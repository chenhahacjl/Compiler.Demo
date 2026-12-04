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
using Cocoa.Targeting;


using Cocoa.CodeGen.Native.Lir;

namespace Cocoa.CodeGen.Native
{
    /// <summary>
    /// 绑定树（Lowerer 输出）→ IR。逐方法对齐 NativeCodeEmitter 的发射语义；
    /// 字节宽仅按类型区分；仅当 double 作 8 字节运行时的寄存器参数时按平台调整 ordinal（x86 拆 low/high 两寄存器）。
    /// 帧布局/对齐/TEB 检查收敛到 LirToAssembler。
    /// 表达式求值顺序与现有实现完全一致（二元右操作数后求值、调用参数右→左求值、混合副作用保持）。
    /// </summary>
    internal sealed partial class MirToLir
    {
        private LirVirtualRegister EmitConditionalExpression(BoundConditionalExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var result = AllocateRegister(TypeOf(node.Type));
            var elseLabel = AllocLabel();
            var endLabel = AllocLabel();

            var condition = EmitExpression(node.Condition);
            Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(condition), LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(elseLabel)));

            var whenTrue = EmitExpression(node.WhenTrue);
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(whenTrue)));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(endLabel)));

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(elseLabel)));
            var whenFalse = EmitExpression(node.WhenFalse);
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(whenFalse)));
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(endLabel)));

            return result;
        }

        /// <summary>6e-M19 M5-b：is 动态判定——[obj] vtable 与目标祖先链 vtable 指针逐一比对（仅严格基类接收者到达）。</summary>
        private LirVirtualRegister EmitIsExpression(BoundIsExpression node)
        {
            var result = AllocateRegister(4);
            var obj = EmitExpression(node.Expression);
            EmitTypeChainCompare(obj, node.TargetType, out var found, out var notFound, out var done);

            var instructions = _builder.CurrentFunction.Instructions;
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(found)));
            var one = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, one, LirOperand.Constant(1)));
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(one)));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(done)));
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(notFound)));
            var zero = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(zero)));
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(done)));

            return result;
        }

        /// <summary>6e-M19 M5-b：as 动态转换——同一链比对，命中返回原引用、失败得 null（空值）。</summary>
        private LirVirtualRegister EmitAsExpression(BoundAsExpression node)
        {
            var result = AllocateRegister(LirType.Addr);
            var obj = EmitExpression(node.Expression);
            EmitTypeChainCompare(obj, node.TargetType, out var found, out var notFound, out var done);

            var instructions = _builder.CurrentFunction.Instructions;
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(found)));
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(obj)));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(done)));
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(notFound)));
            var nullReg = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Const, nullReg, LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(nullReg)));
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(done)));

            return result;
        }

        /// <summary>声明模式（`expr is T var`）：类型链比对命中 → 绑定模式变量（值类型拆箱，引用直通）并得 true；否则 false。</summary>
        private LirVirtualRegister EmitDeclarationPattern(BoundDeclarationPattern node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var value = EmitExpression(node.Expression);
            var targetType = node.TargetType;
            var patternVar = GetVariable(node.Variable);
            var result = AllocateRegister(4);

            // EmitTypeChainCompare 尾部是 Jmp notFound——下列 const 必须置于各自分支内（EmitIsExpression 同构），
            // 否则将成为不可达死代码、found 分支 Mov 用未初始化寄存器。
            EmitTypeChainCompare(value, targetType, out var found, out var notFound, out var done);

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(found)));
            if (IsBoxableValueType(targetType))
            {
                var unboxed = EmitUnboxValue(value, targetType);
                Add(instructions, new LirInstruction(LirOpCode.Mov, patternVar, LirOperand.Reg(unboxed)));
            }
            else
            {
                Add(instructions, new LirInstruction(LirOpCode.Mov, patternVar, LirOperand.Reg(value)));
            }

            var one = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, one, LirOperand.Constant(1)));
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(one)));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(done)));

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(notFound)));
            var zero = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(zero)));

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(done)));

            return result;
        }

        /// <summary>
        /// S2（native-s1）共享类型表 vtable 装载：用户库（sharedTypeTable）取 String/Array 的唯一身份记录 →
        /// 经 <c>Cocoa_Rt_type_get</c>（导入）；否则本地 vtable 数据项（exe 内联/登记策略，历史行为不变）。
        /// </summary>
        private void EmitSharedVt(LirVirtualRegister dst, string fullName)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            if (_sharedTypeTable)
            {
                var keyText = _irProgram.InternString(fullName);
                var key = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.LeaData, key, LirOperand.Data(keyText)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(key)));
                Add(instructions, new LirInstruction(LirOpCode.Call, dst, LirOperand.Runtime("TypeGet"), LirOperand.Constant(0)));
            }
            else
            {
                Add(instructions, new LirInstruction(LirOpCode.LeaData, dst, LirOperand.Data(NativeObjectModel.PseudoVTableKey(fullName))));
            }
        }

        /// <summary>发射 obj（可空）对目标类的类型链比较：null 短路未命中；命中/未命中，汇合三标签交调用方回填结果。</summary>
        private void EmitTypeChainCompare(LirVirtualRegister obj, TypeSymbol targetType, out int found, out int notFound, out int done)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var ps = _isX64 ? 8 : 4;
            found = AllocLabel();
            notFound = AllocLabel();
            done = AllocLabel();

            Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(obj), LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(notFound)));

            var curVt = AllocateRegister(_isX64 ? LirType.Addr : LirType.I32);
            Add(instructions, new LirInstruction(LirOpCode.Load, curVt, LirOperand.Reg(obj), LirOperand.None, 0, ps));

            var candidate = AllocateRegister(_isX64 ? LirType.Addr : LirType.I32);
            if (IsBoxableValueType(targetType))
            {
                // object 多态：值类型 is/as → 比对 box 伪 vtable（唯一 key）。
                EnsurePseudoVTable(BoxVTableName(targetType));
                EmitSharedVt(candidate, BoxVTableName(targetType));
                Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(curVt), LirOperand.Reg(candidate)));
                Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(found)));
            }
            else if (targetType == TypeSymbol.String)
            {
                // 方案 B：string 是完整对象（vtable 头 = $vt:System.String）。
                EnsurePseudoVTable(NativeObjectModel.SystemStringVTableName);
                EmitSharedVt(candidate, NativeObjectModel.SystemStringVTableName);
                Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(curVt), LirOperand.Reg(candidate)));
                Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(found)));
            }
            else if (targetType.ElementType != null)
            {
                // 方案 B：数组是完整对象（vtable 头统一 $vt:System.Array，GetType 返回 System.Array）。
                EnsurePseudoVTable("System.Array");
                EmitSharedVt(candidate, "System.Array");
                Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(curVt), LirOperand.Reg(candidate)));
                Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(found)));
            }
            else
            {
                foreach (var key in EnumerateDescendantVTableKeys((NamedTypeSymbol)targetType))
                {
                    Add(instructions, new LirInstruction(LirOpCode.LeaData, candidate, LirOperand.Data(key)));
                    Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(curVt), LirOperand.Reg(candidate)));
                    Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(found)));
                }
            }

            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(notFound)));
        }

        /// <summary>
        /// 6e-M19 M5-b：x is/as T 的运行时命中范围 = 存活类中 T 的自身与全部后代（vtable 一一比对）；
        /// 接口目标补实现它的存活类（IsBaseOf 只沿基类链，不含接口实现）。
        /// </summary>
        private IEnumerable<string> EnumerateDescendantVTableKeys(NamedTypeSymbol targetClass)
        {
            return _liveClasses
                .Where(c => c == targetClass || targetClass.IsBaseOf(c) ||
                            (targetClass.IsInterface && c.GetAllInterfaces().Contains(targetClass)))
                .OrderBy(c => c.FullName, System.StringComparer.Ordinal)
                .Select(NativeObjectModel.VTableKey);
        }

        private LirVirtualRegister EmitRuntimeBinary(BoundBinaryExpression node, string runtimeName, int resultSize, bool invert = false)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var left = EmitExpression(node.Left);
            var right = EmitExpression(node.Right);

            LirVirtualRegister result;
            if (runtimeName == "ObjectEquals")
            {
                // M4：ObjectEquals 为栈 ABI（与 vtable 槽共享实现）。
                // 8 字节 Addr 指针原样传入（movzx 会截断 64 位地址）；仅窄于 8 字节的值零扩展。
                var leftArg = _builder.CurrentFunction.RegisterSize(left) < 8 ? WidenTo8(left) : left;
                var rightArg = _builder.CurrentFunction.RegisterSize(right) < 8 ? WidenTo8(right) : right;
                result = EmitStackRuntimeCall(runtimeName, resultSize, leftArg, rightArg);
            }
            else
            {
                result = AllocateRegister(resultSize);
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(left)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(1), LirOperand.Reg(right)));
                Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime(runtimeName), LirOperand.Constant(0)));
            }

            if (invert)
            {
                Add(instructions, new LirInstruction(LirOpCode.Xor, result, LirOperand.Reg(result), LirOperand.Constant(1)));
            }

            return result;
        }

        /// <summary>
        /// M4：栈 ABI 运行时调用。ObjectToString/ObjectGetHashCode/ObjectGetType/ObjectEquals 四个运行时
        /// 函数同时作为 vtable 固定槽默认实现（槽内容可能是用户 override，callreg 无法区分 ABI），
        /// 故统一采用与用户函数一致的 ReserveArgs/StoreArg 栈传参约定；参数一律 8 字节槽。
        /// </summary>
        private LirVirtualRegister EmitStackRuntimeCall(string name, int resultSize, params LirVirtualRegister[] args)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var totalBytes = 8 * args.Length;

            Add(instructions, new LirInstruction(LirOpCode.ReserveArgs, LirOperand.Constant(totalBytes)));
            for (var i = args.Length - 1; i >= 0; i--)
            {
                Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(8 * i), LirOperand.Reg(args[i])));
            }

            var result = AllocateRegister(resultSize);
            Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime(name), LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.FreeArgs, LirOperand.Constant(totalBytes)));
            return result;
        }

        // ------------------------------------------------------------------
        // 函数调用
        // ------------------------------------------------------------------

        private LirVirtualRegister _voidResult = null!;

        private LirVirtualRegister EmitCallExpression(BoundCallExpression node)
        {
            if (node.Function.BuiltinKind != null)
            {
                return EmitBuiltinCall(node.Function, node.Arguments);
            }

            if (node.Function.IsExtern)
            {
                return EmitExternCall(node);
            }

            return EmitUserCall(node);
        }

        /// <summary>
        /// 用户定义运算符（`function operator +`）的 native 发射：包装为等价
        /// <see cref="BoundCallExpression"/> 复用 <see cref="EmitUserCall"/>（静态方法恒无接收者）。
        /// </summary>
        private LirVirtualRegister EmitUserDefinedOperator(
            Cocoa.CodeAnalysis.Syntax.SyntaxNode syntax,
            FunctionSymbol method,
            params BoundExpression[] arguments)
        {
            return EmitUserCall(new BoundCallExpression(syntax, method, ImmutableArray.Create(arguments)));
        }

        private LirVirtualRegister EmitExternCall(BoundCallExpression node)
        {
            return EmitExternCall(node.Function, node.Arguments);
        }

        private LirVirtualRegister EmitExternCall(FunctionSymbol function, ImmutableArray<BoundExpression> arguments)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var count = arguments.Length;

        // 函数调用：先求值并编组全部实参（可能触发运行时调用），再统一 SetArg，
        // 避免中途的运行时调用覆盖已就位的 extern 参数寄存器/栈槽（6e-M25 阶段 4）。
            var values = new LirVirtualRegister[count];
            var stringSlot = 0;
            for (var i = 0; i < count; i++)
            {
                var value = EmitExpression(arguments[i]);
                var parameterType = function.Parameters[i].Type;

                if (parameterType == TypeSymbol.String)
                {
                    value = EmitExternStringArg(value, stringSlot);
                    stringSlot = stringSlot + 1;
                    if (stringSlot > 3)
                    {
                        stringSlot = 0;
                    }
                }
                else if (IsBlittableExternArray(parameterType))
                {
                    var elementPtr = AllocateRegister(LirType.Addr);
                    Add(instructions, new LirInstruction(LirOpCode.Lea, elementPtr, LirOperand.Reg(value), LirOperand.None, NativeObjectModel.ArrayElementOffset, 0));
                    value = elementPtr;
                }

                values[i] = value;
            }

            for (var i = 0; i < count; i++)
            {
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(i), LirOperand.Reg(values[i])));
            }

            // T3：Linux kernel32 shim 重定向——GetTickCount/Sleep/Beep/ExitProcess 落到运行时 syscall
            // 实现（零导入）；未命中继续走 DLL 导入（Linux 侧在 NativeBackend 校验被拒）。
            var shimName = _os == TargetOS.Linux
                ? PlatformDllResolver.LinuxKernel32Shim(function.EntryPoint ?? function.Name)
                : null;
            if (shimName != null)
            {
                var shimResult = function.ReturnType == TypeSymbol.Void ? null : AllocateRegister(TypeOf(function.ReturnType));
                Add(instructions, new LirInstruction(LirOpCode.Call, shimResult, LirOperand.Runtime(shimName), LirOperand.Constant(count)));
                return shimResult ?? VoidResult();
            }

            var import = new LirImport(function.DllName!, function.EntryPoint ?? function.Name, function.CallingConvention == CallingConvention.Cdecl);
            if (!_irProgram.Imports.Contains(import))
            {
                _irProgram.Imports.Add(import);
            }

            var result = function.ReturnType == TypeSymbol.Void ? null : AllocateRegister(TypeOf(function.ReturnType));
            Add(instructions, new LirInstruction(LirOpCode.SysCall, result, LirOperand.Import(import), LirOperand.Constant(count)));
            return result ?? VoidResult();
        }

        /// <summary>
        /// extern string 参数编组：复制为 null 结尾窄串并按平台编码返回指针
        /// （Windows UTF-16 LPCWSTR / Linux UTF-8 char*，按序号取用独立缓冲）。
        /// </summary>
        private LirVirtualRegister EmitExternStringArg(LirVirtualRegister value, int slot)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
            var ptr = AllocateRegister(LirType.Addr);
            var marshaler = _os == TargetOS.Linux ? "ExternUtf8Ptr" : "ExternWidePtr";
            Add(instructions, new LirInstruction(LirOpCode.Call, ptr, LirOperand.Runtime(marshaler + slot), LirOperand.Constant(0)));
            return ptr;
        }

        private static bool IsBlittableExternArray(TypeSymbol type)
        {
            var element = type.ElementType;
            if (element == null)
            {
                return false;
            }

            return element == TypeSymbol.Int8 || element == TypeSymbol.UInt8
                || element == TypeSymbol.Int16 || element == TypeSymbol.UInt16
                || element == TypeSymbol.Int32 || element == TypeSymbol.UInt32
                || element == TypeSymbol.Int64 || element == TypeSymbol.UInt64
                || element == TypeSymbol.Char || element == TypeSymbol.Float
                || element == TypeSymbol.Double || element == TypeSymbol.Boolean;
        }

        private LirVirtualRegister VoidResult()
        {
            if (_voidResult == null)
            {
                _voidResult = AllocateRegister(4);
            }

            return _voidResult;
        }

        private void EmitPrintArguments(BoundExpression argument) => EmitWriteArguments(argument, newline: true);

        /// <summary>输出参数（newline=false 为 Write* 运行时函数不换行，true 为 Print* 带换行）。</summary>
        private void EmitWriteArguments(BoundExpression argument, bool newline)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var type = argument.Type;
            LirVirtualRegister value;

            if (type == TypeSymbol.Object && argument is BoundConversionExpression conversion)
            {
                // 剥掉向对象根 object 的装箱转换，直接按源值类型打印（值不装箱，与所选输出函数匹配）
                type = conversion.Expression.Type;
                value = EmitExpression(conversion.Expression);
            }
            else
            {
                value = EmitExpression(argument);
            }

            var stringFn = newline ? "PrintString" : "WriteString";
            var intFn = newline ? "PrintInt" : "WriteInt";

            if (type == TypeSymbol.String)
            {
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.Int32 || type is NamedTypeSymbol { TypeKind: TypeKind.Enum } || type == TypeSymbol.UInt8 ||
                     type == TypeSymbol.Int8 || type == TypeSymbol.Int16 || type == TypeSymbol.UInt16)
            {
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(intFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.Boolean)
            {
                var text = EmitSelectString("True", "False", value);
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(text)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.Char)
            {
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("CharToString"), LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(text)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.Float)
            {
                // 6e-M21 Phase 5b：float 打印经单→双精度中转复用 DoubleToString
                var asDouble = AllocateRegister(LirType.F64);
                Add(instructions, new LirInstruction(LirOpCode.FCvtSSD, asDouble, LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(asDouble)));
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("DoubleToString"), LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(text)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.Double)
            {
                Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(value)));
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("DoubleToString"), LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(text)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.UInt32)
            {
                // u32 零扩展进 8 字节寄存器后按无符号 64 位打印（值域非负，符号解释正确）
                var widened = AllocateRegister(LirType.I64);
                Add(instructions, new LirInstruction(LirOpCode.Movzx64, widened, LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(widened)));
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("UInt64ToString"), LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(text)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.UInt64)
            {
                // u64 打印：UInt64ToString（无符号十进制，支持 >2^63 大值）→ PrintString/WriteString
Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(value)));
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("UInt64ToString"), LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(text)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else if (type == TypeSymbol.Int64)
            {
                // long 打印（Int64ToString）：x64 传 64 位参；x86 拆 low/high 两寄存器。走 PrintString/WriteString
                Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(value)));
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("Int64ToString"), LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(text)));
                Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime(stringFn), LirOperand.Constant(0)));
            }
            else
            {
                throw new Exception($"Native code generation does not support printing values of type '{type}'");
            }
        }

        private LirVirtualRegister EmitSelectString(string trueText, string falseText, LirVirtualRegister condition)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var falseLabel = AllocLabel();
            var doneLabel = AllocLabel();
            var result = AllocateRegister(LirType.Addr);

            Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(condition), LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(falseLabel)));

            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(EmitStringLiteral(trueText))));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(doneLabel)));

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(falseLabel)));
            Add(instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(EmitStringLiteral(falseText))));

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(doneLabel)));
            return result;
        }

        private LirVirtualRegister EmitUserCall(BoundCallExpression node)
        {
            return EmitFunctionCall(node.Function, node.Arguments);
        }

        /// <summary>用户函数调用（栈 ABI）：ReserveArgs/StoreArg/Call/FreeArgs（6e-M18 起亦服务静态容器类方法调用）。</summary>
        private LirVirtualRegister EmitFunctionCall(FunctionSymbol function, ImmutableArray<BoundExpression> arguments)
            => EmitInvoke(function, null, arguments);

        /// <summary>
        /// M4：统一调用发射。receiver != null 为 实例调用（this 为隐式 arg0，参数区前置 8 字节）；
        /// indirectFunction != null 为 CallReg 虚分派（vtable 槽指针）。实参右→左求值（与既有顺序一致）。
        /// </summary>
        private LirVirtualRegister EmitInvoke(
            FunctionSymbol function,
            LirVirtualRegister? receiver,
            ImmutableArray<BoundExpression> arguments,
            LirVirtualRegister? indirectFunction = null)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var hasThis = receiver != null;
            var count = arguments.Length;

            var totalBytes = ParamsTotalBytes(function, count);
            Add(instructions, new LirInstruction(LirOpCode.ReserveArgs, LirOperand.Constant(totalBytes)));

            if (hasThis)
            {
                Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(0), LirOperand.Reg(receiver!)));
            }

        // 函数调用
            for (var i = 0; i < count; i++)
            {
                var value = EmitExpression(arguments[i]);
                // Struct parameters are by value: clone the argument so callee mutations stay local.
                if (i < function.Parameters.Length)
                {
                    var parameter = function.Parameters[i];
                    if (!parameter.IsByRef && IsUserStructType(parameter.Type))
                    {
                        value = EmitCloneStructValue(value, (NamedTypeSymbol)parameter.Type);
                    }
                }

                Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(ParamByteOffset(function, i, count)), LirOperand.Reg(value)));
            }

            var result = function.ReturnType == TypeSymbol.Void ? null : AllocateRegister(TypeOf(function.ReturnType));
            if (indirectFunction != null)
            {
                Add(instructions, new LirInstruction(LirOpCode.CallReg, result, LirOperand.None, LirOperand.Reg(indirectFunction)));
            }
            else if (!_functionMap.TryGetValue(function, out var irFunction))
            {
                // S2/S4（native-s1）：外部化用户库函数——不合并体，调用点经 IAT（Windows）/GLOB_DAT（Linux）
                // 导入 X.Native.{dll,so}（Cocoa_+mangle(FnKey)），栈 ABI（ReserveArgs/StoreArg/FreeArgs）与本地一致。
                var suffix = _os == TargetOS.Linux ? ".so" : ".dll";
                var import = new LirImport(
                    NativeSymbolMangling.LibraryModuleName(function.ContainingLibrary ?? System.String.Empty) + suffix,
                    NativeSymbolMangling.ExportName(Cocoa.CodeAnalysis.Serialization.CoaFunctionNaming.FnKey(function)),
                    Cdecl: false);
                if (!_irProgram.Imports.Contains(import))
                {
                    _irProgram.Imports.Add(import);
                }

                Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Import(import), LirOperand.Constant(0)));
            }
            else
            {
                Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Func(irFunction), LirOperand.Constant(0)));
            }

            Add(instructions, new LirInstruction(LirOpCode.FreeArgs, LirOperand.Constant(totalBytes)));
            return result ?? VoidResult();
        }

        /// <summary>
        /// 6e-M21 Phase 5：系统化整数转换发射。
        /// 槽内规范表示：无符号窄整型=掩码零扩展值；有符号窄整型=符号扩展后的 32 位值（shl+sar）；
        /// ≤32 位来源转 i32/u32 位模式不变；64 位来源先 Trunc64。
        /// ≤64 位按源符号性选 Movsx64/Movzx64（char 零扩展、enum 符号扩展，与既有路径一致）。
        /// </summary>
        private bool TryEmitIntegerConversion(BoundConversionExpression node, LirVirtualRegister value, out LirVirtualRegister result)
        {
            result = value;
            var from = node.Expression.Type;
            var to = node.Type;

            if (from.IsPlaceholder128 || to.IsPlaceholder128)
            {
                return false;
            }

            if (!to.IsInteger || to == TypeSymbol.Boolean)
            {
                return false;
            }

            var fromIsIntLike = (from.IsInteger && from != TypeSymbol.Boolean) ||
                                from == TypeSymbol.Char ||
                                from is NamedTypeSymbol { TypeKind: TypeKind.Enum };
            if (!fromIsIntLike || from == TypeSymbol.String)
            {
                return false;
            }

            var instructions = _builder.CurrentFunction.Instructions;
            var v = value;
            var fromIs64 = from == TypeSymbol.Int64 || from == TypeSymbol.UInt64;

            if (to == TypeSymbol.Int8 || to == TypeSymbol.UInt8 ||
                to == TypeSymbol.Int16 || to == TypeSymbol.UInt16)
            {
                var source = v;
                if (fromIs64)
                {
                    var truncated = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.Trunc64, truncated, LirOperand.Reg(v)));
                    source = truncated;
                }

                switch (to.Name)
                {
                    case "u8":
                    {
                        var r = AllocateRegister(4);
                        Add(instructions, new LirInstruction(LirOpCode.And, r, LirOperand.Reg(source), LirOperand.Constant(0xFF)));
                        result = r;
                        break;
                    }
                    case "u16":
                    {
                        var r = AllocateRegister(4);
                        Add(instructions, new LirInstruction(LirOpCode.And, r, LirOperand.Reg(source), LirOperand.Constant(0xFFFF)));
                        result = r;
                        break;
                    }
                    case "i8":
                    {
                        var shifted = AllocateRegister(4);
                        var r = AllocateRegister(4);
                        var count24 = AllocateRegister(4);
                        Add(instructions, new LirInstruction(LirOpCode.Const, count24, LirOperand.Constant(24)));
                        Add(instructions, new LirInstruction(LirOpCode.Shl, shifted, LirOperand.Reg(source), LirOperand.Reg(count24)));
                        Add(instructions, new LirInstruction(LirOpCode.Sar, r, LirOperand.Reg(shifted), LirOperand.Reg(count24)));
                        result = r;
                        break;
                    }
                    default: // i16
                    {
                        var shifted = AllocateRegister(4);
                        var r = AllocateRegister(4);
                        var count16 = AllocateRegister(4);
                        Add(instructions, new LirInstruction(LirOpCode.Const, count16, LirOperand.Constant(16)));
                        Add(instructions, new LirInstruction(LirOpCode.Shl, shifted, LirOperand.Reg(source), LirOperand.Reg(count16)));
                        Add(instructions, new LirInstruction(LirOpCode.Sar, r, LirOperand.Reg(shifted), LirOperand.Reg(count16)));
                        result = r;
                        break;
                    }
                }

                return true;
            }

            if (to == TypeSymbol.Int32 || to == TypeSymbol.UInt32)
            {
                if (fromIs64)
                {
                    var r = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.Trunc64, r, LirOperand.Reg(v)));
                    result = r;
                }

                // ≤32 位来源：位模式即结果
                return true;
            }

            if (to == TypeSymbol.Int64 || to == TypeSymbol.UInt64)
            {
        // 函数调用
                if (fromIs64)
                {
                    return true;
                }

                // char 无符号零扩展；enum 底层 int 符号扩展（与既有路径一致）
                var zeroExtend = (from.IsInteger && !from.IsSigned) || from == TypeSymbol.Char;
                var r = AllocateRegister(LirType.I64);
                Add(instructions, new LirInstruction(
                    zeroExtend ? LirOpCode.Movzx64 : LirOpCode.Movsx64,
                    r, LirOperand.Reg(v)));
                result = r;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 6e-M21 Phase 5b：涉及浮点的系统化转换。
        /// 无符号≤32 位整数经 Movzx64 零扩展后按 long 转换（值非负语义正确）。
        /// float↔double 用 FCvtSSD/FCvtDS；f32 目标/源全部带 single 标志选 ss 族指令。
        /// </summary>
        private bool TryEmitFloatConversion(BoundConversionExpression node, LirVirtualRegister value, out LirVirtualRegister result)
        {
            result = value;
            var from = node.Expression.Type;
            var to = node.Type;

            if (from.IsPlaceholder128 || to.IsPlaceholder128)
            {
                return false;
            }

            var toIsFloat = to == TypeSymbol.Float || to == TypeSymbol.Double;
            var fromIsFloatType = from == TypeSymbol.Float;
            if (!toIsFloat && !fromIsFloatType)
            {
                return false;
            }

            var singleTarget = to == TypeSymbol.Float;
            if (!(from.IsNumeric && !from.IsPlaceholder128) && from != TypeSymbol.Char && !(from is NamedTypeSymbol { TypeKind: TypeKind.Enum }))
            {
        // 函数调用
            }

            var instructions = _builder.CurrentFunction.Instructions;

            // 6e-M21 Phase 5b：float 转整数（cvttss2si 截断；宽整型经 double 中转的 64 位路径）
            if (from == TypeSymbol.Float)
            {
                if (to == TypeSymbol.Double)
                {
                    var widened = AllocateRegister(LirType.F64);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSSD, widened, LirOperand.Reg(value)));
                    result = widened;
                    return true;
                }

                if (to == TypeSymbol.Int32 || to == TypeSymbol.UInt32)
                {
                    var r32 = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSD, r32, LirOperand.Reg(value), LirOperand.None, 0, 0, true));
                    result = r32;
                    return true;
                }

                if (to == TypeSymbol.Int64 || to == TypeSymbol.UInt64)
                {
                    var r64 = AllocateRegister(LirType.I64);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSD64, r64, LirOperand.Reg(value), LirOperand.None, 0, 0, true));
                    result = r64;
                    return true;
                }

        // 函数调用
                if (to == TypeSymbol.Int8 || to == TypeSymbol.Int16 ||
                    to == TypeSymbol.UInt8 || to == TypeSymbol.UInt16)
                {
                    var truncated = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSD, truncated, LirOperand.Reg(value), LirOperand.None, 0, 0, true));

                    switch (to.Name)
                    {
                        case "u8":
                        {
                            var r = AllocateRegister(4);
                            Add(instructions, new LirInstruction(LirOpCode.And, r, LirOperand.Reg(truncated), LirOperand.Constant(0xFF)));
                            result = r;
                            break;
                        }
                        case "u16":
                        {
                            var r = AllocateRegister(4);
                            Add(instructions, new LirInstruction(LirOpCode.And, r, LirOperand.Reg(truncated), LirOperand.Constant(0xFFFF)));
                            result = r;
                            break;
                        }
                        case "i8":
                        {
                            var shifted = AllocateRegister(4);
                            var r = AllocateRegister(4);
                            var c24 = AllocateRegister(4);
                            Add(instructions, new LirInstruction(LirOpCode.Const, c24, LirOperand.Constant(24)));
                            Add(instructions, new LirInstruction(LirOpCode.Shl, shifted, LirOperand.Reg(truncated), LirOperand.Reg(c24)));
                            Add(instructions, new LirInstruction(LirOpCode.Sar, r, LirOperand.Reg(shifted), LirOperand.Reg(c24)));
                            result = r;
                            break;
                        }
                        default: // i16
                        {
                            var shifted = AllocateRegister(4);
                            var r = AllocateRegister(4);
                            var c16 = AllocateRegister(4);
                            Add(instructions, new LirInstruction(LirOpCode.Const, c16, LirOperand.Constant(16)));
                            Add(instructions, new LirInstruction(LirOpCode.Shl, shifted, LirOperand.Reg(truncated), LirOperand.Reg(c16)));
                            Add(instructions, new LirInstruction(LirOpCode.Sar, r, LirOperand.Reg(shifted), LirOperand.Reg(c16)));
                            result = r;
                            break;
                        }
                    }

                    return true;
                }

                return false;
            }

            if (to == TypeSymbol.Double)
            {
                if (from == TypeSymbol.Float)
                {
                    var r = AllocateRegister(LirType.F64);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSSD, r, LirOperand.Reg(value)));
                    result = r;
                    return true;
                }

                if (from == TypeSymbol.Int64 || from == TypeSymbol.UInt64)
                {
                    var r = AllocateRegister(LirType.F64);
                    if (from == TypeSymbol.UInt64)
                    {
                        // 6e-M21 Phase 7：无符号精确转换（清 MSB + 补偿 2^63），支持 >2^63 大值
                        Add(instructions, new LirInstruction(LirOpCode.FCvtSI64U, r, LirOperand.Reg(value)));
                    }
                    else
                    {
                        Add(instructions, new LirInstruction(LirOpCode.FCvtSI64, r, LirOperand.Reg(value)));
                    }

                    result = r;
                    return true;
                }

if (from.IsInteger && !from.IsSigned || from == TypeSymbol.Char)
                {
                    // 无符号零扩展后按 long 转（u32 最大值在 double 精度内精确）
                    var wide = AllocateRegister(LirType.I64);
                    Add(instructions, new LirInstruction(LirOpCode.Movzx64, wide, LirOperand.Reg(value)));
                    var r = AllocateRegister(LirType.F64);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSI64, r, LirOperand.Reg(wide)));
                    result = r;
                    return true;
                }

        // 函数调用
                var signedResult = AllocateRegister(LirType.F64);
                Add(instructions, new LirInstruction(LirOpCode.FCvtSI, signedResult, LirOperand.Reg(value)));
                result = signedResult;
                return true;
            }

            // to == Float
            if (from == TypeSymbol.Double)
            {
                var r4 = AllocateRegister(4);
                Add(instructions, new LirInstruction(LirOpCode.FCvtDS, r4, LirOperand.Reg(value)));
                result = r4;
                return true;
            }

            if (from.IsInteger && !from.IsSigned || from == TypeSymbol.Char)
            {
var wide = AllocateRegister(LirType.I64);
                Add(instructions, new LirInstruction(LirOpCode.Movzx64, wide, LirOperand.Reg(value)));
                if (to == TypeSymbol.Float)
                {
        // 函数调用
                    var r4 = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSI64U, r4, LirOperand.Reg(wide), LirOperand.None, 0, 0, true));
                    result = r4;
                    return true;
                }

                var r = AllocateRegister(LirType.F64);
                Add(instructions, new LirInstruction(LirOpCode.FCvtSI64, r, LirOperand.Reg(wide)));
                result = r;
                return true;
            }

        // 函数调用
            var fResult = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.FCvtSI, fResult, LirOperand.Reg(value), LirOperand.None, 0, 0, true));
            result = fResult;
            return true;
        }

        private LirVirtualRegister EmitConversionExpression(BoundConversionExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var value = EmitExpression(node.Expression);
            var from = node.Expression.Type;
            var to = node.Type;

        // 函数调用
            if (from == TypeSymbol.Null)
            {
                return value;
            }

            // 6e-M22 委托真实类型化 M5：向具名 delegate 类型的转换。
            // 方法组/匿名函数（fnty）→ 构造单播委托对象（list 单元素）；delegate→delegate 引用直通；null → null。
            if (to is NamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateClass)
            {
                if (from is FunctionTypeSymbol)
                {
                    return EmitDelegateWrap(delegateClass, value);
                }
                return value;
            }

            // object 多态：值类型 → 对象根 object（System.Object）装箱；object → 值类型 拆箱；
            // string/类/接口（引用型）→ object 引用直通（本身即对象引用）。
            if (to == NamedTypeSymbol.SystemObject)
            {
                // User structs are already heap objects with their own vtable; boxing = value copy.
                if (IsUserStructType(from))
                {
                    return EmitCloneStructValue(value, (NamedTypeSymbol)from);
                }

                return IsBoxableValueType(from) ? EmitBoxValue(value, from) : value;
            }

            if (from == NamedTypeSymbol.SystemObject)
            {
                // Unboxing a user struct returns the struct object itself (value copy happens on store).
                if (IsUserStructType(to))
                {
                    return value;
                }

                return IsBoxableValueType(to) ? EmitUnboxValue(value, to) : value;
            }

        // 函数调用
            if (from is NamedTypeSymbol { IsValueType: false } && to is NamedTypeSymbol { IsValueType: false })
            {
                return value;
            }

        // 函数调用
            if (TryEmitIntegerConversion(node, value, out var integerResult))
            {
                return integerResult;
            }

        // 函数调用
            if (TryEmitFloatConversion(node, value, out var floatResult))
            {
                return floatResult;
            }

            // nint/nuint（原生整型，Addr 表示，平台自适应）转换
            if (to == TypeSymbol.NativeInt32 || to == TypeSymbol.NativeUInt32 ||
                from == TypeSymbol.NativeInt32 || from == TypeSymbol.NativeUInt32)
            {
                return EmitNativeIntConversion(value, from, to);
            }

            if (from == TypeSymbol.Char && to == TypeSymbol.Int32 ||
                from == TypeSymbol.Int32 && to == TypeSymbol.Char ||
                from is NamedTypeSymbol { TypeKind: TypeKind.Enum } && to == TypeSymbol.Int32 ||
                from == TypeSymbol.Int32 && to is NamedTypeSymbol { TypeKind: TypeKind.Enum } ||
                from == TypeSymbol.UInt8 && to == TypeSymbol.Int32)
            {
                // 同为 4 字节值，无需指令
                return value;
            }

            if (from == TypeSymbol.Double && to == TypeSymbol.Int32)
            {
                var result = AllocateRegister(4);
                Add(instructions, new LirInstruction(LirOpCode.FCvtSD, result, LirOperand.Reg(value)));
                return result;
            }

            if (from == TypeSymbol.Double && to == TypeSymbol.Int64)
            {
                // 截断取整（与 C# 一致）；LeaSlot 保证 x86 帧底缓冲（EmitFCvtSD64 的控制字区）
                var scratch = AllocateRegister(LirType.I64);
                Add(instructions, new LirInstruction(LirOpCode.LeaSlot, scratch, LirOperand.Reg(scratch)));
                var result = AllocateRegister(LirType.I64);
                Add(instructions, new LirInstruction(LirOpCode.FCvtSD64, result, LirOperand.Reg(value)));
                return result;
            }

            if (to == TypeSymbol.Int64)
            {
                if (from == TypeSymbol.Int32 || from is NamedTypeSymbol { TypeKind: TypeKind.Enum })
                {
                    // 符号扩展
                    var result = AllocateRegister(LirType.I64);
                    Add(instructions, new LirInstruction(LirOpCode.Movsx64, result, LirOperand.Reg(value)));
                    return result;
                }

                if (from == TypeSymbol.UInt8)
                {
                    // 零扩展（byte 无符号）
                    var result = AllocateRegister(LirType.I64);
                    Add(instructions, new LirInstruction(LirOpCode.Movzx64, result, LirOperand.Reg(value)));
                    return result;
                }

                if (from == TypeSymbol.Char)
                {
                    // 零扩展（char 无符号，槽内已是零扩展的 32 位值）
                    var result = AllocateRegister(LirType.I64);
                    Add(instructions, new LirInstruction(LirOpCode.Movzx64, result, LirOperand.Reg(value)));
                    return result;
                }

                if (from == TypeSymbol.String)
                {
                    var result = AllocateRegister(LirType.I64);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime("ParseInt64"), LirOperand.Constant(0)));
                    return result;
                }

                throw new Exception($"Unexpected conversion from {from} to {to}");
            }

            if (from == TypeSymbol.Int64)
            {
                if (to == TypeSymbol.Int32)
                {
        // 函数调用
                    var result = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.Trunc64, result, LirOperand.Reg(value)));
                    return result;
                }

                if (to == TypeSymbol.UInt8)
                {
                    var truncatedLong = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.Trunc64, truncatedLong, LirOperand.Reg(value)));
                    var result = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.And, result, LirOperand.Reg(truncatedLong), LirOperand.Constant(0xFF)));
                    return result;
                }

                if (to == TypeSymbol.Char)
                {
                    var truncatedLong = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.Trunc64, truncatedLong, LirOperand.Reg(value)));
                    return truncatedLong;
                }

                if (to == TypeSymbol.Double)
                {
                    var result = AllocateRegister(LirType.F64);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSI64, result, LirOperand.Reg(value)));
                    return result;
                }

                if (to == TypeSymbol.String)
                {
                    var text = AllocateRegister(LirType.Addr);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(value)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("Int64ToString"), LirOperand.Constant(0)));
                    return text;
                }

                throw new Exception($"Unexpected conversion from {from} to {to}");
            }

            if (from == TypeSymbol.Int32 && to == TypeSymbol.Double ||
                from == TypeSymbol.UInt8 && to == TypeSymbol.Double)
            {
                var result = AllocateRegister(LirType.F64);
                Add(instructions, new LirInstruction(LirOpCode.FCvtSI, result, LirOperand.Reg(value)));
                return result;
            }

            if (to == TypeSymbol.UInt8)
            {
                if (from == TypeSymbol.Double)
                {
                    // 与 C# 语义一致：(byte) 3.9 == 3（先截断为 int 再取低 8 位）
                    var truncated = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.FCvtSD, truncated, LirOperand.Reg(value)));
                    var result = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.And, result, LirOperand.Reg(truncated), LirOperand.Constant(0xFF)));
                    return result;
                }

                if (from == TypeSymbol.Int32)
                {
                    // 无符号字节截断，与 C# (byte)300 == 44 语义一致
                    var result = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.And, result, LirOperand.Reg(value), LirOperand.Constant(0xFF)));
                    return result;
                }

                throw new Exception($"Unexpected conversion from {from} to {to}");
            }

            if (to == TypeSymbol.String)
            {
                if (from == TypeSymbol.Double)
                {
                    var result = AllocateRegister(LirType.Addr);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(value)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime("DoubleToString"), LirOperand.Constant(0)));
                    return result;
                }

                if (from == TypeSymbol.Int32)
                {
                    var result = AllocateRegister(LirType.Addr);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime("IntToString"), LirOperand.Constant(0)));
                    return result;
                }

                if (from == TypeSymbol.Char)
                {
                    var result = AllocateRegister(LirType.Addr);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime("CharToString"), LirOperand.Constant(0)));
                    return result;
                }

                if (from == TypeSymbol.Boolean)
                {
                    return EmitSelectString("True", "False", value);
                }

                throw new Exception($"Unexpected conversion from {from} to {to}");
            }

            if (to == TypeSymbol.Int32)
            {
                if (from == TypeSymbol.String)
                {
                    var result = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime("ParseInt"), LirOperand.Constant(0)));
                    return result;
                }

                throw new Exception($"Unexpected conversion from {from} to {to}");
            }

            if (to == TypeSymbol.Boolean)
            {
                if (from == TypeSymbol.String)
                {
                    var result = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime("ParseBool"), LirOperand.Constant(0)));
                    return result;
                }

                throw new Exception($"Unexpected conversion from {from} to {to}");
            }

            throw new Exception($"Unexpected conversion from {from} to {to}");
        }

        // ------------------------------------------------------------------
        // object 多态：值类型装箱/拆箱（box 对象 = 头[vtablePtr] + 偏移 HeaderBytes 的值字段）
        // ------------------------------------------------------------------

        private static bool IsBoxableValueType(TypeSymbol type)
            => type == TypeSymbol.Int32 || type == TypeSymbol.Double || type == TypeSymbol.Boolean ||
               type == TypeSymbol.Char || type == TypeSymbol.Int64 || type == TypeSymbol.UInt8 ||
               type == TypeSymbol.Int8 || type == TypeSymbol.Int16 || type == TypeSymbol.UInt16 ||
               type == TypeSymbol.UInt32 || type == TypeSymbol.UInt64 || type == TypeSymbol.Float;

        /// <summary>装箱伪 vtable 全名（isinst/box 共用）：`Boxed.System.Int32` 等。</summary>
        private static string BoxVTableName(TypeSymbol type)
            => "Boxed." + (type == TypeSymbol.Boolean ? "System.Boolean"
                : type == TypeSymbol.Int32 ? "System.Int32"
                : type == TypeSymbol.Int64 ? "System.Int64"
                : type == TypeSymbol.Char ? "System.Char"
                : type == TypeSymbol.UInt8 ? "System.Byte"
                : type == TypeSymbol.Int8 ? "System.SByte"
                : type == TypeSymbol.Int16 ? "System.Int16"
                : type == TypeSymbol.UInt16 ? "System.UInt16"
                : type == TypeSymbol.UInt32 ? "System.UInt32"
                : type == TypeSymbol.UInt64 ? "System.UInt64"
                : type == TypeSymbol.Float ? "System.Single"
                : "System.Double");

        /// <summary>值类型 → object 装箱：分配 头+值 对象（8 对齐，native 对象模型假设），写 box vtable 头 + 值字段。</summary>
        private LirVirtualRegister EmitBoxValue(LirVirtualRegister value, TypeSymbol type)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var pointerSize = _isX64 ? 8 : 4;
            var valueSize = NativeObjectModel.FieldSize(type);
            var total = (NativeObjectModel.HeaderBytes + valueSize + 7) / 8 * 8;
            var sizeReg = EmitConst(total);
            var box = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(sizeReg)));
            Add(instructions, new LirInstruction(LirOpCode.Call, box, LirOperand.Runtime("Alloc"), LirOperand.Constant(0)));

            var vtable = EmitPseudoVTable(BoxVTableName(type));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(box), LirOperand.Reg(vtable), 0, pointerSize));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(box), LirOperand.Reg(value), NativeObjectModel.HeaderBytes, valueSize));
            return box;
        }

        /// <summary>object → 值类型 拆箱：读偏移 HeaderBytes 的值字段。</summary>
        private LirVirtualRegister EmitUnboxValue(LirVirtualRegister obj, TypeSymbol type)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var valueSize = NativeObjectModel.FieldSize(type);
            var result = AllocateRegister(TypeOf(type));
            Add(instructions, new LirInstruction(LirOpCode.Load, result, LirOperand.Reg(obj), LirOperand.None, NativeObjectModel.HeaderBytes, valueSize));
            return result;
        }

        /// <summary>nint/nuint（原生整型）native 转换：Addr 表示层级——整型源按符号/零扩展到平台宽（x64 8 字节）；
        /// native→i64/u64 同宽直通；native→i32/u32 走 Trunc64（x86 下低 4 字节即句柄值）。</summary>
        private LirVirtualRegister EmitNativeIntConversion(LirVirtualRegister value, TypeSymbol from, TypeSymbol to)
        {
            var instructions = _builder.CurrentFunction.Instructions;

            if (to == TypeSymbol.NativeInt32 || to == TypeSymbol.NativeUInt32)
            {
                if (from == TypeSymbol.Int64 || from == TypeSymbol.UInt64 ||
                    from == TypeSymbol.NativeInt32 || from == TypeSymbol.NativeUInt32)
                {
                    return value;
                }

                // 32 位源：符号/零扩展到平台宽（unsigned/char 零扩展）
                var zeroExtend = (from.IsInteger && !from.IsSigned) || from == TypeSymbol.Char;
                var result = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(
                    zeroExtend ? LirOpCode.Movzx64 : LirOpCode.Movsx64,
                    result, LirOperand.Reg(value)));
                return result;
            }

            if (to == TypeSymbol.Int64 || to == TypeSymbol.UInt64)
            {
                return value;
            }

            if (to == TypeSymbol.Int32 || to == TypeSymbol.UInt32)
            {
                var result = AllocateRegister(4);
                Add(instructions, new LirInstruction(LirOpCode.Trunc64, result, LirOperand.Reg(value)));
                return result;
            }

            throw new Exception($"Unexpected native-int conversion from {from} to {to}");
        }

        // ------------------------------------------------------------------
        // 变量/标签
        // ------------------------------------------------------------------

        private LirVirtualRegister GetVariable(VariableSymbol variable)
        {
            if (_builder.Variables.TryGetValue(variable, out var register))
            {
                return register;
            }

            return AllocateRegister(variable, TypeOf(variable.Type));
        }

        private int GetLabel(BoundLabel label)
        {
            if (!_builder.Labels.TryGetValue(label, out var result))
            {
                result = AllocLabel();
                _builder.Labels.Add(label, result);
            }

            return result;
        }

        private int AllocLabel() => _builder.NextLabelId++;
    }
}
