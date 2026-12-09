using Cocoa.CodeAnalysis.Symbols;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Cocoa.CodeAnalysis.Serialization.CoaFormat
{
    /// <summary>写侧符号注册表：去重 + 发射顺序（id 仅用于排序，不写入文件）。（源 <c>CoaSerializer.Registry</c> 提升；
    /// <c>Emitters</c> 改挂 <see cref="CoaFormatWriter"/> 实例方法。）</summary>
    internal sealed class CoaRegistry
    {
        private readonly Dictionary<object, int> _ids = new(ReferenceEqualityComparer.Instance);
        private readonly List<FunctionSymbol> _functions = new();
        private readonly List<(VariableSymbol Symbol, FunctionSymbol? Owner)> _variables = new();
        private readonly Dictionary<FunctionSymbol, string> _fnKeys = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<object, string> _varKeys = new(ReferenceEqualityComparer.Instance);

        /// <summary>当前模块名（`.coa` 库名）：FnKey 库维度前缀的回退归属（符号未带 ContainingLibrary 时）。</summary>
        private readonly string _moduleName;

        public CoaRegistry(string moduleName)
        {
            _moduleName = moduleName;
        }

        /// <summary>调试：当前序列化函数名（WriteBodyEntry 设置，供 Unserializable 错误定位）。</summary>
        public string? CurrentFunctionName { get; set; }

        public List<Action<CoaFormatWriter>> Emitters { get; } = new();

        /// <summary>6f-2：该函数是否已注册（具 fn 记录）——体序列化前校验，避免无符号孤儿体。</summary>
        public bool IsFunctionRegistered(FunctionSymbol fn) => _ids.ContainsKey(fn);

        public string FnKey(FunctionSymbol fn)
        {
            // 6e-G7：开放体携带后，部分符号（如 coa 注入链上的实例化副本）不经 RegisterFunction——
            // 缺键时回退动态计算（公式与 Seal 一致），读写两侧对称即自洽
            return _fnKeys.TryGetValue(fn, out var key) ? key : ComputeFnKey(fn);
        }

        public string VarKey(VariableSymbol v) => _varKeys[v];

        public void RegisterType(TypeSymbol type)
        {
            if (_ids.ContainsKey(type))
            {
                return;
            }

            // 引用库类型不入本库符号表：消费方经 external 库解析（否则两库各带一份声明，
            // 同引用时出现「Ambiguous owner-class method」）。仅本库源码类型（ContainingLibrary 空）落条目。
            // 注意：`CoaSerializer.Read(text)` 无模块名时读侧回填空串——空串视为「归属未知/本库」，
            // 否则 read→write round-trip 会丢枚举等类型。
            if (type is NamedTypeSymbol referencedType &&
                !string.IsNullOrEmpty(referencedType.ContainingLibrary) &&
                !string.Equals(referencedType.ContainingLibrary, _moduleName, StringComparison.Ordinal))
            {
                return;
            }

            // 6e-G7 S1：开放类型参数自描述（gcls 内 tpar 声明 + !属主.名引用），无独立条目。
            if (type is TypeParameterSymbol)
            {
                return;
            }

            // 6e-G7 S1：实例化类型 → 注册泛型定义与全部实参（依赖先行）；本体无独立条目（引用处 mangle 自描述）
            if (type is InstantiatedTypeSymbol instantiated)
            {
                _ids[type] = _ids.Count;
                RegisterType(instantiated.GenericDefinition);
                foreach (var argument in instantiated.TypeArguments)
                {
                    RegisterType(argument);
                }

                return;
            }

            _ids[type] = _ids.Count;

            if (type is NamedTypeSymbol { TypeKind: not TypeKind.Enum } classType && type.SpecialType == SpecialType.None)
            {
                RegisterClassCore(classType);
            }
            else if (type is NamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                Emitters.Add(w => w.EmitEnumSymbol(enumType));
            }
            // 其余（内建/数组）自描述，无需独立条目
        }

        private void RegisterClassCore(NamedTypeSymbol classType)
        {
            // 6e-M19 M2-c：内建单例（System.Object/System.Type）不发 cls——读侧会造出新类破坏单例同一性；
            // 改以 systype 按全名映射回单例（成员面由 Ensure 内建注入，不序列化）。
            if (SystemObjectMembers.IsBuiltinSystemClass(classType))
            {
                Emitters.Add(w => w.EmitBuiltinSystemClass(classType));
                return;
            }

            // 6e-G7 S1：泛型定义走 gcls 专属节点；gcls 必须先于其静态方法 fn 落盘
            // （fn 的 ret/par 引用 !开放参数，读侧需先经 gcls 注册限定键）；连带注册非开放类型依赖
            if (classType.IsGenericDefinition)
            {
                foreach (var iface in classType.Interfaces)
                {
                    RegisterType(iface);
                }

                Emitters.Add(w => w.EmitGenericClassSymbol(classType));

                foreach (var typeParameter in classType.TypeParameters)
                {
                    foreach (var constraint in typeParameter.ConstraintTypes)
                    {
                        RegisterType(constraint);
                    }
                }

                foreach (var field in classType.Fields)
                {
                    RegisterType(field.Type);
                }

                foreach (var method in classType.Methods.Where(m => m.IsStatic))
                {
                    RegisterFunction(method);
                }

                return;
            }

            foreach (var iface in classType.Interfaces)
            {
                RegisterType(iface);
            }

            Emitters.Add(w => w.EmitClassSymbol(classType));
        }

        public void RegisterFunction(FunctionSymbol fn, bool force = false)
        {
            if (_ids.ContainsKey(fn))
            {
                return;
            }

            // 实例化泛型类型（`KeyValuePair`2#!K$!V` 等）的成员不属于定义类契约：
            // 定义类自身的开放 fn 已随库携带，消费方按实参单态化重建成员与体。
            // 若把实例化副本也写成 fn，读侧 mangle owner 只按「mangle 头」回落到定义类
            // （ResolveOwnerClassFromHead），会把签名含他人类型参数（K/V）的成员挂到定义上，
            // 后续实例化复制出 `get_Key(): K` → IlEmitter `Unexpected type K`。
            if (fn.ContainingClass is InstantiatedTypeSymbol)
            {
                return;
            }

            // 6e 跨库里程碑：非本库符号不入本库 fn 条目——跨库 callee 由依赖库（external）提供符号，
            // 本库只引用其键；避免重复声明致符号身份分裂（Binder 按引用相等合并函数体）。
            // 接口成员等 fn.ContainingLibrary 可能未回填，按所属类兜底判定；
            // 空串（读侧无模块名回填）同样视为本库。
            var ownerLibrary = fn.ContainingLibrary ?? fn.ContainingClass?.ContainingLibrary;
            if (!string.IsNullOrEmpty(ownerLibrary) &&
                !string.Equals(ownerLibrary, _moduleName, StringComparison.Ordinal))
            {
                return;
            }

            // 类方法：容器类全静态（syscall/extern 及带体静态方法，6e-M18）作为独立 fn 序列化；实例方法/构造由类壳过滤。
            // 例外：Object 内建方法（M2-c）按 BuiltinKind，读侧经单例复用重建，须随引用序列化。
            // 6e-G7 S1/S2：泛型定义的实例方法/构造也随库携带（消费方单态化素材）；其余实例方法仍由类壳过滤
            // 6e-Step D-b：普通实例类（base=Object 无属性）实例方法/构造器随库携带——事件类触发/订阅体依赖
            // 6e-Step D-c：delegate 类的 Invoke（签名载体，供消费方 DelegateSignature/事件类型解析）
            var containingClass = fn.ContainingClass;
            var isDelegateInvoke = containingClass != null &&
                                   containingClass.TypeKind == TypeKind.Delegate &&
                                   string.Equals(fn.Name, "Invoke", StringComparison.Ordinal);
            if (!force &&
                !isDelegateInvoke &&
                containingClass != null && !fn.IsStatic &&
                !SystemObjectMembers.IsBuiltinSystemClass(containingClass) &&
                !containingClass.IsGenericDefinition &&
                !IsPlainInstanceCoaClass(containingClass) &&
                !(containingClass.IsAbstract && AssemblyReferenceManager.IsCoaSerializableClass(containingClass)))
            {
                return;
            }

            _ids[fn] = _ids.Count;
            _functions.Add(fn);

            RegisterType(fn.ReturnType);
            foreach (var p in fn.Parameters)
            {
                RegisterType(p.Type);
            }

            Emitters.Add(w => w.EmitFunctionSymbol(fn));

            foreach (var p in fn.Parameters)
            {
                _ids[p] = _ids.Count;
                _variables.Add((p, fn));
            }
        }

        public void RegisterVariable(VariableSymbol v, FunctionSymbol? owner = null)
        {
            if (_ids.ContainsKey(v))
            {
                return;
            }

            RegisterType(v.Type);

            _ids[v] = _ids.Count;
            _variables.Add((v, owner));
            Emitters.Add(w => w.EmitVariableSymbol(v));
        }

        /// <summary>收集完成后统一命名：函数键与变量键（全局 global:名字；局部（参数）函数键/名字；冲突加 #2/#3）。</summary>
        /// <summary>FnKey 计算（6e-G7 抽取）：owner/ns 前缀 + 名 + [参数类型]；仅有 out/ref 的重载键不同。
        /// 公式归口 <see cref="CoaFunctionNaming.FnKey"/>（native-s1 共享契约，逐字节一致）。</summary>
        private string ComputeFnKey(FunctionSymbol fn) => CoaFunctionNaming.FnKey(fn, _moduleName);

        // 6e-Step D-b：普通实例类（base=Object 无属性）实例方法/构造随库携带——事件类触发/订阅体依赖。
        // 收紧：需真实实例语义（实例字段/非构造实例方法/事件），杜绝纯静态容器类的隐式默认构造器泄漏进库。
        // 6e-M33：base 放宽为「同库普通实例类」（Handle 族 FileHandle extends Handle 继承链），递归判定终止于 Object。
        private static bool IsPlainInstanceCoaClass(NamedTypeSymbol classType)
        {
            if (classType == null || classType.TypeKind == TypeKind.Interface)
            {
                return false;
            }

            if (classType.BaseType != null && !classType.BaseType.IsSystemObjectRoot &&
                !IsPlainInstanceCoaClass(classType.BaseType) &&
                !AssemblyReferenceManager.IsCoaSerializableClass(classType.BaseType))
            {
                return false;
            }

            return classType.Fields.Any(f => !f.IsStatic) ||
                   classType.Events.Length > 0 ||
                   classType.Methods.Any(m => !m.IsStatic && !m.IsConstructor);
        }

        public void Seal()
        {
            foreach (var fn in _functions)
            {
                _fnKeys[fn] = ComputeFnKey(fn);
            }

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (symbol, owner) in _variables)
            {
                var baseKey = owner == null
                    ? "global:" + symbol.Name
                    : _fnKeys[owner] + "/" + symbol.Name;
                var key = baseKey;
                var suffix = 2;
                while (!used.Add(key))
                {
                    key = baseKey + "#" + suffix;
                    suffix++;
                }

                _varKeys[symbol] = key;
            }
        }
    }
}
