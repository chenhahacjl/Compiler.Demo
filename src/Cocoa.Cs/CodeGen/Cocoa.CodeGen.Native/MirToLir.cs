using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;

using Cocoa.CodeAnalysis;

using Cocoa.CodeGen.ObjectFormat.PE;
 using Cocoa.Targeting;
using Cocoa.CodeGen.Native.Lir;

namespace Cocoa.CodeGen.Native
{
    /// <summary>
    /// MIR → LIR（<c>MirToLir</c>）：输入 = MIR（<see cref="BoundProgram.Functions"/> 规范树，
    /// 即 Lowerer「Hir→Mir」输出 —— goto/CFG 形态、无 for/while/if 等结构节点；消费契约见 CanonicalIr）。 
    /// 输出 = LIR（3 地址码，<see cref="LirProgram"/>）。逐方法对照 NativeCodeEmitter 的发射语义；
    /// 字节宽仅按类型区分；仅当 double 作 8 字节运行时的寄存器参数时按平台调整 ordinal（x86 拆 low/high 两寄存器）。
    /// 帧布局/对齐/TEB 检查收敛到 LirToAssembler。
    /// 表达式求值顺序与现有实现完全一致（二元右操作数后求值、调用参数右→左求值、混合副作用保持）。
    /// LIR 为 native 私有独立类型族（Lir*）；MIR 与 LIR 之间一步完成（无独立 MIR 数据结构落盘）。
    /// </summary>
    internal sealed partial class MirToLir
    {
        private readonly BoundProgram _program;
        private readonly bool _isX64;
        private readonly TargetOS _os;
        private readonly LirVirtualRegisterAllocator _allocator = new();
        private readonly LirProgram _irProgram;

        private readonly Dictionary<FunctionSymbol, LirFunction> _functionMap = new();

        /// <summary>S3（native-s1）：库形态按函数容错跳过的函数集（native 不支持的函数体，如 decimal 打印）。</summary>
        private readonly HashSet<FunctionSymbol> _skippedNativeFunctions = new();

        /// <summary>4.2 试点：方法体构建状态协作对象（当前函数/变量槽/标签/this/闭包寄存器）。</summary>
        private readonly LirFunctionBuilder _builder = new();

        /// <summary>6e-M22 C4-c：env-first 形态的提升 lambda 集合（参数区前置 8 字节环境槽）。</summary>
        private readonly Dictionary<FunctionSymbol, LirFunction> _staticThunks = new();
        private readonly HashSet<FunctionSymbol> _environmentFirstFunctions = new();

        /// <summary>M4：存活类集合（new 可达 → 类 + 基类链），vtable 发射与可达成员入队的依据。</summary>
        private readonly HashSet<NamedTypeSymbol> _liveClasses = new();

        /// <summary>M4：已登记的虚方法根（Object 固定三虚根预种子）。</summary>
        private readonly HashSet<FunctionSymbol> _virtualRoots = new();

        /// <summary>M4：根方法 → vtable 槽索引（可达性收敛后分配）。</summary>
        private Dictionary<FunctionSymbol, int> _virtualSlots = new();
        /// <summary>追加槽游标：库形态下「类型未在本模块实例化」的虚根按需分配（见 EmitLoadVirtualFunctionPointer）。</summary>
        private int _nextVirtualSlot;

        /// <summary>M4：类实例布局缓存（字段偏移 + 实例尺寸）。</summary>
        private readonly Dictionary<NamedTypeSymbol, (Dictionary<FieldSymbol, int> Offsets, int InstanceSize)> _layoutCache = new();

        /// <summary>M4：已发射的伪 vtable（System.Type 对象）key 集合。</summary>
        private readonly HashSet<string> _pseudoVTableKeys = new();

        private readonly HashSet<string> _topLevelOverloadKeys = new(StringComparer.Ordinal);

        private static readonly FunctionSymbol[] ObjectBuiltinVirtualRoots =
        {
            SystemObjectMembers.ToString,
            SystemObjectMembers.GetHashCode,
            SystemObjectMembers.Equals,
        };

        /// <summary>S1/S2（native-s1）：模块是否走共享类型表（String/Array vtable 经 Cocoa_Rt_type_get 取，
        /// 跨模块身份唯一）。exe 用「首登记本模块记录」策略（保持 false）；用户库（embedRuntime=false）置 true。</summary>
        private readonly bool _sharedTypeTable;

        private MirToLir(BoundProgram program, TargetPlatform platform, bool sharedTypeTable = false)
        {
            _program = program;
            _isX64 = platform.Arch == Architecture.X64;
            _os = platform.OS;
            _sharedTypeTable = sharedTypeTable;
            // 库形态（native-s1：EmitNativeLibrary）无入口 → EntryFunctionName 置空，
            // MirToLir/LirToAssembler 均以「无匹配函数名」处理（全部函数用普通 label、无 BuildArgs）。
            _irProgram = new LirProgram(program.MainFunction?.Name ?? "");
        }

        public static LirProgram Generate(BoundProgram program, TargetPlatform platform)
        {
            var result = GenerateWithSnapshot(program, platform);
            return result.Program;
        }

        /// <summary>发射 + 捕获「发射后实际符号集」快照（M2，纯暴露不加逻辑：发射路径与 <see cref="Generate"/> 完全一致）。</summary>
        public static NativeEmitResult GenerateWithSnapshot(BoundProgram program, TargetPlatform platform)
        {
            var generator = new MirToLir(program, platform);
            generator.ComputeTopLevelOverloads();
            generator.EmitProgram();
            generator.EmitVTableData();
            return new NativeEmitResult(generator._irProgram, generator.CaptureSnapshot());
        }

        /// <summary>
        /// S1（native-s1）：库形态发射——无入口，根 = program.Functions 全部函数（每库一 DLL 的「全公共函数根」），
        /// vtable 数据/存活类按全根可达性聚合。与 <see cref="GenerateWithSnapshot"/> 共享同一发射路径。
        /// </summary>
        public static NativeEmitResult GenerateLibrary(BoundProgram program, TargetPlatform platform, bool sharedTypeTable = false)
        {
            if (program.MainFunction != null)
            {
                throw new System.InvalidOperationException("GenerateLibrary 要求无入口（mainFunction=null）的库程序。");
            }

            var generator = new MirToLir(program, platform, sharedTypeTable);
            generator.ComputeTopLevelOverloads();
            generator.EmitLibraryProgram();
            generator.EmitVTableData();
            return new NativeEmitResult(
                generator._irProgram,
                generator.CaptureSnapshot(),
                generator._skippedNativeFunctions.ToImmutableArray());
        }

        /// <summary>M2：从内部发射状态捕获只读符号快照（存活类 + 实际发射函数），纯暴露不加逻辑。</summary>
        internal EmittedSymbolSnapshot CaptureSnapshot()
        {
            var classes = _liveClasses.OrderBy(c => c.FullName, System.StringComparer.Ordinal).ToImmutableArray();
            return new EmittedSymbolSnapshot(classes, _functionMap.ToImmutableDictionary());
        }

        /// <summary>程序内同名顶层函数（同命名空间）超过一个 → 该名进入重载组，native 名字 mangle。</summary>
        private void ComputeTopLevelOverloads()
        {
            var groups = new Dictionary<string, List<FunctionSymbol>>();
            foreach (var function in _program.Functions.Keys)
            {
                if (function.ContainingClass != null)
                {
                    continue;
                }

                var key = (function.Namespace.Length == 0 ? "" : function.Namespace + ".") + function.Name;
                if (!groups.TryGetValue(key, out var list))
                {
                    groups[key] = list = new List<FunctionSymbol>();
                }

                list.Add(function);
            }

            foreach (var pair in groups)
            {
                if (pair.Value.Count > 1)
                {
                    _topLevelOverloadKeys.Add(pair.Key);
                }
            }
        }

        /// <summary>顶层重载感知的 Lir 函数名（入口裸名特判由调用方保留）。</summary>
        private string FunctionIrName(FunctionSymbol function)
        {
            if (function.ContainingClass == null)
            {
                var key = (function.Namespace.Length == 0 ? "" : function.Namespace + ".") + function.Name;
                if (_topLevelOverloadKeys.Contains(key))
                {
                    return NativeObjectModel.FunctionIrName(function, topLevelOverloaded: true);
                }
            }

            return NativeObjectModel.FunctionIrName(function);
        }

        /// <summary>
        /// M4：为全部存活具体类发射 vtable 数据项（即 System.Type 对象）。
        /// 槽 0..2 固定 Object 面（override 经 FindImplementation 覆写），GetType=3，
        /// 用户虚根按槽位续接；类未继承的根槽以 ObjectGetType 填充（合法已发射函数名）。
        /// </summary>
        private void EmitVTableData()
        {
            foreach (var classType in _liveClasses.OrderBy(c => c.FullName, System.StringComparer.Ordinal))
            {
                // 数组按实际最大槽号定长（无用户虚根时仅 Object 固定四槽，不留 null 尾部）
                var maxSlot = NativeObjectModel.SlotGetType;
                foreach (var used in _virtualSlots.Values)
                {
                    if (used > maxSlot)
                    {
                        maxSlot = used;
                    }
                }

                var slots = new string[maxSlot + 1];

                slots[NativeObjectModel.SlotToString] = ResolveObjectSlot(classType, SystemObjectMembers.ToString, "ObjectToString");
                slots[NativeObjectModel.SlotGetHashCode] = ResolveObjectSlot(classType, SystemObjectMembers.GetHashCode, "ObjectGetHashCode");
                slots[NativeObjectModel.SlotEquals] = ResolveObjectSlot(classType, SystemObjectMembers.Equals, "ObjectEquals");
                slots[NativeObjectModel.SlotGetType] = "ObjectGetType";

                var isAbstractOrIface = classType.IsAbstract || classType.TypeKind == TypeKind.Interface;
                foreach (var kvp in _virtualSlots.Where(k => !NativeObjectModel.IsObjectBuiltinRoot(k.Key)).OrderBy(k => k.Value))
                {
                    // 类未继承该根 → 填充占位；继承 → 沿链最近实现。
                    // 抽象类/接口不会被实例化分派，vtable 只用于 `is`/`as` 类型标识：
                    // 其未实现（或实现本身为抽象声明、无函数体）的槽填占位，避免生成失败。
                    var inherited = InheritsRoot(classType, kvp.Key);
                    if (!inherited)
                    {
                        slots[kvp.Value] = "ObjectGetType";
                    }
                    else if (isAbstractOrIface)
                    {
                        var implementation = NativeObjectModel.FindImplementation(classType, kvp.Key);
                        slots[kvp.Value] = implementation != null && !implementation.IsAbstract && _functionMap.ContainsKey(implementation)
                            ? FunctionIrName(implementation)
                            : "ObjectGetType";
                    }
                    else
                    {
                        slots[kvp.Value] = ResolveRequiredImplementation(classType, kvp.Key);
                    }
                }

                var key = NativeObjectModel.VTableKey(classType);
                if (!_irProgram.Data.ContainsKey(key))
                {
                    // 全部 vtable 一律自引用头（[0]=自身地址）：使 Type 值（vtable 指针）与对象
                    // 共用同一访问公式 [[x]+8] 取类型名——ObjectToString/Name/FullName 三路一致。
                    // （typeId 字段无消费方，M4 不分配；后续 is/typeid 需求再扩展头部。）
                    _irProgram.AddData(LirDataItem.VTable(key, -1, _irProgram.InternString(classType.FullName), slots));
                }
            }
        }

        /// <summary>类继承链是否包含虚根的声明类（接口根：类实现的接口含声明接口）。</summary>
        private static bool InheritsRoot(NamedTypeSymbol classType, FunctionSymbol root)
        {
            var declaringClass = root.ContainingClass;
            if (declaringClass == null)
            {
                return false;
            }

            // 接口方法根：类实现该接口 → 视为继承
            if (declaringClass.TypeKind == TypeKind.Interface)
            {
                return classType.GetAllInterfaces().Contains(declaringClass);
            }

            var seen = new HashSet<NamedTypeSymbol>();
            for (var current = classType; current != null && !current.IsSystemObjectRoot && seen.Add(current); current = current.BaseType)
            {
                if (current == declaringClass)
                {
                    return true;
                }
            }

            return false;
        }

        private string ResolveObjectSlot(NamedTypeSymbol classType, FunctionSymbol root, string runtimeFallback)
        {
            var implementation = NativeObjectModel.FindImplementation(classType, root);
            return implementation != null
                ? FunctionIrName(implementation)
                : runtimeFallback;
        }

        private string ResolveRequiredImplementation(NamedTypeSymbol classType, FunctionSymbol root)
        {
            var implementation = NativeObjectModel.FindImplementation(classType, root)
                ?? throw new Exception($"vtable slot for '{root.Name}' has no implementation in concrete class '{classType.FullName}'");

            if (!_functionMap.ContainsKey(implementation))
            {
                throw new Exception($"vtable implementation '{implementation.Name}' of '{classType.FullName}' was not emitted (unreachable)");
            }

            return FunctionIrName(implementation);
        }

        private void EmitProgram()
        {
            // 对齐 .NET 对象模型：String/Array 是完整对象，基础 vtable 恒注册（运行时引用）
            EnsurePseudoVTable(NativeObjectModel.SystemStringVTableName);
            EnsurePseudoVTable("System.Array");

            // 可达性过滤（6e-M17）：仅发射从入口可达的函数；M4 起存活类把构造函数与
            // 虚槽实现并入可达集（vtable 分派目标无法静态枚举，须随类存活整体发射）
            var reachable = ComputeReachableFunctions(new[] { _program.MainFunction! });
            // 6e-M26：program.Functions（ImmutableDictionary，引用哈希进程随机）枚举不稳定 →
            // 按确定性键排序，保证 native 产物函数顺序可复现。
            var functionsToEmit = _program.Functions
                .Where(kv => reachable.Contains(kv.Key))
                .OrderBy(kv => SymbolSorting.FunctionSortKey(kv.Key), StringComparer.Ordinal)
                .ToArray();

            foreach (var (function, body) in functionsToEmit)
            {
                // 入口函数保持裸名（LirToAssembler 以 Name==EntryFunctionName 标记入口标签；
                // 入口可为命名空间/类静态方法，mangle 名会破坏匹配）
                var irName = _program.MainFunction != null && function == _program.MainFunction
                    ? function.Name
                    : FunctionIrName(function);

                // 6e-M22 C4-c：提升 lambda 统一 env-first 形态（前置 8 字节环境槽）——
                // 函数值对象调用约定恒为 (env, args...)；lambda 体不读该槽
                var parameters = CreateParameters(function);
                if (function.IsStatic && function.IsLambda)
                {
                    parameters.Insert(0, new LirParameter("__env", 0));
                    for (var p = 0; p < parameters.Count; p++)
                    {
                        parameters[p] = new LirParameter(parameters[p].Name, p);
                    }

                    _environmentFirstFunctions.Add(function);
                }

                var irFunction = new LirFunction(irName, parameters);
                irFunction.ReturnSize = ReturnSize(function.ReturnType);
                _functionMap.Add(function, irFunction);
                _irProgram.Functions.Add(irFunction);
            }

            foreach (var (function, body) in functionsToEmit)
            {
                EmitFunction(_functionMap[function], function, body);
            }
        }

        /// <summary>
        /// S1 库形态入口（每 coa 一 DLL）：根 = program.Functions 全部函数；存活类/虚槽/vtable 数据
        /// 按全根绑定图聚合（复用 <see cref="ComputeReachableFunctions(IEnumerable{FunctionSymbol})"/>）。
        /// </summary>
        private void EmitLibraryProgram()
        {
            EnsurePseudoVTable(NativeObjectModel.SystemStringVTableName);
            EnsurePseudoVTable("System.Array");

            var reachable = ComputeReachableFunctions(_program.Functions.Keys);

            var functionsToEmit = _program.Functions
                .Where(kv => reachable.Contains(kv.Key))
                .OrderBy(kv => SymbolSorting.FunctionSortKey(kv.Key), StringComparer.Ordinal)
                .ToArray();

            foreach (var (function, body) in functionsToEmit)
            {
                var parameters = CreateParameters(function);
                if (function.IsStatic && function.IsLambda)
                {
                    parameters.Insert(0, new LirParameter("__env", 0));
                    for (var p = 0; p < parameters.Count; p++)
                    {
                        parameters[p] = new LirParameter(parameters[p].Name, p);
                    }

                    _environmentFirstFunctions.Add(function);
                }

                var irFunction = new LirFunction(FunctionIrName(function), parameters);
                irFunction.ReturnSize = ReturnSize(function.ReturnType);
                _functionMap.Add(function, irFunction);
                _irProgram.Functions.Add(irFunction);
            }

            foreach (var (function, body) in functionsToEmit)
            {
                // S3（native-s1）：库形态按函数容错——native 后端不支持个别函数体（如 decimal 打印）时
                // 该函数不发射且不导出（库形态可跳过；exe 形态保持既有抛错诊断）。跳过函数须无内部调用者。
                var irFunction = _functionMap[function];
                try
                {
                    EmitFunction(irFunction, function, body);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (System.Environment.GetEnvironmentVariable("COCOA_NATIVE_DEBUG") != null)
                    {
                        System.Console.Error.WriteLine($"[native-lib-skip] {(function.ContainingClass?.FullName ?? "")}.{function.Name}: {ex}");
                    }

                    if (_functionMap.Remove(function))
                    {
                        _irProgram.Functions.Remove(irFunction);
                        _skippedNativeFunctions.Add(function);
                    }
                }
            }
        }

        // ------------------------------------------------------------------
        // 可达性与存活类（M4）
        // ------------------------------------------------------------------

        /// <summary>
        /// 从根集合沿绑定调用图收集可达函数；BoundObjectCreationExpression 把类标记为存活，
        /// 存活类连带基类链、全部实例构造与虚槽实现（新根登记时对既有存活类补扫）。
        /// </summary>
        private HashSet<FunctionSymbol> ComputeReachableFunctions(IEnumerable<FunctionSymbol> roots)
        {
            foreach (var root in ObjectBuiltinVirtualRoots)
            {
                _virtualRoots.Add(root);
            }

            var reachable = new HashSet<FunctionSymbol>();
            var pendingFunctions = new Stack<FunctionSymbol>();
            var pendingClasses = new Stack<NamedTypeSymbol>();
            foreach (var root in roots)
            {
                pendingFunctions.Push(root);
            }

            // 6e-M22 委托真实类型化 M5：具名 delegate 类全部存活（委托对象 vtable 由 MirToLir 构造时引用）
            foreach (var classType in _program.Classes)
            {
                if (classType.TypeKind == TypeKind.Delegate && !_liveClasses.Contains(classType))
                {
                    pendingClasses.Push(classType);
                }
            }

            while (pendingFunctions.Count > 0 || pendingClasses.Count > 0)
            {
                if (pendingClasses.Count > 0)
                {
                    ProcessLiveClass(pendingClasses.Pop(), pendingFunctions, pendingClasses);
                    continue;
                }

                var function = pendingFunctions.Pop();
                if (!reachable.Add(function))
                {
                    continue;
                }

                if (_program.Functions.TryGetValue(function, out var body))
                {
                    foreach (var called in CollectCalledFunctions(body))
                    {
                        if (!reachable.Contains(called))
                        {
                            pendingFunctions.Push(called);
                        }
                    }

                    foreach (var created in CollectCreatedClasses(body))
                    {
                        if (!_liveClasses.Contains(created))
                        {
                            pendingClasses.Push(created);
                        }
                    }
                }
            }

            _virtualSlots = NativeObjectModel.AssignVirtualSlots(_liveClasses);
            _nextVirtualSlot = _virtualSlots.Count == 0 ? 0 : _virtualSlots.Values.Max() + 1;
            return reachable;
        }

        private void ProcessLiveClass(NamedTypeSymbol classType, Stack<FunctionSymbol> pendingFunctions, Stack<NamedTypeSymbol> pendingClasses)
        {
            if (!_liveClasses.Add(classType))
            {
                return;
            }

            // 基类链全部存活
            var seenBases = new HashSet<NamedTypeSymbol>();
            for (var baseType = classType.BaseType; baseType != null && !baseType.IsSystemObjectRoot && seenBases.Add(baseType); baseType = baseType.BaseType)
            {
                if (!_liveClasses.Contains(baseType))
                {
                    pendingClasses.Push(baseType);
                }
            }

            // 实例构造函数（new 绑定的 ctor 由发射端查找；保守入队全部实例构造）
            foreach (var method in classType.Methods)
            {
                if (method.IsConstructor && !method.IsStatic)
                {
                    pendingFunctions.Push(method);
                }
            }

            // 本类链上新登记的虚根：对全部存活类补扫实现（override 所在派生类可能先于声明类处理）
            foreach (var method in EnumerateDeclaredVirtualMethods(classType))
            {
                var root = NativeObjectModel.VirtualRoot(method);
                if (_virtualRoots.Add(root))
                {
                    EnqueueImplementations(root, pendingFunctions);
                }
            }

            // B3 接口方法虚根：类实现接口 → 接口方法登记为虚根，实现方法经 FindImplementation 签名匹配入队
            foreach (var ifaceMethod in EnumerateInterfaceMethods(classType))
            {
                if (_virtualRoots.Add(ifaceMethod))
                {
                    EnqueueImplementations(ifaceMethod, pendingFunctions);
                }
            }

            // 已知全部虚根在本类的生效实现
            foreach (var root in _virtualRoots)
            {
                EnqueueImplementation(classType, root, pendingFunctions);
            }
        }

        /// <summary>类实现的全部接口的非构造/非静态方法（B3：接口方法虚根的候选根）。</summary>
        private static IEnumerable<FunctionSymbol> EnumerateInterfaceMethods(NamedTypeSymbol classType)
        {
            foreach (var iface in classType.GetAllInterfaces())
            {
                foreach (var method in iface.Methods)
                {
                    if (method.IsConstructor || method.IsStatic)
                    {
                        continue;
                    }

                    yield return method;
                }
            }
        }

        private void EnqueueImplementations(FunctionSymbol root, Stack<FunctionSymbol> pendingFunctions)
        {
            foreach (var liveClass in _liveClasses)
            {
                EnqueueImplementation(liveClass, root, pendingFunctions);
            }
        }

        private void EnqueueImplementation(NamedTypeSymbol classType, FunctionSymbol root, Stack<FunctionSymbol> pendingFunctions)
        {
            if (classType.IsAbstract || classType.IsInterface)
            {
                return;
            }

            var implementation = NativeObjectModel.FindImplementation(classType, root);
            if (implementation != null)
            {
                pendingFunctions.Push(implementation);
            }
        }

        private static IEnumerable<NamedTypeSymbol> CollectCreatedClasses(BoundNode node)
        {
            if (node.Kind == BoundNodeKind.ObjectCreationExpression && ((BoundObjectCreationExpression)node).Type is NamedTypeSymbol created)
            {
                yield return created;
            }

            // 6e-M22 委托真实类型化 M5：具名 delegate 转换目标（方法组→委托）标记载活（委托对象 vtable）
            if (node.Kind == BoundNodeKind.ConversionExpression &&
                ((BoundConversionExpression)node).Type is NamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateTarget)
            {
                yield return delegateTarget;
            }

            // 6e-M19 M5-b：is/as 目标类标记存活（vtable 链比对依赖目标及祖先已发射）；抽象/接口无 vtable 不入
            if (node.Kind == BoundNodeKind.IsExpression && ((BoundIsExpression)node).TargetType is NamedTypeSymbol isTarget &&
                !isTarget.IsAbstract && !isTarget.IsInterface)
            {
                yield return isTarget;
            }

            if (node.Kind == BoundNodeKind.AsExpression && ((BoundAsExpression)node).TargetType is NamedTypeSymbol asTarget &&
                !asTarget.IsAbstract && !asTarget.IsInterface)
            {
                yield return asTarget;
            }

            foreach (var child in Compilation.BoundChildren(node))
            {
                foreach (var nested in CollectCreatedClasses(child))
                {
                    yield return nested;
                }
            }
        }

        private IEnumerable<FunctionSymbol> EnumerateDeclaredVirtualMethods(NamedTypeSymbol classType)
        {
            var seenTypes = new HashSet<NamedTypeSymbol>();
            for (var current = classType; current != null && !current.IsSystemObjectRoot && seenTypes.Add(current); current = current.BaseType)
            {
                foreach (var method in current.Methods)
                {
                    if (!method.IsConstructor && !method.IsStatic && (method.IsVirtual || method.IsOverride))
                    {
                        yield return method;
                    }
                }
            }
        }

        private static IEnumerable<FunctionSymbol> CollectCalledFunctions(BoundNode node)
        {
            switch (node)
            {
                case BoundCallExpression call:
                    yield return call.Function;
                    break;
                case BoundBinaryExpression binary:
                    // 用户定义二元运算符（op_Addition 等）：Op.IsUserDefined 时目标方法须随发射集存活
                    if (binary.Op.IsUserDefined && binary.Op.UserDefinedMethod != null)
                    {
                        yield return binary.Op.UserDefinedMethod;
                    }

                    break;
                case BoundUnaryExpression unary:
                    // 用户定义一元运算符（op_UnaryNegation 等）
                    if (unary.Op.IsUserDefined && unary.Op.UserDefinedMethod != null)
                    {
                        yield return unary.Op.UserDefinedMethod;
                    }

                    break;
                case BoundMemberCallExpression memberCall:
                    if (memberCall.Method != null)
                    {
                        yield return memberCall.Method;
                    }
                    break;
                case BoundFunctionValueExpression functionValue:
                    // 6e-M22 C4-c：函数值目标（lambda/方法组）必须随发射集存活
                    yield return functionValue.Function;
                    break;
            }

            foreach (var child in Compilation.BoundChildren(node))
            {
                foreach (var called in CollectCalledFunctions(child))
                {
                    yield return called;
                }
            }
        }

        private static List<LirParameter> CreateParameters(FunctionSymbol function)
        {
            var parameters = new List<LirParameter>();
            foreach (var parameter in function.Parameters)
            {
                parameters.Add(new LirParameter(parameter.Name, parameter.Ordinal));
            }

            return parameters;
        }

        private static int ReturnSize(TypeSymbol type)
        {
            if (type == TypeSymbol.Void)
            {
                return 0;
            }

            return Is8ByteType(type) ? 8 : 4;
        }

        private static bool Is8ByteType(TypeSymbol type) => type == TypeSymbol.String || type == TypeSymbol.Object ||
            type == TypeSymbol.Double || type == TypeSymbol.Int64 || type == TypeSymbol.UInt64 ||
            type == TypeSymbol.NativeInt32 || type == TypeSymbol.NativeUInt32 ||
            type.ElementType != null || (type is NamedTypeSymbol { IsValueType: false }) ||
            (type is NamedTypeSymbol { TypeKind: TypeKind.Struct } && !type.IsPrimitiveValueType) || type is FunctionTypeSymbol;

        /// <summary>类型符号 → LirType（Phase 2 LirType 落位）：宽度与运算语义由类型驱动。</summary>
        private static LirType TypeOf(TypeSymbol type)
        {
            if (type == TypeSymbol.Double)
            {
                return LirType.F64;
            }

            if (type == TypeSymbol.Float)
            {
                return LirType.F32;
            }

            if (type == TypeSymbol.Int64 || type == TypeSymbol.UInt64)
            {
                return LirType.I64;
            }

            // nint/nuint（原生整型，平台自适应）：走指针宽 Addr——x64=8 字节、x86=单 dword 槽，
            // 隐含导入/导出句柄边界按平台位宽自动装卸（杜绝 64 位截断 / 32 位压栈错位）。
            if (type == TypeSymbol.NativeInt32 || type == TypeSymbol.NativeUInt32)
            {
                return LirType.Addr;
            }

            // 引用/数组/字符串/函数值/任意 → 指针（逻辑宽 8 字节）
            if (type == TypeSymbol.String || type == TypeSymbol.Object ||
                type.ElementType != null || (type is NamedTypeSymbol { IsValueType: false }) ||
                (type is NamedTypeSymbol { TypeKind: TypeKind.Struct } && !type.IsPrimitiveValueType) || type is FunctionTypeSymbol)
            {
                return LirType.Addr;
            }

            return LirType.I32;
        }
        /// <summary>M4：实例方法/实例构造含隐藏 this 首参（静态成员与顶层函数无）。</summary>
        private static bool HasThisParameter(FunctionSymbol function)
            => function.ContainingClass != null && !function.IsStatic;

        /// <summary>this 参数在参数区占用的字节数（两架构均 8 字节槽；x86 双 dword）。</summary>
        private int ThisParamBytes(FunctionSymbol function) => HasThisParameter(function) || _environmentFirstFunctions.Contains(function) ? 8 : 0;

        /// <summary>byref 形参的参数区槽宽 = 指针宽（6e-M23 R7）；其余按值类型宽度。</summary>
        private int ParamSlotSize(ParameterSymbol parameter) => parameter.IsByRef ? (_isX64 ? 8 : 4) : ReturnSize(parameter.Type);

        /// <summary>x86 用户函数实参/形参的字节偏移：double 占 8 字节，byref 占指针宽，其余 4 字节（x64 统一每参 8 字节槽）。实例方法前置 8 字节 this 槽。</summary>
        private int ParamByteOffset(FunctionSymbol function, int index, int count)
        {
            var offset = ThisParamBytes(function);
            if (_isX64)
            {
                return offset + 8 * index;
            }

            for (var i = 0; i < index && i < count; i++)
            {
                offset += ParamSlotSize(function.Parameters[i]);
            }

            return offset;
        }

        private int ParamsTotalBytes(FunctionSymbol function, int count)
        {
            var total = ThisParamBytes(function);
            if (_isX64)
            {
                return total + 8 * count;
            }

            for (var i = 0; i < count; i++)
            {
                total += ParamSlotSize(function.Parameters[i]);
            }

            return total;
        }

        // ------------------------------------------------------------------
        // 函数
        // ------------------------------------------------------------------

        private void EmitFunction(LirFunction irFunction, FunctionSymbol function, BoundBlockStatement body)
        {
            // 4.2 试点：方法体构建状态收进 LirFunctionBuilder（当前函数/变量槽/标签/this/闭包）
            _builder.Reset(irFunction);

            irFunction.EndLabelId = AllocLabel();
            Add(irFunction.Instructions, new LirInstruction(LirOpCode.StackCheck));

            // 6e-M22 C5：闭包环境接线
            _builder.ClosureClass = function.EnvironmentClass;

            if (_builder.ClosureClass != null && function.IsLambda)
            {
                // lambda：隐藏 __env 首参（LirParameter 已在创建时前置）即环境对象
                _builder.ClosureRegister = AllocateRegister(LirType.Addr);
                Add(irFunction.Instructions, new LirInstruction(LirOpCode.InitParam, _builder.ClosureRegister, LirOperand.Constant(0)));
            }

            if (HasThisParameter(function))
            {
                // M4：隐藏 this = 参数区偏移 0（BoundThisExpression/BaseExpression 映射该寄存器）
                _builder.ThisRegister = AllocateRegister(LirType.Addr);
                Add(irFunction.Instructions, new LirInstruction(LirOpCode.InitParam, _builder.ThisRegister, LirOperand.Constant(0)));
            }

            foreach (var parameter in function.Parameters)
            {
                // 6e-M23 R7：byref 形参寄存器持指针（槽宽 = 指针宽），点类型尺寸仅用于解引用读写
                var register = AllocateRegister(parameter, parameter.IsByRef ? LirType.Addr : TypeOf(parameter.Type));
                if (function.Name == _irProgram.EntryFunctionName)
                {
                    // 入口函数参数（main(args: string[])）由运行时从命令行构造，无需 ABI 传参。
                    Add(irFunction.Instructions, new LirInstruction(LirOpCode.Call, register, LirOperand.Runtime("BuildArgs")));
                }
                else
                {
                    Add(irFunction.Instructions, new LirInstruction(LirOpCode.InitParam, register, LirOperand.Constant(ParamByteOffset(function, parameter.Ordinal, function.Parameters.Length))));
                }

                if (parameter.IsOut)
                {
                    // 明确赋值防御兜底（设计 §5.3）：out 形参入口写穿透默认值，杜绝未赋值读到帧垃圾
                    var valueSize = ReturnSize(parameter.Type);
                    var zero = AllocateRegister(TypeOf(parameter.Type));
                    Add(irFunction.Instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
                    Add(irFunction.Instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(register), LirOperand.Reg(zero), 0, valueSize));
                }
            }

            // 宿主函数：入口处创建环境对象（清零 + 捕获参数播种）
            if (_builder.ClosureClass != null && !function.IsLambda)
            {
                var (envOffsets, envSize) = NativeObjectModel.BuildLayout(_builder.ClosureClass);
                var pointerSize = _isX64 ? 8 : 4;

                var sizeRegister = EmitConst(envSize + pointerSize);
                var envObject = AllocateRegister(LirType.Addr);
                Add(irFunction.Instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(sizeRegister)));
                Add(irFunction.Instructions, new LirInstruction(LirOpCode.Call, envObject, LirOperand.Runtime("Alloc"), LirOperand.Constant(0)));

                // [0] typeId 占位 0
                var zero = AllocateRegister(4);
                Add(irFunction.Instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
                Add(irFunction.Instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(envObject), LirOperand.Reg(zero), 0, 4));

                // 字段清零
                foreach (var field in NativeObjectModel.CollectInstanceFields(_builder.ClosureClass))
                {
                    var fieldSize = NativeObjectModel.FieldSize(field.Type);
                    var zeroField = AllocateRegister(fieldSize == 8 ? 8 : 4);
                    Add(irFunction.Instructions, new LirInstruction(LirOpCode.Const, zeroField, LirOperand.Constant(0)));
                    Add(irFunction.Instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(envObject), LirOperand.Reg(zeroField), envOffsets[field], fieldSize));
                }

                // 捕获参数播种：入参值写入环境字段
                if (function.CapturedVariables != null)
                {
                    foreach (var captured in function.CapturedVariables)
                    {
                        if (captured is ParameterSymbol parameter)
                        {
                            var field = _builder.ClosureClass.GetField(captured.Name)!;
                            var value = GetVariable(parameter);
                            Add(irFunction.Instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(envObject), LirOperand.Reg(value), envOffsets[field], NativeObjectModel.FieldSize(captured.Type)));
                        }
                    }
                }

                _builder.ClosureRegister = envObject;
            }

            EmitStatement(body);

            Add(irFunction.Instructions, new LirInstruction(LirOpCode.Ret, LirOperand.Label(irFunction.EndLabelId)));
        }

        private LirVirtualRegister AllocateRegister(VariableSymbol? symbol, int size)
        {
            var register = _allocator.Allocate(size == 8 ? LirType.I64 : LirType.I32);
            _builder.CurrentFunction.Register(register);
            if (symbol != null)
            {
                _builder.Variables.Add(symbol, register);
            }

            return register;
        }

        private LirVirtualRegister AllocateRegister(int size)
        {
            var register = _allocator.Allocate(size == 8 ? LirType.I64 : LirType.I32);
            _builder.CurrentFunction.Register(register);
            return register;
        }

        private LirVirtualRegister AllocateRegister(LirType type)
        {
            var register = _allocator.Allocate(type);
            _builder.CurrentFunction.Register(register);
            return register;
        }

        private LirVirtualRegister AllocateRegister(VariableSymbol? symbol, LirType type)
        {
            var register = _allocator.Allocate(type);
            _builder.CurrentFunction.Register(register);
            if (symbol != null)
            {
                _builder.Variables.Add(symbol, register);
            }

            return register;
        }

        private void Add(List<LirInstruction> instructions, LirInstruction instruction)
        {
            instructions.Add(instruction);
        }

        // ------------------------------------------------------------------
        // 语句
        // ------------------------------------------------------------------

    }
}
