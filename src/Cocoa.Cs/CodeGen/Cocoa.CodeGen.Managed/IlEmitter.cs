using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.IlMetadata;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.CodeAnalysis.Syntax.Green;

using Cocoa.CodeAnalysis;
using Cocoa.Targeting;

namespace Cocoa.CodeGen.Managed
{
    /// <summary>
    /// IL 路径发射器：绑定树 → 自研 IL 组件（IlAssembler/MetadataBuilder/ManagedPEWriter）。
    /// 发射语义与原 Mono.Cecil 实现一致（表达式/语句 → IL 指令序列）。
    /// </summary>
    internal sealed partial class IlEmitter
    {
        private readonly MetadataBuilder _metadata;
        private readonly IlFramework _framework;
        private readonly string _moduleName;

        // 动态链接（阶段 A3）：coa 来源符号 → 库程序集名；据此合成 AssemblyRef/TypeRef/MemberRef 指向各库 dll
        private readonly ImmutableDictionary<object, string> _coaAssemblies;
        private readonly Dictionary<string, IlAssemblyRef> _coaAssemblyRefs = new Dictionary<string, IlAssemblyRef>();

        /// <summary>coa 顶层函数重载组（同库内同 (ns,name) 的函数 >1）：方法名追加参数类型后缀，与库侧发射规则一致。</summary>
        private readonly HashSet<(string asm, string ns, string name)> _coaOverloadedGroups = new();
        private readonly Dictionary<FunctionSymbol, IlMethodDef> _methods = new Dictionary<FunctionSymbol, IlMethodDef>();

        /// <summary>4.1：当前方法体发射状态（局部槽/标签/异常保护区/return 出口/闭包局部），经转发访问。</summary>
        private MethodBodyBuilder _bodyBuilder = null!;

        /// <summary>当前方法体语句级序列点捕获（(指令下标, 源行, 源文件)）；EmitStatement 写入，EmitFunctionBody 换算为字节偏移。</summary>
        private System.Collections.Generic.List<(int InstructionIndex, int Line, string File)>? _currentSequencePoints;

        private Dictionary<VariableSymbol, int> _locals => _bodyBuilder.Locals;
        private Dictionary<BoundExpression, int> _temporaryLocalIndices => _bodyBuilder.TemporaryLocalIndices;
        private Dictionary<object, int> _syntheticTemporaryLocalIndices => _bodyBuilder.SyntheticTemporaryLocalIndices;
        private List<IlType>? _currentFunctionLocals
        {
            get => _bodyBuilder.CurrentFunctionLocals;
            set => _bodyBuilder.CurrentFunctionLocals = value ?? new List<IlType>();
        }

        /// <summary>保护区内 return 的出口块（leave 目标）——CLR 要求离开保护区域须 leave，且 finally 须先执行。</summary>
        private IlInstruction? _returnExitTarget { get => _bodyBuilder.ReturnExitTarget; set => _bodyBuilder.ReturnExitTarget = value; }
        private bool _returnExitHasValue { get => _bodyBuilder.ReturnExitHasValue; set => _bodyBuilder.ReturnExitHasValue = value; }
        /// <summary>当前是否在 checked 块内（整数算术发 add.ovf/sub.ovf/mul.ovf，溢出抛 OverflowException）。</summary>
        private bool _checkedArithmetic { get => _bodyBuilder.CheckedArithmetic; set => _bodyBuilder.CheckedArithmetic = value; }
        private int _returnExitTemp { get => _bodyBuilder.ReturnExitTemp; set => _bodyBuilder.ReturnExitTemp = value; }
        private int _protectedBlockDepth { get => _bodyBuilder.ProtectedBlockDepth; set => _bodyBuilder.ProtectedBlockDepth = value; }
        private Dictionary<BoundLabel, IlInstruction> _labelTargets => _bodyBuilder.LabelTargets;

        private FunctionSymbol? _entryFunction;
        private bool _entryVoidMain { get => _bodyBuilder.EntryVoidMain; set => _bodyBuilder.EntryVoidMain = value; }
        private TypeSymbol _currentMethodReturnType { get => _bodyBuilder.CurrentMethodReturnType; set => _bodyBuilder.CurrentMethodReturnType = value; }

        private readonly IlTypeDef _typeDefinition;
        /// <summary>库产物（emitLibrary）：类型/方法统一按 public 发布（分发面即公共契约）。</summary>
        private bool _publishPublicSurface;

        /// <summary>PE 资源选项（图标 / 通用 RT_RCDATA / IL 内嵌资源）→ 构建时嵌入。null = 无资源。</summary>
        private readonly Cocoa.CodeAnalysis.PeResourceOptions? _resourceOptions;

        /// <summary>PE 子系统（2=Windows GUI，3=Console）；netfx/netcore 的 exe 头部均写入该值。</summary>
        private readonly ushort _subsystem;

        private readonly Dictionary<NamedTypeSymbol, IlTypeDef> _classTypeDefs = new Dictionary<NamedTypeSymbol, IlTypeDef>();
        private readonly Dictionary<FieldSymbol, IlFieldDef> _fieldDefs = new Dictionary<FieldSymbol, IlFieldDef>();

        /// <summary>script 顶层变量（GlobalVariableSymbol）→ &lt;CocoaTopLevel&gt; 静态字段（IlEmit 全局变量持久）。</summary>
        private readonly Dictionary<VariableSymbol, IlFieldDef> _globalVariableFields = new Dictionary<VariableSymbol, IlFieldDef>();
    private readonly DelegateShapeCache _delegateShapes;
        private HashSet<(string Namespace, string Name)>? _overloadedGroups;
        private bool _currentMethodIsInstance { get => _bodyBuilder.CurrentMethodIsInstance; set => _bodyBuilder.CurrentMethodIsInstance = value; }

        /// <summary>6e-M22 C5-c：当前方法的环境对象局部槽索引与布局类（无捕获 = null）。</summary>
        private int? _closureEnvLocalIndex { get => _bodyBuilder.ClosureEnvLocalIndex; set => _bodyBuilder.ClosureEnvLocalIndex = value; }
        private NamedTypeSymbol? _closureClass { get => _bodyBuilder.ClosureClass; set => _bodyBuilder.ClosureClass = value; }
        private Dictionary<string, IlFieldDef>? _closureFieldDefs { get => _bodyBuilder.ClosureFieldDefs; set => _bodyBuilder.ClosureFieldDefs = value; }
        private readonly Dictionary<NamedTypeSymbol, IlMethodDef> environmentCtorDefs = new();

        /// <summary>6e-M22 委托真实类型化：delegate 类合成 `.ctor(object, IntPtr)` MethodDef（newobj 目标）。</summary>
        private readonly Dictionary<NamedTypeSymbol, IlMethodDef> _delegateCtors = new();
        /// <summary>6e-M22 委托真实类型化：delegate 类合成 `Invoke` MethodDef（callvirt 目标）。</summary>
        private readonly Dictionary<NamedTypeSymbol, IlMethodDef> _delegateInvokes = new();

        /// <summary>闭包环境类判定：Binder 合成的 `__Env_<fn>` 命名约定（契约单一事实源，3.1）。</summary>
        private static bool IsClosureEnvironmentClass(NamedTypeSymbol classType)
            => Cocoa.CodeAnalysis.Contracts.ClosureContract.IsEnvironmentClass(classType);

        private IlEmitter(string moduleName, string[] references, ImmutableDictionary<object, string>? coaAssemblies = null, Cocoa.CodeAnalysis.PeVersionInfo? versionInfo = null, Cocoa.CodeAnalysis.PeResourceOptions? resourceOptions = null, ushort subsystem = 3)
        {
            _moduleName = moduleName;
            _coaAssemblies = coaAssemblies ?? ImmutableDictionary<object, string>.Empty;
            _resourceOptions = resourceOptions;
            _subsystem = subsystem;
            BuildCoaOverloadGroups();
            _metadata = new MetadataBuilder(moduleName, moduleName, versionInfo);
            _framework = new IlFramework(_metadata, references);
            _delegateShapes = new DelegateShapeCache(_metadata, _framework);
            // 程序集级版本属性（右键属性 → 详细信息）
            if (versionInfo != null)
            {
                _metadata.AddAssemblyVersionAttributes(versionInfo,
                    _framework.AssemblyVersionAttributeCtor, _framework.AssemblyFileVersionAttributeCtor,
                    _framework.AssemblyCompanyAttributeCtor, _framework.AssemblyProductAttributeCtor,
                    _framework.AssemblyDescriptionAttributeCtor, _framework.AssemblyCopyrightAttributeCtor);
            }

            // 顶层函数容器 TypeDef。名字用尖括号（非法标识符）杜绝与用户类同名冲突
            // （否则用户定义 `class Program` 时与默认 "Program" TypeDef 撞名 → BadImageFormatException）。
            _typeDefinition = new IlTypeDef("<CocoaTopLevel>", "", _framework.ObjectType);
            _metadata.AddTypeDef(_typeDefinition);
        }

        public static ImmutableArray<Diagnostic> Emit(BoundProgram program, string moduleName, string[] references, string outputPath)
            => Emit(program, moduleName, references, outputPath, IlTarget.Default, emitLibrary: false);

        public static ImmutableArray<Diagnostic> Emit(BoundProgram program, string moduleName, string[] references, string outputPath, IlTarget target)
            => Emit(program, moduleName, references, outputPath, target, emitLibrary: false);

        public static ImmutableArray<Diagnostic> Emit(BoundProgram program, string moduleName, string[] references, string outputPath, IlTarget target, bool emitLibrary)
        {
            return Emit(program, moduleName, references, outputPath, target, emitLibrary, program.CoaAssemblies);
        }

        public static ImmutableArray<Diagnostic> Emit(BoundProgram program, string moduleName, string[] references, string outputPath, IlTarget target, bool emitLibrary, ImmutableDictionary<object, string>? coaAssemblies, bool publishPublicSurface = false)
        {
            return Emit(program, moduleName, references, outputPath, target, emitLibrary, coaAssemblies, versionInfo: null, resourceOptions: null, publishPublicSurface);
        }

        internal static ImmutableArray<Diagnostic> Emit(BoundProgram program, string moduleName, string[] references, string outputPath, IlTarget target, bool emitLibrary, ImmutableDictionary<object, string>? coaAssemblies, Cocoa.CodeAnalysis.PeVersionInfo? versionInfo, Cocoa.CodeAnalysis.PeResourceOptions? resourceOptions, bool publishPublicSurface = false, ushort subsystem = 3)
        {
            if (program.Diagnostics.HasErrors())
            {
                return program.Diagnostics;
            }

            var emitter = new IlEmitter(moduleName, references, coaAssemblies, versionInfo, resourceOptions, subsystem);

            return emitter.Emit(program, outputPath, target, emitLibrary, publishPublicSurface);
        }

        public ImmutableArray<Diagnostic> Emit(BoundProgram program, string outputPath)
            => Emit(program, outputPath, IlTarget.Default);

        public ImmutableArray<Diagnostic> Emit(BoundProgram program, string outputPath, IlTarget target)
            => Emit(program, outputPath, target, emitLibrary: false);

        /// <summary>BCL 重名类的本体发射判定：有实例字段或实例方法（真实 Cocoa body，如 MemoryStream/StreamWriter）
        /// → 必须发射 TypeDef + 方法体；纯静态容器（Console/Environment/Convert）→ 调用点 BCL 直链。</summary>
        private static bool MustEmitBody(NamedTypeSymbol c) =>
            c.Fields.Any(f => !f.IsStatic) || c.Methods.Any(m => !m.IsStatic);

        public ImmutableArray<Diagnostic> Emit(BoundProgram program, string outputPath, IlTarget target, bool emitLibrary, bool publishPublicSurface = false)
        {
        // 库产物的分发面即其公共契约：internal 门面类/方法在 dll 形态下发布为 public。
        // 仅 `.coa` 动态链接库启用（CoaLibraryCompiler）——消费方跨程序集访问需要；
        // `-f library`（C# 互操作）保持符号原可见性：internal 隐藏是既定访问控制语义
        _publishPublicSurface = publishPublicSurface;
        _entryFunction = emitLibrary ? null : program.MainFunction;

            // 6e-M26：FunctionSymbol 走默认引用 GetHashCode（进程随机）→ program.Functions（ImmutableDictionary）
            // 枚举顺序跨运行不稳定，导致方法体/MemberRef/#US 注册顺序变化、构建不可复现。
            // 统一按确定性键排序后再迭代（FunctionSortKey：Ordinal 组合键），保证发射顺序可复现。
            //
            // 脚本 submission 链（引擎 IlEmit）：B 层只绑定本层 globalScope.Functions，previous 层
            // 的函数/体在 program.Previous 链上。与 Evaluator 的合并语义一致（latest 优先覆盖，indexer
            // overwrite）：沿链收集全量函数体，新提交同名函数覆盖旧提交（REPL 重定义语义）。
            var allFunctions = CollectMergedFunctions(program);

            var orderedFunctions = allFunctions.Keys
                .OrderBy(SymbolSorting.FunctionSortKey, StringComparer.Ordinal)
                .ToList();

            // 1. 收集 class（基类在前）→ 建 IlTypeDef + 字段
            // 6e-M18：补入函数引用的注入容器类（System.Core.coa 的 Console/Math 等，不在 program.Classes 的源码声明集内）
            // 非 facade 类出 TypeDef，除非是「与 BCL 重名且无实例状态」的静态容器类（Console/Environment 等：
            // 调用点按 BCL 同名直链 TypeRef，避免本地 TypeDef 与 BCL TypeRef 冲撞）。
            // 有实例字段/实例方法的 BCL 重名类（MemoryStream/StreamWriter 等真实 Cocoa body）必须发射本体。
            var classes = program.Classes.Where(c => (!c.IsFacadeClass || IsNativeIntCarrier(c))
                && (c.ContainingLibrary == null || !_framework.TypeExistsInReferences(c.FullName) || MustEmitBody(c))).ToList();
            foreach (var f in orderedFunctions)
            {
                if (f.ContainingClass != null && (!f.ContainingClass.IsFacadeClass || IsNativeIntCarrier(f.ContainingClass))
                    && (f.ContainingClass.ContainingLibrary == null || !_framework.TypeExistsInReferences(f.ContainingClass.FullName) || MustEmitBody(f.ContainingClass))
                    && !classes.Contains(f.ContainingClass))
                {
                    classes.Add(f.ContainingClass);
                }
            }

            var emitted = new HashSet<NamedTypeSymbol>();
            var emittedClassSet = new HashSet<NamedTypeSymbol>(classes);

            // 1a：先注册全部 TypeDef 壳（6e-M20：泛型实例化类的字段可前向引用兄弟实例化类，
            // 依赖序无法仅按基类链排序——壳先行入表，Extends/字段随后填充）
            foreach (var classType in classes)
            {
                // B9：嵌套类型 TypeDef 用简单名 + **空命名空间**（ECMA-335：嵌套类型的 Namespace 恒为 ""，
                // 真实命名空间由外层 TypeDef 决定）；外层未发射时退回旧的扁平命名空间，避免悬空 NestedClass。
                var isEmittedNested = classType.ContainingType != null && emittedClassSet.Contains(classType.ContainingType);
                var typeDef = new IlTypeDef(classType.Name, isEmittedNested ? "" : classType.MetadataNamespace, null, isPublic: _publishPublicSurface || classType.Visibility == Cocoa.CodeAnalysis.Symbols.Visibility.Public || IsClosureEnvironmentClass(classType), baseTypeDef: null)
                {
                    IsAbstract = classType.IsAbstract,
                    IsSealed = classType.IsSealed,
                    IsInterface = classType.IsInterface,
                    IsValueType = classType.IsValueType,
                    Visibility = ToIlVisibility(classType.Visibility),
                };
                _classTypeDefs.Add(classType, typeDef);
                _metadata.AddTypeDef(typeDef);
                emitted.Add(classType);
            }

            // B9：嵌套 TypeDef → EnclosingTypeDef（NestedClass 表来源）。壳已全部注册，可任意顺序解析。
            foreach (var classType in classes)
            {
                if (classType.ContainingType != null &&
                    _classTypeDefs.TryGetValue(classType.ContainingType, out var enclosingTypeDef))
                {
                    _classTypeDefs[classType].EnclosingTypeDef = enclosingTypeDef;
                }
            }

            // 注册内建 Delegate/MulticastDelegate TypeRef（供 delegate 子类 Extends 引用）
            var multicastDelegateRef = _framework.RequireType("System.MulticastDelegate");

            // 1b：填充 Extends + 字段（全部 TypeDef 已在表内，任意顺序安全）
            foreach (var classType in classes)
            {
                EmitClassDeclaration(classType, multicastDelegateRef);
            }

            // 6e-M22 C5-c：合成环境类的默认 .ctor（ldarg.0 → Object::.ctor → ret），
            // 直接挂 TypeDef；方法体在本函数尾部统一手工组装
            var environmentCtorBodies = new List<(NamedTypeSymbol ClassType, IlMethodDef Ctor)>();
            foreach (var classType in classes)
            {
                if (IsClosureEnvironmentClass(classType))
                {
                    var ctorDef = new IlMethodDef(".ctor", IlType.Void, Array.Empty<IlType>(), null, isStatic: false) { Visibility = IlVisibility.Public };
                    _metadata.AddMethodDef(_classTypeDefs[classType], ctorDef);
                    environmentCtorDefs[classType] = ctorDef;
                    
                    environmentCtorBodies.Add((classType, ctorDef));
                }
            }

            // 1.5 InterfaceImpl：所有 TypeDef 就绪后，把类实现/继承的接口（含基类链与接口继承）写入各自 TypeDef
            foreach (var classType in classes)
            {
                if (!_classTypeDefs.TryGetValue(classType, out var typeDef)) continue;

                // 6e-M25：基类已实现的接口不再在派生类重列（否则派生类 InterfaceImpl 指向基类方法时，
                // 跨程序集基类（如 System.UI.WindowHandle extends System.Core.Handle 实现 IDisposable）
                // 会被 CLR 判为未实现 → TypeLoadException）。
                var inheritedInterfaces = classType.BaseType?.GetAllInterfaces() ?? ImmutableArray<NamedTypeSymbol>.Empty;

                foreach (var iface in classType.GetAllInterfaces())
                {
                    if (inheritedInterfaces.Contains(iface))
                    {
                        continue;
                    }

                    if (IsFacadeRedirect(iface))
                    {
                        // facade interface (e.g. IDisposable) has no TypeDef: point InterfaceImpl at the BCL TypeRef.
                        typeDef.Interfaces.Add(new IlInterfaceImpl(null, _framework.RequireType(FacadeBclFullName(iface))));
                    }
                    if (iface.IsExternal)
                    {
                        typeDef.Interfaces.Add(new IlInterfaceImpl(null, ResolveExternalTypeRef(iface)));
                    }
                    else if (iface.ContainingLibrary != null && iface.TypeKind == TypeKind.Interface)
                    {
                        // coa 库接口分两类：
                        // 1) BCL 同名接口（IDisposable/IEnumerable 等）：无 TypeDef，按全名直联 BCL TypeRef。
                        //    仅当 BCL 对应物确实为接口时才重定向（System.IO.Stream 在 Cocoa 是接口、BCL 是类 → 跳过，
                        //    否则 TypeDef 会"把类当接口实现"被 CLR 拒绝）。
                        // 2) 用户自定义接口（如 System.UI.Rendering.IRenderBackend）：本库发射 TypeDef，
                        //    InterfaceImpl 指向该 TypeDef（与 Co IlDriver 的 B3t 逻辑一致）。
                        if (_framework.IsInterfaceInReferences(iface.FullName))
                        {
                            typeDef.Interfaces.Add(new IlInterfaceImpl(null, _framework.RequireType(iface.FullName)));
                        }
                        else
                        {
                            var ifaceDef = FindEmittedTypeDef(iface);
                            if (ifaceDef != null)
                            {
                                typeDef.Interfaces.Add(new IlInterfaceImpl(ifaceDef, null));
                            }
                            else if (_coaAssemblies.TryGetValue(iface, out var ifaceAssembly))
                            {
                                // 跨库用户接口（System.UI.Skia implements System.UI.Rendering.IRenderBackend）：
                                // 接口 TypeDef 属于依赖库，本程序集不发射 → InterfaceImpl 指向该库 TypeRef。
                                // 缺失时 CLR 不认为类实现接口，接口调用运行期报 EntryPointNotFoundException。
                                typeDef.Interfaces.Add(new IlInterfaceImpl(null, CoaClassRef(iface, ifaceAssembly)));
                            }
                        }
                    }
                    else
                    {
                        // 泛型标记接口（6e-M20 IEnumerable$T 等）不进发射清单：仅作编译期能力标记
                        if (!_classTypeDefs.TryGetValue(iface, out var ifaceDef))
                        {
                            continue;
                        }

                        typeDef.Interfaces.Add(new IlInterfaceImpl(ifaceDef, null));
                    }
                }
            }

            // 1.6 script 顶层变量（GlobalVariableSymbol）→ <CocoaTopLevel> 静态字段（IlEmit 全局变量持久）。
            // 供 $eval 与各顶层/类函数跨提交共享（引擎 GetGlobal/SetGlobal 经反射读写）。
            EmitGlobalVariables(program);

            // 2. 方法声明（顺序 = 顶层 + 各 class 方法，与 typeDefs 分组一致）
            // 先计算重载组（同 (ns, name) 顶层函数 >1）：IL 方法名追加参数类型后缀保证元数据唯一
            _overloadedGroups = new HashSet<(string, string)>();
            var topLevelNameCounts = new Dictionary<(string, string), int>();
            foreach (var f in orderedFunctions)
            {
                if (f.ContainingClass == null && !f.IsConstructor)
                {
                    var key = (f.Namespace, f.Name);
                    topLevelNameCounts[key] = topLevelNameCounts.GetValueOrDefault(key) + 1;
                }
            }

            foreach (var kv in topLevelNameCounts)
            {
                if (kv.Value > 1)
                {
                    _overloadedGroups.Add(kv.Key);
                }
            }

            foreach (var function in orderedFunctions)
            {
                if (function.ContainingClass?.IsFacadeClass == true && !IsNativeIntCarrier(function.ContainingClass)) continue;
                if (function.ContainingClass != null && !classes.Contains(function.ContainingClass)) continue; // 类型未入 TypeDef 表
                if (function.ContainingClass is { TypeKind: TypeKind.Delegate }) continue;
                if (function.BuiltinKind != null)
                {
                    // syscall 内部原语：无方法体、调用点按 BuiltinKind 分发，不声明为 IL 方法
                    continue;
                }

                EmitFunctionDeclaration(function);
            }

            // 2.6 显式接口实现 → MethodImpl 表（接口成员 ↔ 本类显式方法重定向；_methods 此刻已全量就绪）
            RegisterExplicitInterfaceMethodImpls();

            // 2.5 属性定义（getter/setter 方法已发射）
            foreach (var classType in classes)
            {
                if (!_classTypeDefs.TryGetValue(classType, out var typeDef)) continue;
                foreach (var property in classType.Properties)
                {
                    IlMethodDef? getterMethod = null;
                    IlMethodDef? setterMethod = null;
                    if (property.Getter != null && _methods.TryGetValue(property.Getter, out var gm))
                    {
                        getterMethod = gm;
                    }
                    if (property.Setter != null && _methods.TryGetValue(property.Setter, out var sm))
                    {
                        setterMethod = sm;
                    }

                    if (getterMethod != null)
                    {
                        typeDef.Properties.Add(new IlPropertyDef(property.Name, ToIlType(property.Type), getterMethod, setterMethod));
                    }
                }
            }

            var bodies = new List<ManagedPEWriter.MethodBodyBlob>();
            var methods = new List<IlMethodDef>();
            var methodSequencePoints = new Dictionary<IlMethodDef, System.Collections.Generic.List<(int Offset, int Line, string File)>>();

            foreach (var function in orderedFunctions)
            {
                if (function.ContainingClass?.IsFacadeClass == true && !IsNativeIntCarrier(function.ContainingClass)) continue;
                if (function.ContainingClass != null && !classes.Contains(function.ContainingClass)) continue; // 类型未入 TypeDef 表
                if (function.ContainingClass is { TypeKind: TypeKind.Delegate }) continue;
                if (function.IsExtern || function.IsAbstract || function.BuiltinKind != null)
                {
                    continue;
                }

                var method = _methods[function];
                methods.Add(method);
                var (code, localSigToken, maxStack, exceptionTable, sequencePoints) = EmitFunctionBody(method, function, allFunctions[function], _entryFunction == function && function.ReturnType == TypeSymbol.Void);
                bodies.Add(new ManagedPEWriter.MethodBodyBlob(code, localSigToken, (ushort)maxStack, exceptionTable));
                if (sequencePoints != null && sequencePoints.Count > 0)
                {
                    methodSequencePoints[method] = sequencePoints;
                }
            }

            // 6e-M22 C5-c：环境类 .ctor 方法体（ldarg.0 → Object::.ctor → ret）
            foreach (var (classType, ctorDef) in environmentCtorBodies)
            {
                var ctorAssembler = new IlAssembler();
                ctorAssembler.Emit(IlOpCodeTable.Get("Ldarg_0"));
                ctorAssembler.Emit(IlOpCodeTable.Get("Call"), _framework.ObjectCtor);
                ctorAssembler.Emit(IlOpCodeTable.Get("Ret"));

                var ctorCode = ctorAssembler.Assemble();
                ctorAssembler.PatchTokens(ctorCode, _metadata.BuildTokenMap());

                methods.Add(ctorDef);
                bodies.Add(new ManagedPEWriter.MethodBodyBlob(ctorCode, 0, 1));
            }

            // 6e-M32 Tier-2：用户 attribute 发射（函数 + 类；字段/属性随类型成员行映射后续扩展）。
            // 属性类 ctor 为程序集内 MethodDef（CustomAttributeType tag=2）。
            foreach (var function in orderedFunctions)
            {
                if (function.Attributes.IsDefaultOrEmpty || !_methods.ContainsKey(function))
                {
                    continue;
                }

                var parentRow = _metadata.MethodDefRowOf(_methods[function]);
                EmitSymbolAttributes(function.Attributes, parentRow, parentTag: 0);
            }

            foreach (var classType in classes)
            {
                if (classType.Attributes.IsDefaultOrEmpty || !_classTypeDefs.TryGetValue(classType, out var typeDef))
                {
                    continue;
                }

                var parentRow = _metadata.TypeDefRowOf(typeDef);
                EmitSymbolAttributes(classType.Attributes, parentRow, parentTag: 2);
            }

            _metadata.AddCustomAttribute(new IlCustomAttribute(_framework.DebuggableAttributeCtor, MetadataBuilder.EncodeDebuggableAttributeBlob(), parentRow: 1, parentTag: 0x0E, ctorRow: _metadata.GetMemberRefRow(_framework.DebuggableAttributeCtor), ctorTag: 3));

            var entryPointToken = program.MainFunction == null ? 0 : _metadata.BuildTokenMap()[_methods[program.MainFunction]];

            // IL 产物资源：win32 图标 / 通用 RT_RCDATA → .rsrc；内嵌资源 → ManifestResource（GetManifestResourceStream 读取）
            var win32Resources = _resourceOptions != null ? Cocoa.CodeGen.ObjectFormat.PE.PeResourceSet.BuildWin32Only(_resourceOptions) : null;
            foreach (var embedded in _resourceOptions?.EmbeddedResources ?? System.Array.Empty<Cocoa.CodeAnalysis.PeEmbeddedResource>())
            {
                _metadata.AddManifestResource(new Cocoa.IlMetadata.IlManifestResource(embedded.Name, embedded.Data));
            }

            var pdbGuid = Cocoa.CodeGen.ObjectFormat.PE.PdbWriter.MakeGuid(_moduleName);
            var pdbPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(outputPath) ?? ".", _moduleName + ".pdb");
            var pe = ManagedPEWriter.Build(_moduleName, methods, bodies, _metadata, entryPointToken, target, win32Resources, (pdbGuid, pdbPath), _subsystem);

            File.WriteAllBytes(outputPath, pe);
            EmitPortablePdb(pe, outputPath, orderedFunctions, classes, methodSequencePoints, pdbGuid, pdbPath);
            // 库（dll）不直接运行，不写 runtimeconfig；netcore exe 写。
            if (!emitLibrary && target.Runtime == IlRuntime.NetCore)
            {
                WriteRuntimeConfig(outputPath, target, SharedManagedProbingPaths());
            }

            return ImmutableArray<Diagnostic>.Empty;
        }

        /// <summary>
        /// 生成 Portable PDB（ECMA-335）旁置产物：每用户方法一条序列点（IL offset 0 → 声明文件:行）。
        /// 用 System.Reflection.Metadata.PortablePdbBuilder；MVID 取产物自身，供 dotnet/VS 调试器匹配。
        /// 行号粒度 = 方法入口；语句级序列点需 IL 发射期逐指令映射，后续。
        /// </summary>
        private void EmitPortablePdb(byte[] pe, string outputPath, IReadOnlyList<FunctionSymbol> orderedFunctions, System.Collections.Generic.List<NamedTypeSymbol> classes, IReadOnlyDictionary<IlMethodDef, System.Collections.Generic.List<(int Offset, int Line, string File)>> methodSequencePoints, Guid pdbGuid, string pdbPath)
        {
            if (pe == null || pe.Length == 0)
            {
                return;
            }

            using var peReader = new PEReader(new MemoryStream(pe));
            var reader = peReader.GetMetadataReader();
            var mvid = reader.GetModuleDefinition().Mvid;
            var methodDefCount = reader.GetTableRowCount(TableIndex.MethodDef);

            var pdbBuilder = new System.Reflection.Metadata.Ecma335.MetadataBuilder();
            pdbBuilder.AddModule(0, pdbBuilder.GetOrAddString(_moduleName), mvid, default(GuidHandle), default(GuidHandle));

            var tokenMap = _metadata.BuildTokenMap();
            var documents = new Dictionary<string, DocumentHandle>(StringComparer.Ordinal);
            var addedMethodRows = 0;

            foreach (var function in orderedFunctions)
            {
                if (function.ContainingClass?.IsFacadeClass == true && !IsNativeIntCarrier(function.ContainingClass)) continue;
                if (function.ContainingClass != null && !classes.Contains(function.ContainingClass)) continue;
                if (function.ContainingClass is { TypeKind: TypeKind.Delegate }) continue;
                if (function.IsExtern || function.IsAbstract || function.BuiltinKind != null) continue;
                if (!_methods.TryGetValue(function, out var method)) continue;

                var rid = (int)(tokenMap[method] & 0x00FFFFFF);
                if (rid <= 0 || rid > methodDefCount) continue;

                // 序列点：优先语句级（发射期捕获），否则回落方法声明行（offset 0）。
                var points = new System.Collections.Generic.List<(int Offset, int Line, string File)>();
                if (methodSequencePoints.TryGetValue(method, out var stmtPoints) && stmtPoints.Count > 0)
                {
                    points.AddRange(stmtPoints);
                }
                else
                {
                    var declaration = function.Declaration ?? function.Syntax;
                    if (declaration != null)
                    {
                        var location = declaration.Location;
                        if (!string.IsNullOrEmpty(location.FileName) && location.StartLine + 1 > 0)
                        {
                            points.Add((0, location.StartLine + 1, location.FileName));
                        }
                    }
                }

                // 过滤：文件非空、行>0、偏移严格递增。
                var orderedPoints = points
                    .Where(p => !string.IsNullOrEmpty(p.File) && p.Line > 0)
                    .GroupBy(p => p.Offset)
                    .Select(g => g.Last())
                    .OrderBy(p => p.Offset)
                    .ToList();
                var increasingPoints = new System.Collections.Generic.List<(int Offset, int Line, string File)>();
                var lastOffset = -1;
                foreach (var p in orderedPoints)
                {
                    if (p.Offset > lastOffset)
                    {
                        increasingPoints.Add(p);
                        lastOffset = p.Offset;
                    }
                }

                if (increasingPoints.Count == 0) continue;

                DocumentHandle document = default;
                foreach (var p in increasingPoints)
                {
                if (!documents.TryGetValue(p.File, out document))
                {
                    // ECMA-335 II.22.29：Document.Name blob = <路径格式码:byte><UTF8 名>（NUL 结尾，GetDocumentName 按 NUL 终止读）
                    var nameBlob = new System.Reflection.Metadata.BlobBuilder();
                    nameBlob.WriteByte(p.File.Contains('/') && !p.File.Contains('\\') ? (byte)2 : (byte)1);
                    nameBlob.WriteUTF8(p.File);
                    nameBlob.WriteByte(0);
                    document = pdbBuilder.AddDocument(pdbBuilder.GetOrAddBlob(nameBlob), default(GuidHandle), default(BlobHandle), default(GuidHandle));
                    documents[p.File] = document;
                }
                }

                while (addedMethodRows < rid - 1)
                {
                    addedMethodRows++;
                    pdbBuilder.AddMethodDefinition(System.Reflection.MethodAttributes.Private, System.Reflection.MethodImplAttributes.IL, pdbBuilder.GetOrAddString("__placeholder__"), default(BlobHandle), 0, default(ParameterHandle));
                }

                addedMethodRows++; // == rid：用户方法行（真实名）
                pdbBuilder.AddMethodDefinition(System.Reflection.MethodAttributes.Private, System.Reflection.MethodImplAttributes.IL, pdbBuilder.GetOrAddString(function.Name), default(BlobHandle), 0, default(ParameterHandle));

                var sequenceBlob = new System.Reflection.Metadata.BlobBuilder();
                EncodeSequencePoints(sequenceBlob, increasingPoints, documents);
                pdbBuilder.AddMethodDebugInformation(document, pdbBuilder.GetOrAddBlob(sequenceBlob));
            }

            var idProvider = new Func<System.Collections.Generic.IEnumerable<System.Reflection.Metadata.Blob>, BlobContentId>(
                _ => new BlobContentId(pdbGuid, 0));
            // PortablePdbBuilder 需要产物各 ECMA 类型系统表的行数（64 项）。
            var typeSystemRowCounts = System.Collections.Immutable.ImmutableArray.CreateBuilder<int>(64);
            for (var t = 0; t < 64; t++)
            {
                typeSystemRowCounts.Add((int)reader.GetTableRowCount((TableIndex)t));
            }

            var portablePdb = new System.Reflection.Metadata.Ecma335.PortablePdbBuilder(
                pdbBuilder, typeSystemRowCounts.MoveToImmutable(), default(System.Reflection.Metadata.MethodDefinitionHandle), idProvider);
            var pdbStream = new System.Reflection.Metadata.BlobBuilder();
            portablePdb.Serialize(pdbStream);
            System.IO.File.WriteAllBytes(pdbPath, pdbStream.ToArray());
        }

        /// <summary>
        /// 手编 Portable PDB 序列点 blob（net9.0 SRM 无 SequencePointEncoder），格式对齐
        /// SequencePointCollection.Enumerator（dotnet/runtime）：
        ///   header(localSignature) → 首点(绝对IL偏移, deltaLines, deltaColumns, 绝对startLine, 绝对startCol)
        ///   → 后续点(增量IL偏移, deltaLines, deltaColumns, 增量startLine, 增量startCol)
        ///   文件变更：在增量IL偏移处发 0x00 + 文档行号；无终止符（读到字节耗尽）。
        ///   可见点要求 deltaLines/deltaColumns 非全 0（(0,0)=hidden）→ 用 endCol=startCol+1。
        /// </summary>
        private static void EncodeSequencePoints(
            System.Reflection.Metadata.BlobBuilder blob,
            System.Collections.Generic.List<(int Offset, int Line, string File)> points,
            Dictionary<string, DocumentHandle> documents)
        {
            blob.WriteByte(0); // local signature = 0
            var prevOffset = -1;
            var prevLine = 0;
            var prevColumn = 0;
            var prevFile = "";

            foreach (var p in points)
            {
                if (prevOffset < 0)
                {
                    // 首点：绝对 IL 偏移（文档由行 Document 列提供，blob 内不含）
                    WriteCompressedUnsigned(blob, (uint)p.Offset);
                    prevOffset = p.Offset;
                }
                else
                {
                    if (!string.Equals(p.File, prevFile, StringComparison.Ordinal))
                    {
                        // 文档变更标记：0x00 + 新文档行号
                        WriteCompressedUnsigned(blob, 0);
                        WriteCompressedUnsigned(blob, (uint)System.Reflection.Metadata.Ecma335.MetadataTokens.GetRowNumber(documents[p.File]));
                        prevFile = p.File;
                    }

                    WriteCompressedUnsigned(blob, (uint)(p.Offset - prevOffset));
                    prevOffset = p.Offset;
                }

                // 可见点：deltaLines=0、deltaColumns=1（endCol = startCol+1，避免 (0,0)=hidden）
                WriteCompressedUnsigned(blob, 0);
                WriteCompressedUnsigned(blob, 1);

                if (prevLine == 0 && prevColumn == 0)
                {
                    // 首个非隐藏点：startLine/startColumn 绝对（无符号）
                    WriteCompressedUnsigned(blob, (uint)p.Line);
                    WriteCompressedUnsigned(blob, 0);
                }
                else
                {
                    WriteCompressedSigned(blob, p.Line - prevLine);
                    WriteCompressedSigned(blob, 0 - prevColumn);
                }

                prevLine = p.Line;
                prevColumn = 0;
                prevFile = p.File;
            }
        }

        private static void WriteCompressedUnsigned(System.Reflection.Metadata.BlobBuilder blob, uint value)
        {
            if (value <= 0x7F)
            {
                blob.WriteByte((byte)value);
            }
            else if (value <= 0x3FFF)
            {
                blob.WriteByte((byte)(0x80 | (value >> 8)));
                blob.WriteByte((byte)value);
            }
            else
            {
                blob.WriteByte((byte)(0xC0 | (value >> 24)));
                blob.WriteByte((byte)(value >> 16));
                blob.WriteByte((byte)(value >> 8));
                blob.WriteByte((byte)value);
            }
        }

        private static void WriteCompressedSigned(System.Reflection.Metadata.BlobBuilder blob, int value)
        {
            var encoded = value < 0 ? ((-value) << 1) | 1 : value << 1;
            WriteCompressedUnsigned(blob, (uint)encoded);
        }

        /// <summary>
        /// collect + 发射 script 顶层变量（GlobalVariableSymbol）为 <CocoaTopLevel> 静态字段。
        /// 收集范围：程序全部函数体（含 $eval 与各函数对全局变量的声明/读写引用）。
        /// 静态字段命名用宿主前缀防与函数名撞（BindGlobalScope 已做变量名去重校验）。
        /// </summary>
        private void EmitGlobalVariables(BoundProgram program)
        {
            var globals = CollectGlobalVariables(program);
            if (globals.Count == 0)
            {
                return;
            }

            foreach (var variable in globals.OrderBy(v => v.Name, StringComparer.Ordinal))
            {
                var fieldDef = new IlFieldDef("GV_" + variable.Name, ToIlType(variable.Type), IlVisibility.Public, isStatic: true);
                _typeDefinition.Fields.Add(fieldDef);
                _globalVariableFields[variable] = fieldDef;
            }
        }

        private static HashSet<GlobalVariableSymbol> CollectGlobalVariables(BoundProgram program)
        {
            var result = new HashSet<GlobalVariableSymbol>();
            for (var current = program; current != null; current = current.Previous)
            {
                foreach (var (_, body) in current.Functions)
                {
                    CollectGlobalVariables(body, result);
                }

                foreach (var (_, body) in current.RawFunctions)
                {
                    CollectGlobalVariables(body, result);
                }
            }

            return result;
        }

        /// <summary>
        /// 脚本 submission 链合并：沿 <paramref name="program"/> + Previous 链收集全部函数体（latest 优先覆盖，
        /// 对齐 Evaluator 的 indexer-overwrite 语义）。非 script 链（previous == null）原样返回本层。
        /// </summary>
        private static Dictionary<FunctionSymbol, BoundBlockStatement> CollectMergedFunctions(BoundProgram program)
        {
            var result = new Dictionary<FunctionSymbol, BoundBlockStatement>();
            for (var current = program; current != null; current = current.Previous)
            {
                foreach (var kv in current.Functions)
                {
                    result[kv.Key] = kv.Value; // indexer overwrite：新提交优先
                }
            }

            return result;
        }

        private static void CollectGlobalVariables(BoundNode node, HashSet<GlobalVariableSymbol> result)
        {
            switch (node)
            {
                case BoundVariableDeclaration variableDeclaration:
                    if (variableDeclaration.Variable is GlobalVariableSymbol globalSymbol)
                    {
                        result.Add(globalSymbol);
                    }

                    if (variableDeclaration.Initializer != null)
                    {
                        CollectGlobalVariables(variableDeclaration.Initializer, result);
                    }

                    return;
                case BoundAssignmentExpression assignment when assignment.Variable is GlobalVariableSymbol:
                    result.Add((GlobalVariableSymbol)assignment.Variable);
                    CollectGlobalVariables(assignment.Expression, result);
                    return;
                case BoundVariableExpression variableExpression when variableExpression.Variable is GlobalVariableSymbol variableGlobal:
                    result.Add(variableGlobal);
                    return;
            }

            foreach (var child in Cocoa.CodeAnalysis.Compilation.BoundChildren(node))
            {
                CollectGlobalVariables(child, result);
            }
        }

        /// <summary>framework-dependent 运行所需的 runtimeconfig.json（S6：注入 SDK 共享目录探路，宿主按附加探路解析预编译系统库）。</summary>
        private static void WriteRuntimeConfig(string outputPath, IlTarget target, IReadOnlyList<string>? probingPaths)
        {
            var runtimeConfigPath = Path.ChangeExtension(outputPath, ".runtimeconfig.json");
            File.WriteAllText(runtimeConfigPath, target.GetRuntimeConfigJson(probingPaths));
        }

        /// <summary>
        /// S6（managed 共享）：netcore 探路注入——SDK 系统库目录（<c>System.Core.Managed.dll</c> 预编译所在）。
        /// app 目录优先（copy-local 兜底），探路仅作共享解析补充，不改默认行为。
        /// </summary>
        private static IReadOnlyList<string>? SharedManagedProbingPaths()
        {
            var corePath = SystemLibrary.TryResolveCoaPath("System.Core");
            if (string.IsNullOrEmpty(corePath))
            {
                return null;
            }

            var dir = System.IO.Path.GetDirectoryName(corePath);
            return string.IsNullOrEmpty(dir) ? null : new[] { dir };
        }

        private void EmitSymbolAttributes(ImmutableArray<AttributeSymbol> attributes, int parentRow, int parentTag)
        {
            foreach (var attribute in attributes)
            {
                var ctorFn = attribute.Type.Methods.FirstOrDefault(m => m.IsConstructor && !m.IsStatic);
                if (ctorFn == null || !_methods.TryGetValue(ctorFn, out var ctorDef))
                {
                    // 外部属性类（非程序集内）ctor → MemberRef 路径暂缺省；程序集内优先
                    continue;
                }

                var blob = MetadataBuilder.EncodeAttributeBlob(
                    attribute.Arguments.Select(a => a.Value).ToArray(),
                    attribute.Arguments.Select(a => a.Type).ToArray());
                _metadata.AddCustomAttribute(new IlCustomAttribute(
                    (IlMethodRef)null!, blob,
                    parentRow: parentRow, parentTag: parentTag,
                    ctorRow: _metadata.MethodDefRowOf(ctorDef), ctorTag: 2));
            }
        }

        private void EmitFunctionDeclaration(FunctionSymbol function)
        {
            // 入口统一为 static int Main()：语言 void main（默认返回 0）→ IL 返回 int，尾部补 0
            var returnType = _entryFunction == function && function.ReturnType == TypeSymbol.Void
                ? ToIlType(TypeSymbol.Int32)
                : ToIlType(function.ReturnType);
            var isInstance = function.ContainingClass != null && !function.IsStatic;
            var parameterTypes = new List<IlType>();
            foreach (var parameter in function.Parameters)
            {
                // 6e-M23 R6：byref 形参编码为 T&
                parameterTypes.Add(parameter.IsByRef ? IlType.ByRefOf(ToIlType(parameter.Type)) : ToIlType(parameter.Type));
            }

            var callingConvention = function.CallingConvention switch
            {
                CallingConvention.Cdecl => IlCallingConvention.Cdecl,
                CallingConvention.StdCall => IlCallingConvention.StdCall,
                _ => IlCallingConvention.Winapi,
            };

            // 顶层函数：命名空间限定名（EmitName）；重载组内追加参数类型后缀保证同一 TypeDef 内元数据方法名唯一
            var name = function.IsConstructor ? (function.IsStatic ? ".cctor" : ".ctor") : function.EmitName;
            if (function.ContainingClass == null && !function.IsConstructor &&
                _overloadedGroups!.Contains((function.Namespace, function.Name)))
            {
                // 6e-M23 R6：仅差 out/ref 的重载也须名字唯一（修饰符前缀入 mangle）
                name += "$" + string.Join("$", function.Parameters.Select(p =>
                    (p.IsOut ? "out$" : p.IsRef ? "ref$" : "") + EncodeTypeNameForMethodName(p.Type)));
            }

            var implementsInterfaceMember = isInstance &&
                function.ContainingClass!.GetAllInterfaces().Any(i =>
                    i.GetDeclaredMethod(function.Name) != null ||
                    i.Properties.Any(p => p.Getter?.Name == function.Name || p.Setter?.Name == function.Name));

            var method = new IlMethodDef(name, returnType, parameterTypes, null, function.IsExtern ? function.DllName : null, function.EntryPoint, callingConvention, isStatic: !isInstance, charSet: function.CharSet == null ? IlCharSet.Unicode : ToIlCharSet(function.CharSet.Value))
            {
                Visibility = _publishPublicSurface || (function.IsLambda && function.EnvironmentClass != null) ? IlVisibility.Public : ToIlVisibility(function.Visibility),
                // 显式接口实现（`function IShape.Area()`）是 MethodImpl 的 MethodBody：CLR 要求其 virtual
                // （C# 发射为 private final virtual newslot；仅 virtual 即可满足接口方法分派）
                IsVirtual = function.IsVirtual || function.IsOverride || implementsInterfaceMember || function.ExplicitInterfaceMethod != null,
                IsAbstract = function.IsAbstract,
                IsSealed = function.IsSealed,
                IsExplicitThis = false,
            };
            _methods.Add(function, method);

            // 6e-M22 C5-c：捕获 lambda 声明为环境类的实例方法（this = 环境对象，经委托 target 传入）
            if (function.EnvironmentClass != null && function.IsLambda)
            {
                method.IsStatic = false;
                _metadata.AddMethodDef(_classTypeDefs[function.EnvironmentClass], method);
                return;
            }

            var declaringType = function.ContainingClass != null ? _classTypeDefs[function.ContainingClass] : _typeDefinition;
            _metadata.AddMethodDef(declaringType, method);
        }

        /// <summary>
        /// 显式接口实现（`function IShape.Area()`）→ MethodImpl 表登记：
        /// 接口成员（MethodDeclaration）的本类实现重定向到显式方法（MethodBody）。
        /// 本程序集接口 TypeDef 的成员用 MethodDef；外部/facade 接口成员用 MemberRef。
        /// </summary>
        private void RegisterExplicitInterfaceMethodImpls()
        {
            foreach (var pair in _classTypeDefs)
            {
                var classType = pair.Key;
                var typeDef = pair.Value;
                foreach (var method in classType.Methods)
                {
                    if (method.ExplicitInterfaceMethod == null || !_methods.TryGetValue(method, out var bodyDef))
                    {
                        continue;
                    }

                    var ifaceMember = method.ExplicitInterfaceMethod;
                    var iface = ifaceMember.ContainingClass;
                    if (iface == null)
                    {
                        continue;
                    }

                    if (_methods.TryGetValue(ifaceMember, out var declarationDef))
                    {
                        typeDef.MethodImpls.Add(new IlMethodImpl(bodyDef, declarationDef, null));
                    }
                    else
                    {
                        // 外部/facade 接口：MemberRef 到接口成员（DefineMethodRef 已注册 MemberRef 表）
                        var paramNames = ifaceMember.Parameters
                            .Select(p => ToIlType(p.Type).FullName)
                            .ToArray();
                        var ifaceFullName = iface.IsFacadeClass ? FacadeBclFullName(iface) : iface.FullName;
                        var declarationRef = _framework.RequireMethod(ifaceFullName, ifaceMember.Name, paramNames);
                        typeDef.MethodImpls.Add(new IlMethodImpl(bodyDef, null, declarationRef));
                    }
                }
            }
        }

        /// <summary>
        /// 查找本程序集已登记的 TypeDef：先按符号 identity，再按全名兜底
        /// （.coa 读侧重建的符号可能与类声明持有不同实例，与 6f-1 库类溯源同系）。
        /// </summary>
        private IlTypeDef? FindEmittedTypeDef(NamedTypeSymbol type)
        {
            if (_classTypeDefs.TryGetValue(type, out var def))
            {
                return def;
            }

            foreach (var pair in _classTypeDefs)
            {
                if (pair.Key.FullName == type.FullName)
                {
                    return pair.Value;
                }
            }

            return null;
        }

        /// <summary>
        /// coa 库类型 → 程序集名溯源：先按 identity，再按全名兜底
        /// （消费侧绑定可能持有 .coa 重建的不同符号实例）。
        /// </summary>
        private string? FindCoaAssemblyForType(NamedTypeSymbol type)
        {
            if (_coaAssemblies.TryGetValue(type, out var assembly))
            {
                return assembly;
            }

            foreach (var entry in _coaAssemblies)
            {
                if (entry.Key is NamedTypeSymbol named && named.FullName == type.FullName)
                {
                    return entry.Value;
                }
            }

            return null;
        }

        private void EmitClassDeclaration(NamedTypeSymbol classType, IlTypeRef multicastDelegateRef)
        {
            var typeDef = _classTypeDefs[classType];
            var hasUserBase = classType.BaseType != null && !classType.BaseType.IsSystemObjectRoot;
            IlTypeDef? baseTypeDef = null;
            IlTypeRef? baseTypeRef = null;

            if (hasUserBase)
            {
                if (classType.BaseType == NamedTypeSymbol.SystemMulticastDelegate)
                {
                    // delegate 子类 extends System.MulticastDelegate → 框架 TypeRef
                    baseTypeRef = multicastDelegateRef;
                }
                else if (IsFacadeRedirect(classType.BaseType!))
                {
                    // 6e-M25：facade 基类（MyError extends Exception，Exception → System.Exception）
                    // TypeDef 基类指向框架 TypeRef（facade 类无 TypeDef）。
                    baseTypeRef = ToIlType(classType.BaseType!).Reference;
                }
                else if (_classTypeDefs.TryGetValue(classType.BaseType!, out var bt))
                {
                    baseTypeDef = bt;
                }
                else if (classType.BaseType!.ContainingLibrary != null && !classType.BaseType.IsValueType)
                {
                    // 跨库基类（.coa 引用库中的类）：必须发射为指向该库的 TypeRef。
                    // 旧实现回落 System.Object，却在构造函数里 call 基类 .ctor → 对象实际未派生，
                    // 基类字段写入越界（实测 AV / 堆损坏）。此处按 ToIlType 的 coa 容器分支取 TypeRef。
                    baseTypeRef = ToIlType(classType.BaseType).Reference;
                }
            }

            // Extends 决策：接口无基类；无显式基类走 Object；用户基类走 TypeDef；MulticastDelegate 走 TypeRef
            if (classType.IsInterface)
            {
                typeDef.SetBase(null, null);
            }
            else if (baseTypeRef != null)
            {
                typeDef.SetBase(baseTypeRef, null);
            }
            else if (baseTypeDef != null)
            {
                typeDef.SetBase(null, baseTypeDef);
            }
            else if (classType.IsValueType)
            {
                typeDef.SetBase(_framework.ValueType, null);
            }
            else
            {
                typeDef.SetBase(_framework.ObjectType, null);
            }

            foreach (var field in classType.Fields)
            {
                var fieldDef = new IlFieldDef(field.Name, ToIlType(field.Type), ToIlVisibility(field.Visibility), isStatic: field.IsStatic);
                typeDef.Fields.Add(fieldDef);
                _fieldDefs.Add(field, fieldDef);
            }

            // 6e-M22 委托真实类型化：delegate 类合成 `.ctor(object, IntPtr)` + `Invoke(签名)` MethodDef。
            // csc 同构（见 DlgCS 反射基线）：委托类所有方法均为 **Runtime 实现**（impl=0x0003、RVA=0），
            // 由 CLR 在委托实例化时填充——.ctor(object,IntPtr) 设置 target/method，Invoke 提供委托分派。
            if (classType.TypeKind == TypeKind.Delegate)
            {
                var ctorDef = new IlMethodDef(".ctor", IlType.Void, new[] { IlType.Object, IlType.NativeInt }, null, isStatic: false)
                {
                    Visibility = IlVisibility.Public,
                    IsRuntimeImplementation = true,
                };
                _metadata.AddMethodDef(typeDef, ctorDef);
                _delegateCtors[classType] = ctorDef;

                var signature = classType.DelegateSignature();
                if (signature != null)
                {
                    var parameterTypes = signature.ParameterTypes.Select(ToIlType).ToList();
                    var invokeDef = new IlMethodDef("Invoke", ToIlType(signature.ReturnType), parameterTypes, null, isStatic: false)
                    {
                        Visibility = IlVisibility.Public,
                        IsVirtual = true,
                        IsNewSlot = true,
                        IsRuntimeImplementation = true,
                    };
                    _metadata.AddMethodDef(typeDef, invokeDef);
                    _delegateInvokes[classType] = invokeDef;
                }
            }
        }

        private (byte[] Code, uint LocalSigToken, int MaxStack, byte[]? ExceptionTable, System.Collections.Generic.List<(int Offset, int Line, string File)>? SequencePoints) EmitFunctionBody(IlMethodDef method, FunctionSymbol function, BoundBlockStatement body, bool entryVoidMain)
        {
            // 4.1：方法体发射状态收进 MethodBodyBuilder（随方法体创建，结束时由调用方丢弃）
            _bodyBuilder = new MethodBodyBuilder
            {
                CurrentMethodIsInstance = !method.IsStatic,
                CurrentMethodReturnType = function.ReturnType,
                ReturnExitTarget = null,
                ReturnExitHasValue = false,
                ReturnExitTemp = -1,
                ProtectedBlockDepth = 0,
                EntryVoidMain = entryVoidMain,
            };

            var assembler = new IlAssembler();

            // 预收集局部变量（按声明顺序分配索引）
            var localTypes = _bodyBuilder.CurrentFunctionLocals;

            // 6e-M22 C5-c：环境对象局部槽预留 + 前奏 IL
            _closureClass = function.EnvironmentClass;
            _closureEnvLocalIndex = null;

            if (_closureClass != null)
            {
                var envIlType = ToIlType(_closureClass);
                localTypes.Add(envIlType);
                _closureEnvLocalIndex = localTypes.Count - 1;
                _closureFieldDefs = _closureClass.Fields.ToDictionary(f => f.Name, f => _fieldDefs[f]);

                if (function.IsLambdaWithEnvironment)
                {
                    // lambda：this（ldarg.0）即环境对象 → 存入局部
                    assembler.Emit(IlOpCodeTable.Get("Ldarg_0"));
                    assembler.Emit(IlOpCodeTable.Get("Stloc"), (ushort)_closureEnvLocalIndex.Value);
                }
            }

            CollectLocals(body, localTypes);

            // 宿主函数：newobj 环境实例 + 捕获参数播种
            if (_closureClass != null && !function.IsLambdaWithEnvironment)
            {
                if (!environmentCtorDefs.TryGetValue(_closureClass, out var envCtorDef))
                {
                    throw new Exception($"环境类 {_closureClass.Name} 缺少 .ctor。");
                }

                assembler.Emit(IlOpCodeTable.Get("Newobj"), envCtorDef);
                assembler.Emit(IlOpCodeTable.Get("Stloc"), (ushort)_closureEnvLocalIndex!.Value);

                if (function.CapturedVariables != null)
                {
                    foreach (var captured in function.CapturedVariables)
                    {
                        if (captured is ParameterSymbol parameter)
                        {
                            var field = _closureFieldDefs![captured.Name];
                            assembler.Emit(IlOpCodeTable.Get("Ldloc"), (ushort)_closureEnvLocalIndex.Value);
                            assembler.Emit(IlOpCodeTable.Get("Ldarg"), (ushort)(parameter.Ordinal + (_currentMethodIsInstance ? 1 : 0)));
                            assembler.Emit(IlOpCodeTable.Get("Stfld"), field);
                        }
                    }
                }
            }

            // 预收集 label 占位（前向引用需要目标指令对象）
            CollectLabels(body);

            _currentSequencePoints = new System.Collections.Generic.List<(int InstructionIndex, int Line, string File)>();

            foreach (var statement in body.Statements)
            {
                EmitStatement(assembler, statement);
            }

            // 6e-M22：方法体末尾补隐式 ret（若无显式 return 终结）
            // 1c/C4：判断"有效尾"须下探嵌套结构——最后一条语句是块（取其尾）或双分支 if
            // （两分支都以 return 收尾）时视为已有 return 收尾；旧实现只看最外层语句 Kind，
            // 嵌套块尾的 return 会被误判为缺收尾而多补一个 Ret（不可达冗余），
            // 且若 lowering 行为变化则可能反向漏补，产出 fall-through 的无效 IL。
            var lastStatement = body.Statements.Length == 0 ? null : body.Statements[^1];
            var needsImplicitRet = !TailEndsWithReturn(lastStatement);
            if (needsImplicitRet)
            {
                assembler.Emit(IlOpCodeTable.Get("Ret"));
            }

            // 保护区返回出口块：仅经 leave 可达，CLR 执行全部 finally 后落在出口 → ldloc+ret
            if (_returnExitTarget != null)
            {
                assembler.Emit(_returnExitTarget);
                if (_returnExitHasValue)
                {
                    assembler.Emit(IlOpCodeTable.Get("Ldloc"), (ushort)_returnExitTemp);
                }

                assembler.Emit(IlOpCodeTable.Get("Ret"));
            }

            var code = assembler.Assemble();
            var maxStack = assembler.ComputeMaxStack(assembler.Instructions);

            // 语句级序列点：指令下标 → 字节偏移（Assemble 已回填 IlInstruction.Offset）；同偏移取最后（内层语句行）。
            var sequencePoints = new System.Collections.Generic.List<(int Offset, int Line, string File)>();
            if (_currentSequencePoints != null)
            {
                foreach (var (instructionIndex, line, file) in _currentSequencePoints)
                {
                    if (instructionIndex >= 0 && instructionIndex < assembler.Instructions.Count)
                    {
                        sequencePoints.Add((assembler.Instructions[instructionIndex].Offset, line, file));
                    }
                }

                _currentSequencePoints = null;
                sequencePoints = sequencePoints
                    .GroupBy(p => p.Offset)
                    .Select(g => g.Last())
                    .OrderBy(p => p.Offset)
                    .ToList();
            }

            // 注册 #US 字符串（Ldstr fixup 回填前）
            foreach (var value in assembler.StringFixupValues)
            {
                _metadata.GetOrAddUserString(value);
            }

            // 先注册 StandAloneSig（局部变量签名），再构建 token 映射回填
            uint localSigToken = 0;
            var sigReference = localTypes.Count > 0
                ? _metadata.AddStandAloneSig(_metadata.EncodeLocalVarSignature(localTypes))
                : null;

            var tokenMap = _metadata.BuildTokenMap();
            assembler.PatchTokens(code, tokenMap);
            assembler.PatchStrings(code, _metadata.UserStringTokens);
            assembler.ValidatePatched(code); // 1c/C5：占位符回填自检，拦截坏 token 于发射现场

            if (sigReference != null)
            {
                localSigToken = tokenMap[sigReference];
            }

            byte[]? exceptionTable = null;
            if (assembler.ExceptionClauses.Count > 0)
            {
                exceptionTable = BuildExceptionTable(assembler.ExceptionClauses, tokenMap, _framework);
            }

            return (code, localSigToken, maxStack, exceptionTable, sequencePoints);
        }

        /// <summary>由 SEH 子句生成异常表字节（fat 格式 24 字节/子句；子句偏移为方法体代码段相对偏移，即 IlInstruction.Offset）。</summary>
        private static byte[] BuildExceptionTable(List<ExceptionClause> clauses, IReadOnlyDictionary<object, uint> tokenMap, IlFramework framework)
        {
            var section = new MemoryStream();
            using var writer = new BinaryWriter(section);

            var totalSize = 4 + clauses.Count * 24;
            // 节头：低 8 位 = EH 表(0x01) | fat 格式(0x40)；高位 = 节总字节数
            writer.Write((uint)((totalSize << 8) | 0x41));

            foreach (var clause in clauses)
            {
                var tryStart = (uint)clause.TryStart.Offset;
                var tryEnd = (uint)clause.TryEnd.Offset;
                var handlerStart = (uint)clause.HandlerStart.Offset;
                var handlerEnd = (uint)clause.HandlerEnd.Offset;

                uint classToken = 0;
                if (clause.CatchType != null)
                {
                    object? key = clause.CatchType.TypeDef as object
                               ?? clause.CatchType.Reference as object
                               ?? (clause.CatchType.Kind == IlTypeKind.String ? framework.StringType : null)
                               ?? throw new InvalidOperationException("catch 类型既无 TypeDef 也无 Reference。");
                    classToken = tokenMap[key];
                }

                writer.Write((uint)clause.HandlerKind);
                writer.Write(tryStart);
                writer.Write(tryEnd - tryStart);
                writer.Write(handlerStart);
                writer.Write(handlerEnd - handlerStart);
                writer.Write(classToken);
            }

            return section.ToArray();
        }

        /// <summary>
        /// 1c/C4：判断语句是否"以 return 收尾"。下探块（取尾语句）与双分支 if
        /// （两分支各自收尾）；goto/throw 等按"未收尾"处理——多补的隐式 Ret
        /// 位于不可达位置，安全冗余，漏补的 fall-through 才是无效 IL。
        /// </summary>
        private static bool TailEndsWithReturn(BoundStatement? statement)
        {
            switch (statement)
            {
                case BoundReturnStatement:
                    return true;
                case BoundBlockStatement block:
                    return TailEndsWithReturn(block.Statements.Length == 0 ? null : block.Statements[^1]);
                case BoundIfStatement ifStatement:
                    return ifStatement.ElseStatement != null &&
                           TailEndsWithReturn(ifStatement.ThenStatement) &&
                           TailEndsWithReturn(ifStatement.ElseStatement);
                case BoundSequencePointStatement sequencePoint:
                    return TailEndsWithReturn(sequencePoint.Statement);
                default:
                    return false;
            }
        }

        private void CollectLabels(BoundStatement node)
        {
            switch (node)
            {
                case BoundBlockStatement block:
                    foreach (var statement in block.Statements)
                    {
                        CollectLabels(statement);
                    }

                    break;
                case BoundLabelStatement labelStatement:
                    _labelTargets[labelStatement.Label] = new IlInstruction(IlOpCodeTable.Get("Nop"), null);
                    break;
                case BoundSequencePointStatement sequencePoint:
                    CollectLabels(sequencePoint.Statement);
                    break;
                case BoundTryStatement tryStatement:
                    // N1：try/finally/catch 体内同样可能含 label（lock 体中的循环 lowering 产物）
                    CollectLabels(tryStatement.TryBlock);
                    if (tryStatement.FinallyBlock != null)
                    {
                        CollectLabels(tryStatement.FinallyBlock);
                    }
                    foreach (var catchClause in tryStatement.Catches)
                    {
                        CollectLabels(catchClause.Body);
                    }
                    break;
            }
        }

        private void CollectLocals(BoundStatement node, List<IlType> localTypes)
        {
            switch (node)
            {
                case BoundBlockStatement block:
                    foreach (var statement in block.Statements)
                    {
                        CollectLocals(statement, localTypes);
                    }

                    break;
                case BoundVariableDeclaration variableDeclaration:
                    _locals.Add(variableDeclaration.Variable, localTypes.Count);
                    localTypes.Add(ToIlType(variableDeclaration.Variable.Type));
                    // 初始化表达式内可能含 out var（`var ok = TryGet(out var value)`）
                    CollectExpressionLocals(variableDeclaration.Initializer, localTypes);
                    break;
                case BoundExpressionStatement expressionStatement:
                    // out var 内联声明变量（无显式声明语句）：从任意表达式位置的 byref 变量收集局部
                    CollectExpressionLocals(expressionStatement.Expression, localTypes);
                    break;
                case BoundSequencePointStatement sequencePoint:
                    CollectLocals(sequencePoint.Statement, localTypes);
                    break;
                case BoundCheckedStatement checkedStatement:
                    CollectLocals(checkedStatement.Body, localTypes);
                    break;
                case BoundIfStatement ifStatement:
                    // 条件里可能含声明模式（`if o is A a`）与 out var（`if F(out r)`），两者都需占槽
                    CollectExpressionLocals(ifStatement.Condition, localTypes);
                    CollectLocals(ifStatement.ThenStatement, localTypes);
                    if (ifStatement.ElseStatement != null)
                    {
                        CollectLocals(ifStatement.ElseStatement, localTypes);
                    }

                    break;
                case BoundReturnStatement returnStatement:
                    CollectExpressionLocals(returnStatement.Expression, localTypes);
                    break;
                case BoundWhileStatement whileStatement:
                    CollectExpressionLocals(whileStatement.Condition, localTypes);
                    CollectLocals(whileStatement.Body, localTypes);
                    break;
                case BoundDoWhileStatement doWhileStatement:
                    CollectExpressionLocals(doWhileStatement.Condition, localTypes);
                    CollectLocals(doWhileStatement.Body, localTypes);
                    break;
                case BoundConditionalGotoStatement conditionalGoto:
                    CollectExpressionLocals(conditionalGoto.Condition, localTypes);
                    break;
                case BoundThrowStatement throwStatement:
                    CollectExpressionLocals(throwStatement.Expression, localTypes);
                    break;
                case BoundYieldReturnStatement yieldReturnStatement:
                    CollectExpressionLocals(yieldReturnStatement.Expression, localTypes);
                    break;
                case BoundForRangeStatement forRangeStatement:
                    if (forRangeStatement.Variable is LocalVariableSymbol)
                    {
                        DeclareLocal(forRangeStatement.Variable, localTypes);
                    }

                    CollectExpressionLocals(forRangeStatement.LowerBound, localTypes);
                    CollectExpressionLocals(forRangeStatement.UpperBound, localTypes);
                    CollectExpressionLocals(forRangeStatement.Step, localTypes);
                    CollectLocals(forRangeStatement.Body, localTypes);
                    break;
                case BoundTryStatement tryStatement:
                    CollectLocals(tryStatement.TryBlock, localTypes);
                    foreach (var catchClause in tryStatement.Catches)
                    {
                        _locals.Add(catchClause.Variable, localTypes.Count);
                        localTypes.Add(ToIlType(catchClause.CatchType));
                        CollectLocals(catchClause.Body, localTypes);
                    }

                    if (tryStatement.FinallyBlock != null)
                    {
                        CollectLocals(tryStatement.FinallyBlock, localTypes);
                    }

                    break;
            }
        }

        /// <summary>
        /// 为表达式子树中出现的**声明模式变量**（<c>is T v</c>）与 **out var 实参**登记局部槽。
        /// 二者都是表达式内的引入（而非语句内的 <see cref="BoundVariableDeclaration"/>），
        /// 故 <see cref="CollectLocals"/> 的语句遍历覆盖不到，必须显式下探表达式。
        /// </summary>
        private void CollectExpressionLocals(BoundExpression? expression, List<IlType> localTypes)
        {
            switch (expression)
            {
                case null:
                    break;

                case BoundDeclarationPattern declaration:
                    DeclareLocal(declaration.Variable, localTypes);
                    CollectExpressionLocals(declaration.Expression, localTypes);
                    break;

                case BoundByRefArgument byRef:
                    // out var：内联声明的变量没有独立声明语句，由此处按需占槽
                    if (byRef.Expression is BoundVariableExpression byRefVariable)
                    {
                        DeclareLocal(byRefVariable.Variable, localTypes);
                    }

                    CollectExpressionLocals(byRef.Expression, localTypes);
                    break;

                case BoundLogicalPattern logical:
                    CollectExpressionLocals(logical.Left, localTypes);
                    CollectExpressionLocals(logical.Right, localTypes);
                    CollectExpressionLocals(logical.Operand, localTypes);
                    break;

                case BoundPropertyPattern property:
                    CollectExpressionLocals(property.Expression, localTypes);
                    foreach (var sub in property.Subpatterns)
                    {
                        CollectExpressionLocals(sub.Pattern, localTypes);
                    }

                    break;

                case BoundRelationalPattern relational:
                    CollectExpressionLocals(relational.Expression, localTypes);
                    CollectExpressionLocals(relational.Value, localTypes);
                    break;

                case BoundBinaryExpression binary:
                    CollectExpressionLocals(binary.Left, localTypes);
                    CollectExpressionLocals(binary.Right, localTypes);
                    break;

                case BoundUnaryExpression unary:
                    CollectExpressionLocals(unary.Operand, localTypes);
                    break;

                case BoundMemberCallExpression memberCall:
                    CollectExpressionLocals(memberCall.Expression, localTypes);
                    foreach (var argument in memberCall.Arguments)
                    {
                        CollectExpressionLocals(argument, localTypes);
                    }

                    break;

                case BoundCallExpression call:
                    foreach (var argument in call.Arguments)
                    {
                        CollectExpressionLocals(argument, localTypes);
                    }

                    break;

                case BoundConditionalExpression conditional:
                    CollectExpressionLocals(conditional.Condition, localTypes);
                    CollectExpressionLocals(conditional.WhenTrue, localTypes);
                    CollectExpressionLocals(conditional.WhenFalse, localTypes);
                    break;

                case BoundAssignmentExpression assignment:
                    // 列表模式切片变量 `..rest`：rest 在条件表达式内作为赋值目标出现，
                    // 非声明语句，须在此占槽（对齐 BoundDeclarationPattern 的表达式内引入）。
                    if (assignment.Variable is LocalVariableSymbol)
                    {
                        DeclareLocal(assignment.Variable, localTypes);
                    }

                    CollectExpressionLocals(assignment.Expression, localTypes);
                    break;

                case BoundObjectCreationExpression creation:
                    foreach (var argument in creation.Arguments)
                    {
                        CollectExpressionLocals(argument, localTypes);
                    }

                    break;

                case BoundConstructorChainExpression chain:
                    foreach (var argument in chain.Arguments)
                    {
                        CollectExpressionLocals(argument, localTypes);
                    }

                    break;

                case BoundArrayCreationExpression arrayCreation:
                    CollectExpressionLocals(arrayCreation.Length, localTypes);
                    foreach (var initializer in arrayCreation.Initializers)
                    {
                        CollectExpressionLocals(initializer, localTypes);
                    }

                    break;

                case BoundArraySpreadExpression spread:
                    CollectExpressionLocals(spread.Array, localTypes);
                    break;

                case BoundElementAccessExpression elementAccess:
                    CollectExpressionLocals(elementAccess.Target, localTypes);
                    CollectExpressionLocals(elementAccess.Index, localTypes);
                    break;

                case BoundElementAssignmentExpression elementAssignment:
                    CollectExpressionLocals(elementAssignment.Target, localTypes);
                    CollectExpressionLocals(elementAssignment.Expression, localTypes);
                    if (elementAssignment.Target is BoundElementAccessExpression && elementAssignment.Target.Index != null)
                    {
                        CollectExpressionLocals(elementAssignment.Target.Index, localTypes);
                    }

                    break;

                case BoundMemberAccessExpression memberAccess:
                    CollectExpressionLocals(memberAccess.Target, localTypes);
                    break;

                case BoundMemberAssignmentExpression memberAssignment:
                    CollectExpressionLocals(memberAssignment.Target, localTypes);
                    CollectExpressionLocals(memberAssignment.Expression, localTypes);
                    break;

                case BoundCompoundAssignmentExpression compound:
                    if (compound.Variable is LocalVariableSymbol)
                    {
                        DeclareLocal(compound.Variable, localTypes);
                    }

                    CollectExpressionLocals(compound.Expression, localTypes);
                    break;

                case BoundConversionExpression conversion:
                    CollectExpressionLocals(conversion.Expression, localTypes);
                    break;

                case BoundAsExpression asExpression:
                    CollectExpressionLocals(asExpression.Expression, localTypes);
                    break;

                case BoundIsExpression isExpression:
                    CollectExpressionLocals(isExpression.Expression, localTypes);
                    break;

                case BoundConditionalAccessExpression conditionalAccess:
                    CollectExpressionLocals(conditionalAccess.Expression, localTypes);
                    CollectExpressionLocals(conditionalAccess.WhenNotNull, localTypes);
                    break;

                case BoundInvocationExpression invocation:
                    CollectExpressionLocals(invocation.Callee, localTypes);
                    foreach (var argument in invocation.Arguments)
                    {
                        CollectExpressionLocals(argument, localTypes);
                    }

                    break;

                case BoundInterpolatedStringExpression interpolated:
                    foreach (var item in interpolated.Items)
                    {
                        CollectExpressionLocals(item.Value, localTypes);
                    }

                    break;

                case BoundFormatExpression format:
                    CollectExpressionLocals(format.Value, localTypes);
                    break;

                case BoundFunctionValueExpression functionValue:
                    CollectExpressionLocals(functionValue.Receiver, localTypes);
                    break;
            }
        }

        private void DeclareLocal(VariableSymbol variable, List<IlType> localTypes)
        {
            if (!_locals.ContainsKey(variable))
            {
                _locals.Add(variable, localTypes.Count);
                localTypes.Add(ToIlType(variable.Type));
            }
        }

        private static IlCharSet ToIlCharSet(Cocoa.CodeAnalysis.Symbols.CharSet charSet)
    {
        return charSet switch
        {
            Cocoa.CodeAnalysis.Symbols.CharSet.Ansi => IlCharSet.Ansi,
            Cocoa.CodeAnalysis.Symbols.CharSet.Auto => IlCharSet.Auto,
            _ => IlCharSet.Unicode,
        };
    }

    private static IlVisibility ToIlVisibility(Cocoa.CodeAnalysis.Symbols.Visibility visibility)
    {
        return visibility switch
        {
            Cocoa.CodeAnalysis.Symbols.Visibility.Public => IlVisibility.Public,
            Cocoa.CodeAnalysis.Symbols.Visibility.Internal => IlVisibility.Internal,
            Cocoa.CodeAnalysis.Symbols.Visibility.Protected => IlVisibility.Protected,
            _ => IlVisibility.Private,
        };
    }

    private IlType ToIlType(TypeSymbol type)
        {
            if (type == TypeSymbol.Object)
            {
                return IlType.Object;
            }

            if (type == TypeSymbol.Boolean)
            {
                return IlType.Boolean;
            }

            if (type == TypeSymbol.Int32)
            {
                return IlType.Int32;
            }

            if (type == TypeSymbol.Int64)
            {
                return IlType.Int64;
            }

            if (type == TypeSymbol.Char)
            {
                return IlType.Char;
            }

            if (type == TypeSymbol.UInt8)
            {
                return IlType.Byte;
            }

            if (type == TypeSymbol.Int8)
            {
                return IlType.SByte;
            }

            if (type == TypeSymbol.Int16)
            {
                return IlType.Int16;
            }

            if (type == TypeSymbol.UInt16)
            {
                return IlType.UInt16;
            }

            if (type == TypeSymbol.UInt32)
            {
                return IlType.UInt32;
            }

            if (type == TypeSymbol.UInt64)
            {
                return IlType.UInt64;
            }

            if (type == TypeSymbol.Float)
            {
                return IlType.Float;
            }

            if (type == TypeSymbol.Double)
            {
                return IlType.Double;
            }

            if (type == TypeSymbol.Decimal || type == TypeSymbol.Float16)
            {
                // decimal/half：非 IL 基元——BCL struct（16/2 字节），经 TypeRef 承载
                return IlType.Class(_framework.RequireType(type == TypeSymbol.Decimal ? "System.Decimal" : "System.Half"), isValueType: true);
            }

            if (type == TypeSymbol.NativeInt32)
            {
                return IlType.NativeInt;
            }

            if (type == TypeSymbol.NativeUInt32)
            {
                return IlType.NativeUInt;
            }

            if (type == TypeSymbol.String)
            {
                return IlType.String;
            }

            if (type == TypeSymbol.Void)
            {
                return IlType.Void;
            }

            if (type is NamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                // facade enum：整型映射到 BCL 同名枚举（FileMode/FileAccess/FileShare 等，facade 直链签名匹配用）
                if (enumType.IsFacadeClass)
                {
                    return IlType.Class(_framework.RequireType(enumType.FullName), isValueType: true);
                }

                return IlType.Int32;
            }

            // 6e-M22 委托真实类型化：delegate 类即真实 TypeDef（进 classes 发射清单），不再映射 Func`N——
            // 旧 D-B 遗留"delegate 类→Func 等价类型"映射删除后，走下方 NamedTypeSymbol → TypeDef 分支。
            if (type is NamedTypeSymbol classType)
            {
                // facade 类：整类映射到 BCL（非泛型 → TypeRef；泛型实例化 → TypeSpec）。
                // struct facade 须发射为 valuetype，并使用 FacadeThisType 提供的 BCL 值类型全名。
                if (IsFacadeRedirect(classType))
                {
                    var isStructFacade = classType.TypeKind == TypeKind.Struct;

                    if (classType is InstantiatedTypeSymbol inst)
                    {
                        var def = inst.GenericDefinition!;
                        var openName = FacadeBclFullName(def) + "`" + def.TypeParameters.Length;
                        var genericDef = _framework.RequireType(openName);
                        return new IlType(IlTypeKind.GenericInst, genericDef, isValueType: isStructFacade, genericArguments: inst.TypeArguments.Select(ToIlType).ToArray());
                    }

                    var openNameDef = isStructFacade
                        ? FacadeBclFullName(classType)
                        : (classType.IsGenericDefinition
                            ? FacadeBclFullName(classType) + "`" + classType.TypeParameters.Length
                            : FacadeBclFullName(classType));
                    return IlType.Class(_framework.RequireType(openNameDef), isValueType: isStructFacade);
                }

                // 动态链接：coa 容器类 → 指向其库 dll 的 TypeRef
                // 值类型（SDK struct，如 TimeSpan/Index）必须以 VALUETYPE 编码，否则消费方
                // 局部/形参/返回签名会与库侧 TypeDef 的 valuetype 属性冲突 → TypeLoadException。
                if (_coaAssemblies.TryGetValue(classType, out var coaAssembly))
                {
                    return IlType.Class(CoaClassRef(classType, coaAssembly), isValueType: classType.IsValueType);
                }

                // 6f-1 库类兜底：溯源表按 identity 索引，消费侧绑定可能经重建符号持有不同实例，
                // 依全名唯一性补一次匹配（与 6e-M23 泛型 owner 反解同系）。
                if (coaAssembly == null)
                {
                    foreach (var entry in _coaAssemblies)
                    {
                        if (entry.Key is NamedTypeSymbol named && named.FullName == classType.FullName)
                        {
                            coaAssembly = entry.Value;
                            break;
                        }
                    }

                    if (coaAssembly != null)
                    {
                        return IlType.Class(CoaClassRef(classType, coaAssembly), isValueType: classType.IsValueType);
                    }
                }

                if (classType.IsExternal)
                {
                    return IlType.Class(ResolveExternalTypeRef(classType), isValueType: classType.IsValueType);
                }

                // 6e-M19 M2-a：内建 Object/Type 单例不产生 TypeDef，映射框架 TypeRef
                if (classType.IsSystemObjectRoot)
                {
                    return IlType.Class(_framework.ObjectType);
                }

                if (classType == NamedTypeSymbol.SystemType)
                {
                    return IlType.Class(_framework.RequireType("System.Type"));
                }

                // coa 库接口分两类：
                // 1) BCL 同名接口（System.IDisposable / IEnumerable 等）：无 TypeDef，按全名直联 BCL TypeRef。
                //    （接口在 .coa 重建后 ContainingLibrary 已回填，正值系统库与消费方共享接口成员。）
                // 2) 用户自定义接口（如 System.UI.Rendering.IRenderBackend）：BCL 无同名类型，
                //    必须落到本库发射的 TypeDef（见下方 _classTypeDefs 查找），与 Co IlDriver 一致。
                if (classType.ContainingLibrary != null && classType.TypeKind == TypeKind.Interface &&
                    _framework.IsInterfaceInReferences(classType.FullName))
                {
                    return IlType.Class(_framework.RequireType(classType.FullName));
                }

                // coa 库类已在 BCL 引用中定义（MemoryStream 等）：无 TypeDef，按全名直联 BCL TypeRef。
                if (_classTypeDefs.TryGetValue(classType, out var typeDef))
                {
                    return IlType.Class(typeDef, isValueType: classType.IsValueType);
                }

                // 泛型实例化未入 TypeDef 表（ValueTuple`2 等合成值类型）：按泛型定义 + 实参构 GenericInst，
                // 不能用 FullName——InstantiatedTypeSymbol 的 FullName 是乱码（System.System.ValueTuple`2#@...）。
                if (classType is InstantiatedTypeSymbol instGen && instGen.GenericDefinition != null)
                {
                    var defRef = _framework.RequireType(FacadeBclFullName(instGen.GenericDefinition) + "`" + instGen.GenericDefinition.TypeParameters.Length);
                    return new IlType(IlTypeKind.GenericInst, defRef, isValueType: classType.IsValueType, genericArguments: instGen.TypeArguments.Select(ToIlType).ToArray());
                }

                return IlType.Class(_framework.RequireType(classType.FullName), isValueType: classType.IsValueType);
            }

            if (type.ElementType != null)
            {
                return IlType.SzArrayOf(ToIlType(type.ElementType));
            }

            // 函数类型（6e-M22 C4-b）：映射 System.Func`N / Action`N 泛型实例化
            if (type is FunctionTypeSymbol functionType)
            {
                return _delegateShapes.Resolve(functionType, ToIlType).Type;
            }

            throw new System.Exception($"Unexpected type {type}");
        }

        /// <summary>类型名编码进方法名后缀（`int[]` 的 `[]` 非法，转下划线）。</summary>
        private static string EncodeTypeNameForMethodName(TypeSymbol type)
        {
            return type.Name.Replace("[", "_").Replace("]", "_");
        }

        private readonly Dictionary<(string asm, string ns, string name), IlTypeRef> _coaTypeRefs = new Dictionary<(string asm, string ns, string name), IlTypeRef>();

        /// <summary>复制库侧顶层函数重载分组规则（同 (asm, ns, name) 计数 >1 即成组）。</summary>
        private void BuildCoaOverloadGroups()
        {
            if (_coaAssemblies.IsEmpty)
            {
                return;
            }

            var counts = new Dictionary<(string asm, string ns, string name), int>();
            foreach (var pair in _coaAssemblies)
            {
                if (pair.Key is FunctionSymbol fn && fn.ContainingClass == null && !fn.IsConstructor)
                {
                    var key = (pair.Value, fn.Namespace, fn.Name);
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
            }

            foreach (var group in counts)
            {
                if (group.Value > 1)
                {
                    _coaOverloadedGroups.Add(group.Key);
                }
            }
        }

        private IlAssemblyRef CoaAssemblyRef(string assemblyName)
        {
            if (!_coaAssemblyRefs.TryGetValue(assemblyName, out var reference))
            {
                reference = _metadata.DefineAssemblyRef(assemblyName, new Version(0, 0, 0, 0), Array.Empty<byte>(), null, flags: 0);
                _coaAssemblyRefs[assemblyName] = reference;
            }

            return reference;
        }

        /// <summary>库侧顶层函数容器 TypeRef（名字含尖括号，非法标识符故不与用户类型冲突）。</summary>
        private IlTypeRef CoaTopLevelTypeRef(string assemblyName)
        {
            return CoaTypeRef(assemblyName, "", "<CocoaTopLevel>");
        }

        private readonly Dictionary<(string Assembly, string FullName), IlTypeRef> _coaNestedTypeRefs = new Dictionary<(string, string), IlTypeRef>();

        private IlTypeRef CoaClassRef(NamedTypeSymbol classType, string assemblyName)
        {
            // B9：嵌套类型 → 外层 TypeRef 作为 ResolutionScope（TypeRef scope，tag=3）。
            if (classType.ContainingType != null)
            {
                var key = (assemblyName, classType.FullName);
                if (!_coaNestedTypeRefs.TryGetValue(key, out var nestedRef))
                {
                    var enclosing = CoaClassRef(classType.ContainingType, assemblyName);
                    nestedRef = _metadata.DefineNestedTypeRef(enclosing, classType.Name);
                    _coaNestedTypeRefs[key] = nestedRef;
                }

                return nestedRef;
            }

            // 与库侧 TypeDef 命名同构：Namespace/Name 原样拆分
            return CoaTypeRef(assemblyName, classType.Namespace, classType.Name);
        }

        private IlTypeRef CoaTypeRef(string assemblyName, string namespaceName, string name)
        {
            var key = (assemblyName, namespaceName, name);
            if (!_coaTypeRefs.TryGetValue(key, out var reference))
            {
                reference = _metadata.DefineTypeRef(CoaAssemblyRef(assemblyName), namespaceName, name);
                _coaTypeRefs[key] = reference;
            }

            return reference;
        }

        /// <summary>
        /// coa 函数的 MemberRef 合成：类方法挂宿主类 TypeRef（方法名 EmitName 原样）；顶层函数挂
        /// &lt;CocoaTopLevel&gt; TypeRef（EmitName 全名 + 重载后缀，规则与库侧发射一致）。
        /// </summary>
        private IlMethodRef CoaMethodRef(FunctionSymbol function, string assemblyName)
        {
            IlTypeRef declaringType;
            string methodName;
            if (function.ContainingClass != null)
            {
                declaringType = CoaClassRef(function.ContainingClass, assemblyName);
                methodName = function.IsConstructor
                    ? (function.IsStatic ? ".cctor" : ".ctor")
                    : function.EmitName;
            }
            else
            {
                declaringType = CoaTopLevelTypeRef(assemblyName);
                methodName = function.IsConstructor
                    ? (function.IsStatic ? ".cctor" : ".ctor")
                    : function.EmitName;
                if (_coaOverloadedGroups.Contains((assemblyName, function.Namespace, function.Name)))
                {
                    methodName += "$" + string.Join("$", function.Parameters.Select(p => EncodeTypeNameForMethodName(p.Type)));
                }
            }

            var returnType = ToIlType(function.ReturnType);
            var parameterTypes = function.Parameters.Select(p => ToIlType(p.Type)).ToArray();
            // 静态位与本地方法发射一致（316 行）：顶层函数（ContainingClass==null）恒 static；类成员按 IsStatic。
            var isStaticMethod = function.ContainingClass == null || function.IsStatic;
            return _metadata.DefineMethodRef(declaringType, methodName, returnType, parameterTypes, isStatic: isStaticMethod);
        }

        private IlTypeRef ResolveExternalTypeRef(NamedTypeSymbol classType)
        {
            return _framework.RequireType(classType.FullName);
        }

        // ------------------------------------------------------------------
        // 语句
        // ------------------------------------------------------------------

    }
}
