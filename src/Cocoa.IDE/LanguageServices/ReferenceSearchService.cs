using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.IDE.Services;

namespace Cocoa.IDE.LanguageServices;

/// <summary>一处符号引用（或声明）位置，行列与偏移均为 1-based 行列 / 0-based 字符偏移。</summary>
public sealed record ReferenceLocation(
    string FilePath,
    int Offset,
    int Length,
    int Line,
    int Column,
    string LineText);

public sealed record ReferenceSearchResult(
    string SymbolName,
    string SymbolDisplay,
    IReadOnlyList<ReferenceLocation> Locations,
    string? Error);

/// <summary>
/// 语义级查找所有引用：在项目/解决方案文件内容快照上建立统一编译，
/// 解析光标处符号后逐个候选标识符 token 做语义确认（排除同名不同符号的误报）。
/// </summary>
public static class ReferenceSearchService
{
    public static ReferenceSearchResult FindReferences(
        string activeFilePath,
        string activeContent,
        int offset,
        IReadOnlyList<(string FilePath, string Content)> files,
        ProjectContext? context)
    {
        if (string.IsNullOrEmpty(activeFilePath))
            return new ReferenceSearchResult("", "", Array.Empty<ReferenceLocation>(), "请先打开源文件");

        var snapshot = new List<(string FilePath, string Text)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        snapshot.Add((activeFilePath, activeContent ?? ""));
        seen.Add(activeFilePath);
        foreach (var (path, content) in files)
        {
            if (string.IsNullOrEmpty(path) || !seen.Add(path)) continue;
            snapshot.Add((path, content ?? ""));
        }

        var parsed = new List<(string FilePath, SyntaxTree Tree, string Text)>();
        try
        {
            foreach (var (path, text) in snapshot)
            {
                var tree = SyntaxTree.Parse(Cocoa.Text.SourceText.From(text, path));
                parsed.Add((path, tree, text));
            }

            var references = context?.References?.ToArray() ?? Array.Empty<string>();
            var compilation = Compilation.Create(references, parsed.Select(p => p.Tree).ToArray());
            var trees = parsed.Select(p => p.Tree).ToArray();

            // 活动文件必须使用解析目标时的同一个 SemanticModel 实例，局部变量/形参符号才能按引用相等匹配。
            var activeIndex = parsed.FindIndex(p => string.Equals(p.FilePath, activeFilePath, StringComparison.OrdinalIgnoreCase));
            if (activeIndex < 0)
                return new ReferenceSearchResult("", "", Array.Empty<ReferenceLocation>(), "未找到当前文件");
            var activeModel = compilation.GetSemanticModel(trees[activeIndex]);
            var resolved = SemanticModelHost.ResolveSymbolAt(trees[activeIndex], activeModel, offset);
            if (resolved is not { symbol: { } targetSymbol })
                return new ReferenceSearchResult("", "", Array.Empty<ReferenceLocation>(), "光标处没有可识别的符号");
            if (string.IsNullOrEmpty(targetSymbol.Name))
                return new ReferenceSearchResult("", "", Array.Empty<ReferenceLocation>(), "光标处符号没有可重命名的名称");

            var targetTree = trees[activeIndex];
            var targetFunction = FindEnclosingFunctionSpan(targetTree, offset);
            var locations = new List<ReferenceLocation>();
            for (var i = 0; i < parsed.Count; i++)
            {
                var (path, tree, text) = parsed[i];
                var model = i == activeIndex ? activeModel : compilation.GetSemanticModel(tree);
                foreach (var token in tree.Root.DescendantTokens())
                {
                    if (token.IsMissing || token.Kind != SyntaxKind.IdentifierToken) continue;
                    if (!string.Equals(token.Text, targetSymbol.Name, StringComparison.Ordinal)) continue;

                    var candidate = SemanticModelHost.ResolveSymbolAt(tree, model, token.Span.Start);
                    if (candidate is not { symbol: { } candidateSymbol })
                        continue;
                    if (!SymbolsMatch(candidateSymbol, targetSymbol) &&
                        !ContextualParameterMatch(candidateSymbol, targetSymbol, tree, token.Span.Start, targetTree, targetFunction))
                        continue;

                    var (line, column) = GlobalSearchService.GetLineColumn(text, token.Span.Start);
                    var lineText = GlobalSearchService.GetLineText(text, line);
                    locations.Add(new ReferenceLocation(path, token.Span.Start, token.Span.Length, line, column, lineText));
                }
            }

            return new ReferenceSearchResult(targetSymbol.Name, targetSymbol.ToString() ?? targetSymbol.Name, locations, null);
        }
        catch (Exception ex)
        {
            return new ReferenceSearchResult("", "", Array.Empty<ReferenceLocation>(), "分析失败：" + ex.Message);
        }
    }

    /// <summary>符号等价：优先引用相等；跨 SemanticModel 的全局/成员符号按种类+名称+所属类型+签名比对。</summary>
    public static bool SymbolsMatch(Symbol candidate, Symbol target)
    {
        if (ReferenceEquals(candidate, target)) return true;
        if (candidate.Kind != target.Kind || !string.Equals(candidate.Name, target.Name, StringComparison.Ordinal))
            return false;

        switch (candidate)
        {
            case FunctionSymbol cf when target is FunctionSymbol tf:
                return string.Equals(cf.ContainingClass == null ? null : TypeIdentity(cf.ContainingClass),
                           tf.ContainingClass == null ? null : TypeIdentity(tf.ContainingClass), StringComparison.Ordinal)
                       && string.Equals(cf.Namespace, tf.Namespace, StringComparison.Ordinal)
                       && cf.Parameters.Length == tf.Parameters.Length
                       && cf.IsConstructor == tf.IsConstructor
                       && cf.IsStatic == tf.IsStatic
                       && string.Equals(cf.ContainingProperty?.Name, tf.ContainingProperty?.Name, StringComparison.Ordinal);

            case NamedTypeSymbol ct when target is NamedTypeSymbol tt:
                return string.Equals(TypeIdentity(ct), TypeIdentity(tt), StringComparison.Ordinal);

            case FieldSymbol cf when target is FieldSymbol tf:
                return string.Equals(TypeIdentity(cf.ContainingClass), TypeIdentity(tf.ContainingClass), StringComparison.Ordinal);

            case PropertySymbol cp when target is PropertySymbol tp:
                return string.Equals(TypeIdentity(cp.ContainingClass), TypeIdentity(tp.ContainingClass), StringComparison.Ordinal)
                       && cp.IsIndexer == tp.IsIndexer;

            case EventSymbol ce when target is EventSymbol te:
                return string.Equals(TypeIdentity(ce.ContainingClass), TypeIdentity(te.ContainingClass), StringComparison.Ordinal);

            case GlobalVariableSymbol:
                return true;

            // 局部变量/形参/type parameter 仅在同一语法树/同一 SemanticModel 内有意义（已由 ReferenceEquals 覆盖）。
            default:
                return false;
        }
    }

    /// <summary>形参在不同绑定路径下可能是不同 ParameterSymbol 实例：按所属函数范围 + 序号/名称/类型确认。</summary>
    private static bool ContextualParameterMatch(
        Symbol candidate, Symbol target, SyntaxTree tree, int offset,
        SyntaxTree targetTree, (int Start, int End)? targetFunction)
    {
        if (!ReferenceEquals(tree, targetTree)) return false;
        if (candidate is not ParameterSymbol cp || target is not ParameterSymbol tp) return false;
        if (cp.Ordinal != tp.Ordinal || cp.Name != tp.Name || cp.Type?.ToString() != tp.Type?.ToString())
            return false;
        var candidateFunction = FindEnclosingFunctionSpan(tree, offset);
        return candidateFunction != null && targetFunction != null &&
               candidateFunction.Value.Start == targetFunction.Value.Start &&
               candidateFunction.Value.End == targetFunction.Value.End;
    }

    private static (int Start, int End)? FindEnclosingFunctionSpan(SyntaxTree tree, int offset)
    {
        SyntaxNode? best = null;
        foreach (var node in tree.Root.DescendantNodes())
        {
            if (node.Kind != SyntaxKind.FunctionDeclaration) continue;
            if (node.Span.Start <= offset && offset <= node.Span.End &&
                (best == null || node.Span.Length < best.Span.Length))
                best = node;
        }
        return best == null ? null : (best.Span.Start, best.Span.End);
    }

    private static string TypeIdentity(NamedTypeSymbol type) =>
        type.ContainingType != null
            ? TypeIdentity(type.ContainingType) + "." + type.Name
            : type.FullName;
}
