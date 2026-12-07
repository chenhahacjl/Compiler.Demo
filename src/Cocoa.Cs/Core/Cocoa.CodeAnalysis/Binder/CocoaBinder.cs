using Cocoa.CodeAnalysis.Lowering;
using CoreSyntaxNodes = Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;
using CoreSyntax = Cocoa.CodeAnalysis.Syntax;
using Cocoa.Text;
using Cocoa.CodeAnalysis.Bound;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Cocoa.CodeAnalysis.Binder
{
    /// <summary>
    /// 绑定器
    /// </summary>
    public sealed partial class CocoaBinder
    {
        /// <summary>
        /// 嵌入式引擎回调放行钩子（M3）：syscall 声明未命中内置表时回调此委托；
        /// 返回 true 表示该名为引擎注册的 C# 回调（不再报 SyscallFunctionUnknown）。
        /// 进程级静态委托：REPL/CLI 不注册 → 行为不变；CocoaEngine 注册后按回调表裁决。
        /// </summary>
        public static Func<string, bool>? SyscallCallbackResolver;

        /// <summary>P5 步骤 1：绑定期只读上下文聚合（诊断/引用/using/内建解析/运算符/扩展方法/全局命名空间/coa 库/环境元组缓存）。</summary>
        private readonly BindingContext _context;

        private DiagnosticBag _diagnostics => _context.Diagnostics;
        private bool _isScript => _context.IsScript;
        private string[] _references => _context.References;
        private Func<string, TypeSymbol?> _builtinTypeResolver => _context.BuiltinTypeResolver;
        private List<string> _usingNamespaces => _context.UsingNamespaces;
        private List<string> _usingStatics => _context.UsingStatics;
        private Dictionary<string, string> _usingAliases => _context.UsingAliases;
        private ImmutableArray<CoaProgram> _coaLibraries => _context.CoaLibraries;
        private ImmutableHashSet<string> _ambiguousCoaTypeNames => _context.AmbiguousCoaTypeNames;
        private NamespaceSymbol? _globalNamespace => _context.GlobalNamespace;
        internal OperatorRegistry _operators => _context.Operators;
        private Dictionary<FunctionSymbol, NamedTypeSymbol> _environmentClasses => _context.EnvironmentClasses;
        private Dictionary<string, NamedTypeSymbol> _tupleTypes => _context.TupleTypes;
        private Dictionary<FunctionSymbol, BoundBlockStatement> _tupleCtorBodies => _context.TupleCtorBodies;
        private HashSet<FunctionSymbol> _extensionMethods => _context.ExtensionMethods;

        /// <summary>P5 步骤 2：绑定主体上下文（当前函数/类/声明类/泛型参数/环境宿主/lambda 深度）。</summary>
        private readonly BindingSubject _subject = new();

        private FunctionSymbol? _function => _subject.Function;
        private NamedTypeSymbol? _currentClass => _subject.CurrentClass;
        private NamedTypeSymbol? _bindingClass
        {
            get => _subject.BindingClass;
            set => _subject.BindingClass = value;
        }

        private ImmutableArray<TypeParameterSymbol> _declaringMethodTypeParameters
        {
            get => _subject.DeclaringMethodTypeParameters;
            set => _subject.DeclaringMethodTypeParameters = value;
        }

        private FunctionSymbol? _environmentOwner
        {
            get => _subject.EnvironmentOwner;
            set => _subject.EnvironmentOwner = value;
        }

        private int _lambdaBodyDepth
        {
            get => _subject.LambdaBodyDepth;
            set => _subject.LambdaBodyDepth = value;
        }

        /// <summary>P5 步骤 2：作用域栈（当前作用域 + 推弹）。</summary>
        private ScopeStack _scopeStack = null!;
        private BoundScope _scope => _scopeStack.Current;

        /// <summary>P5 步骤 2：泛型绑定上下文（Monomorphizer 类型实参名映射）。</summary>
        private readonly GenericBindingContext _generic = new GenericBindingContext();
        private Dictionary<string, TypeSymbol> _typeArgumentsByName => _generic.TypeArgumentsByName;

        /// <summary>循环嵌套上下文栈（绑定期专用）：break/continue 合法性校验（空栈即非法）与目标标签解析。
        /// 元素为绑定期脱糖（foreach→while / switch→if 链）生成的跳转目标：<see cref="BoundLoopStatement"/> 的
        /// Break/Continue 标签在体绑定前即由 <see cref="_labelCounter"/> 生成并压栈；switch 压 (switchEnd, null)
        /// 使 break 落到节末、continue 穿透到外层循环（C# 语义）。标签只在此处消费，不参与发射期分配。</summary>
        private Stack<(BoundLabel BreakLabel, BoundLabel? ContinueLabel)> _loopNestingStack = new Stack<(BoundLabel BreakLabel, BoundLabel? ContinueLabel)>();

        /// <summary>绑定期脱糖合成名序号：为 foreach/switch/事件脱糖生成的隐藏局部（__foreach_*/__switch_v/__evt*）
        /// 与循环/节标签（break/continue/switchend）提供唯一后缀。属绑定语义状态（标签在绑定期间即解析为
        /// BoundGotoStatement，且合成局部名在树内被多处引用），非纯降级期状态，故不迁 Lowerer。</summary>
        private int _labelCounter;

        /// <summary>lambda 提升全局序号（6e-M22 C4）：进程内单调，保证合成名 `__Lambda$N` 唯一。</summary>
        private static int _lambdaGlobalSequence;

        private bool IsBindingLambdaBody() => _lambdaBodyDepth > 0;

        /// <summary>设置声明绑定上下文（BindGlobalScope 阶段 3/3.2/3.5 调用）。</summary>
        internal void SetBindingClass(NamedTypeSymbol? classType) => _bindingClass = classType;

        internal CocoaBinder(bool isScript, BoundScope? parent, FunctionSymbol? function, ImmutableArray<string> references, ImmutableArray<string> usingNamespaces, Func<string, TypeSymbol?> builtinTypeResolver, ImmutableArray<string> usingStatics = default, ImmutableDictionary<string, string> usingAliases = null!, ImmutableArray<CoaProgram> coaLibraries = default, NamespaceSymbol? globalNamespace = null, OperatorRegistry? operators = null)
        {
            _scopeStack = ScopeStack.Create(parent);
            _subject.Function = function;
            _subject.CurrentClass = function?.ContainingClass;
            _context = new BindingContext(
                isScript,
                references.ToArray(),
                builtinTypeResolver,
                usingNamespaces,
                usingStatics,
                usingAliases,
                coaLibraries,
                globalNamespace,
                operators ?? new OperatorRegistry(),
                new DiagnosticBag());

            if (function != null)
            {
                foreach (var parameter in function.Parameters)
                {
                    _scope.TryDeclareVariable(parameter);
                }
            }
        }

        /// <summary>
        /// 构建 coa 库的 GlobalNamespace 树（与 Compilation.GlobalNamespace 同款逻辑）。
        /// 供绑定期 LookupType 解析未进 scope 的 coa 泛型定义/类/枚举。
        /// </summary>
        private static NamespaceSymbol BuildCoaGlobalNamespace(ImmutableArray<CoaProgram> coaLibraries)
        {
            var root = NamespaceSymbol.CreateGlobal();
            if (coaLibraries.IsDefaultOrEmpty)
            {
                return root;
            }

            foreach (var type in coaLibraries.SelectMany(l => l.Enums)
                                             .Concat(coaLibraries.SelectMany(l => l.Classes))
                                             .Concat(coaLibraries.SelectMany(l => l.GenericDefinitions)))
            {
                var ns = NamespaceSymbol.GetOrCreateNamespace(root, type.Namespace);
                ns.AddTypeMember(type);
            }

            foreach (var function in coaLibraries.SelectMany(l => l.Functions).Where(f => f.ContainingClass == null))
            {
                var ns = NamespaceSymbol.GetOrCreateNamespace(root, function.Namespace);
                ns.AddFunctionMember(function);
            }

            return root;
        }

        public static BoundGlobalScope BindGlobalScope(bool isScript, BoundGlobalScope? previous, ImmutableArray<CoreSyntax.SyntaxTree> syntaxTrees, string entryPointName = "Main", string[]? references = null, ImmutableArray<CoaProgram> coaLibraries = default)
        {
            // 6e-M19 M2-c：System.Object 成员面注入（幂等）——须先于类成员绑定，
            // 用户类 override 解析与成员沿链上溯依赖 Object 四虚方法已就位
            SystemObjectMembers.Ensure();

            // 6e-M22 C5+：委托根继承链惰性初始化（须在 SystemObjectMembers.Ensure 之后，
            // 彼时 TypeSymbol.Object 已构造完成，转发 SystemObject 才能读到有效对象根）
            NamedTypeSymbol.EnsureDelegateBaseTypes();

            var parentScope = CreateParentScope(previous);
            InjectCoaSymbols(parentScope, coaLibraries);

            // 6e-M22 C5+：内建 Delegate/MulticastDelegate 注册进根作用域（类型位置可用）
            parentScope.TryDeclareClass(NamedTypeSymbol.SystemDelegate);
            parentScope.TryDeclareClass(NamedTypeSymbol.SystemMulticastDelegate);

            // 脚本链（REPL）：using 延续先前提交（对齐 csi）；非脚本编译每次独立
            var seedUsings = isScript && previous != null ? previous.UsingNamespaces : ImmutableArray<string>.Empty;
            var seedStatics = isScript && previous != null ? previous.UsingStatics : default(ImmutableArray<string>);

            // coa 泛型定义不进 scope（InjectCoaSymbols 跳过 gcls），其类型引用（如 `List<i32>`、
            // `ImmutableArray<i32>`）须经 GlobalNamespace 树解析。此前 BindGlobalScope 未传
            // globalNamespace，导致绑定期 LookupType 找不到 coa 泛型类型。此处按 Compilation
            // 同款逻辑构建并传入（Imports 见 Compilation.GlobalNamespace）。
            var globalNs = BuildCoaGlobalNamespace(coaLibraries);
            var binder = new CocoaBinder(isScript, parentScope, null, references?.ToImmutableArray() ?? ImmutableArray<string>.Empty, seedUsings, BuiltinTypes.Lookup, seedStatics, coaLibraries: coaLibraries, globalNamespace: globalNs);

            binder.Diagnostics.AddRange(syntaxTrees.SelectMany(st => st.Diagnostics));
            if (binder.Diagnostics.HasErrors())
            {
                return new BoundGlobalScope(previous, binder.Diagnostics.ToImmutableArray(), null, null, ImmutableArray<FunctionSymbol>.Empty, ImmutableArray<NamedTypeSymbol>.Empty, ImmutableArray<NamedTypeSymbol>.Empty, ImmutableArray<VariableSymbol>.Empty, ImmutableArray<BoundStatement>.Empty, seedUsings, seedStatics, ImmutableDictionary<string, string>.Empty, (references ?? Array.Empty<string>()).ToImmutableArray());
            }

            var globalStatements = syntaxTrees.SelectMany(st => st.GetRootMembers())
                                              .OfType<GlobalStatementSyntax>();

            string? importedDll = null;

            var classFunctions = new List<FunctionSymbol>();
            var allClasses = new List<(ClassDeclarationSyntax Syntax, string Namespace)>();
            var pendingDelegates = new List<(DelegateDeclarationSyntax Syntax, string Namespace)>();
            var allInterfaces = new List<(InterfaceDeclarationSyntax Syntax, string Namespace)>();
            var allEnums = new List<(EnumDeclarationSyntax Syntax, string Namespace)>();
            var pendingFunctions = new List<(FunctionDeclarationSyntax Syntax, string Namespace, string? Dll)>();
            var usingDirectives = new List<UsingDirectiveSyntax>();

            // 阶段 1：处理 import/function/enum/using + 收集所有类/接口/枚举声明（递归 namespace）
            foreach (var member in syntaxTrees.SelectMany(st => st.GetRootMembers()))
            {
                if (member is ImportClauseSyntax importClause)
                {
                    importedDll = importClause.DllName;
                }
                else if (member is FunctionDeclarationSyntax function)
                {
                    // 函数签名延后到阶段 2.5（接口声明）之后绑定：签名类型可引用接口。
                    // 快照当前 import DLL —— 多个 import 声明各自对应其后的 extern 函数
                    pendingFunctions.Add((function, "", importedDll));
                }
                else if (member is EnumDeclarationSyntax enumDeclaration)
                {
                    allEnums.Add((enumDeclaration, ""));
                }
                else if (member is ClassDeclarationSyntax classDeclaration)
                {
                    allClasses.Add((classDeclaration, ""));
                    // 顶层类的嵌套类型同样要登记（命名空间内的走 CollectClasses 那条路）
                    binder.CollectNestedClasses(classDeclaration, classDeclaration.Identifier.Text, allClasses);
                }
                else if (member is DelegateDeclarationSyntax delegateDeclaration)
                {
                    pendingDelegates.Add((delegateDeclaration, ""));
                }
                else if (member is InterfaceDeclarationSyntax interfaceDeclaration)
                {
                    allInterfaces.Add((interfaceDeclaration, ""));
                }
                else if (member is NamespaceDeclarationSyntax namespaceDeclaration)
                {
                    binder.CollectClasses(namespaceDeclaration, "", allClasses);
                    binder.CollectInterfaces(namespaceDeclaration, "", allInterfaces);
                    binder.CollectEnums(namespaceDeclaration, "", allEnums);
                    binder.CollectNamespaceFunctions(namespaceDeclaration, "", importedDll, pendingFunctions);
                    binder.CollectNamespaceUsings(namespaceDeclaration, binder._usingNamespaces, usingDirectives);
                }
                else if (member is UsingDirectiveSyntax usingDirective)
                {
                    binder.CollectUsingDirective(usingDirective);
                    usingDirectives.Add(usingDirective);
                }
            }

            // 阶段 1.4：using 命名空间解析警告（6e-M15）——在程序/引用/.coa 库中都找不到时发警告
            binder.ReportUnresolvedUsings(usingDirectives, allClasses, allInterfaces, allEnums, pendingFunctions, coaLibraries);

            // 阶段 1.5：绑定枚举（顶层 + 命名空间内）
            foreach (var (syntax, ns) in allEnums)
            {
                binder.BindEnumDeclaration(syntax, ns);
            }

            // 阶段 2：声明所有类壳（部分类按全名+泛型元数分组合并为同一符号；两阶段：类可前向引用基类）
            var classGroups = new List<(NamedTypeSymbol Type, List<(ClassDeclarationSyntax Syntax, string Namespace)> Parts)>();
            var classByName = new Dictionary<string, List<(ClassDeclarationSyntax Syntax, string Namespace)>>();

            foreach (var (syntax, ns) in allClasses)
            {
                // 分组键含泛型元数：同名不同元数的泛型类（如 ValueTuple<T1>..<T1..T7>）是独立符号，
                // 不得按名字合并为 partial（否则首段类型参数表被套用到全部段）
                var arity = syntax.TypeParameters?.Parameters.Length ?? 0;
                var fullName = (ns.Length == 0 ? syntax.Identifier.Text : ns + "." + syntax.Identifier.Text) + "`" + arity;
                if (!classByName.TryGetValue(fullName, out var parts))
                {
                    parts = new List<(ClassDeclarationSyntax Syntax, string Namespace)>();
                    classByName.Add(fullName, parts);
                }

                parts.Add((syntax, ns));
            }

            foreach (var parts in classByName.Values)
            {
                classGroups.Add((binder.DeclareClassGroup(parts), parts));
            }

            // B9：登记嵌套类型的外层符号（语法父子关系是权威来源）。
            // FullName/Namespace 仍沿用「外层限定名进 Namespace」的既有模型，供全名查找/Coa 兼容；
            // ContainingType 供 IL TypeDef/NestedClass 与嵌套私有访问判定使用。
            var classBySyntax = new Dictionary<ClassDeclarationSyntax, NamedTypeSymbol>();
            foreach (var (type, parts) in classGroups)
            {
                foreach (var (syntax, _) in parts)
                {
                    classBySyntax[syntax] = type;
                }
            }

            foreach (var (type, parts) in classGroups)
            {
                var outerSyntax = FindContainingClassSyntax(parts[0].Syntax);
                if (outerSyntax != null && classBySyntax.TryGetValue(outerSyntax, out var outerType))
                {
                    type.ContainingType = outerType;
                }
            }

            // 阶段 2.5：声明接口（先于类，类可实现后声明的接口）
            var interfaceSymbols = new List<(InterfaceDeclarationSyntax Syntax, string Namespace, NamedTypeSymbol Symbol)>();
            foreach (var (syntax, ns) in allInterfaces)
            {
                var symbol = binder.DeclareInterfaceSymbol(syntax, ns);
                interfaceSymbols.Add((syntax, ns, symbol));
            }

            // 阶段 3：绑定接口（基接口 + 抽象成员）→ 泛型约束（6e-M20 阶段 3.2）→ 类成员 → 接口实现完整性检查
            foreach (var (syntax, ns, symbol) in interfaceSymbols)
            {
                binder.SetBindingClass(symbol);
                binder.BindInterfaceDeclaration(syntax, symbol, classFunctions);
            }

            binder.SetBindingClass(null);

            // 阶段 3.1：绑定 delegate 声明（6e-M22 D-A）——合成 sealed class extends MulticastDelegate
            foreach (var (delegateSyntax, delegateNs) in pendingDelegates)
            {
                binder.BindTopLevelDelegateDeclaration(delegateSyntax, delegateNs);
            }

            // 阶段 3.2：类泛型 where 约束解析（6e-M20；接口/类符号均已声明）
            foreach (var (classType, parts) in classGroups)
            {
                binder.BindClassWhereClauses(parts, classType);
            }

            // 阶段 3.5：绑定类成员（字段/方法/构造/基类）——基类优先拓扑序（6e-M34）
            foreach (var (classType, parts) in OrderClassesByBaseFirst(classGroups))
            {
                var primary = parts[0].Syntax;

                // 6e-M19 M2-b → 6e-M20 v3：facade 类标记——显式 `facade` 修饰符 或 6e-M32 `[Facade("target")]` attribute 驱动——//
                // 命中 FacadeTargets 且带标记 → 认领；命中但无标记 → 警告（按普通类处理）；
                // 须先于成员绑定，实例方法声明时的降级依赖此标记
                var facadeAttr = binder.TryGetFacadeAttribute(primary, out var facadeAttrTarget);
                var declaredFacade = facadeAttr;
                if (FacadeTargets.TryGetValue(classType.FullName, out var facadeTarget))
                {
                    if (declaredFacade)
                    {
                        classType.IsFacadeClass = true;
                        classType.FacadeThisType = facadeTarget;
                        if (facadeAttr)
                        {
                            classType.FacadeBclTargetName = facadeAttrTarget;
                        }
                    }
                    else
                    {
                        binder.Diagnostics.ReportFacadeMarkerRecommended(primary.Identifier.Location, classType.FullName, facadeTarget!.Name);
                    }
                }

                // 3.5a：先落位全部部分的显式基类（部分类一致性检查 + 循环继承检测）
                foreach (var (baseSyntax, _) in parts)
                {
                    binder.BindClassBase(baseSyntax, classType);
                }

                // 6e-M19 M2-c 前移：无显式基类的非接口类默认继承 System.Object——
                // 须先于成员绑定，override 签名解析/base 表达式/成员沿链上溯依赖基类链就位（接口不默认）。
                // facade struct 无 CO 基类（整类映射到 BCL 值类型），跳过默认 Object 基类。
                if (!classType.IsInterface && classType.BaseType == null &&
                    !declaredFacade)
                {
                    classType.BaseType = NamedTypeSymbol.SystemObject;
                }

                // 6e-M26 Phase3：facade struct → 整类映射到 BCL 值类型（FullName 即 BCL 全名，对齐 facade class 约定）：
                // 不发射 CO TypeDef，类型/成员调用重定向到 BCL（this 为 BCL 值类型，按托管指针传参）。
                // 可选基类子句（单标识符）作为显式映射目标；缺省则直接用 FullName 解析 BCL 类型。
                if (classType.TypeKind == TypeKind.Struct && facadeAttr)
                {
                    classType.IsFacadeClass = true;
                    if (classType.BaseType != null)
                    {
                        if (!classType.BaseType.IsValueType)
                        {
                            binder.Diagnostics.ReportError(primary.Identifier.Location, $"facade struct '{classType.Name}' 的基类 '{classType.BaseType.Name}' 必须是值类型（BCL struct）。");
                        }
                        else
                        {
                            classType.FacadeThisType = classType.BaseType;
                        }
                    }
                }

                // facade interface: facade modifier claims (FullName == BCL interface name, like facade struct; no FacadeTargets whitelist).
                // IL side redirects interface type/impl/member calls to BCL; Evaluator/native use Cocoa interface semantics (vtable to impl class).
                if (classType.TypeKind == TypeKind.Interface && facadeAttr)
                {
                    classType.IsFacadeClass = true;
                }

                // 3.5b：成员绑定
                foreach (var (syntax, ns) in parts)
                {
                    binder.BindClassMembers(syntax, classType, classFunctions, ns);
                }

                binder.DeclareImplicitConstructor(classType, classFunctions, primary);
                binder.DeclareImplicitStaticConstructor(classType, classFunctions, primary);
            }

            // 3.6：枚举 attribute 晚绑定（属性类基链在阶段 3.5a 才就绪；枚举声明于阶段 1.5 过早）
            foreach (var (syntax, ns) in allEnums)
            {
                var enumFullName = ns.Length == 0 ? syntax.Identifier.Text : ns + "." + syntax.Identifier.Text;
                if (binder.FindDeclaredEnumByFullName(enumFullName) is NamedTypeSymbol enumType)
                {
                    enumType.Attributes = binder.BindAttributes(syntax.Attributes, syntax);
                }
            }

            // 3.6b：类 attribute 晚绑定（FacadeAttribute 等基链含 System.Attribute 须在全部 3.5a 基类定型后）
            foreach (var (classType, parts) in classGroups)
            {
                classType.Attributes = binder.BindAttributes(parts[0].Syntax.Attributes, parts[0].Syntax);
            }

            // 阶段 4：接口实现完整性检查（类须实现其所有接口的全部成员）
            foreach (var (classType, parts) in classGroups)
            {
                binder.CheckInterfaceImplementation(classType);
            }

// 阶段 4.5：绑定全局函数签名（类型可引用接口/类）
            foreach (var (function, ns, dll) in pendingFunctions)
            {
                binder.BindFunctionDeclaration(function, ns, dll);
            }

            var statements = ImmutableArray.CreateBuilder<BoundStatement>();

            foreach (var globalStatement in globalStatements)
            {
                var statement = binder.BindGlobalStatement(globalStatement.Statement);

                statements.Add(statement);
            }

            // Check global statements

            var firstGlobalStatementPerSyntaxTree = syntaxTrees
                .Select(st => st.GetRootMembers().OfType<GlobalStatementSyntax>().FirstOrDefault())
                .Where(g => g != null)
                .Select(g => g!)
                .ToArray();

            if (firstGlobalStatementPerSyntaxTree.Length > 1)
            {
                foreach (var globalStatement in firstGlobalStatementPerSyntaxTree)
                {
                    binder.Diagnostics.ReportOnlyOneFileCanHaveGlobalStatements(globalStatement.Location);
                }
            }

            // Check for main/script with global statements

            var functions = binder._scope.GetDeclaredFunctions();
            if (classFunctions.Count > 0)
            {
                functions = functions.AddRange(classFunctions);
            }

            FunctionSymbol? mainFunction;
            FunctionSymbol? scriptFunction;

            if (isScript)
            {
                mainFunction = null;

                if (globalStatements.Any())
                {
                    scriptFunction = new FunctionSymbol("$eval", ImmutableArray<ParameterSymbol>.Empty, TypeSymbol.Object, null);
                }
                else
                {
                    scriptFunction = null;
                }
            }
            else
            {
                scriptFunction = null;

                // 入口解析：`ClassName.Method` / `Namespace.ClassName.Method`（带点）或顶层/类静态函数名（无点）
                var entryLocation = new TextLocation(syntaxTrees[0].Text, new TextSpan(0, 0));
                if (entryPointName.IndexOf('.') >= 0)
                {
                    mainFunction = ResolveQualifiedEntryPoint(binder, entryPointName, entryLocation);
                }
                else
                {
                    var entryCandidates = functions.Where(f => f.Name == entryPointName).ToArray();
                    if (entryCandidates.Length == 1)
                    {
                        mainFunction = entryCandidates[0];
                    }
                    else if (entryCandidates.Length > 1)
                    {
                        // 顶层函数与类静态方法并存（或多个类同名静态方法）→ 歧义诊断，替代 SingleOrDefault 崩溃
                        binder.Diagnostics.ReportAmbiguousEntryPoint(entryLocation, entryPointName);
                        mainFunction = null;
                    }
                    else
                    {
                        mainFunction = null;
                    }
                }

                if (mainFunction != null)
                {
                    var returnTypeOk = mainFunction.ReturnType == TypeSymbol.Void || mainFunction.ReturnType == TypeSymbol.Int32;
                    var parametersOk = mainFunction.Parameters.Length == 0 ||
                                       (mainFunction.Parameters.Length == 1 && mainFunction.Parameters[0].Type == TypeSymbol.ArrayOf(TypeSymbol.String));
                    if (!parametersOk || !returnTypeOk)
                    {
                        binder.Diagnostics.ReportMainMustHaveCorrectSignature(((FunctionDeclarationSyntax)mainFunction.Declaration!).Identifier.Location);
                    }
                }

                if (globalStatements.Any())
                {
                    if (mainFunction != null)
                    {
                        binder.Diagnostics.ReportCannotMixMainAndGlobalStatements(((FunctionDeclarationSyntax)mainFunction.Declaration!).Identifier.Location);

                        foreach (var globalStatement in firstGlobalStatementPerSyntaxTree)
                        {
                            binder.Diagnostics.ReportCannotMixMainAndGlobalStatements(globalStatement.Location);
                        }
                    }
                    else
                    {
                        mainFunction = new FunctionSymbol(entryPointName, ImmutableArray<ParameterSymbol>.Empty, TypeSymbol.Void, null);
                    }
                }
            }

            var diagnostics = binder.Diagnostics.ToImmutableArray();
            var variables = binder._scope.GetDeclaredVariables();
            var enums = binder._scope.GetDeclaredEnums();
            var classes = binder._scope.GetDeclaredClasses();
            var usingNamespaces = binder._usingNamespaces.ToImmutableArray();
            var usingStatics = binder._usingStatics.ToImmutableArray();
            var usingAliases = binder._usingAliases.ToImmutableDictionary();

            if (previous != null)
            {
                diagnostics = diagnostics.InsertRange(0, previous.Diagnostics);
            }

            return new BoundGlobalScope(previous, diagnostics, mainFunction, scriptFunction, functions, enums, classes, variables, statements.ToImmutable(), usingNamespaces, usingStatics, usingAliases, (references ?? Array.Empty<string>()).ToImmutableArray())
            {
                TupleCtorBodies = binder._tupleCtorBodies.ToImmutableDictionary(),
                // 运算符注册表随 scope 传递：体绑定期的新 binder 实例据此解析用户定义运算符
                Operators = binder._operators,
            };
        }

        /// <summary>库程序集名 `X.Managed` → coa 基名 `X`（S2 外部化判定用）。</summary>
        private static string CoaBaseName(string libraryName)
        {
            const string suffix = CoaAssemblyNaming.ManagedSuffix;
            return libraryName.EndsWith(suffix, System.StringComparison.Ordinal)
                ? libraryName.Substring(0, libraryName.Length - suffix.Length)
                : libraryName;
        }

        public static BoundProgram BindProgram(bool isScript, BoundProgram? previous, BoundGlobalScope globalScope, ImmutableArray<CoaProgram> coaLibraries = default, bool linkCoaDynamically = false, NamespaceSymbol? globalNamespace = null, ImmutableHashSet<string>? externalNativeLibraries = null)
        {
            var parentScope = CreateParentScope(globalScope);
            InjectCoaSymbols(parentScope, coaLibraries);

            if (globalScope.Diagnostics.HasErrors())
            {
                return new BoundProgram(previous, globalScope.Diagnostics, null, null, ImmutableDictionary<FunctionSymbol, BoundBlockStatement>.Empty, globalScope.Classes);
            }

            var functionBodies = ImmutableDictionary.CreateBuilder<FunctionSymbol, BoundBlockStatement>();
            var rawBodies = ImmutableDictionary.CreateBuilder<FunctionSymbol, BoundBlockStatement>();
            var genericOpenBodies = ImmutableDictionary.CreateBuilder<FunctionSymbol, BoundBlockStatement>();
            var allTupleCtorBodies = globalScope.TupleCtorBodies.ToBuilder();
            var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();

            foreach (var function in globalScope.Functions)
            {
                // 泛型定义方法（6e-M20）：模板体不进发射清单——实例化类方法经 Monomorphizer 重绑后并入。
                // 6e-G7 S2：改跳过为「构建开放绑定体」（T 保持开放的降级 Bound 块）随库携带，
                // 供消费方 BoundTreeSubstituter 替换展开（coa 库无源码，语法重绑路径不可达）。
                if (function.ContainingClass?.IsGenericDefinition == true)
                {
                    // 开放体在 T 开放上下文下绑定，个别转换检查会报「假阳性」诊断
                    // （历史边界：正因此前选语法重绑路线）——诊断不外泄，体照常携带供替换展开
                    if (!function.IsGenericMethod && !function.IsExtern && !function.IsAbstract && function.BuiltinKind == null)
                    {
                        // S-7：泛型开放体随库携带为 raw（结构化 HIR）——读侧并入 coa.Bodies，
                        // 消费方 Monomorphizer 替换展开后由其捷径补 Lower（见 Monomorphizer 三个替换点）。
                        var (rawOpenBody, _, _, _) = BuildFunctionBody(isScript, parentScope, function, globalScope, coaLibraries, globalNamespace);
                        genericOpenBodies.Add(function, rawOpenBody);
                    }

                    continue;
                }

                if (function.IsGenericMethod)
                {
                    continue;
                }

                if (function.IsExtern)
                {
                    functionBodies.Add(function, new BoundBlockStatement(function.Declaration!, ImmutableArray<BoundStatement>.Empty));
                    continue;
                }

                if (function.IsAbstract || function.BuiltinKind != null)
                {
                    // 抽象成员（接口/抽象类）无实现：空 body；syscall 内部原语同样无实现
                    functionBodies.Add(function, new BoundBlockStatement(function.Declaration!, ImmutableArray<BoundStatement>.Empty));
                    continue;
                }

                var (rawBody, loweredBody, bodyDiagnostics, functionTupleCtors) = BuildFunctionBody(isScript, parentScope, function, globalScope, coaLibraries, globalNamespace);
                functionBodies.Add(function, loweredBody);
                rawBodies.Add(function, rawBody);
                foreach (var tupleCtorBody in functionTupleCtors)
                {
                    allTupleCtorBodies[tupleCtorBody.Key] = tupleCtorBody.Value;
                }

                diagnostics.AddRange(bodyDiagnostics);
            }

            // 6e-M20 G2 单态化展开：语法扫描收集活实例化 → 实例化类方法体重绑（T→实参）→ 类并入发射清单
            // 6e-G7 S1：泛型定义单独携带（仅 .coa gcls 消费）
            var (emittedClasses, genericDefinitions) = Monomorphizer.Expand(globalScope, parentScope, isScript, coaLibraries, functionBodies, diagnostics);

            // 6e-M22 C4：lambda 提升后处理——函数值携带的已绑定体入 Functions 清单
            // （BoundProgram.Functions == bodies 键集）；体中嵌套 lambda 一并发现，工作表至不动点
            {
                var pendingLambdaScopes = new Queue<BoundNode>();
                foreach (var statement in globalScope.Statements)
                {
                    pendingLambdaScopes.Enqueue(statement);
                }

                foreach (var existing in functionBodies.Keys)
                {
                    pendingLambdaScopes.Enqueue(functionBodies[existing]);
                }

                var environmentClasses = new HashSet<NamedTypeSymbol>();

                while (pendingLambdaScopes.Count > 0)
                {
                    foreach (var node in EnumerateBoundDescendants(pendingLambdaScopes.Dequeue()))
                    {
                        if (node is BoundFunctionValueExpression { Body: not null } functionValue &&
                            !functionBodies.ContainsKey(functionValue.Function))
                        {
                            // 6e-M25 阶段 5：lambda 体与普通函数一致需 Lower（if/while → CFG），否则 IL/native 后端遇结构化节点抛错。
                            functionBodies.Add(functionValue.Function, Lowerer.Lower(functionValue.Function, functionValue.Body));
                            pendingLambdaScopes.Enqueue(functionValue.Body);
                        }

                        // 6e-M22 C5：合成环境类并入发射清单（堆上对象承载捕获变量）
                        if (node is BoundFunctionValueExpression { EnvironmentClass: not null } withEnvironment)
                        {
                            environmentClasses.Add(withEnvironment.EnvironmentClass);
                        }
                    }
                }

                // 6e-M22 委托真实类型化：delegate 合成类入发射清单（IL 侧发真 MulticastDelegate 子类 TypeDef）
                emittedClasses = emittedClasses
                    .Concat(environmentClasses)
                    .ToImmutableArray();
            }

            var compilationUnit = globalScope.Statements.Any()
                ? globalScope.Statements.First().Syntax.AncestorsAndSelf().LastOrDefault()
                : null;

            if (globalScope.MainFunction != null && globalScope.Statements.Any())
            {
                var body = Lowerer.Lower(globalScope.MainFunction, InterpolationNormalizer.Rewrite(new BoundBlockStatement(compilationUnit!, globalScope.Statements)));

                functionBodies.Add(globalScope.MainFunction, body);
            }
            else if (globalScope.ScriptFunction != null)
            {
                var statements = globalScope.Statements;

                if (statements.Length == 1 &&
                    statements[0] is BoundExpressionStatement es &&
                    es.Expression.Type != TypeSymbol.Void)
                {
                    statements = statements.SetItem(0, new BoundReturnStatement(es.Expression.Syntax, es.Expression));
                }
                else if (statements.Any() && statements.Last().Kind != BoundNodeKind.ReturnStatement)
                {
                    var nullValue = new BoundLiteralExpression(compilationUnit!, "");

                    statements = statements.Add(new BoundReturnStatement(compilationUnit!, nullValue));
                }

                var body = Lowerer.Lower(globalScope.ScriptFunction, InterpolationNormalizer.Rewrite(new BoundBlockStatement(compilationUnit!, statements)));

                functionBodies.Add(globalScope.ScriptFunction, body);
            }

            // `.coa` 库接入（语义层）：
            // 内联模式（默认/native/Evaluator）：库函数体合并进消费方 functionBodies，消费方同名优先；
            // 动态链接模式（dotnet 后端，阶段 A2）：不合并——符号经 AssemblyRef/MemberRef 指向各库 dll。
            // 两种模式下符号注入（BindGlobalScope→InjectCoaSymbols）一致，绑定期无差别。
            // S-7：.coa 存 raw 结构化 HIR（含 for/while/if），链接合并前统一 Lower 为 MIR，
            // 保持 program.Functions 规范契约（三后端/求值器/CanonicalIr.Verify 零改动）。
            var coaAssemblies = ImmutableDictionary<object, string>.Empty;
            if (!coaLibraries.IsDefaultOrEmpty)
            {
                if (!linkCoaDynamically)
                {
                    foreach (var library in coaLibraries)
                    {
                        // S2（native-s1）：外部化用户库——不合并函数体（符号照常注入，调用点经 native 导入 X.Native.dll）
                        if (externalNativeLibraries != null &&
                            !externalNativeLibraries.IsEmpty &&
                            externalNativeLibraries.Contains(CoaBaseName(library.Name)))
                        {
                            continue;
                        }

                        foreach (var (fn, body) in library.Bodies)
                        {
                            // 6e-G7 S6：泛型定义方法（开放体）仅供 Monomorphizer 替换展开源使用，
                            // 不进消费方发射清单（开放类型无法编码到三后端）
                            if (fn.ContainingClass?.IsGenericDefinition == true || fn.IsGenericMethod)
                            {
                                continue;
                            }

                            if (!functionBodies.ContainsKey(fn))
                            {
                                // AllPathsReturn 已由库构建期校验；此处仅 Lower（raw HIR → MIR）
                                var lowered = Lowerer.Lower(fn, body);
                                functionBodies.Add(fn, lowered);
                            }
                        }
                    }

                }
                else
                {
                    // 溯源表：coa 符号 → 库程序集名。extern(P/Invoke) 本地声明；内建单例走消费方
                    // 本地运行时分发（BuiltinKind 分派），二者均不外链。
                    var provenance = ImmutableDictionary.CreateBuilder<object, string>(ReferenceEqualityComparer.Instance);
                    foreach (var library in coaLibraries)
                    {
                        foreach (var fn in library.Functions)
                        {
                            if (fn.IsExtern || fn.BuiltinKind != null)
                            {
                                continue;
                            }

                            provenance[fn] = library.Name;
                            var containingClass = fn.ContainingClass;
                            if (containingClass != null && !SystemObjectMembers.IsBuiltinSystemClass(containingClass))
                            {
                                provenance[containingClass] = library.Name;
                            }
                        }

                        foreach (var containerClass in library.Classes)
                        {
                            if (!SystemObjectMembers.IsBuiltinSystemClass(containerClass))
                            {
                                provenance[containerClass] = library.Name;
                            }
                        }
                    }

                    coaAssemblies = provenance.ToImmutable();
                }
            }

            foreach (var tupleBody in allTupleCtorBodies)
            {
                if (!functionBodies.ContainsKey(tupleBody.Key))
                {
                    functionBodies.Add(tupleBody.Key, tupleBody.Value);
                }
            }

            // 元组合成类型入发射清单（IL/native 输出 TypeDef）；Evaluator 直接消费 symbols 无需。
            var tupleClasses = allTupleCtorBodies
                .Select(kv => kv.Key.ContainingClass)
                .Where(c => c != null)
                .Select(c => c!)
                .ToImmutableArray();
            emittedClasses = emittedClasses.Concat(tupleClasses).ToImmutableArray();

            return new BoundProgram(previous, diagnostics.ToImmutable(), globalScope.MainFunction, globalScope.ScriptFunction, functionBodies.ToImmutable(), emittedClasses, coaAssemblies, genericDefinitions, genericOpenBodies.ToImmutable(), rawBodies.ToImmutable());
        }

        /// <summary>绑定树先序递归枚举（6e-M22 C4）：lambda 后处理走查用。</summary>
        private static IEnumerable<BoundNode> EnumerateBoundDescendants(BoundNode root)
        {
            yield return root;

            foreach (var child in Compilation.BoundChildren(root))
            {
                foreach (var descendant in EnumerateBoundDescendants(child))
                {
                    yield return descendant;
                }
            }
        }

        /// <summary>
        /// 单函数体构建（6e-M20 自 BindProgram 抽取复用）：方法体绑定 + 构造链/字段初始化器前缀 + 降级 + AllPathsReturn 检查。
        /// 返回 <c>(raw, lowered, diagnostics)</c>：raw 为 S-7 HIR（.coa 持久化用，未 Lower）；lowered 为 MIR（三后端/求值器消费）。
        /// </summary>
        private static (BoundBlockStatement Raw, BoundBlockStatement Body, ImmutableArray<Diagnostic> Diagnostics, ImmutableDictionary<FunctionSymbol, BoundBlockStatement> TupleCtors) BuildFunctionBody(bool isScript, BoundScope parentScope, FunctionSymbol function, BoundGlobalScope globalScope, ImmutableArray<CoaProgram> coaLibraries, NamespaceSymbol? globalNamespace)
        {
            var bodySyntax = ((FunctionDeclarationSyntax?)function.Declaration)?.Body;
            var bodyLocation = (CoreSyntax.SyntaxNode?)((FunctionDeclarationSyntax?)function.Declaration)?.Identifier ?? function.Syntax;

            if (function.Syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                bodySyntax = ctorSyntax.Body;
                bodyLocation = (CoreSyntax.SyntaxNode?)ctorSyntax.ConstructorKeyword ?? ctorSyntax.OpenParenthesisToken;
            }

            var binder = new CocoaBinder(isScript, parentScope, function, globalScope.References, globalScope.UsingNamespaces, BuiltinTypes.Lookup, globalScope.UsingStatics, globalScope.UsingAliases, coaLibraries, globalNamespace, operators: globalScope.Operators);
            if (!function.IsLambda)
            {
                // 6e-M22 C5：非 lambda 函数 = 环境宿主（其体内 lambda 的捕获变量由该环境对象承载）
                binder._environmentOwner = function;
            }
            BoundBlockStatement body;

            if (function.Syntax is PropertyAccessorSyntax accessorSyntax)
            {
                bodyLocation = accessorSyntax.Keyword;
                body = accessorSyntax.Body != null
                    ? WrapAsBlock(binder.BindStatement(accessorSyntax.Body), accessorSyntax.Body)
                    : binder.BindAutoPropertyBody(accessorSyntax, function);
            }
            else if (bodySyntax == null)
            {
                // 无方法体（extern/abstract/隐式构造）：空 body
                body = new BoundBlockStatement(function.Syntax ?? function.Declaration!, ImmutableArray<BoundStatement>.Empty);
            }
            else
            {
                body = WrapAsBlock(binder.BindStatement(bodySyntax), bodySyntax);
            }

            // F2 共享绑定服务（A3-3）：构造链（base/this）+ 字段初始化器 → 函数体前缀（见 BuildConstructorPrefix）
            body = BuildConstructorPrefix(binder, function, bodySyntax ?? function.Syntax!, body);

            // extern / 引擎回调 syscall / abstract 等无本体的非 void 函数不校验全路径返回（无实现可校验）
            var returnCheckLocation = function.ReturnType != TypeSymbol.Void && bodySyntax != null && !function.IsAbstract
                ? (function.Declaration != null ? ((FunctionDeclarationSyntax)function.Declaration).Identifier.Location : bodyLocation!.Location)
                : (TextLocation?)null;

            // S-7：拆双产物——raw（构造前缀/插值归一后、未 Lower 的结构化 HIR）供 .coa 持久化；
            // lowered（Lowerer 输出 goto/CFG 的 MIR）供三后端与求值器消费。Library 消费边界见链接处补 Lower。
            var rawBody = (BoundBlockStatement)InterpolationNormalizer.Rewrite(body);

            // required 成员（C# 11）：实例构造器必须赋值全部 required 字段/属性（按名收集本构造体赋值）
            CheckRequiredMembersAssigned(binder, function, rawBody);

            var loweredBody = LoweringPipeline.Lower(function, rawBody, binder._diagnostics, returnCheckLocation);

            // 明确赋值分析（6e-M23 R4）：跟踪本函数 out 形参——独立 Flow Analysis pass（3.3），
            // 输入 MIR、输出诊断数组，不持有 Binder 状态。
            var flowDiagnostics = Cocoa.CodeAnalysis.FlowAnalysis.FlowAnalysis.Run(
                loweredBody,
                function.Parameters.Where(p => p.IsOut).ToImmutableArray());
            binder._diagnostics.AddRange(flowDiagnostics);

            return (rawBody, loweredBody, binder.Diagnostics.ToImmutableArray(), binder._tupleCtorBodies.ToImmutableDictionary());
        }

        /// <summary>
        /// required 成员（C# 11）：实例构造器必须赋值全部 required 字段/属性。
        /// 按名收集构造体中的字段写与属性 setter 调用（宽松——不做每路径明确赋值，仅要求"至少赋值一处"）。
        /// </summary>
        private static void CheckRequiredMembersAssigned(CocoaBinder binder, FunctionSymbol function, BoundBlockStatement body)
        {
            if (!function.IsConstructor || function.IsStatic || function.ContainingClass == null)
            {
                return;
            }

            var requiredNames = new List<string>();
            foreach (var field in function.ContainingClass.Fields)
            {
                if (field.IsRequired)
                {
                    requiredNames.Add(field.Name);
                }
            }
            foreach (var property in function.ContainingClass.Properties)
            {
                if (property.IsRequired)
                {
                    requiredNames.Add(property.Name);
                }
            }
            if (requiredNames.Count == 0)
            {
                return;
            }

            var assigned = new HashSet<string>(StringComparer.Ordinal);
            CollectAssignedMemberNames(body, assigned);

            foreach (var name in requiredNames)
            {
                if (!assigned.Contains(name))
                {
                    binder._diagnostics.ReportError(
                        function.Declaration?.GetDeclarationNameLocation() ?? function.Syntax?.Location ?? default,
                        $"required 成员 '{name}' 必须由构造器赋值。");
                }
            }
        }

        private static void CollectAssignedMemberNames(BoundNode node, HashSet<string> assigned)
        {
            switch (node)
            {
                case BoundMemberAssignmentExpression ma when ma.Field != null:
                    assigned.Add(ma.Field.Name);
                    break;
                case BoundMemberCallExpression { Method: FunctionSymbol mcFn } when mcFn.IsPropertyAccessor && mcFn.Name.StartsWith("set_"):
                    assigned.Add(mcFn.Name.Substring(4));
                    break;
                case BoundCallExpression { Function: FunctionSymbol bcFn } when bcFn.IsPropertyAccessor && bcFn.Name.StartsWith("set_"):
                    assigned.Add(bcFn.Name.Substring(4));
                    break;
            }

            foreach (var child in Compilation.BoundChildren(node))
            {
                if (child != null)
                {
                    CollectAssignedMemberNames(child, assigned);
                }
            }
        }

        /// <summary>
        /// Monomorphizer 专用：以实例化方法为容器重绑泛型定义语法。
        /// 与 BuildFunctionBody 同管道，另注入类型参数名→实参映射（T→int 等）。
        /// </summary>
        internal static (BoundBlockStatement Body, ImmutableArray<Diagnostic> Diagnostics) BuildFunctionBodyForMonomorphization(bool isScript, BoundScope parentScope, FunctionSymbol function, BoundGlobalScope globalScope, ImmutableArray<CoaProgram> coaLibraries, Dictionary<string, TypeSymbol> typeArgumentsByName)
        {
            var bodySyntax = ((FunctionDeclarationSyntax?)function.Declaration)?.Body;
            var bodyLocation = (CoreSyntax.SyntaxNode?)((FunctionDeclarationSyntax?)function.Declaration)?.Identifier ?? function.Syntax;

            if (function.Syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                bodySyntax = ctorSyntax.Body;
                bodyLocation = (CoreSyntax.SyntaxNode?)ctorSyntax.ConstructorKeyword ?? ctorSyntax.OpenParenthesisToken;
            }

            var binder = new CocoaBinder(isScript, parentScope, function, globalScope.References, globalScope.UsingNamespaces, BuiltinTypes.Lookup, globalScope.UsingStatics, globalScope.UsingAliases, coaLibraries, operators: globalScope.Operators);
            if (!function.IsLambda)
            {
                // 6e-M22 C5：非 lambda 函数 = 环境宿主（其体内 lambda 的捕获变量由该环境对象承载）
                binder._environmentOwner = function;
            }

            foreach (var (name, type) in typeArgumentsByName)
            {
                binder._typeArgumentsByName[name] = type;
            }

            BoundBlockStatement body;

            if (function.Syntax is PropertyAccessorSyntax accessorSyntax)
            {
                bodyLocation = accessorSyntax.Keyword;
                body = accessorSyntax.Body != null
                    ? WrapAsBlock(binder.BindStatement(accessorSyntax.Body), accessorSyntax.Body)
                    : binder.BindAutoPropertyBody(accessorSyntax, function);
            }
            else if (bodySyntax == null)
            {
                // 隐式构造/无体方法：空体
                body = new BoundBlockStatement(function.Syntax ?? function.Declaration!, ImmutableArray<BoundStatement>.Empty);
            }
            else
            {
                body = WrapAsBlock(binder.BindStatement(bodySyntax), bodySyntax);
            }

            // F2 共享绑定服务（A3-3）：构造链（base/this）+ 字段初始化器 → 函数体前缀（见 BuildConstructorPrefix）
            body = BuildConstructorPrefix(binder, function, bodySyntax ?? function.Syntax!, body);

            // 6e 跨库里程碑：coa 库泛型开放体经 Monomorphizer 重绑时 function 无 Declaration/Syntax
            // （bodyLocation 为 null）——返回位置诊断留空即可，不影响降级。
            var returnCheckLocation = function.ReturnType != TypeSymbol.Void && bodyLocation != null
                ? (TextLocation?)bodyLocation.Location
                : null;
            var loweredBody = LoweringPipeline.Lower(function, InterpolationNormalizer.Rewrite(body), binder._diagnostics, returnCheckLocation);

            return (loweredBody, binder.Diagnostics.ToImmutableArray());
        }

        /// <summary>
        /// F2 共享绑定服务（Y-A3-3）：构造前缀——显式构造链 `base(...)`/`this(...)` + 字段初始化器，
        /// 依序置于函数体开头。此算法是绑定期语义决策（需作用域/类型上下文）。实例字段初始化器 → 每个实例构造函数；
        /// 静态字段初始化器 → .cctor（body 即初始化语句）。
        /// </summary>
        internal static BoundBlockStatement BuildConstructorPrefix(CocoaBinder binder, FunctionSymbol function, CoreSyntax.SyntaxNode wrapSyntax, BoundBlockStatement body)
        {
            var prefixStatements = ImmutableArray<BoundStatement>.Empty;

            // 构造链：`base(...)` / `this(...)` → 函数体开头
            if (function.Syntax is ConstructorDeclarationSyntax chainCtor && chainCtor.InitializerKeyword != null)
            {
                var chain = binder.BindConstructorChain(chainCtor, function.ContainingClass!);
                if (chain != null)
                {
                    prefixStatements = ImmutableArray.Create<BoundStatement>(new BoundExpressionStatement(chainCtor, chain));
                }
            }
            // 隐式 base()：实例构造无显式链（含隐式默认构造），且基类有 0 参构造
            else if (function.IsConstructor && !function.IsStatic &&
                     function.ContainingClass != null && function.ContainingClass.BaseType != null)
            {
                var baseCtor = function.ContainingClass.BaseType.Methods.FirstOrDefault(m => m.IsConstructor && !m.IsStatic && m.Parameters.Length == 0);
                if (baseCtor != null)
                {
                    var chain = new BoundConstructorChainExpression(function.Syntax ?? function.Declaration!, ConstructorInitializerKind.Base, baseCtor, ImmutableArray<BoundExpression>.Empty);
                    prefixStatements = ImmutableArray.Create<BoundStatement>(new BoundExpressionStatement(function.Syntax ?? function.Declaration!, chain));
                }
            }

            // 字段初始化器：实例字段 → 每个实例构造函数（构造链之后）；静态字段 → .cctor（body 即初始化语句）
            if (function.IsConstructor && function.ContainingClass != null)
            {
                var fieldInits = BindFieldInitializerStatements(binder, function.ContainingClass, function.IsStatic);
                if (fieldInits.Length > 0)
                {
                    prefixStatements = prefixStatements.AddRange(fieldInits);
                }
            }

            if (!prefixStatements.IsEmpty)
            {
                return new BoundBlockStatement(wrapSyntax, prefixStatements.AddRange(body.Statements));
            }

            return body;
        }

        private static BoundBlockStatement WrapAsBlock(BoundStatement bound, CoreSyntax.SyntaxNode syntax)
        {
            return bound is BoundBlockStatement b
                ? b
                : new BoundBlockStatement(syntax, ImmutableArray.Create(bound));
        }

        private static List<(NamedTypeSymbol Type, List<(ClassDeclarationSyntax Syntax, string Namespace)> Parts)> OrderClassesByBaseFirst(
            List<(NamedTypeSymbol Type, List<(ClassDeclarationSyntax Syntax, string Namespace)> Parts)> classGroups)
        {
            // 构建类名→group 索引映射（供语法级基类名称查找）
            var nameToGroup = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < classGroups.Count; i++)
            {
                nameToGroup[classGroups[i].Type.Name] = i;
            }

            // 构建依赖图：若 BaseType 已落位则用 BaseType，否则从语法中提取基类名
            var needsBefore = new HashSet<int>();
            for (var i = 0; i < classGroups.Count; i++)
            {
                var (classType, parts) = classGroups[i];
                var baseType = classType.BaseType;
                if (baseType != null && !baseType.IsSystemObjectRoot && !baseType.IsInterface &&
                    nameToGroup.TryGetValue(baseType.Name, out var baseIdx) && baseIdx != i)
                {
                    needsBefore.Add(i); // 依赖已在列表中——标记需要排序
                    continue;
                }

                // BaseType 未落位——从语法中提取首个基类名
                if (baseType == null && parts.Count > 0)
                {
                    foreach (var baseClause in parts[0].Syntax.BaseTypes)
                    {
                        var baseName = baseClause.Identifier.Text;
                        if (nameToGroup.TryGetValue(baseName, out var syntaxBaseIdx) && syntaxBaseIdx != i)
                        {
                            needsBefore.Add(i);
                            break;
                        }
                    }
                }
            }

            var ordered = new List<(NamedTypeSymbol Type, List<(ClassDeclarationSyntax Syntax, string Namespace)> Parts)>();
            var done = new HashSet<int>();

            while (ordered.Count < classGroups.Count)
            {
                var progressed = false;
                for (var i = 0; i < classGroups.Count; i++)
                {
                    if (done.Contains(i)) continue;

                    if (!needsBefore.Contains(i))
                    {
                        ordered.Add(classGroups[i]);
                        done.Add(i);
                        progressed = true;
                        continue;
                    }

                    // 检查所有依赖是否已处理
                    var (classType, _) = classGroups[i];
                    var baseType = classType.BaseType;
                    var allResolved = true;
                    if (baseType != null && !baseType.IsSystemObjectRoot && !baseType.IsInterface &&
                        nameToGroup.TryGetValue(baseType.Name, out var baseIdx) && !done.Contains(baseIdx))
                    {
                        allResolved = false;
                    }
                    // 语法级依赖检查
                    if (allResolved && baseType == null && classGroups[i].Parts.Count > 0)
                    {
                        foreach (var baseClause in classGroups[i].Parts[0].Syntax.BaseTypes)
                        {
                            var baseName = baseClause.Identifier.Text;
                            if (nameToGroup.TryGetValue(baseName, out var syntaxBaseIdx) && !done.Contains(syntaxBaseIdx))
                            {
                                allResolved = false;
                                break;
                            }
                        }
                    }

                    if (allResolved)
                    {
                        ordered.Add(classGroups[i]);
                        done.Add(i);
                        progressed = true;
                    }
                }

                if (!progressed)
                {
                    for (var i = 0; i < classGroups.Count; i++)
                    {
                        if (!done.Contains(i))
                        {
                            ordered.Add(classGroups[i]);
                            done.Add(i);
                        }
                    }
                    break;
                }
            }

            return ordered;
        }

    }
}
