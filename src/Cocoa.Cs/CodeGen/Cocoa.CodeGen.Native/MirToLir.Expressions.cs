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


using Cocoa.CodeGen.Native.Lir;

namespace Cocoa.CodeGen.Native
{
    /// <summary>
    /// 绑定树（Lowerer 输出）→ IR。逐方法对照 NativeCodeEmitter 的发射语义；
    /// 字节宽仅按类型区分；仅当 double 作 8 字节运行时的寄存器参数时按平台调整 ordinal（x86 拆 low/high 两寄存器）。
    /// 帧布局/对齐/TEB 检查收敛到 LirToAssembler。
    /// 表达式求值顺序与现有实现完全一致（二元右操作数后求值、调用参数右→左求值、混合副作用保持）。
    /// </summary>
    internal sealed partial class MirToLir
    {
        private LirVirtualRegister EmitArrayCreationExpression(BoundArrayCreationExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var elementType = node.Type.ElementType!;
            var elementSize = ElementSize(elementType);

            var length = EmitExpression(node.Length);
            var array = AllocateRegister(LirType.Addr);
            var elementSizeRegister = EmitConst(elementSize);
            var arrayVtable = EmitPseudoVTable(FacadeFullNameOfType(node.Type));
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(length)));
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(1), LirOperand.Reg(elementSizeRegister)));
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(2), LirOperand.Reg(arrayVtable)));
            Add(instructions, new LirInstruction(LirOpCode.Call, array, LirOperand.Runtime("NewArray"), LirOperand.Constant(0)));

            // 运行时写入下标（普通元素 +1；spread 拷贝后 += src.Length）——统一路径兼容无 spread 场景
            var writeIndex = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, writeIndex, LirOperand.Constant(0)));

            foreach (var initializer in node.Initializers)
            {
                if (initializer is BoundArraySpreadExpression spreadExpr)
                {
                    // [..src]：ArrayCopyElements(src, dst=array, dstStart=writeIndex, elemSize)（count 内部按 src.Length 推导）
                    var src = EmitExpression(spreadExpr.Array);
                    var srcLength = AllocateRegister(4);
                    Add(instructions, new LirInstruction(LirOpCode.Load, srcLength, LirOperand.Reg(src), LirOperand.None, NativeObjectModel.ArrayLengthOffset, 4));
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(src)));
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(1), LirOperand.Reg(array)));
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(2), LirOperand.Reg(writeIndex)));
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(3), LirOperand.Reg(elementSizeRegister)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, null, LirOperand.Runtime("ArrayCopyElements"), LirOperand.Constant(0)));

                    // writeIndex += src.Length
                    Add(instructions, new LirInstruction(LirOpCode.Add, writeIndex, LirOperand.Reg(writeIndex), LirOperand.Reg(srcLength)));
                }
                else
                {
                    EmitArrayBoundsCheck(instructions, writeIndex, length);

                    // address = array 元素区 + writeIndex*elementSize
                    var offset = AllocateRegister(LirType.I64);
                    Add(instructions, new LirInstruction(LirOpCode.Mov, offset, LirOperand.Reg(writeIndex)));
                    EmitScaleOffset(instructions, offset, elementSize);

                    var address = AllocateRegister(LirType.Addr);
                    Add(instructions, new LirInstruction(LirOpCode.Lea, address, LirOperand.Reg(array), LirOperand.None, NativeObjectModel.ArrayElementOffset, 0));
                    Add(instructions, new LirInstruction(LirOpCode.Add, address, LirOperand.Reg(address), LirOperand.Reg(offset)));
                    var value = EmitExpression(initializer);
                    if (IsUserStructType(elementType))
                    {
                        value = EmitCloneStructValue(value, (NamedTypeSymbol)elementType);
                    }

                    Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(address), LirOperand.Reg(value), 0, elementSize));

                    Add(instructions, new LirInstruction(LirOpCode.Add, writeIndex, LirOperand.Reg(writeIndex), LirOperand.Constant(1)));
                }
            }

            // M4：引用类型数组元素零值默认（null）——bump 分配器不复位脏页，逐元素清零（值类型数组不在此列）
            if (IsUserStructType(elementType) && node.Initializers.Length == 0)
            {
                EmitFillDefaultStructElements(instructions, array, length, (NamedTypeSymbol)elementType, elementSize);
            }
            else if (elementType is NamedTypeSymbol && !elementType.IsPrimitiveValueType && node.Initializers.Length == 0)
            {
                EmitZeroFillElements(instructions, array, length, elementSize);
            }

            return array;
        }

        /// <summary>按元素宽度把 index 寄存器扩展为字节偏移（1 倍直通，2/4/8 移位）。</summary>
        private void EmitScaleOffset(List<LirInstruction> instructions, LirVirtualRegister offset, int elementSize)
        {
            switch (elementSize)
            {
                case 2:
                    Add(instructions, new LirInstruction(LirOpCode.Shl, offset, LirOperand.Reg(offset), LirOperand.Constant(1)));
                    break;
                case 4:
                    Add(instructions, new LirInstruction(LirOpCode.Shl, offset, LirOperand.Reg(offset), LirOperand.Constant(2)));
                    break;
                case 8:
                    Add(instructions, new LirInstruction(LirOpCode.Shl, offset, LirOperand.Reg(offset), LirOperand.Constant(3)));
                    break;
            }
        }

        /// <summary>M4：把数组数据区（[8..8+len·elem]）清零（i 循环，仅引用宽度场景使用）。</summary>
        private void EmitZeroFillElements(List<LirInstruction> instructions, LirVirtualRegister array, LirVirtualRegister length, int elementSize)
        {
            var index = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, index, LirOperand.Constant(0)));

            var loop = AllocLabel();
            var done = AllocLabel();

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(loop)));
            Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(index), LirOperand.Reg(length)));
            Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.AboveOrEqual), LirOperand.Label(done)));

            var offset = AllocateRegister(LirType.I64);
            Add(instructions, new LirInstruction(LirOpCode.Mov, offset, LirOperand.Reg(index)));
            if (elementSize == 2)
            {
                Add(instructions, new LirInstruction(LirOpCode.Shl, offset, LirOperand.Reg(offset), LirOperand.Constant(1)));
            }
            else if (elementSize == 4)
            {
                Add(instructions, new LirInstruction(LirOpCode.Shl, offset, LirOperand.Reg(offset), LirOperand.Constant(2)));
            }
            else if (elementSize == 8)
            {
                Add(instructions, new LirInstruction(LirOpCode.Shl, offset, LirOperand.Reg(offset), LirOperand.Constant(3)));
            }

            var address = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Lea, address, LirOperand.Reg(array), LirOperand.None, NativeObjectModel.ArrayElementOffset, 0));
            Add(instructions, new LirInstruction(LirOpCode.Add, address, LirOperand.Reg(address), LirOperand.Reg(offset)));

            var zero = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(address), LirOperand.Reg(zero), 0, elementSize));

            Add(instructions, new LirInstruction(LirOpCode.Add, index, LirOperand.Reg(index), LirOperand.Constant(1)));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(loop)));

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(done)));
        }

        /// <summary>
        /// byref 实参取址（6e-M23 R7）：变量 → LeaVar（帧槽地址）；静态字段 → 数据段符号地址；
        /// 实例字段 → 对象指针 + 布局偏移；数组元素 → 越界检查后数据区地址（复用 EmitElementAddress）。
        /// </summary>
        private LirVirtualRegister EmitByRefArgument(BoundByRefArgument node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var pointerSize = _isX64 ? 8 : 4;

            switch (node.Expression)
            {
                case BoundVariableExpression variable:
                {
                    var variableRegister = GetVariable(variable.Variable);
                    var address = AllocateRegister(pointerSize);
                    Add(instructions, new LirInstruction(LirOpCode.LeaVar, address, LirOperand.Reg(variableRegister)));
                    return address;
                }

                case BoundMemberAccessExpression member when member.Field is { IsStatic: true } staticField:
                    return EmitStaticFieldAddress(staticField);

                case BoundMemberAccessExpression member when member.Field != null:
                {
                    var target = EmitExpression(member.Target);
                    var (offsets, _) = GetLayout((NamedTypeSymbol)member.Field.ContainingClass);
                    var address = AllocateRegister(pointerSize);
                    Add(instructions, new LirInstruction(LirOpCode.Lea, address, LirOperand.Reg(target), LirOperand.None, offsets[member.Field], 0));
                    return address;
                }

                case BoundElementAccessExpression element when element.Target.Type != TypeSymbol.String &&
                                                               element.Target.Type.ElementType != null:
                {
                    var array = EmitExpression(element.Target);
                    var index = EmitExpression(element.Index);
                    return EmitElementAddress(instructions, array, index, ElementSize(node.Type));
                }

                default:
                    throw new Exception($"Unexpected by-ref argument target {node.Expression.Kind}");
            }
        }

        private LirVirtualRegister EmitElementAccessExpression(BoundElementAccessExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var elementType = node.Type;
            var elementSize = ElementSize(elementType);

            var target = EmitExpression(node.Target);
            var index = EmitExpression(node.Index);

            if (node.Target.Type == TypeSymbol.String)
            {
                // 字符串布局（对齐 .NET 对象模型）：[vtablePtr][pad][len:4][chars:2×len]
                var length = AllocateRegister(4);
                Add(instructions, new LirInstruction(LirOpCode.Load, length, LirOperand.Reg(target), LirOperand.None, NativeObjectModel.StringLengthOffset, 4));
                EmitArrayBoundsCheck(instructions, index, length);

                var offset = AllocateRegister(4);
                Add(instructions, new LirInstruction(LirOpCode.Mov, offset, LirOperand.Reg(index)));
                Add(instructions, new LirInstruction(LirOpCode.Shl, offset, LirOperand.Reg(offset), LirOperand.Constant(1)));

                var address = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.Lea, address, LirOperand.Reg(target), LirOperand.None, NativeObjectModel.StringDataOffset, 0));
                Add(instructions, new LirInstruction(LirOpCode.Add, address, LirOperand.Reg(address), LirOperand.Reg(offset)));

                var result = AllocateRegister(4);
                Add(instructions, new LirInstruction(LirOpCode.Load, result, LirOperand.Reg(address), LirOperand.None, 0, 2));
                return result;
            }

            var array = EmitElementAddress(instructions, target, index, elementSize);

            var value = AllocateRegister(TypeOf(elementType));
            Add(instructions, new LirInstruction(LirOpCode.Load, value, LirOperand.Reg(array), LirOperand.None, 0, elementSize));
            return value;
        }

        private LirVirtualRegister EmitElementAssignmentExpression(BoundElementAssignmentExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var elementType = node.Target.Type;
            var elementSize = ElementSize(elementType);

            var array = EmitExpression(node.Target.Target);
            var index = EmitExpression(node.Target.Index);
            var address = EmitElementAddress(instructions, array, index, elementSize);
            var value = EmitExpression(node.Expression);
            if (IsUserStructType(node.Expression.Type))
            {
                value = EmitCloneStructValue(value, (NamedTypeSymbol)node.Expression.Type);
            }

            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(address), LirOperand.Reg(value), 0, elementSize));
            return value;
        }

        private LirVirtualRegister EmitMemberAccessExpression(BoundMemberAccessExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;

            // M4：类字段读（含静态字段存储槽）
            if (node.Field != null)
            {
                var field = node.Field;
                var fieldSize = NativeObjectModel.FieldSize(field.Type);

                if (field.IsStatic)
                {
                    var slot = EmitStaticFieldAddress(field);
                    var staticResult = AllocateRegister(TypeOf(field.Type));
                    Add(instructions, new LirInstruction(LirOpCode.Load, staticResult, LirOperand.Reg(slot), LirOperand.None, 0, fieldSize));
                    return staticResult;
                }

                var target = EmitExpression(node.Target);
                var (offsets, _) = GetLayout((NamedTypeSymbol)field.ContainingClass);
                var offset = offsets[field];
                var result = AllocateRegister(TypeOf(field.Type));
                Add(instructions, new LirInstruction(LirOpCode.Load, result, LirOperand.Reg(target), LirOperand.None, offset, fieldSize));
                return result;
            }

            var lengthTarget = EmitExpression(node.Target);
            var length = AllocateRegister(4);
            if (node.Target.Type == TypeSymbol.String)
            {
                Add(instructions, new LirInstruction(LirOpCode.Load, length, LirOperand.Reg(lengthTarget), LirOperand.None, NativeObjectModel.StringLengthOffset, 4));
            }
            else
            {
                // 数组 Length：对象头之后（对齐 .NET 数组布局）
                Add(instructions, new LirInstruction(LirOpCode.Load, length, LirOperand.Reg(lengthTarget), LirOperand.None, NativeObjectModel.ArrayLengthOffset, 4));
            }

            return length;
        }

        /// <summary>M4：静态字段 → 数据段零初始化存储槽（.cctor 触发 native 暂不支持，门禁拒绝非空静态构造）。</summary>
        private LirVirtualRegister EmitStaticFieldAddress(FieldSymbol field)
        {
            var key = NativeObjectModel.StaticFieldKey(field);
            _irProgram.AddData(LirDataItem.ByteArray(key, new byte[NativeObjectModel.FieldSize(field.Type)]));
            var slot = AllocateRegister(LirType.Addr);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.LeaData, slot, LirOperand.Data(key)));
            return slot;
        }

        /// <summary>M4：类字段写（求值顺序对齐 IL：target 先于 value）。</summary>
        private LirVirtualRegister EmitMemberAssignmentExpression(BoundMemberAssignmentExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var field = node.Field;

            if (field.IsStatic)
            {
                var staticSlot = EmitStaticFieldAddress(field);
                var staticValue = EmitExpression(node.Expression);
                if (IsUserStructType(field.Type))
                {
                    staticValue = EmitCloneStructValue(staticValue, (NamedTypeSymbol)field.Type);
                }

                Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(staticSlot), LirOperand.Reg(staticValue), 0, NativeObjectModel.FieldSize(field.Type)));
                return staticValue;
            }

            var target = EmitExpression(node.Target);
            var value = EmitExpression(node.Expression);
            if (IsUserStructType(field.Type))
            {
                value = EmitCloneStructValue(value, (NamedTypeSymbol)field.Type);
            }

            var (offsets, _) = GetLayout((NamedTypeSymbol)field.ContainingClass);
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(target), LirOperand.Reg(value), offsets[field], NativeObjectModel.FieldSize(field.Type)));
            return value;
        }

        /// <summary>
        /// M4：`new Foo(args)` = Alloc(实例尺寸) + 存 vtable 指针 + 字段清零 + call .ctor(this, args)。
        /// </summary>
        private LirVirtualRegister EmitObjectCreationExpression(BoundObjectCreationExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var classType = (NamedTypeSymbol)node.Type;

            // N1：`new object()`（System.Object 无用户布局）——分配仅含 vtable 头的最小对象，
            // 供 Lock._owner 等身份用途（字段初始化器/显式构造）。binder 可能已解析到 Object 的隐式 ctor，
            // 故不检查 node.Constructor。
            if (classType == NamedTypeSymbol.SystemObject)
            {
                var pointerSizeObj = _isX64 ? 8 : 4;
                var objSizeRegister = EmitConst(pointerSizeObj);
                var bareObject = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(objSizeRegister)));
                Add(instructions, new LirInstruction(LirOpCode.Call, bareObject, LirOperand.Runtime("Alloc"), LirOperand.Constant(0)));

                var objectVtable = EmitPseudoVTable("System.Object");
                Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(bareObject), LirOperand.Reg(objectVtable), 0, pointerSizeObj));
                return bareObject;
            }

            var (offsets, instanceSize) = GetLayout(classType);
            var pointerSize = _isX64 ? 8 : 4;

            var sizeRegister = EmitConst(instanceSize);
            var obj = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(sizeRegister)));
            Add(instructions, new LirInstruction(LirOpCode.Call, obj, LirOperand.Runtime("Alloc"), LirOperand.Constant(0)));

            // 对象头 [0] = 具体类 vtable 指针
            var vtable = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.LeaData, vtable, LirOperand.Data(NativeObjectModel.VTableKey(classType))));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(obj), LirOperand.Reg(vtable), 0, pointerSize));

            // 字段零值默认（bump 分配器不复位脏页）
            foreach (var field in NativeObjectModel.CollectInstanceFields(classType))
            {
                var fieldSize = NativeObjectModel.FieldSize(field.Type);
                var zero = AllocateRegister(TypeOf(field.Type));
                Add(instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(obj), LirOperand.Reg(zero), offsets[field], fieldSize));
            }

            var ctor = node.Constructor ?? FindInstanceConstructor(classType, node.Arguments);
            EmitInvoke(ctor, obj, node.Arguments);
            return obj;
        }

        /// <summary>阶段 2b：struct 值语义——深拷贝（alloc + vtable + 逐字段拷贝），防赋值引用残留。</summary>
        private LirVirtualRegister EmitCloneStructValue(LirVirtualRegister source, NamedTypeSymbol structType)
        {
            EnsureStructVTable(structType);
            var instructions = _builder.CurrentFunction.Instructions;
            var (offsets, instanceSize) = GetLayout(structType);
            var pointerSize = _isX64 ? 8 : 4;

            var sizeRegister = EmitConst(instanceSize);
            var copy = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(sizeRegister)));
            Add(instructions, new LirInstruction(LirOpCode.Call, copy, LirOperand.Runtime("Alloc"), LirOperand.Constant(0)));

            var vtable = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.LeaData, vtable, LirOperand.Data(NativeObjectModel.VTableKey(structType))));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(copy), LirOperand.Reg(vtable), 0, pointerSize));

            foreach (var field in NativeObjectModel.CollectInstanceFields(structType))
            {
                var fieldSize = NativeObjectModel.FieldSize(field.Type);
                var valueRegister = AllocateRegister(TypeOf(field.Type));
                Add(instructions, new LirInstruction(LirOpCode.Load, valueRegister, LirOperand.Reg(source), LirOperand.None, offsets[field], fieldSize));
                Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(copy), LirOperand.Reg(valueRegister), offsets[field], fieldSize));
            }

            return copy;
        }

        /// <summary>User struct (primitive/enum/ref excluded).</summary>
        private static bool IsUserStructType(TypeSymbol type)
            => type is NamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None };

        /// <summary>`var p: Point` / default value: allocate a zeroed struct (no ctor).</summary>
        private LirVirtualRegister EmitDefaultStructValue(NamedTypeSymbol structType)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            EnsureStructVTable(structType);
            var (offsets, instanceSize) = GetLayout(structType);
            var pointerSize = _isX64 ? 8 : 4;

            var sizeRegister = EmitConst(instanceSize);
            var obj = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(sizeRegister)));
            Add(instructions, new LirInstruction(LirOpCode.Call, obj, LirOperand.Runtime("Alloc"), LirOperand.Constant(0)));

            var vtable = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.LeaData, vtable, LirOperand.Data(NativeObjectModel.VTableKey(structType))));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(obj), LirOperand.Reg(vtable), 0, pointerSize));

            foreach (var field in NativeObjectModel.CollectInstanceFields(structType))
            {
                var fieldSize = NativeObjectModel.FieldSize(field.Type);
                var zero = AllocateRegister(TypeOf(field.Type));
                Add(instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
                Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(obj), LirOperand.Reg(zero), offsets[field], fieldSize));
            }

            return obj;
        }

        /// <summary>Zero-fill each element with a fresh default struct object.</summary>
        private void EmitFillDefaultStructElements(List<LirInstruction> instructions, LirVirtualRegister array, LirVirtualRegister length, NamedTypeSymbol structType, int elementSize)
        {
            var index = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, index, LirOperand.Constant(0)));
            var loop = AllocLabel();
            var done = AllocLabel();
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(loop)));
            Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(index), LirOperand.Reg(length)));
            Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.AboveOrEqual), LirOperand.Label(done)));

            var value = EmitDefaultStructValue(structType);
            var offset = AllocateRegister(LirType.I64);
            Add(instructions, new LirInstruction(LirOpCode.Mov, offset, LirOperand.Reg(index)));
            EmitScaleOffset(instructions, offset, elementSize);
            var address = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Lea, address, LirOperand.Reg(array), LirOperand.None, NativeObjectModel.ArrayElementOffset, 0));
            Add(instructions, new LirInstruction(LirOpCode.Add, address, LirOperand.Reg(address), LirOperand.Reg(offset)));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(address), LirOperand.Reg(value), 0, elementSize));

            Add(instructions, new LirInstruction(LirOpCode.Add, index, LirOperand.Reg(index), LirOperand.Constant(1)));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(loop)));
            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(done)));
        }

        /// <summary>Register vtable data for structs only referenced as values (no `new`).</summary>
        private void EnsureStructVTable(NamedTypeSymbol structType)
        {
            _liveClasses.Add(structType);
        }

        /// <summary>True when the expression is a null literal (possibly wrapped in a conversion).</summary>
        private static bool IsNullStructLiteral(BoundExpression expression)
        {
            var current = expression;
            while (current is BoundConversionExpression conversion)
            {
                current = conversion.Expression;
            }

            return current is BoundLiteralExpression literal && literal.Value == null;
        }

        /// <summary>M4：`base(...)`/`this(...)` 构造链（ctor 体已由绑定前缀注入，this 即隐藏首参）。null = 链到 Object：no-op。</summary>
        private LirVirtualRegister EmitConstructorChainExpression(BoundConstructorChainExpression node)
        {
            if (node.Constructor == null)
            {
                return VoidResult();
            }

            if (_builder.ThisRegister == null)
            {
                throw new Exception("constructor chain outside constructor context");
            }

            EmitInvoke(node.Constructor, _builder.ThisRegister, node.Arguments);
            return VoidResult();
        }

        private static FunctionSymbol FindInstanceConstructor(NamedTypeSymbol classType, ImmutableArray<BoundExpression> arguments)
        {
            // 无节点携带（序列化/重写路径）时按实参个数+类型回退匹配；仅一个候选直接返回
            FunctionSymbol? arityMatch = null;
            foreach (var method in classType.Methods)
            {
                if (!method.IsConstructor || method.IsStatic)
                {
                    continue;
                }

                if (method.Parameters.Length != arguments.Length)
                {
                    continue;
                }

                if (arityMatch == null && arguments.Length == 0)
                {
                    arityMatch = method;
                    continue;
                }

                var same = true;
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (arguments[i].Type != method.Parameters[i].Type)
                    {
                        same = false;
                        break;
                    }
                }

                if (same)
                {
                    return method;
                }
            }

            if (arityMatch != null)
            {
                return arityMatch;
            }

            throw new Exception($"Class {classType.FullName} has no matching constructor for {arguments.Length} argument(s).");
        }

        /// <summary>类实例布局缓存（偏移按继承链基类在前计算）。</summary>
        private (Dictionary<FieldSymbol, int> Offsets, int InstanceSize) GetLayout(NamedTypeSymbol classType)
        {
            if (!_layoutCache.TryGetValue(classType, out var layout))
            {
                layout = NativeObjectModel.BuildLayout(classType);
                _layoutCache.Add(classType, layout);
            }

            return layout;
        }

        /// <summary>
        /// 函数值对象（6e-M22 C4-c）：`[0]=typeId 占位 0 [ps]=函数地址 [2ps]=环境槽(接收者/0)`。
        /// 函数地址经数据项间接取（复用 vtable 槽的数据→代码绝对重定位机制）：
        /// `__fnptr_&lt;IrName&gt;` = VTable 记录(typeId=0, 单槽)，槽内容为该函数绝对地址，偏移 8+ps。
        /// 静态目标（无 this 槽）经 `EnsureStaticThunk` 适配为统一 env-first 形态。
        /// </summary>
        private LirVirtualRegister EmitFunctionValueExpression(BoundFunctionValueExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var pointerSize = _isX64 ? 8 : 4;
            var function = node.Function;

            var environmentFirst = node.Receiver != null ||
                                   function.IsLambda ||
                                   HasThisParameter(function);
            var targetIr = environmentFirst
                ? _functionMap[function]
                : EnsureStaticThunk(function);

            var key = "__fnptr_" + targetIr.Name;
            _irProgram.AddData(LirDataItem.VTable(key, 0, _irProgram.InternString(function.Name), new[] { targetIr.Name }));

            // obj = Alloc(pointerSize * 3)
            var sizeRegister = EmitConst(pointerSize * 3);
            var obj = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(sizeRegister)));
            Add(instructions, new LirInstruction(LirOpCode.Call, obj, LirOperand.Runtime("Alloc"), LirOperand.Constant(0)));

            // [0] typeId 槽占位 0（函数值不参与虚分派）
            var zero = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, zero, LirOperand.Constant(0)));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(obj), LirOperand.Reg(zero), 0, 4));

            // [ps] 函数地址：LeaData 地址表 → Load 解引用
            var table = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.LeaData, table, LirOperand.Data(key)));
            var functionPointer = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, functionPointer, LirOperand.Reg(table), LirOperand.None, 8 + pointerSize, pointerSize));
            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(obj), LirOperand.Reg(functionPointer), pointerSize, pointerSize));

            // [2ps] 环境槽：实例方法组 = 接收者；静态/lambda = 0
            LirVirtualRegister environment;
            if (node.Receiver != null)
            {
                environment = EmitExpression(node.Receiver);
                if (_builder.CurrentFunction.RegisterSize(environment) < 8)
                {
                    environment = WidenTo8(environment);
                }
            }
            else if (node.EnvironmentClass != null)
            {
                // 6e-M22 C5：捕获闭包——环境槽 = 当前函数的环境对象
                environment = _builder.ClosureRegister ?? throw new Exception("closure lambda created outside environment scope");
            }
            else
            {
                environment = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.Const, environment, LirOperand.Constant(0)));
            }

            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(obj), LirOperand.Reg(environment), pointerSize * 2, pointerSize));
            return obj;
        }

        /// <summary>
        /// 静态目标的 env 适配器（6e-M22 C4-c）：合成 `__thunk_&lt;IrName&gt;(env, p...) → fn(p...)`，
        /// 丢弃首槽环境值后尾调真实函数——使静态目标与实例方法组/lambda 共享统一 env-first 调用约定。
        /// </summary>
        private LirFunction EnsureStaticThunk(FunctionSymbol function)
        {
            if (_staticThunks.TryGetValue(function, out var existing))
            {
                return existing;
            }

            var realIr = _functionMap[function];
            var thunk = new LirFunction("__thunk_" + FunctionIrName(function), new List<LirParameter>())
            {
                ReturnSize = ReturnSize(function.ReturnType),
            };
            thunk.EndLabelId = AllocLabel();

            var savedCurrent = _builder.CurrentFunction;
            _builder.CurrentFunction = thunk;
            var instr = thunk.Instructions;

            // 从自身帧加载原参数：env@0，p_i @ 8 + (x64 ? 8i : Σ 前序尺寸)
            var paramRegisters = new List<LirVirtualRegister>();
            for (var i = 0; i < function.Parameters.Length; i++)
            {
                int offset;
                if (_isX64)
                {
                    offset = 8 + 8 * i;
                }
                else
                {
                    offset = 8;
                    for (var j = 0; j < i; j++)
                    {
                        offset += ReturnSize(function.Parameters[j].Type);
                    }
                }

                var register = AllocateRegister(TypeOf(function.Parameters[i].Type));
                Add(instr, new LirInstruction(LirOpCode.InitParam, register, LirOperand.Constant(offset)));
                paramRegisters.Add(register);
            }

            var totalBytes = ParamsTotalBytes(function, function.Parameters.Length);
            Add(instr, new LirInstruction(LirOpCode.ReserveArgs, LirOperand.Constant(totalBytes)));

            for (var i = function.Parameters.Length - 1; i >= 0; i--)
            {
                Add(instr, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(ParamByteOffset(function, i, function.Parameters.Length)), LirOperand.Reg(paramRegisters[i])));
            }

            LirVirtualRegister? result = function.ReturnType == TypeSymbol.Void ? null : AllocateRegister(TypeOf(function.ReturnType));
            Add(instr, new LirInstruction(LirOpCode.Call, result, LirOperand.Func(realIr), LirOperand.Constant(0)));
            Add(instr, new LirInstruction(LirOpCode.FreeArgs, LirOperand.Constant(totalBytes)));

            // 返回值走 StoreRet/Ret 固定槽（[rbp-slot]），与 EmitFunction 收尾同构
            if (result != null)
            {
                Add(instr, new LirInstruction(LirOpCode.StoreRet, LirOperand.Reg(result)));
            }

            Add(instr, new LirInstruction(LirOpCode.Ret, LirOperand.Label(thunk.EndLabelId)));

            _builder.CurrentFunction = savedCurrent;

            _irProgram.Functions.Add(thunk);
            _staticThunks[function] = thunk;
            return thunk;
        }

        /// <summary>间接调用（6e-M22 C4-c）：加载 fnptr/env → 参数区(this=env@0 + 实参) → CallReg。签名形状取自被调者静态函数类型。</summary>
        private LirVirtualRegister EmitInvocationExpression(BoundInvocationExpression node)
        {
            if (node.Callee.Type is NamedTypeSymbol { TypeKind: TypeKind.Delegate })
            {
                return EmitDelegateInvocation(node);
            }

            var instructions = _builder.CurrentFunction.Instructions;
            var pointerSize = _isX64 ? 8 : 4;
            var functionType = node.Callee.Type switch
            {
                FunctionTypeSymbol ft => ft,
                NamedTypeSymbol { TypeKind: TypeKind.Delegate } dc => dc.DelegateSignature()!,
                _ => throw new Exception($"Unexpected callee type {node.Callee.Type}"),
            };

            var callee = EmitExpression(node.Callee);

            var functionPointer = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, functionPointer, LirOperand.Reg(callee), LirOperand.None, pointerSize, pointerSize));

            var environment = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, environment, LirOperand.Reg(callee), LirOperand.None, pointerSize * 2, pointerSize));

            // 参数区：this(env, 8B) + 实参（x64 每参 8；x86 按 ReturnSize 累计）——与 InvokeVirtualSlot 同构
            var argumentOffsets = new int[node.Arguments.Length];
            var running = 8;
            for (var i = 0; i < node.Arguments.Length; i++)
            {
                argumentOffsets[i] = running;
                running += _isX64 ? 8 : ReturnSize(functionType.ParameterTypes[i]);
            }

            Add(instructions, new LirInstruction(LirOpCode.ReserveArgs, LirOperand.Constant(running)));
            Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(0), LirOperand.Reg(environment)));

            for (var i = node.Arguments.Length - 1; i >= 0; i--)
            {
                var value = EmitExpression(node.Arguments[i]);
                Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(argumentOffsets[i]), LirOperand.Reg(value)));
            }

            var returnType = functionType.ReturnType;
            LirVirtualRegister? result = returnType == TypeSymbol.Void ? null : AllocateRegister(TypeOf(returnType));
            Add(instructions, new LirInstruction(LirOpCode.CallReg, result, LirOperand.None, LirOperand.Reg(functionPointer)));
            Add(instructions, new LirInstruction(LirOpCode.FreeArgs, LirOperand.Constant(running)));

            return result ?? VoidResult();
        }

        /// <summary>6e-M22 M5：委托对象调用 = 快照遍历 list 数组逐个调用（非 void 取最后返回；空列表 → 0）。</summary>
        private LirVirtualRegister EmitDelegateInvocation(BoundInvocationExpression node)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var pointerSize = _isX64 ? 8 : 4;
            var functionType = ((NamedTypeSymbol)node.Callee.Type).DelegateSignature()!;

            var callee = EmitExpression(node.Callee);
            var list = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, list, LirOperand.Reg(callee), LirOperand.None, NativeObjectModel.HeaderBytes, pointerSize));
            var length = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Load, length, LirOperand.Reg(list), LirOperand.None, NativeObjectModel.ArrayLengthOffset, 4));

            // 参数区：this(env, 8B) + 实参（x64 每参 8；x86 按 ReturnSize 累计）——与 fnty 间接调用同构
            var argumentOffsets = new int[node.Arguments.Length];
            var running = 8;
            for (var i = 0; i < node.Arguments.Length; i++)
            {
                argumentOffsets[i] = running;
                running += _isX64 ? 8 : ReturnSize(functionType.ParameterTypes[i]);
            }

            // 实参求值一次（右→左），循环内每轮重复填参（同 fnty 路径副作用顺序）
            var argumentRegisters = new LirVirtualRegister[node.Arguments.Length];
            for (var i = node.Arguments.Length - 1; i >= 0; i--)
            {
                argumentRegisters[i] = EmitExpression(node.Arguments[i]);
            }
            Add(instructions, new LirInstruction(LirOpCode.ReserveArgs, LirOperand.Constant(running)));

            var returnType = functionType.ReturnType;
            var result = returnType == TypeSymbol.Void ? null : AllocateRegister(TypeOf(returnType));
            if (returnType != TypeSymbol.Void)
            {
                // 空列表（已退订至空）→ 返回 0（对齐 Evaluator 快照遍历空列表结果）
                Add(instructions, new LirInstruction(LirOpCode.Const, result!, LirOperand.Constant(0)));
            }

            var index = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Const, index, LirOperand.Constant(0)));
            var loop = AllocLabel();
            var done = AllocLabel();

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(loop)));
            Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(index), LirOperand.Reg(length)));
            Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.AboveOrEqual), LirOperand.Label(done)));

            var elementOffset = AllocateRegister(4);
            Add(instructions, new LirInstruction(LirOpCode.Mov, elementOffset, LirOperand.Reg(index)));
            Add(instructions, new LirInstruction(LirOpCode.Shl, elementOffset, LirOperand.Reg(elementOffset), LirOperand.Constant(3)));
            var elementAddress = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Lea, elementAddress, LirOperand.Reg(list), LirOperand.None, NativeObjectModel.ArrayElementOffset, 0));
            Add(instructions, new LirInstruction(LirOpCode.Add, elementAddress, LirOperand.Reg(elementAddress), LirOperand.Reg(elementOffset)));

            var fnValue = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, fnValue, LirOperand.Reg(elementAddress), LirOperand.None, 0, pointerSize));
            var functionPointer = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, functionPointer, LirOperand.Reg(fnValue), LirOperand.None, pointerSize, pointerSize));
            var environment = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, environment, LirOperand.Reg(fnValue), LirOperand.None, pointerSize * 2, pointerSize));

            Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(0), LirOperand.Reg(environment)));
            for (var i = 0; i < node.Arguments.Length; i++)
            {
                Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(argumentOffsets[i]), LirOperand.Reg(argumentRegisters[i])));
            }
            Add(instructions, new LirInstruction(LirOpCode.CallReg, result, LirOperand.None, LirOperand.Reg(functionPointer)));

            Add(instructions, new LirInstruction(LirOpCode.Add, index, LirOperand.Reg(index), LirOperand.Constant(1)));
            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(loop)));

            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(done)));
            Add(instructions, new LirInstruction(LirOpCode.FreeArgs, LirOperand.Constant(running)));
            return result ?? VoidResult();
        }

        private LirVirtualRegister EmitMemberCallExpression(BoundMemberCallExpression node)
        {
            if (node.Method?.BuiltinKind != null)
            {
                if (!node.Method.IsStatic)
                {
                    // M4c：Object/Type 内建实例方法（receiver 独立于参数）
                    return EmitObjectFaceInstanceCall(node);
                }

                return EmitBuiltinCall(node.Method, node.Arguments);
            }

            // 静态容器类/facade 降级方法调用（6e-M18 + M2-b：receiver 前置首参）：
            // 统一按用户函数/extern 调用发射，跳过实例表达式
            if (node.Method != null && node.Method.IsStatic)
            {
                // extern 类方法（6e-M17 Step 4）：`Kernel32.GetTickCount()` → 导入表符号
                if (node.Method.IsExtern)
                {
                    return EmitExternCall(node.Method, node.Arguments);
                }

                return EmitFunctionCall(node.Method, node.Arguments);
            }

            // 特殊内建：string.substring（Method 为 null 的历史形状，先于实例分派）
            if (node.Method == null)
            {
                var instructions = _builder.CurrentFunction.Instructions;
                var target = EmitExpression(node.Expression);
                var start = EmitExpression(node.Arguments[0]);
                var count = EmitExpression(node.Arguments[1]);

                if (node.Expression.Type == TypeSymbol.String && node.Identifier == "substring")
                {
                    var result = AllocateRegister(LirType.Addr);
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(target)));
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(1), LirOperand.Reg(start)));
                    Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(2), LirOperand.Reg(count)));
                    Add(instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime("Substring"), LirOperand.Constant(0)));
                    return result;
                }

                throw new Exception($"Unexpected member call {node.Identifier}");
            }

            // M4：用户类实例方法——base./非虚直调；virtual/override 经 vtable 虚分派
            var method = node.Method;
            var receiver = EmitExpression(node.Expression);

            var isVirtualDispatch = !node.IsBase && (method.IsVirtual || method.IsOverride);
            if (isVirtualDispatch)
            {
                var functionPointer = EmitLoadVirtualFunctionPointer(receiver, method);
                return EmitInvoke(method, receiver, node.Arguments, indirectFunction: functionPointer);
            }

            return EmitInvoke(method, receiver, node.Arguments);
        }

        /// <summary>M4：加载 receiver 具体类的 vtable 槽函数指针（mov vt=[obj] → mov fn=[vt+8+ps·(slot+1)]）。</summary>
        private LirVirtualRegister EmitLoadVirtualFunctionPointer(LirVirtualRegister receiver, FunctionSymbol method)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var root = NativeObjectModel.VirtualRoot(method);
            if (!_virtualSlots.TryGetValue(root, out var slot))
            {
                // 库形态（如 System.UI.Native.dll）：调用点所在类型只以形参/字段出现、本模块无 new 实例，
                // 存活类集合不含其声明链，AssignVirtualSlots 未登记该虚根。
                // 追加到末尾（不影响既有槽号）；消费方模块须按同一槽序（跨模块虚槽表统一为 S3 前置项）。
                slot = _nextVirtualSlot;
                _nextVirtualSlot = _nextVirtualSlot + 1;
                _virtualSlots.Add(root, slot);
            }

            var pointerSize = _isX64 ? 8 : 4;

            var vtable = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, vtable, LirOperand.Reg(receiver), LirOperand.None, 0, pointerSize));

            var functionPointer = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, functionPointer, LirOperand.Reg(vtable), LirOperand.None, 8 + pointerSize * (slot + 1), pointerSize));
            return functionPointer;
        }

        // ------------------------------------------------------------------
        // M4c：System.Object / System.Type 内建成员面（native）
        // 类 receiver → 固定槽虚分派（override 经槽内容天然生效）；base. → 运行时默认实现直调；
        // 基元 receiver → 对应运行时原语；Type 值（vtable 记录指针）→ 名字字段读取。
        // ------------------------------------------------------------------

        private LirVirtualRegister EmitObjectFaceInstanceCall(BoundMemberCallExpression node)
        {
            var kind = node.Method!.BuiltinKind!.Value;
            var receiverType = node.Expression.Type;

            switch (kind)
            {
                case BuiltinKind.TypeFullName:
                {
                    // Type 值即 vtable 记录指针：[8] = 类型全名字符串
                    var typeValue = EmitExpression(node.Expression);
                    return EmitLoadPointerField(typeValue, 8);
                }

                case BuiltinKind.TypeName:
                {
                    // Name = TypeSimpleName(FullName)——与 IL 组合语义一致（无点回退全名）
                    var typeValue = EmitExpression(node.Expression);
                    var fullName = EmitLoadPointerField(typeValue, 8);
                    var simple = AllocateRegister(LirType.Addr);
                    Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(fullName)));
                    Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Call, simple, LirOperand.Runtime("TypeSimpleName"), LirOperand.Constant(0)));
                    return simple;
                }

                case BuiltinKind.ObjectGetType:
                {
                    var receiver = EmitExpression(node.Expression);
                    if (receiverType is NamedTypeSymbol { IsValueType: false } userClass && receiverType != TypeSymbol.String && !userClass.IsFacadeClass)
                    {
                        // 用户类：对象头 [0] 即具体类 vtable（= System.Type 实例）
                        return EmitLoadPointerField(receiver, 0);
                    }

                    // 基元/string/facade：伪记录（System.Int32 等）作为 Type 对象
                    return EmitPseudoVTable(FacadeFullNameOfType(receiverType));
                }

                case BuiltinKind.ObjectToString:
                {
                    var receiver = EmitExpression(node.Expression);

                    if (receiverType == TypeSymbol.String)
                    {
                        return receiver; // 字符串值自身即表示
                    }

                    if (receiverType == NamedTypeSymbol.SystemType)
                    {
                        // M4c：Type 值（vtable 记录指针）——名字字段读取。不走槽分派：
                        // 槽 0 可能是用户 override（期望对象 this），对记录指针调用会踩字段布局。
                        // 运行时默认读 [[x]+8] 与 IL(RuntimeType.ToString)/Evaluator 三后端一致。
                        return EmitStackRuntimeCall("ObjectToString", 8, receiver);
                    }

                    if (receiverType is NamedTypeSymbol { IsValueType: false } cls && receiverType != TypeSymbol.String && !cls.IsFacadeClass)
                    {
                        if (node.IsBase)
                        {
                            return EmitRuntimeCall1("ObjectToString", receiver);
                        }

                        return InvokeVirtualSlot(cls, NativeObjectModel.SlotToString, receiver, node.Arguments);
                    }

                    return EmitPrimitiveToString(receiverType, receiver);
                }

                case BuiltinKind.ObjectGetHashCode:
                {
                    var receiver = EmitExpression(node.Expression);

                    if (receiverType == NamedTypeSymbol.SystemType)
                    {
                        return EmitStackRuntimeCall("ObjectGetHashCode", 4, WidenTo8(receiver));
                    }

                    if (receiverType is NamedTypeSymbol { IsValueType: false } hcls && receiverType != TypeSymbol.String && !hcls.IsFacadeClass)
                    {
                        if (node.IsBase)
                        {
                            return EmitRuntimeCall1("ObjectGetHashCode", receiver);
                        }

                        return InvokeVirtualSlot(hcls, NativeObjectModel.SlotGetHashCode, receiver, node.Arguments);
                    }

                    // 值类型（基元/枚举）GetHashCode = 值位模式（C# Int32.GetHashCode 返回值本身）。
                    // 不解引用裸值——运行时 ObjectGetHashCode 期望对象指针（读 [x] 会踩数据地址）。
                    if (receiverType.IsPrimitiveValueType || receiverType is NamedTypeSymbol { TypeKind: TypeKind.Enum })
                    {
                        return EmitLowDword(receiver);
                    }

                    return EmitRuntimeCall1("ObjectGetHashCode", receiver);
                }

                case BuiltinKind.ObjectEquals:
                {
                    var receiver = EmitExpression(node.Expression);

                    if (receiverType == NamedTypeSymbol.SystemType)
                    {
                        var typeOther = EmitExpression(node.Arguments[0]);
                        return EmitStackRuntimeCall("ObjectEquals", 4, WidenTo8(receiver), WidenTo8(typeOther));
                    }

                    if (receiverType is NamedTypeSymbol { IsValueType: false } ecl && receiverType != TypeSymbol.String && !ecl.IsFacadeClass)
                    {
                        if (node.IsBase)
                        {
                            var baseOther = EmitExpression(node.Arguments[0]);
                            return EmitRuntimeCall2("ObjectEquals", receiver, baseOther);
                        }

                        return InvokeVirtualSlot(ecl, NativeObjectModel.SlotEquals, receiver, node.Arguments);
                    }

                    // 基元/string：string×string 走内容比较，其余按位比较（any 位模式直读，不解引用）
                    if (receiverType == TypeSymbol.String && node.Arguments[0].Type == TypeSymbol.String)
                    {
                        var other = EmitExpression(node.Arguments[0]);
                        return EmitRuntimeBinaryValues(receiver, other, "StrEquals", invert: false);
                    }

                    // 值类型（基元/枚举）Equals = 位比较（Cmp+Setcc，对齐 int==int 语义）。
                    // 参数剥掉向 any 的装箱转换取源值，避免 ObjectEquals 运行时解引用原始值。
                    if (receiverType.IsPrimitiveValueType || receiverType is NamedTypeSymbol { TypeKind: TypeKind.Enum })
                    {
                        var argExpression = node.Arguments[0];
                        while (argExpression is BoundConversionExpression conversion)
                        {
                            argExpression = conversion.Expression;
                        }

                        var sourceOther = EmitExpression(argExpression);
                        var eqReceiver = receiver;
                        if (_builder.CurrentFunction.RegisterSize(eqReceiver) < 8)
                        {
                            eqReceiver = WidenTo8(eqReceiver);
                        }

                        if (_builder.CurrentFunction.RegisterSize(sourceOther) < 8)
                        {
                            sourceOther = WidenTo8(sourceOther);
                        }

                        var eqResult = AllocateRegister(4);
                        Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(eqReceiver), LirOperand.Reg(sourceOther)));
                        Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Setcc, eqResult, LirOperand.Constant((int)LirCond.Equal)));
                        return eqResult;
                    }

                    var widenedReceiver = receiver;
                    var otherValue = node.Arguments.Length > 0 ? EmitExpression(node.Arguments[0]) : EmitConst(0);
                    if (_builder.CurrentFunction.RegisterSize(widenedReceiver) < 8)
                    {
                        widenedReceiver = WidenTo8(widenedReceiver);
                    }

                    if (_builder.CurrentFunction.RegisterSize(otherValue) < 8)
                    {
                        otherValue = WidenTo8(otherValue);
                    }

                    return EmitRuntimeBinaryValues(widenedReceiver, otherValue, "ObjectEquals", invert: false);
                }

                default:
                    throw new Exception($"Unexpected object face builtin kind: {kind}");
            }
        }

        /// <summary>用户类 receiver 的固定槽分派（ToString/GetHashCode/Equals）。extraArguments 为 Equals 的实参。</summary>
        private LirVirtualRegister InvokeVirtualSlot(NamedTypeSymbol classType, int slotIndex, LirVirtualRegister receiver, ImmutableArray<BoundExpression> extraArguments)
        {
            var instructions = _builder.CurrentFunction.Instructions;
            var pointerSize = _isX64 ? 8 : 4;

            var vtable = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, vtable, LirOperand.Reg(receiver), LirOperand.None, 0, pointerSize));

            var functionPointer = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.Load, functionPointer, LirOperand.Reg(vtable), LirOperand.None, 8 + pointerSize * (slotIndex + 1), pointerSize));

            // 参数区：this(8) + 实参（x64 每参 8；x86 按 ReturnSize 累计）
            var argumentOffsets = new int[extraArguments.Length];
            var running = 8;
            for (var i = 0; i < extraArguments.Length; i++)
            {
                argumentOffsets[i] = running;
                running += _isX64 ? 8 : ReturnSize(extraArguments[i].Type);
            }

            Add(instructions, new LirInstruction(LirOpCode.ReserveArgs, LirOperand.Constant(running)));
            Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(0), LirOperand.Reg(receiver)));

            for (var i = extraArguments.Length - 1; i >= 0; i--)
            {
                var value = EmitExpression(extraArguments[i]);
                Add(instructions, new LirInstruction(LirOpCode.StoreArg, LirOperand.Constant(argumentOffsets[i]), LirOperand.Reg(value)));
            }

            var resultSize = slotIndex == NativeObjectModel.SlotToString ? 8 : 4;
            var result = AllocateRegister(slotIndex == NativeObjectModel.SlotToString ? LirType.Addr : LirType.I32);
            Add(instructions, new LirInstruction(LirOpCode.CallReg, result, LirOperand.None, LirOperand.Reg(functionPointer)));
            Add(instructions, new LirInstruction(LirOpCode.FreeArgs, LirOperand.Constant(running)));
            return result;
        }

        private LirVirtualRegister EmitLoadPointerField(LirVirtualRegister baseRegister, int offset)
        {
            var result = AllocateRegister(LirType.Addr);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Load, result, LirOperand.Reg(baseRegister), LirOperand.None, offset, _isX64 ? 8 : 4));
            return result;
        }

        /// <summary>M4c：基元/伪记录 vtable（System.Type 对象），typeId=-1 表示自引用头。</summary>
        private LirVirtualRegister EmitPseudoVTable(string fullName)
        {
            EnsurePseudoVTable(fullName);
            var vtable = AllocateRegister(LirType.Addr);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.LeaData, vtable, LirOperand.Data(NativeObjectModel.PseudoVTableKey(fullName))));
            return vtable;
        }

        /// <summary>注册伪 vtable 数据项（幂等；box 值类型与 is/as 判定共用）。</summary>
        private void EnsurePseudoVTable(string fullName)
        {
            var key = NativeObjectModel.PseudoVTableKey(fullName);
            if (_pseudoVTableKeys.Add(key))
            {
                // Boxed.* 伪记录的名字去壳（`System.Int32` 而非 `Boxed.System.Int32`），
                // 使 GetType().FullName / Type 值命名与 IL/Evaluator（真实 CLR 类型名）对齐；
                // is/as 判定只读 key（$vt:Boxed.*）不受影响。
                var displayName = fullName.StartsWith("Boxed.", StringComparison.Ordinal)
                    ? fullName.Substring("Boxed.".Length)
                    : fullName;
                _irProgram.AddData(LirDataItem.VTable(key, -1, _irProgram.InternString(displayName), NativeObjectModel.ObjectSlotFunctions));
            }
        }

        /// <summary>类型对应的封装类全名（伪 vtable 名字来源）。</summary>
        private static string FacadeFullNameOfType(TypeSymbol type)
        {
            if (type == NamedTypeSymbol.SystemType)
            {
                return "System.Type";
            }

            if (type.ElementType != null)
            {
                return "System.Array";
            }

            switch (type.Name)
            {
                case "i32": return "System.Int32";
                case "i64": return "System.Int64";
                case "f64": return "System.Double";
                case "bool": return "System.Boolean";
                case "char": return "System.Char";
                case "u8": return "System.Byte";
                case "i8": return "System.SByte";
                case "i16": return "System.Int16";
                case "u16": return "System.UInt16";
                case "u32": return "System.UInt32";
                case "u64": return "System.UInt64";
                case "f32": return "System.Single";
                case "string": return "System.String";
            }

            if (type is NamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                return enumType.FullName;
            }

            if (type is NamedTypeSymbol classType)
            {
                return classType.FullName;
            }

            return type.Name;
        }

        /// <summary>基元 ToString 分发（facade 未覆盖时的回退路径）。</summary>
        private LirVirtualRegister EmitPrimitiveToString(TypeSymbol type, LirVirtualRegister value)
        {
            var instructions = _builder.CurrentFunction.Instructions;

            if (type == TypeSymbol.Boolean)
            {
                return EmitSelectString("True", "False", value);
            }

            if (type == TypeSymbol.Double)
            {
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("DoubleToString"), LirOperand.Constant(0)));
                return text;
            }

            if (type == TypeSymbol.Float)
            {
                var asDouble = AllocateRegister(LirType.F64);
                Add(instructions, new LirInstruction(LirOpCode.FCvtSSD, asDouble, LirOperand.Reg(value)));
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(asDouble)));
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("DoubleToString"), LirOperand.Constant(0)));
                return text;
            }

            if (type == TypeSymbol.Int64 || type == TypeSymbol.UInt64)
            {
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.SetArg64, LirOperand.Constant(0), LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("Int64ToString"), LirOperand.Constant(0)));
                return text;
            }

            if (type == TypeSymbol.Char)
            {
                var text = AllocateRegister(LirType.Addr);
                Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
                Add(instructions, new LirInstruction(LirOpCode.Call, text, LirOperand.Runtime("CharToString"), LirOperand.Constant(0)));
                return text;
            }

            // int/uint/sbyte/short/ushort/byte/enum：32 位规范值
            var intText = AllocateRegister(LirType.Addr);
            Add(instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(value)));
            Add(instructions, new LirInstruction(LirOpCode.Call, intText, LirOperand.Runtime("IntToString"), LirOperand.Constant(0)));
            return intText;
        }

        /// <summary>单参运行时调用（栈 ABI，M4；8 字节槽读取场景由调用方先 WidenTo8）。</summary>
        private LirVirtualRegister EmitRuntimeCall1(string runtimeName, LirVirtualRegister value)
            => EmitStackRuntimeCall(runtimeName, 8, value);

        private LirVirtualRegister EmitRuntimeCall2(string runtimeName, LirVirtualRegister first, LirVirtualRegister second)
            => EmitStackRuntimeCall(runtimeName, 4, first, second);

        /// <summary>求值并把窄于 8 字节的值零扩展（ObjectGetHashCode 等按 8 字节槽读取的场景）。</summary>
        private LirVirtualRegister EmitWidenedArgument(BoundExpression expression)
        {
            var value = EmitExpression(expression);
            return _builder.CurrentFunction.RegisterSize(value) < 8 ? WidenTo8(value) : value;
        }

        private LirVirtualRegister WidenTo8(LirVirtualRegister value)
        {
            var widened = AllocateRegister(LirType.I64);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Movzx64, widened, LirOperand.Reg(value)));
            return widened;
        }

        /// <summary>取寄存器位模式的低 32 位（mov 到 4 字节寄存器即截断高半，对齐值类型 GetHashCode 位语义）。</summary>
        private LirVirtualRegister EmitLowDword(LirVirtualRegister value)
        {
            var result = AllocateRegister(4);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Mov, result, LirOperand.Reg(value)));
            return result;
        }

        /// <summary>两个已求值寄存器的运行时布尔比较。StrEquals 保持寄存器 ABI；ObjectEquals 走栈 ABI（M4）。</summary>
        private LirVirtualRegister EmitRuntimeBinaryValues(LirVirtualRegister left, LirVirtualRegister right, string runtimeName, bool invert)
        {
            var result = AllocateRegister(4);
            if (runtimeName == "ObjectEquals")
            {
                result = EmitStackRuntimeCall(runtimeName, 4, left, right);
            }
            else
            {
                Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(0), LirOperand.Reg(left)));
                Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.SetArg, LirOperand.Constant(1), LirOperand.Reg(right)));
                Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Call, result, LirOperand.Runtime(runtimeName), LirOperand.Constant(0)));
            }

            if (invert)
            {
                Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Xor, result, LirOperand.Reg(result), LirOperand.Constant(1)));
            }

            return result;
        }

        /// <summary>M4c：Object.Equals(a,b)/Object.ReferenceEquals(a,b) 静态相等。双侧值类型 → 常量 false（装箱语义）；否则 ObjectEquals 指针比较。</summary>
        private LirVirtualRegister EmitObjectStaticEquality(ImmutableArray<BoundExpression> arguments)
        {
            static bool IsPureValue(BoundExpression expression)
            {
                // 解开装箱转换取原始操作数类型（参数已转换为 any，直接看类型恒非值）
                var current = expression;
                while (current is BoundConversionExpression conversion)
                {
                    current = conversion.Expression;
                }

                var type = current.Type;
                if (type is NamedTypeSymbol { TypeKind: TypeKind.Enum })
                {
                    return true;
                }

                if ((type is NamedTypeSymbol { IsValueType: false }) ||
                    (type is NamedTypeSymbol { TypeKind: TypeKind.Struct } && !type.IsPrimitiveValueType) ||
                    type.ElementType != null)
                {
                    return false;
                }

                return type != TypeSymbol.String && type != TypeSymbol.Object && type != TypeSymbol.Void && type != TypeSymbol.Error;
            }

            if (IsPureValue(arguments[0]) && IsPureValue(arguments[1]))
            {
                return EmitConst(0);
            }

            var left = EmitWidenedArgument(arguments[0]);
            var right = EmitWidenedArgument(arguments[1]);
            return EmitRuntimeBinaryValues(left, right, "ObjectEquals", invert: false);
        }

    }
}
