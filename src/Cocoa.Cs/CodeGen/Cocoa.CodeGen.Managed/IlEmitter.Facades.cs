using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.IlMetadata;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;

using Cocoa.CodeAnalysis;


namespace Cocoa.CodeGen.Managed
{
    /// <summary>
    /// IL 路径发射器：绑定树 → 自研 IL 组件（IlAssembler/MetadataBuilder/ManagedPEWriter）。
    /// 发射语义与原 Mono.Cecil 实现一致（表达式/语句 → IL 指令序列）。
    /// </summary>
    internal sealed partial class IlEmitter
    {
        private void EmitCallExpression(IlAssembler il, BoundCallExpression node)
        {
            if (node.Function.BuiltinKind != null)
            {
                EmitBuiltinCall(il, node.Function, node.Arguments);
                return;
            }

            // facade 类成员：优先重定向到 BCL（解析失败回退下方 coaAssemblies 的 Cocoa 体）
            if (TryEmitFacadeBclCall(il, node))
            {
                return;
            }

            // 动态链接（阶段 A3）：coa 顶层函数 → <CocoaTopLevel>.MemberRef 外部调用
            if (_coaAssemblies.TryGetValue(node.Function, out var coaAssembly))
            {
                foreach (var argument in node.Arguments)
                {
                    EmitExpression(il, argument);
                }

                il.Emit(IlOpCodeTable.Get("Call"), CoaMethodRef(node.Function, coaAssembly));
                return;
            }

            var isStructInstance = node.Function.ContainingClass is { IsValueType: true } && !node.Function.IsStatic
                && node.Arguments.Length > 0 && node.Function.Parameters.Length > 0;
            foreach (var argument in node.Arguments)
            {
                if (isStructInstance && argument == node.Arguments[0])
                {
                    // struct 实例方法：this 按托管指针传参（ldarga/ldloca 或临时局部取址）
                    var receiverLocal = AllocateTemporaryLocal(argument, argument.Type);
                    EmitExpression(il, argument);
                    il.Emit(IlOpCodeTable.Get("Stloc"), (ushort)receiverLocal);
                    il.Emit(IlOpCodeTable.Get("Ldloca"), (ushort)receiverLocal);
                }
                else
                {
                    EmitExpression(il, argument);
                }
            }

            // System.String 实例方法兜底（IndexOf/LastIndexOf 等，this: string 首参模式）：重建后
            // ContainingClass 可能丢失 facade 标记导致上方 TryEmitFacadeBclCall 未命中；string 无 TypeDef/方法体，
            // 调用点直链 BCL 同名方法。
            if (!_methods.ContainsKey(node.Function)
                && node.Function.Parameters.Length > 0
                && node.Function.Parameters[0].Type == TypeSymbol.String)
            {
                var isStrInstance = node.Function.Parameters[0].IsThisParameter;
                var strArgs = isStrInstance ? node.Arguments.Skip(1) : node.Arguments;
                var strParams = strArgs.Select(a => ToIlType(a.Type).FullName).ToArray();
                var strRef = _framework.FindMethod("System.String", node.Function.Name, strParams);
                if (strRef != null)
                {
                    foreach (var argument in node.Arguments)
                    {
                        EmitExpression(il, argument);
                    }

                    il.Emit(IlOpCodeTable.Get("Callvirt"), strRef);
                    return;
                }
            }

            var methodDefinition = _methods[node.Function];
            il.Emit(IlOpCodeTable.Get("Call"), methodDefinition);
        }

        /// <summary>
        /// facade 类成员在 IL 端重定向到 BCL：按 ContainingClass.FullName + 方法名 + 实参类型
        /// 调 _framework.FindMethod → callvirt/call 到 BCL；解析失败返回 false（调用方回退到
        /// coaAssemblies 的 Cocoa 体）。泛型 facade 的重定向（直构 MemberRef）见后续实现。
        /// 规则见 docs-dev/对象模型设计.md §5.4。
        /// </summary>
private bool IsFacadeRedirect(NamedTypeSymbol classType)
        {
            if (classType.IsFacadeClass) return true;
            if (classType is InstantiatedTypeSymbol inst && inst.GenericDefinition?.IsFacadeClass == true) return true;
            // 合成值类型（System.ValueTuple`2 等 FacadeTargets 成员，.coa 重建丢失 facade 标记）：按名识别
            if (classType is InstantiatedTypeSymbol ivt && ivt.GenericDefinition != null && IsFacadeTargetName(ivt.GenericDefinition.FullName)) return true;
            if (IsFacadeTargetName(classType.FullName)) return true;
            return false;
        }

        /// <summary>6e-M32：nint/nuint 载体类（`[Facade("System.IntPtr")]` / `System.UIntPtr`）——
        /// 真体方法须发射（调用点不走 BCL 重定向，见 TryEmitFacadeBclCall）。</summary>
        private static bool IsNativeIntCarrier(NamedTypeSymbol classType)
            => classType.FacadeBclTargetName is "System.IntPtr" or "System.UIntPtr";

        private static bool IsFacadeTargetName(string fullName)
            => fullName.StartsWith("System.ValueTuple", StringComparison.Ordinal);

        /// <summary>
        /// BCL 方法带回值但 Cocoa facade 声明为 void 时（如 Directory.CreateDirectory 返回 DirectoryInfo），
        /// IL 直连后须弹栈保持平衡，否则 InvalidProgramException。
        /// </summary>
        private bool FacadeBclReturnsValueWhileVoid(NamedTypeSymbol classType, FunctionSymbol method)
        {
            if (method.ReturnType != TypeSymbol.Void) return false;
            var full = FacadeBclFullName(classType);
            return full == "System.IO.Directory" && method.Name == "CreateDirectory";
        }

        /// <summary>facade 类型运行期映射到的 BCL 全名：优先用 6e-M32 `[Facade("X")]` 显式目标（FacadeBclTargetName，
        /// 如 System.NativeInt32 → System.IntPtr）；否则 FacadeThisType（struct facade 由此提供 BCL 值类型名；
        /// class facade 的 FacadeThisType 即 BCL 目标，与自身 FullName 一致，故回退到 FullName 等价）。</summary>
        private string FacadeBclFullName(NamedTypeSymbol classType)
            => classType.FacadeBclTargetName != null
                ? classType.FacadeBclTargetName
                : classType.FacadeThisType is NamedTypeSymbol nts && !nts.IsPrimitiveValueType && nts != TypeSymbol.String
                    ? nts.FullName
                    : classType.FullName;

        private static bool IsValueTypeSymbol(TypeSymbol type)
            => type.IsValueType;

        /// <summary>
        /// facade BCL 调用时计算实参的 IL 类型序列（用于 FindMethod 形参签名 / 泛型直构 MemberRef）。
        /// arguments 不含实例方法的 this 接收者（其位于 node.Expression）；对应形参下标整体右移 1。
        /// byref 形参（out/ref）追加 &（IlType.ByRefOf），与方法真实签名一致。
        /// </summary>
        private IlType[] GetFacadeArgumentIlTypes(FunctionSymbol method, bool isInstance, IEnumerable<BoundExpression> arguments)
        {
            var args = arguments.ToList();
            // 形参表是否以 this 开头（降级 facade 插入 this 参数；保留真实例的同类 facade 如 FileStream 则无）。
            // 实参序列总是与“去 this 后的形参”对齐：CallExpression 调用方已 Skip(1)，MemberCall 的 receiver 在 node.Expression。
            var argOffset = method.Parameters.Length > 0 && method.Parameters[0].IsThisParameter ? 1 : 0;
            var types = new IlType[args.Count];
            for (var i = 0; i < args.Count; i++)
            {
                var p = method.Parameters[i + argOffset];
                var t = ToIlType(args[i].Type);
                if (p.IsByRef)
                {
                    t = IlType.ByRefOf(t);
                }
                types[i] = t;
            }
            return types;
        }

        /// <summary>
        /// 发射 facade 实例调用的接收者：
        /// 引用类型直接入栈 + Callvirt；值类型存入临时局部后取地址（ldloca）+ Call（非虚，this 按托管指针传参）。
        /// </summary>
        private void EmitFacadeInstanceReceiver(IlAssembler il, BoundExpression receiver)
        {
            if (IsValueTypeSymbol(receiver.Type))
            {
                var local = AllocateTemporaryLocal(receiver);
                EmitExpression(il, receiver);
                il.Emit(IlOpCodeTable.Get("Stloc"), (ushort)local);
                il.Emit(IlOpCodeTable.Get("Ldloca"), (ushort)local);
            }
            else
            {
                EmitExpression(il, receiver);
            }
        }

        private bool TryEmitFacadeBclCall(IlAssembler il, BoundCallExpression node)
        {
            var fn = node.Function;
            var cc = fn.ContainingClass;
            if (cc == null || !IsFacadeRedirect(cc)) return false;

            // 6e-M32：nint/nuint 接收者的 facade 实例调用走真体（不重定向 BCL）——
            // IntPtr/UIntPtr 方法面与 SDK 声明面不完全对齐（如仅 Equals(object)、无 Equals(IntPtr)），
            // 且 native-int& receiver 对 valuetype IntPtr 的 call 存在验证风险；真体三后端一致。
            if (fn.Parameters.Length > 0 && fn.Parameters[0].IsThisParameter &&
                node.Arguments.Length > 0 &&
                (node.Arguments[0].Type == TypeSymbol.NativeInt32 || node.Arguments[0].Type == TypeSymbol.NativeUInt32))
            {
                return false;
            }

            // facade 实例方法已降级为静态（首参 = this）；真正静态方法无 this 首参。
            // this 标记经 .coa 序列化保留（IsThisParameter ⇔ IsReadOnly）。
            var isInstance = fn.Parameters.Length > 0 && fn.Parameters[0].IsThisParameter;
            var methodArgs = (isInstance ? node.Arguments.Skip(1) : node.Arguments).ToList();

            IlMethodRef? methodRef;
            // BCL `params` 重载适配：facade 形参可能写成单值（如 String.Split(char)），
            // 而 BCL 只有 `Split(char[])`（C# params 展开）。精确解析失败时，把 char/string 实参
            // 提升为 1 元素数组再匹配；命中则记录哪些实参需要按数组发射。
            bool[]? wrappedParams = null;
            if (cc is InstantiatedTypeSymbol inst)
            {
                // 泛型 facade：直构 MemberRef（绕过 MetadataReader 对 GENERICINST 的解析缺口）
                methodRef = ResolveFacadeGenericMethodRef(inst, fn, methodArgs, isInstance);
            }
            else
            {
                var argTypes = GetFacadeArgumentIlTypes(fn, isInstance, methodArgs);
                methodRef = _framework.FindMethod(FacadeBclFullName(cc), fn.Name, argTypes.Select(t => t.FullName).ToArray());
                if (methodRef == null && argTypes.Length > 0)
                {
                    for (var i = 0; i < argTypes.Length; i++)
                    {
                        var arg = methodArgs[i];
                        if (arg.Type != TypeSymbol.Char && arg.Type != TypeSymbol.String)
                        {
                            continue;
                        }

                        var candidate = (IlType[])argTypes.Clone();
                        candidate[i] = IlType.SzArrayOf(candidate[i]);
                        var paramsRef = _framework.FindMethod(FacadeBclFullName(cc), fn.Name, candidate.Select(t => t.FullName).ToArray());
                        if (paramsRef != null)
                        {
                            methodRef = paramsRef;
                            wrappedParams = new bool[argTypes.Length];
                            wrappedParams[i] = true;
                            break;
                        }
                    }
                }
            }

            if (methodRef == null)
            {
                // 6e-M31：facade 成员种类错配由绑定期诊断拦截（ReportFacadeMemberKindMismatch），
                // 这里不再静默退化到 BCL 字段访问——property↔field 声明错配是编译错误。
                return false;
            }

            if (isInstance) EmitFacadeInstanceReceiver(il, node.Arguments[0]);

            for (var i = 0; i < methodArgs.Count; i++)
            {
                if (wrappedParams != null && wrappedParams[i])
                {
                    EmitSingleElementArray(il, methodArgs[i]);
                }
                else
                {
                    EmitExpression(il, methodArgs[i]);
                }
            }
            var callOp = !isInstance || IsValueTypeSymbol(node.Arguments[0].Type) ? "Call" : "Callvirt";
            il.Emit(IlOpCodeTable.Get(callOp), methodRef);
            // 6e：BCL 方法带回值但 Cocoa facade 声明为 void 时（Directory.CreateDirectory → DirectoryInfo），
            // 直连后须弹栈保持平衡（Branch 1 已覆盖 MemberCall 形态；此处覆盖静态 CallExpression 形态）。
            if (FacadeBclReturnsValueWhileVoid(cc, fn))
            {
                il.Emit(IlOpCodeTable.Get("Pop"));
            }
            return true;
        }

        /// <summary>
        /// 把单值实参包成 1 元素数组（BCL `params` 重载适配，如 String.Split(char) → Split(char[])）。
        /// char/string 之外的实参不会走到这里（调用点只对这两种提升）。
        /// </summary>
        private void EmitSingleElementArray(IlAssembler il, BoundExpression argument)
        {
            var elementType = argument.Type;
            il.Emit(IlOpCodeTable.Get("Ldc_I4_1"));
            if (elementType == TypeSymbol.Char)
            {
                il.Emit(IlOpCodeTable.Get("Newarr"), _framework.RequireType("System.Char"));
            }
            else
            {
                il.Emit(IlOpCodeTable.Get("Newarr"), OperandForTypeToken(ToIlType(elementType)));
            }

            il.Emit(IlOpCodeTable.Get("Dup"));
            il.Emit(IlOpCodeTable.Get("Ldc_I4_0"));
            EmitExpression(il, argument);
            EmitElementStore(il, elementType);
        }

        private IlMethodRef? ResolveFacadeGenericMethodRef(InstantiatedTypeSymbol inst, FunctionSymbol fn, IEnumerable<BoundExpression> methodArgs, bool isInstance)
        {
            var def = inst.GenericDefinition!;
            var openName = def.FullName + "`" + def.TypeParameters.Length;
            var genericDef = _framework.RequireType(openName);
            var declaringSpec = _metadata.DefineTypeSpec(IlType.GenericInstance(genericDef, inst.TypeArguments.Select(ToIlType).ToArray()));
            var returnIlType = ToFacadeIlType(fn.ReturnType, inst);
            var args = methodArgs.ToList();
            var argOffset = isInstance ? 1 : 0;
            var paramIlTypes = args.Select((a, i) =>
            {
                var p = fn.Parameters[i + argOffset];
                var t = ToFacadeIlType(a.Type, inst);
                if (p.IsByRef) t = IlType.ByRefOf(t);
                return t;
            }).ToArray();
            return _metadata.DefineMethodRef(declaringSpec, fn.Name, returnIlType, paramIlTypes, isStatic: !isInstance);
        }

        private IlMethodRef? ResolveFacadeCtor(NamedTypeSymbol classType, ImmutableArray<BoundExpression> arguments)
        {
            var paramTypes = arguments.Select(a => ToIlType(a.Type)).ToArray();
            if (classType is InstantiatedTypeSymbol inst)
            {
                var def = inst.GenericDefinition!;
                var openName = FacadeBclFullName(def) + "`" + def.TypeParameters.Length;
                var genericDef = _framework.RequireType(openName);
                var declaringSpec = _metadata.DefineTypeSpec(IlType.GenericInstance(genericDef, inst.TypeArguments.Select(ToIlType).ToArray()));
                return _metadata.DefineMethodRef(declaringSpec, ".ctor", IlType.Void, paramTypes, isStatic: false);
            }

            var parameterNames = arguments.Select(a => ToIlType(a.Type).FullName).ToArray();
            return _framework.FindMethod(FacadeBclFullName(classType), ".ctor", parameterNames);
        }

        private IlType ToFacadeIlType(TypeSymbol type, InstantiatedTypeSymbol inst)
        {
            if (type is TypeParameterSymbol tp)
            {
                var def = inst.GenericDefinition!;
                for (var i = 0; i < def.TypeParameters.Length; i++)
                {
                    if (def.TypeParameters[i] == tp) return ToIlType(inst.TypeArguments[i]);
                }

                return ToIlType(type);
            }

            if (type.ElementType != null)
            {
                return IlType.SzArrayOf(ToFacadeIlType(type.ElementType, inst));
            }

            return ToIlType(type);
        }


    }
}
