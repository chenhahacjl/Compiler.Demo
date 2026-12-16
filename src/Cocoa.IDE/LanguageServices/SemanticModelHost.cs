using System.Collections.Immutable;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.IDE.Services;

namespace Cocoa.IDE.LanguageServices;

/// <summary>语义服务入口：为单个标签持有最新 Compilation + SemanticModel，
/// 提供光标位置 → 符号 的解析、Hover、F12、补全。</summary>
public sealed class SemanticModelHost
{
    private Compilation? _compilation;
    private SyntaxTree? _tree;
    private SemanticModel? _model;
    private ImmutableArray<SyntaxTree> _otherTrees = ImmutableArray<SyntaxTree>.Empty;
    private string[] _references = Array.Empty<string>();

    /// <summary>用当前文本重建多文件编译（含工程源文件集与引用，跨文件 F12/Hover/补全解析）。</summary>
    public void Update(string text, string fileName, ProjectContext? context = null)
    {
        _tree = SyntaxTree.Parse(Cocoa.Text.SourceText.From(text, fileName));

        var trees = new List<SyntaxTree> { _tree };
        var references = new List<string>();
        if (context != null)
        {
            references.AddRange(context.References);
            foreach (var path in context.SourceFiles)
            {
                if (string.Equals(path, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (System.IO.File.Exists(path))
                        trees.Add(SyntaxTree.Load(path));
                }
                catch { /* 忽略损坏文件 */ }
            }
        }

        _compilation = Compilation.Create(references.ToArray(), trees.ToArray());
        // 缓存语义模型：GetSemanticModel 每次都新建模型，跨调用比对符号引用会失效（本地变量 F12）
        _model = _compilation.GetSemanticModel(_tree);
        _references = references.ToArray();
        _otherTrees = trees.Skip(1).ToImmutableArray();
    }

    /// <summary>容错探针：在文本 offset 处插入占位符后重建单文件语义（复用其它语法树与引用），
    /// 用于补全时未完成语法（如 `obj.`）导致整句绑定失败的场景。返回 null 表示不可用。</summary>
    public SemanticModelHost? WithInsertion(int offset, string insert)
    {
        if (_tree == null || _compilation == null) return null;
        if (offset < 0 || offset > _tree.Text.Length) return null;

        try
        {
            var patchedText = _tree.Text.ToString().Insert(offset, insert);
            var patchedTree = SyntaxTree.Parse(
                Cocoa.Text.SourceText.From(patchedText, _tree.Text.FileName));

            var all = new List<SyntaxTree> { patchedTree };
            all.AddRange(_otherTrees);

            var clone = new SemanticModelHost
            {
                _tree = patchedTree,
                _compilation = Compilation.Create(_references, all.ToArray()),
                _references = _references,
                _otherTrees = _otherTrees,
            };
            clone._model = clone._compilation.GetSemanticModel(patchedTree);
            return clone;
        }
        catch
        {
            return null;
        }
    }

    public SyntaxTree? Tree => _tree;
    public Compilation? Compilation => _compilation;

    /// <summary>当前编译/语法树的语义模型（与 <see cref="ResolveSymbolAt"/> 同一实例，符号引用可比对）。</summary>
    public SemanticModel? Model => _model;

    /// <summary>定位 offset 处最深的 SyntaxToken（跳过缺失令牌）。</summary>
    public static SyntaxToken? FindToken(SyntaxTree tree, int offset)
    {
        // 优先严格包含 [Start, End)：紧邻的 `(` 等前一个 token 的 End 等于后一个 token 的 Start，
        // 若用闭区间会把 offset 判给前一个 token（导致 `f(x)` 里的 x、`(x: i32)` 形参声明解析失败）。
        SyntaxToken? endExact = null;
        foreach (var token in tree.Root.DescendantTokens())
        {
            if (token.IsMissing) continue;
            if (token.Span.Start <= offset && offset < token.Span.End)
                return token;
            if (token.Span.End == offset && endExact == null)
                endExact = token;
        }
        return endExact;
    }

    /// <summary>解析 offset 处的符号。优先 GetSymbolInfo（精确），声明仅名字位置采用，类型兜底。</summary>
    public (Symbol? symbol, SyntaxNode? node)? ResolveSymbolAt(int offset)
    {
        if (_tree == null || _compilation == null) return null;
        var model = _model ?? _compilation.GetSemanticModel(_tree);
        return ResolveSymbolAt(_tree, model, offset);
    }

    /// <summary>在指定语法树/语义模型中解析 offset 处的符号（跨文件查找引用/重命名共用）。</summary>
    public static (Symbol? symbol, SyntaxNode? node)? ResolveSymbolAt(SyntaxTree tree, SemanticModel model, int offset)
    {
        var token = FindToken(tree, offset);
        if (token == null) return null;

        // 0) 声明名字 token：局部变量/形参/字段/属性/事件/函数/类型（补齐 GetDeclaredSymbol 未覆盖的成员声明）
        if (TryResolveDeclarationToken(model, token) is { } declaration)
            return declaration;

        var cursor = token.Parent;
        while (cursor != null && cursor.Kind != SyntaxKind.CompilationUnit)
        {
            // 1) 表达式/调用 → 符号（最精确）
            var info = model.GetSymbolInfo(cursor);
            if (info != null)
            {
                // 类内非限定静态调用（如 `Factorial(...)`）被绑定为 this 类型 → 按名字回落到该类型成员
                if (info is NamedTypeSymbol namedType && token.Kind == SyntaxKind.IdentifierToken &&
                    token.Text != namedType.Name)
                {
                    var member = namedType.GetMethod(token.Text)
                        ?? (Symbol?)namedType.GetField(token.Text)
                        ?? namedType.GetProperty(token.Text);
                    if (member != null) return (member, cursor);
                }

                return (info, cursor);
            }

            // 2) 类型信息（仅当确实是名字/类型节点时）
            var type = model.GetTypeInfo(cursor);
            if (type != null && type != TypeSymbol.Error && cursor.Span.Start == token.Span.Start && cursor.Span.End == token.Span.End)
                return (type, cursor);

            // 3) 声明：仅当 token 位于声明名字处才返回（避免外层声明误命中）
            var declared = model.GetDeclaredSymbol(cursor);
            if (declared != null)
            {
                var nameLoc = cursor.GetDeclarationNameLocation();
                if (nameLoc != null && nameLoc.Value.Span.Start <= token.Span.Start && token.Span.Start <= nameLoc.Value.Span.End)
                    return (declared, cursor);
            }

            cursor = cursor.Parent;
        }

        // 兜底：无类型名称（如未知标识符）
        return (null, token.Parent);
    }

    /// <summary>声明名字 token → 符号：局部变量/形参/字段/属性/事件/函数/类/枚举（局部变量用绑定操作匹配）。</summary>
    private static (Symbol? symbol, SyntaxNode? node)? TryResolveDeclarationToken(SemanticModel model, SyntaxToken token)
    {
        if (token.Kind != SyntaxKind.IdentifierToken) return null;

        switch (token.Parent)
        {
            case VariableDeclarationSyntax variableDecl when ReferenceEquals(variableDecl.Identifier, token):
                if (model.GetOperation(variableDecl) is BoundVariableDeclaration { Variable: var variable })
                    return (variable, variableDecl);
                break;

            case ParameterSyntax parameterSyntax when ReferenceEquals(parameterSyntax.Identifier, token):
                foreach (var ancestor in parameterSyntax.Ancestors())
                {
                    if (ancestor is not FunctionDeclarationSyntax functionDecl) continue;
                    var function = ResolveFunctionSymbol(functionDecl, model);
                    if (function != null)
                    {
                        var parameter = function.Parameters.FirstOrDefault(p => !p.IsThisParameter && p.Name == token.Text)
                            ?? function.Parameters.FirstOrDefault(p => p.Name == token.Text);
                        if (parameter != null) return (parameter, parameterSyntax);
                    }
                    break;
                }
                break;

            case FunctionDeclarationSyntax functionDecl when ReferenceEquals(functionDecl.Identifier, token):
                if (ResolveFunctionSymbol(functionDecl, model) is { } functionSymbol)
                    return (functionSymbol, functionDecl);
                break;

            case ClassFieldDeclarationSyntax fieldDecl when ReferenceEquals(fieldDecl.Identifier, token):
                if (FindEnclosingType(fieldDecl, model) is { } fieldType && fieldType.GetField(token.Text) is { } field)
                    return (field, fieldDecl);
                break;

            case PropertyDeclarationSyntax propertyDecl when ReferenceEquals(propertyDecl.Identifier, token):
                if (FindEnclosingType(propertyDecl, model) is { } propertyType && propertyType.GetProperty(token.Text) is { } property)
                    return (property, propertyDecl);
                break;

            case EventDeclarationSyntax eventDecl when ReferenceEquals(eventDecl.Identifier, token):
                if (FindEnclosingType(eventDecl, model) is { } eventType && eventType.GetEvent(token.Text) is { } eventSymbol)
                    return (eventSymbol, eventDecl);
                break;

            case ClassDeclarationSyntax classDecl when ReferenceEquals(classDecl.Identifier, token):
                if (model.GetDeclaredSymbol(classDecl) is { } classSymbol)
                    return (classSymbol, classDecl);
                break;

            case EnumDeclarationSyntax enumDecl when ReferenceEquals(enumDecl.Identifier, token):
                if (model.GetDeclaredSymbol(enumDecl) is { } enumSymbol)
                    return (enumSymbol, enumDecl);
                break;
        }

        return null;
    }

    private static NamedTypeSymbol? FindEnclosingType(SyntaxNode node, SemanticModel model)
    {
        for (var current = node.Parent; current != null; current = current.Parent)
        {
            if (current is ClassDeclarationSyntax classDecl && model.GetDeclaredSymbol(classDecl) is NamedTypeSymbol type)
                return type;
        }
        return null;
    }

    /// <summary>由函数声明语法找到其函数符号（顶层函数经 GetDeclaredSymbol；类方法按父类型 Methods 匹配 Declaration）。</summary>
    private static FunctionSymbol? ResolveFunctionSymbol(SyntaxNode functionDecl, SemanticModel model)
    {
        if (model.GetDeclaredSymbol(functionDecl) is FunctionSymbol direct) return direct;

        for (var current = functionDecl.Parent; current != null; current = current.Parent)
        {
            if (!current.Kind.ToString().Contains("ClassDeclaration", StringComparison.Ordinal)) continue;
            if (model.GetDeclaredSymbol(current) is NamedTypeSymbol type)
                return type.Methods.FirstOrDefault(m => ReferenceEquals(m.Declaration, functionDecl));
            break;
        }
        return null;
    }

    /// <summary>补全候选：作用域内符号（全局函数/变量/类/枚举/内建函数/内建类型；给定 offset 时含形参与局部变量）。</summary>
    public IEnumerable<Symbol> GetScopeSymbols(int offset = -1)
    {
        if (_compilation == null) yield break;

        foreach (var f in _compilation.Functions)
            if (f.ContainingClass == null && !f.IsConstructor && !f.IsLambda)
                yield return f;

        foreach (var v in _compilation.Variables)
            yield return v;

        foreach (var cls in _compilation.GlobalScope.Classes)
            yield return cls;

        foreach (var en in _compilation.GlobalScope.Enums)
            yield return en;

        foreach (var b in BuiltinFunctions.GetAll())
            yield return b;

        foreach (var t in _compilation.GlobalNamespace.GetTypeMembers())
            yield return t;

        if (offset >= 0)
            foreach (var local in GetLocalsAt(offset))
                yield return local;
    }

    /// <summary>光标所在函数的形参 + 声明于光标之前的局部变量（含 for 循环变量）。</summary>
    private IEnumerable<Symbol> GetLocalsAt(int offset)
    {
        if (_tree == null || _model == null) yield break;

        offset = Math.Clamp(offset, 0, _tree.Text.Length);

        // 按 span 包含关系找最内层函数声明（不依赖 token，避免光标落在空白/trivia 时找不到）
        SyntaxNode? functionDecl = null;
        foreach (var node in _tree.Root.DescendantNodes())
        {
            if (!node.Kind.ToString().Contains("FunctionDeclaration", StringComparison.Ordinal)) continue;
            if (node.Span.Start <= offset && offset <= node.Span.End &&
                (functionDecl == null || node.Span.Length < functionDecl.Span.Length))
                functionDecl = node;
        }
        if (functionDecl == null) yield break;

        var model = _model;
        if (ResolveFunctionSymbol(functionDecl, model) is { } function)
            foreach (var parameter in function.Parameters)
                yield return parameter;

        foreach (var node in functionDecl.DescendantNodes())
        {
            if (model.GetOperation(node) is BoundVariableDeclaration { Variable: var variable } declaration
                && declaration.Syntax != null
                && declaration.Syntax.Span.Start < offset)
                yield return variable;
        }
    }

    /// <summary>成员补全：类型的所有公开成员（含继承与 facade）。</summary>
    public static IEnumerable<(Symbol symbol, string insertText, bool isMethod)> GetMembers(TypeSymbol type, bool staticContext)
    {
        if (type is not NamedTypeSymbol named) yield break;

        foreach (var m in named.Methods)
        {
            if (IsUsableMember(m, staticContext) && !m.IsAccessor() && !m.IsConstructor && !m.IsLambda && !m.IsIndexer())
                yield return (m, m.Name, true);
        }

        foreach (var p in named.Properties)
        {
            if (p.IsStatic == staticContext && p.Visibility is Visibility.Public or Visibility.Internal)
                yield return (p, p.Name, false);
        }

        foreach (var f in named.Fields)
        {
            if (f.IsStatic == staticContext && f.Visibility is Visibility.Public or Visibility.Internal)
                yield return (f, f.Name, false);
        }

        foreach (var e in named.Events)
        {
            if (e.IsStatic == staticContext && e.Visibility is Visibility.Public or Visibility.Internal)
                yield return (e, e.Name, false);
        }

        if (named.FacadeCompanion != null && named.FacadeCompanion != named)
        {
            foreach (var item in GetMembers(named.FacadeCompanion, staticContext))
                yield return item;
        }
    }

    private static bool IsUsableMember(FunctionSymbol m, bool staticContext)
    {
        if (m.ContainingProperty != null) return false;
        if (m.IsAccessor() || m.IsConstructor || m.IsLambda || m.IsIndexer()) return false;
        if (m.IsStatic != staticContext) return false;
        return m.Visibility is Visibility.Public or Visibility.Internal;
    }

    private static bool IsTypeContext(SyntaxNode node)
    {
        // 粗略：节点本身就是类型声明或类型引用时不为补全返回类型符号
        return node is SyntaxToken t && t.IsMissing == false && node.Parent != null &&
               (node.Parent.Kind.ToString().Contains("Type")
                || node.Parent.Kind.ToString().Contains("Declaration"));
    }
}

internal static class MemberExtensions
{
    public static bool IsAccessor(this FunctionSymbol m) => m.IsPropertyAccessor || m.ContainingProperty != null;
    public static bool IsIndexer(this FunctionSymbol m) => m.ContainingProperty is { IsIndexer: true };
}
