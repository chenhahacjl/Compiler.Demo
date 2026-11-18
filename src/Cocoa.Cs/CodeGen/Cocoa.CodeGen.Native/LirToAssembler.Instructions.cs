using System;
using System.Collections.Generic;
using System.Linq;
using Cocoa.CodeGen.Native.Assembler;
using Cocoa.CodeGen.Native.Assembler.X64;
using Cocoa.CodeGen.ObjectFormat.PE;

using Cocoa.CodeAnalysis;


using Cocoa.CodeGen.Native.Lir;

namespace Cocoa.CodeGen.Native
{
    /// <summary>
    /// IR 到 IAssembler 的映射。寄存器分配策略：每个虚拟寄存器 → 函数帧内唯一栈槽
    /// （slot k @ [rbp - 16 - slotSize*k]），物理寄存器（eax/ecx/edx…）仅作瞬时运算载体。
    /// 帧布局、参数传递、TEB 栈限检查、x64 16 字节对齐与现有 NativeCodeEmitter 完全一致。
    /// </summary>
    internal sealed partial class LirToAssembler
    {
        private void EmitInstruction(LirInstruction instruction)
        {
            switch (instruction.OpCode)
            {
                case LirOpCode.Const:
                    EmitConst(instruction);
                    break;
                case LirOpCode.Mov:
                    EmitMov(instruction);
                    break;
                case LirOpCode.Load:
                    EmitLoad(instruction);
                    break;
                case LirOpCode.LoadSlotField:
                    EmitLoadSlotField(instruction);
                    break;
                case LirOpCode.StoreSlotField:
                    EmitStoreSlotField(instruction);
                    break;
                case LirOpCode.Store:
                    EmitStore(instruction);
                    break;
                case LirOpCode.LeaData:
                    EmitLeaData(instruction);
                    break;
                case LirOpCode.Lea:
                    EmitLea(instruction);
                    break;
                case LirOpCode.LeaSlot:
                    EmitLeaSlot(instruction);
                    break;
                case LirOpCode.LeaVar:
                    EmitLeaVar(instruction);
                    break;
                case LirOpCode.InitParam:
                    EmitInitParam(instruction);
                    break;
                case LirOpCode.InitRegArg:
                    EmitInitRegArg(instruction);
                    break;
                case LirOpCode.Add:
                case LirOpCode.Sub:
                case LirOpCode.Imul:
                case LirOpCode.And:
                case LirOpCode.Or:
                case LirOpCode.Xor:
                    EmitBinary(instruction);
                    break;
                case LirOpCode.Idiv:
                    EmitIdiv(instruction);
                    break;
                case LirOpCode.Irem:
                    EmitIrem(instruction);
                    break;
                case LirOpCode.Udiv:
                    EmitUdiv(instruction);
                    break;
                case LirOpCode.Urem:
                    EmitUrem(instruction);
                    break;
                case LirOpCode.Neg:
                case LirOpCode.Not:
                    EmitUnary(instruction);
                    break;
                case LirOpCode.Shl:
                case LirOpCode.Shr:
                case LirOpCode.Sar:
                    EmitShift(instruction);
                    break;
                case LirOpCode.Cmp:
                case LirOpCode.CmpU:
                    EmitCmp(instruction);
                    break;
                case LirOpCode.Setcc:
                    EmitSetcc(instruction);
                    break;
                case LirOpCode.Call:
                    EmitCall(instruction);
                    break;
                case LirOpCode.CallReg:
                    EmitCallReg(instruction);
                    break;
                case LirOpCode.ReserveArgs:
                    EmitReserveArgs(instruction);
                    break;
                case LirOpCode.FreeArgs:
                    EmitFreeArgs(instruction);
                    break;
                case LirOpCode.StoreArg:
                    EmitStoreArg(instruction);
                    break;
                case LirOpCode.SetArg:
                    EmitSetArg(instruction);
                    break;
                case LirOpCode.SetArg64:
                    EmitSetArg64(instruction);
                    break;
                case LirOpCode.FConst:
                    EmitFConst(instruction);
                    break;
                case LirOpCode.FMov:
                    EmitFMove(instruction);
                    break;
                case LirOpCode.FAdd:
                case LirOpCode.FSub:
                case LirOpCode.FMul:
                case LirOpCode.FDiv:
                    EmitFBinary(instruction);
                    break;
                case LirOpCode.FNeg:
                    EmitFNeg(instruction);
                    break;
                case LirOpCode.FSqrt:
                case LirOpCode.FFloor:
                case LirOpCode.FCeiling:
                case LirOpCode.FTruncate:
                case LirOpCode.FRound:
                    EmitFUnary(instruction);
                    break;
                case LirOpCode.FCmp:
                    EmitFCmp(instruction);
                    break;
                case LirOpCode.FCvtSI:
                    EmitFCvtSI(instruction);
                    break;
                case LirOpCode.FCvtSD:
                    EmitFCvtSD(instruction);
                    break;
                case LirOpCode.FCvtSI64:
                    EmitFCvtSI64(instruction);
                    break;
                case LirOpCode.FCvtSD64:
                    EmitFCvtSD64(instruction);
                    break;
                case LirOpCode.FCvtDS:
                    EmitFCvtDS(instruction);
                    break;
                case LirOpCode.FCvtSSD:
                    EmitFCvtSSD(instruction);
                    break;
                case LirOpCode.FCvtSI64U:
                    EmitFCvtSI64U(instruction);
                    break;
                case LirOpCode.Movsx64:
                    EmitMovsx64(instruction);
                    break;
                case LirOpCode.Movzx64:
                    EmitMovzx64(instruction);
                    break;
                case LirOpCode.Trunc64:
                    EmitTrunc64(instruction);
                    break;
                case LirOpCode.StoreRet:
                    EmitStoreRet(instruction);
                    break;
                case LirOpCode.StackCheck:
                    EmitStackCheck();
                    break;
                case LirOpCode.SysCall:
                    EmitSysCall(instruction);
                    break;
                case LirOpCode.Syscall:
                    EmitLinuxSyscall(instruction);
                    break;
                case LirOpCode.Push:
                    EmitPush(instruction);
                    break;
                case LirOpCode.Pop:
                    EmitPop(instruction);
                    break;
                case LirOpCode.Nop:
                    _a.Nop();
                    break;
                case LirOpCode.SeqPoint:
                    break;
                default:
                    throw new Exception($"Unexpected IR opcode: {instruction.OpCode}");
            }
        }

        // ------------------------------------------------------------------
        // 数据移动
        // ------------------------------------------------------------------

        private void EmitConst(LirInstruction instruction)
        {
            if (RegisterSize(instruction.Dst!) == 8)
            {
                if (_isX64)
                {
                    _a.Mov(X64Register.RAX, instruction.A.Imm);
                }
                else
                {
        // 数据移动
                    var slot = GetSlotOffset(instruction.Dst!);
                    var low = unchecked((int)instruction.A.Imm);
                    var high = unchecked((int)(instruction.A.Imm >> 32));
                    if (high == 0)
                    {
                        _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot - 4), 0);
                        _a.Mov(X64Size.Dword, X64Register.EAX, low);
                        _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot), X64Register.EAX);
                    }
                    else
                    {
                        _a.Mov(X64Size.Dword, X64Register.EAX, high);
                        _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot - 4), X64Register.EAX);
                        _a.Mov(X64Size.Dword, X64Register.EAX, low);
                        _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot), X64Register.EAX);
                    }

                    return;
                }
            }
            else
            {
                _a.Mov(X64Size.Dword, X64Register.EAX, (int)instruction.A.Imm);
            }

            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        private void EmitMov(LirInstruction instruction)
        {
            var srcSize = RegisterSize(instruction.A.Register!);
            var dstSize = RegisterSize(instruction.Dst!);
            if (!_isX64 && srcSize == 8 && dstSize == 8)
            {
                // x86 无 64 位通用寄存器：8 字节寄存器分两次 32 位搬运到目标双槽
                var srcSlot = GetSlotOffset(instruction.A.Register!);
                var dstSlot = GetSlotOffset(instruction.Dst!);
                _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, srcSlot));
                _a.Mov(X64Size.Dword, X64Register.EDX, new X64MemoryOperand(X64Register.RBP, srcSlot - 4));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.ECX);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.EDX);
                return;
            }

            LoadSlot(X64Register.EAX, instruction.A.Register!, srcSize);
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        private void EmitLoad(LirInstruction instruction)
        {
            var baseSize = RegisterSize(instruction.A.Register!);
            var baseReg = baseSize == 8 ? X64Register.RAX : X64Register.EAX;
            LoadSlot(baseReg, instruction.A.Register!, baseSize);
            var operand = new X64MemoryOperand(baseReg, instruction.Offset);

            if (!_isX64 && instruction.ByteSize == 8)
            {
                // x86 无 64 位通用寄存器：8 字节寄存器分两次 32 位搬运到目标双槽
                var dstSlot = GetSlotOffset(instruction.Dst!);
                _a.Mov(X64Size.Dword, X64Register.ECX, operand);
                _a.Mov(X64Size.Dword, X64Register.EDX, new X64MemoryOperand(baseReg, instruction.Offset + 4));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.ECX);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.EDX);
                return;
            }

            if (instruction.ByteSize == 2)
            {
                _a.Movzx(X64Size.Word, X64Register.EAX, operand);
            }
            else if (instruction.ByteSize == 1)
            {
                _a.Movzx(X64Size.Byte, X64Register.EAX, operand);
            }
            else
            {
                _a.Mov(ToSize(instruction.ByteSize), X64Register.EAX, operand);
            }
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        /// <summary>对 <paramref name="instruction.A"/> 的槽内存（而非其指向的地址）按偏移直接读取。用于取 double 槽的低 dword 等标量位模式，避免把值当指针解引用。</summary>
        private void EmitLoadSlotField(LirInstruction instruction)
        {
            var operand = new X64MemoryOperand(X64Register.RBP, GetSlotOffset(instruction.A.Register!) + instruction.Offset);
            if (instruction.ByteSize == 2)
            {
                _a.Movzx(X64Size.Word, X64Register.EAX, operand);
            }
            else if (instruction.ByteSize == 1)
            {
                _a.Movzx(X64Size.Byte, X64Register.EAX, operand);
            }
            else
            {
                _a.Mov(ToSize(instruction.ByteSize), X64Register.EAX, operand);
            }

            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        /// <summary>把 <paramref name="instruction.B"/> 的值写入 <paramref name="instruction.A"/> 的槽内存（而非其指向的地址）的偏移处。用于把 double 的低/高 dword 拼进槽。</summary>
        private void EmitStoreSlotField(LirInstruction instruction)
        {
            LoadSlot(X64Register.EAX, instruction.B.Register!, RegisterSize(instruction.B.Register!));
            var operand = new X64MemoryOperand(X64Register.RBP, GetSlotOffset(instruction.A.Register!) + instruction.Offset);
            _a.Mov(ToSize(instruction.ByteSize), operand, X64Register.EAX);
        }

        private void EmitStore(LirInstruction instruction)
        {
            var baseSize = RegisterSize(instruction.A.Register!);
            var baseReg = baseSize == 8 ? X64Register.RAX : X64Register.EAX;
            LoadSlot(baseReg, instruction.A.Register!, baseSize);
            var operand = new X64MemoryOperand(baseReg, instruction.Offset);

            if (!_isX64 && instruction.ByteSize == 8)
            {
                var srcSlot = GetSlotOffset(instruction.B.Register!);
                _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, srcSlot));
                _a.Mov(X64Size.Dword, X64Register.EDX, new X64MemoryOperand(X64Register.RBP, srcSlot - 4));
                _a.Mov(X64Size.Dword, operand, X64Register.ECX);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(baseReg, instruction.Offset + 4), X64Register.EDX);
                return;
            }

            LoadSlot(X64Register.ECX, instruction.B.Register!, RegisterSize(instruction.B.Register!));
            _a.Mov(ToSize(instruction.ByteSize), operand, X64Register.ECX);
        }

        private void EmitLeaData(LirInstruction instruction)
        {
            var key = (string)instruction.A.Symbol!;
            _a.LeaRip(X64Register.RAX, _dataSymbols[key]);
            StoreSlot(instruction.Dst!, X64Register.RAX);
        }

        private void EmitLea(LirInstruction instruction)
        {
            var size = RegisterSize(instruction.A.Register!);
            var reg = size == 8 ? X64Register.RAX : X64Register.EAX;
            LoadSlot(reg, instruction.A.Register!, size);
            _a.Add(size == 8 ? X64Size.Qword : X64Size.Dword, reg, instruction.Offset);
            StoreSlot(instruction.Dst!, reg);
        }

        private void EmitLeaSlot(LirInstruction instruction)
        {
            // 1c/C1：LeaSlot 缓冲基址须跳过帧底的 x87 暂存区（[-fb..+16)），否则两特性
            // 共存时缓冲与 u64→浮点常量槽重叠互相踩踏（详见 LirToAssembler._x87ScratchBytes）
            var offset = -_frameBytes + _x87ScratchBytes + _slotSize;
            _a.Lea(X64Register.EAX, new X64MemoryOperand(X64Register.RBP, offset));
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        /// <summary>LeaVar（6e-M23 R7）：dst = &amp;变量槽——byref 实参把调用方变量的帧槽地址传给被调方。</summary>
        private void EmitLeaVar(LirInstruction instruction)
        {
            var slot = GetSlotOffset(instruction.A.Register!);
            _a.Lea(X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot));
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        private void EmitInitParam(LirInstruction instruction)
        {
            var offset = (int)instruction.A.Imm;
            var size = RegisterSize(instruction.Dst!);
            if (!_isX64 && size == 8)
            {
                InitParam8X86(instruction.Dst!, offset);
                return;
            }

            var operand = new X64MemoryOperand(X64Register.RBP, _paramOffset + offset);
            _a.Mov(ToSize(size), X64Register.EAX, operand);
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        /// <summary>x86：把参数区（字节偏移 offset）的 8 字节 double 搬到双 dword 槽（低 dword 在 [slot]，高 dword 在 [slot-4]）。</summary>
        private void InitParam8X86(LirVirtualRegister dst, int offset)
        {
            var slot = GetSlotOffset(dst);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, _paramOffset + offset));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot), X64Register.EAX);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, _paramOffset + offset + 4));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot - 4), X64Register.EAX);
        }

        private void EmitInitRegArg(LirInstruction instruction)
        {
            var size = RegisterSize(instruction.Dst!);
            var ordinal = (int)instruction.A.Imm;
            // T1：入口参数寄存器经 ABI 描述符（x64: rcx,rdx,r8,r9；x86: ecx,edx,esi,edi）
            var source = ordinal < _abi.ArgumentRegisterCount
                ? AbiToRegister(_abi.ArgumentRegisters[ordinal])
                : X64Register.EAX;
            _a.Mov(ToSize(size), X64Register.EAX, source);
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        // ------------------------------------------------------------------
        // 算术/逻辑/位
        // ------------------------------------------------------------------

        private void EmitBinary(LirInstruction instruction)
        {
        // 数据移动
            // x64：8 字节（I64/Addr）→ qword；I32 → dword。
            // x86：真 64 位整型（I64）走双 dword 进位链；I32 与 Addr（指针 4 字节）走单 dword。
            if (!_isX64 && instruction.Dst!.Type == LirType.I64)
            {
                EmitBinary64X86(instruction);
                return;
            }

            var size = ToSize(RegisterSize(instruction.Dst!));
            LoadOperand(X64Register.EAX, instruction.A, size);
            LoadOperand(X64Register.ECX, instruction.B, size);

            switch (instruction.OpCode)
            {
                case LirOpCode.Add:
                    _a.Add(size, X64Register.EAX, X64Register.ECX);
                    break;
                case LirOpCode.Sub:
                    _a.Sub(size, X64Register.EAX, X64Register.ECX);
                    break;
                case LirOpCode.Imul:
                    _a.Imul(size, X64Register.EAX, X64Register.ECX);
                    break;
                case LirOpCode.And:
                    _a.And(size, X64Register.EAX, X64Register.ECX);
                    break;
                case LirOpCode.Or:
                    _a.Or(size, X64Register.EAX, X64Register.ECX);
                    break;
                case LirOpCode.Xor:
                    _a.Xor(size, X64Register.EAX, X64Register.ECX);
                    break;
            }

            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        /// <summary>x86 64 位整型二进制运算（进位链/交叉积）：与归并前 EmitBinary64 的 x86 分支同语义。</summary>
        private void EmitBinary64X86(LirInstruction instruction)
        {
            var dst = instruction.Dst!;
            var dstSlot = GetSlotOffset(dst);
            var aSlot = GetSlotOffset(instruction.A.Register!);
            var bSlot = GetSlotOffset(instruction.B.Register!);
            var aLo = new X64MemoryOperand(X64Register.RBP, aSlot);
            var aHi = new X64MemoryOperand(X64Register.RBP, aSlot - 4);
            var bLo = new X64MemoryOperand(X64Register.RBP, bSlot);
            var bHi = new X64MemoryOperand(X64Register.RBP, bSlot - 4);
            var dLo = new X64MemoryOperand(X64Register.RBP, dstSlot);
            var dHi = new X64MemoryOperand(X64Register.RBP, dstSlot - 4);

            switch (instruction.OpCode)
            {
                case LirOpCode.Add:
                    // 低 32 位相加 + adc 高 32 位
                    _a.Mov(X64Size.Dword, X64Register.EAX, aLo);
                    _a.Add(X64Size.Dword, X64Register.EAX, bLo);
                    _a.Mov(X64Size.Dword, X64Register.ECX, aHi);
                    _a.Adc(X64Size.Dword, X64Register.ECX, bHi);
                    _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dHi, X64Register.ECX);
                    break;

                case LirOpCode.Sub:
                    _a.Mov(X64Size.Dword, X64Register.EAX, aLo);
                    _a.Sub(X64Size.Dword, X64Register.EAX, bLo);
                    _a.Mov(X64Size.Dword, X64Register.ECX, aHi);
                    _a.Sbb(X64Size.Dword, X64Register.ECX, bHi);
                    _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dHi, X64Register.ECX);
                    break;

                case LirOpCode.Imul:
                    EmitImul64X86(aLo, aHi, bLo, bHi, dLo, dHi);
                    break;

                case LirOpCode.And:
                    _a.Mov(X64Size.Dword, X64Register.EAX, aLo);
                    _a.And(X64Size.Dword, X64Register.EAX, bLo);
                    _a.Mov(X64Size.Dword, X64Register.ECX, aHi);
                    _a.And(X64Size.Dword, X64Register.ECX, bHi);
                    _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dHi, X64Register.ECX);
                    break;

                case LirOpCode.Or:
                    _a.Mov(X64Size.Dword, X64Register.EAX, aLo);
                    _a.Or(X64Size.Dword, X64Register.EAX, bLo);
                    _a.Mov(X64Size.Dword, X64Register.ECX, aHi);
                    _a.Or(X64Size.Dword, X64Register.ECX, bHi);
                    _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dHi, X64Register.ECX);
                    break;

                case LirOpCode.Xor:
                    _a.Mov(X64Size.Dword, X64Register.EAX, aLo);
                    _a.Xor(X64Size.Dword, X64Register.EAX, bLo);
                    _a.Mov(X64Size.Dword, X64Register.ECX, aHi);
                    _a.Xor(X64Size.Dword, X64Register.ECX, bHi);
                    _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dHi, X64Register.ECX);
                    break;
            }
        }

        private void EmitIdiv(LirInstruction instruction)
        {
            // Phase 2 归并：Idiv 携带 LirType 驱动：8 字节整型（I64）→ x64 qword cqo+idiv / x86 运行时 helper。
            if (instruction.Dst!.Type.Is8Bytes())
            {
                EmitIdiv64Core(instruction);
                return;
            }

            LoadSlot(X64Register.EAX, instruction.Dst!, RegisterSize(instruction.Dst!));
            LoadSlot(X64Register.ECX, instruction.A.Register!, RegisterSize(instruction.A.Register!));

            _a.Cmp(X64Size.Dword, X64Register.ECX, 0);
            _a.Jcc(X64CondCode.Equal, RuntimeTrapLabel("DivByZero"));

            _a.Mov(X64Size.Dword, X64Register.EDX, X64Register.EAX);
            _a.Sar(X64Size.Dword, X64Register.EDX, 31);
            _a.Idiv(X64Size.Dword, X64Register.ECX);
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        private void EmitIrem(LirInstruction instruction)
        {
            if (instruction.Dst!.Type.Is8Bytes())
            {
                EmitIrem64Core(instruction);
                return;
            }

            LoadSlot(X64Register.EAX, instruction.Dst!, RegisterSize(instruction.Dst!));
            LoadSlot(X64Register.ECX, instruction.A.Register!, RegisterSize(instruction.A.Register!));

            _a.Cmp(X64Size.Dword, X64Register.ECX, 0);
            _a.Jcc(X64CondCode.Equal, RuntimeTrapLabel("DivByZero"));

            _a.Mov(X64Size.Dword, X64Register.EDX, X64Register.EAX);
            _a.Sar(X64Size.Dword, X64Register.EDX, 31);
            _a.Idiv(X64Size.Dword, X64Register.ECX);
            StoreSlot(instruction.Dst!, X64Register.EDX);
        }

        private void EmitUdiv(LirInstruction instruction)
        {
            if (instruction.Dst!.Type.Is8Bytes())
            {
                EmitUdiv64Core(instruction);
                return;
            }

            LoadSlot(X64Register.EAX, instruction.Dst!, RegisterSize(instruction.Dst!));
            LoadSlot(X64Register.ECX, instruction.A.Register!, RegisterSize(instruction.A.Register!));

            _a.Cmp(X64Size.Dword, X64Register.ECX, 0);
            _a.Jcc(X64CondCode.Equal, RuntimeTrapLabel("DivByZero"));

            _a.Mov(X64Size.Dword, X64Register.EDX, 0);
            _a.Div(X64Size.Dword, X64Register.ECX);
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        private void EmitUrem(LirInstruction instruction)
        {
            if (instruction.Dst!.Type.Is8Bytes())
            {
                EmitUrem64Core(instruction);
                return;
            }

            LoadSlot(X64Register.EAX, instruction.Dst!, RegisterSize(instruction.Dst!));
            LoadSlot(X64Register.ECX, instruction.A.Register!, RegisterSize(instruction.A.Register!));

            _a.Mov(X64Size.Dword, X64Register.EDX, 0);
            _a.Div(X64Size.Dword, X64Register.ECX);
            StoreSlot(instruction.Dst!, X64Register.EDX);
        }

        private void EmitUnary(LirInstruction instruction)
        {
            var dst = instruction.Dst!;
            // Neg/Not 归并（Phase 2）：x86 8 字节整型（I64）走双 dword（进位链二补码或 not）。
            if (!_isX64 && dst.Type == LirType.I64)
            {
                var slot = GetSlotOffset(dst);
                var lo = new X64MemoryOperand(X64Register.RBP, slot);
                var hi = new X64MemoryOperand(X64Register.RBP, slot - 4);
                if (instruction.OpCode == LirOpCode.Neg)
                {
                    // neg lo; adc hi,0; neg hi
                    _a.Mov(X64Size.Dword, X64Register.EAX, lo);
                    _a.Neg(X64Size.Dword, X64Register.EAX);
                    _a.Mov(X64Size.Dword, X64Register.ECX, hi);
                    _a.AdcRegImm(X64Register.ECX, 0);
                    _a.Neg(X64Size.Dword, X64Register.ECX);
                    _a.Mov(X64Size.Dword, lo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, hi, X64Register.ECX);
                }
                else
                {
                    _a.Mov(X64Size.Dword, X64Register.EAX, lo);
                    _a.Not(X64Size.Dword, X64Register.EAX);
                    _a.Mov(X64Size.Dword, X64Register.ECX, hi);
                    _a.Not(X64Size.Dword, X64Register.ECX);
                    _a.Mov(X64Size.Dword, lo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, hi, X64Register.ECX);
                }

                return;
            }

            var size = ToSize(RegisterSize(dst));
            LoadSlot(X64Register.EAX, dst, RegisterSize(dst));

            if (instruction.OpCode == LirOpCode.Neg)
            {
                _a.Neg(size, X64Register.EAX);
            }
            else
            {
                _a.Not(size, X64Register.EAX);
            }

            StoreSlot(dst, X64Register.EAX);
        }

        private void EmitShift(LirInstruction instruction)
        {
            // Phase 2 归并：Shl/Shr/Sar 携带 LirType 驱动。x86 8 字节整型（I64）走 shld/shrd 双 dword。
            if (!_isX64 && instruction.Dst!.Type == LirType.I64)
            {
                EmitShift64X86(instruction);
                return;
            }

            var size = ToSize(RegisterSize(instruction.Dst!));
            LoadSlot(X64Register.EAX, instruction.A.Register!, RegisterSize(instruction.A.Register!));

            if (instruction.B.Kind == LirOperandKind.Constant)
            {
                var count = (int)instruction.B.Imm;
                switch (instruction.OpCode)
                {
                    case LirOpCode.Shl:
                        _a.Shl(size, X64Register.EAX, count);
                        break;
                    case LirOpCode.Shr:
                        _a.Shr(size, X64Register.EAX, count);
                        break;
                    case LirOpCode.Sar:
                        _a.Sar(size, X64Register.EAX, count);
                        break;
                }
            }
            else
            {
                LoadSlot(X64Register.ECX, instruction.B.Register!, RegisterSize(instruction.B.Register!));
                switch (instruction.OpCode)
                {
                    case LirOpCode.Shl:
                        _a.Shl(size, X64Register.EAX);
                        break;
                    case LirOpCode.Shr:
                        _a.Shr(size, X64Register.EAX);
                        break;
                    case LirOpCode.Sar:
                        _a.Sar(size, X64Register.EAX);
                        break;
                }
            }

            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        // ------------------------------------------------------------------
        // 数据移动
        // 数据移动
        // 数据移动
        //      除法经运行时 Idiv64/Irem64（EDX:EAX 约定），比较经三路结果（-1/0/+1）。
        // ------------------------------------------------------------------

        private bool _pendingCmp64Trichotomy;

        /// <summary>x86 有符号 64×64→64 位：无符号低积（k1 进位），高位交叉积（t1、t2）；补码乘积低位即位模式无符号乘积模 2^64，无需额外符号修正。</summary>
        private void EmitImul64X86(
            X64MemoryOperand aLo, X64MemoryOperand aHi,
            X64MemoryOperand bLo, X64MemoryOperand bHi,
            X64MemoryOperand dLo, X64MemoryOperand dHi)
        {
            _a.Push(X64Register.EBX);
            _a.Push(X64Register.ESI);
            _a.Push(X64Register.EDI);

            // 低 32 × 低 32 全积
            _a.Mov(X64Size.Dword, X64Register.EAX, aLo);
            _a.Mov(X64Size.Dword, X64Register.EBX, bLo);
            _a.Mul(X64Size.Dword, X64Register.EBX);   // EDX:EAX = aLo×bLo（无符号）
            _a.Mov(X64Size.Dword, X64Register.ECX, X64Register.EAX); // 积低 32
            _a.Mov(X64Size.Dword, X64Register.ESI, X64Register.EDX); // 进位

            // 高位交叉积（imul 保号取低 32）
            _a.Mov(X64Size.Dword, X64Register.EAX, aHi);
            _a.Imul(X64Size.Dword, X64Register.EAX, X64Register.EBX);
            _a.Add(X64Size.Dword, X64Register.ESI, X64Register.EAX);
            _a.Mov(X64Size.Dword, X64Register.EAX, aLo);
            _a.Mov(X64Size.Dword, X64Register.EBX, bHi);
            _a.Imul(X64Size.Dword, X64Register.EAX, X64Register.EBX);
            _a.Add(X64Size.Dword, X64Register.ESI, X64Register.EAX);

            // 注：补码 64 位乘积低位 = 位模式无符号乘积模 2^64，高位 32 位 = k1 + t1 + t2（mod 2^32），
            // 无需额外符号修正（之前“a<0 减 bLo / b<0 减 aLo”会重复扣减而算错，见 -12345 × -2 用例）。

            _a.Mov(X64Size.Dword, dLo, X64Register.ECX);
            _a.Mov(X64Size.Dword, dHi, X64Register.ESI);

            _a.Pop(X64Register.EDI);
            _a.Pop(X64Register.ESI);
            _a.Pop(X64Register.EBX);
        }

        private void EmitIdiv64Core(LirInstruction instruction)
        {
            if (_isX64)
            {
                LoadSlot(X64Register.RAX, instruction.Dst!, 8);
                LoadSlot(X64Register.RCX, instruction.A.Register!, 8);

                _a.Test(X64Size.Qword, X64Register.RCX, X64Register.RCX);
                _a.Jcc(X64CondCode.Equal, RuntimeTrapLabel("DivByZero"));

                _a.Cqo();
                _a.Idiv(X64Size.Qword, X64Register.RCX);
                StoreSlot(instruction.Dst!, X64Register.RAX);
                return;
            }

            // x86：运行时 Idiv64(aLo=ECX, aHi=EDX, bLo=ESI, bHi=EDI) → 商 EDX:EAX
            LoadIdivArgs(instruction);
            CallRuntimeHelper("Idiv64");
            StoreCallResult(instruction.Dst!);
        }

        private void EmitIrem64Core(LirInstruction instruction)
        {
            if (_isX64)
            {
                LoadSlot(X64Register.RAX, instruction.Dst!, 8);
                LoadSlot(X64Register.RCX, instruction.A.Register!, 8);

                _a.Test(X64Size.Qword, X64Register.RCX, X64Register.RCX);
                _a.Jcc(X64CondCode.Equal, RuntimeTrapLabel("DivByZero"));

                _a.Cqo();
                _a.Idiv(X64Size.Qword, X64Register.RCX);
                StoreSlot(instruction.Dst!, X64Register.RDX);
                return;
            }

            // x86：运行时 Irem64(aLo=ECX, aHi=EDX, bLo=ESI, bHi=EDI) → 余数 EDX:EAX
            LoadIdivArgs(instruction);
            CallRuntimeHelper("Irem64");
            StoreCallResult(instruction.Dst!);
        }

        /// <summary>6e-M21 Phase 5：无符号 64 位除法——x64 走 xor edx + div；x86 走运行时 Udiv64 helper。</summary>
        private void EmitUdiv64Core(LirInstruction instruction)
        {
            if (_isX64)
            {
                LoadSlot(X64Register.RAX, instruction.Dst!, 8);
                LoadSlot(X64Register.RCX, instruction.A.Register!, 8);

                _a.Test(X64Size.Qword, X64Register.RCX, X64Register.RCX);
                _a.Jcc(X64CondCode.Equal, RuntimeTrapLabel("DivByZero"));

                _a.Xor(X64Size.Dword, X64Register.EDX, X64Register.EDX);
                _a.Div(X64Size.Qword, X64Register.RCX);
                StoreSlot(instruction.Dst!, X64Register.RAX);
                return;
            }

            LoadIdivArgs(instruction);
            CallRuntimeHelper("Udiv64");
            StoreCallResult(instruction.Dst!);
        }

        private void EmitUrem64Core(LirInstruction instruction)
        {
            if (_isX64)
            {
                LoadSlot(X64Register.RAX, instruction.Dst!, 8);
                LoadSlot(X64Register.RCX, instruction.A.Register!, 8);

                _a.Test(X64Size.Qword, X64Register.RCX, X64Register.RCX);
                _a.Jcc(X64CondCode.Equal, RuntimeTrapLabel("DivByZero"));

                _a.Xor(X64Size.Dword, X64Register.EDX, X64Register.EDX);
                _a.Div(X64Size.Qword, X64Register.RCX);
                StoreSlot(instruction.Dst!, X64Register.RDX);
                return;
            }

            LoadIdivArgs(instruction);
            CallRuntimeHelper("Urem64");
            StoreCallResult(instruction.Dst!);
        }

        /// <summary>x86：把被除数（dst 槽）与除数（A 槽）装入 ECX/EDX/ESI/EDI。</summary>
        private void LoadIdivArgs(LirInstruction instruction)
        {
            var slot = GetSlotOffset(instruction.Dst!);
            var divisorSlot = GetSlotOffset(instruction.A.Register!);
            _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, slot));
            _a.Mov(X64Size.Dword, X64Register.EDX, new X64MemoryOperand(X64Register.RBP, slot - 4));
            _a.Mov(X64Size.Dword, X64Register.ESI, new X64MemoryOperand(X64Register.RBP, divisorSlot));
            _a.Mov(X64Size.Dword, X64Register.EDI, new X64MemoryOperand(X64Register.RBP, divisorSlot - 4));
        }

        /// <summary>x86：直接 call 运行时辅助函数（对齐补丁 + 结果已在 EDX:EAX）。</summary>
        private void CallRuntimeHelper(string name)
        {
            var aligned = EmitAlign(0);
            EmitRuntimeCall(name);
            if (aligned)
            {
                _a.Add(X64Size.Qword, X64Register.RSP, 8);
                _stackDepth--;
            }
        }

        private void EmitShift64X86(LirInstruction instruction)
        {
            var dst = instruction.Dst!;
            var src = instruction.A.Register!;
            var countIsConst = instruction.B.Kind == LirOperandKind.Constant;

            // 先比较高 32 位（有符号）
            var srcSlot = GetSlotOffset(src);
            var lo = new X64MemoryOperand(X64Register.RBP, srcSlot);
            var hi = new X64MemoryOperand(X64Register.RBP, srcSlot - 4);
            var dSlot = GetSlotOffset(dst);
            var dLo = new X64MemoryOperand(X64Register.RBP, dSlot);
            var dHi = new X64MemoryOperand(X64Register.RBP, dSlot - 4);

            var smallLabel = _a.CreateLabel();
            var doneLabel = _a.CreateLabel();

            if (countIsConst)
            {
                var count = ((int)instruction.B.Imm) & 63;
                if (count == 0)
                {
                    // 移位 0：原样
                    _a.Mov(X64Size.Dword, X64Register.EAX, lo);
                    _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, X64Register.EAX, hi);
                    _a.Mov(X64Size.Dword, dHi, X64Register.EAX);
                    return;
                }

                if (count < 32)
                {
                    _a.Mov(X64Size.Dword, X64Register.EAX, lo);
                    _a.Mov(X64Size.Dword, X64Register.ECX, hi);
                    EmitShldShrd64(instruction.OpCode, count, X64Register.ECX, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dHi, X64Register.ECX);
                }
                else
                {
        // 数据移动
                    var inner = count - 32;
                    _a.Mov(X64Size.Dword, X64Register.EAX, lo);
                    EmitShift32Reg(instruction.OpCode, inner, X64Register.EAX);
                    _a.Mov(X64Size.Dword, dLo, 0);
                    _a.Mov(X64Size.Dword, dHi, X64Register.EAX);
                }

                return;
            }

            // 运行时 count（ECX）
            LoadSlot(X64Register.ECX, instruction.B.Register!, RegisterSize(instruction.B.Register!));
            _a.Mov(X64Size.Dword, X64Register.EAX, lo);
            _a.Mov(X64Size.Dword, X64Register.EDX, hi);
            _a.Test(X64Size.Dword, X64Register.ECX, X64Register.ECX);
            _a.Jcc(X64CondCode.Equal, smallLabel); // count 低 32 位为 0 → 原样（count mod 2^32 语义）
            _a.Cmp(X64Size.Dword, X64Register.ECX, 32);
            _a.Jcc(X64CondCode.Below, smallLabel);
            // count ≥ 32：lo 单独移位进 hi，lo 置 0
            var bigLabel = _a.CreateLabel();
            var bigDone = _a.CreateLabel();
            _a.Sub(X64Size.Dword, X64Register.ECX, 32);
            _a.Mov(X64Size.Dword, X64Register.EDX, X64Register.EAX); // 把 lo 升为高
            EmitShift32Reg(instruction.OpCode, -1, X64Register.EDX); // cl 计数
            _a.Xor(X64Size.Dword, X64Register.EAX, X64Register.EAX);
            _a.Jmp(bigDone);
            _a.MarkLabel(smallLabel);
            _a.Mov(X64Size.Dword, X64Register.ECX, X64Register.ECX);
            // shld/shrd：dst=hi(src), src=lo
            switch (instruction.OpCode)
            {
                case LirOpCode.Shl:
                    _a.ShldCl(X64Register.EDX, X64Register.EAX);
                    _a.Shl(X64Size.Dword, X64Register.EAX);
                    break;
                case LirOpCode.Shr:
                    _a.ShrdCl(X64Register.EAX, X64Register.EDX);
                    _a.Shr(X64Size.Dword, X64Register.EDX);
                    break;
                case LirOpCode.Sar:
                    _a.ShrdCl(X64Register.EAX, X64Register.EDX);
                    _a.Sar(X64Size.Dword, X64Register.EDX);
                    break;
            }

            _a.MarkLabel(bigDone);
            _a.Mov(X64Size.Dword, dLo, X64Register.EAX);
            _a.Mov(X64Size.Dword, dHi, X64Register.EDX);
        }

        /// <summary>按移位方向对单个 32 位寄存器执行 shl/shr/sar；count=-1 表示用 CL 计数。</summary>
        private void EmitShift32Reg(LirOpCode opCode, int count, X64Register reg)
        {
            var size = X64Size.Dword;
            if (count >= 0)
            {
                switch (opCode)
                {
                    case LirOpCode.Shl:
                        _a.Shl(size, reg, count);
                        break;
                    case LirOpCode.Shr:
                        _a.Shr(size, reg, count);
                        break;
                    case LirOpCode.Sar:
                        _a.Sar(size, reg, count);
                        break;
                }
            }
            else
            {
                switch (opCode)
                {
                    case LirOpCode.Shl:
                        _a.Shl(size, reg);
                        break;
                    case LirOpCode.Shr:
                        _a.Shr(size, reg);
                        break;
                    case LirOpCode.Sar:
                        _a.Sar(size, reg);
                        break;
                }
            }
        }

        private void EmitShldShrd64(LirOpCode opCode, int count, X64Register dst, X64Register src)
        {
            switch (opCode)
            {
                case LirOpCode.Shl:
                    _a.ShldImm8(dst, src, (byte)count);
                    _a.Shl(X64Size.Dword, src, count);
                    break;
                case LirOpCode.Shr:
                    _a.ShrdImm8(dst, src, (byte)count);
                    _a.Shr(X64Size.Dword, dst, count);
                    break;
                case LirOpCode.Sar:
                    _a.ShrdImm8(dst, src, (byte)count);
                    _a.Sar(X64Size.Dword, dst, count);
                    break;
            }
        }

        private void EmitCmp(LirInstruction instruction)
        {
            // Phase 2 归并：Cmp 携带 LirType 驱动。x86 8 字节整型（I64）走三路结果（_pendingCmp64Trichotomy）；
            // CmpU 为该比较的无符号变体（u64 语义，高 32 位按无符号排序）。
            if (!_isX64 && instruction.A.Kind == LirOperandKind.Register && instruction.A.Register!.Type == LirType.I64
                && instruction.B.Kind == LirOperandKind.Register)
            {
                EmitCmp64X86(instruction, unsigned: instruction.OpCode == LirOpCode.CmpU);
                return;
            }

            var size = ToSize(RegisterSize(instruction.A.Register!));
            LoadSlot(X64Register.EAX, instruction.A.Register!, RegisterSize(instruction.A.Register!));
            if (instruction.B.Kind == LirOperandKind.Constant)
            {
                _a.Cmp(size, X64Register.EAX, (int)instruction.B.Imm);
            }
            else
            {
                var operand = new X64MemoryOperand(X64Register.RBP, GetSlotOffset(instruction.B.Register!));
                _a.Cmp(ToSize(RegisterSize(instruction.B.Register!)), X64Register.EAX, operand);
            }

            // 32 位 Cmp 直接置标志：任何残留的 I64 三路 pending 均已过时（前一 I64 Cmp 若未被消费即孤儿）。
            _pendingCmp64Trichotomy = false;
        }

        /// <summary>x86 64 位比较（与归并前 EmitCmp64 的 x86 分支同语义）：计算三路结果（-1/0/+1）入 EAX。
        /// 紧随其后的 Setcc/Jcc 先 cmp eax,0 再按条件分支（_pendingCmp64Trichotomy 标记）。
        /// unsigned=true（CmpU，u64 语义）：高 32 位按无符号排序（Below/Above）——修复 u64 `<`/`<=` 恒假
        /// （原恒用有符号 Less/Greater，高 32 ≥ 0x80000000 的值被视负）。</summary>
        private void EmitCmp64X86(LirInstruction instruction, bool unsigned)
        {
            var aSlot = GetSlotOffset(instruction.A.Register!);
            var bSlot = GetSlotOffset(instruction.B.Register!);
            var lessLabel = _a.CreateLabel();
            var greaterLabel = _a.CreateLabel();
            var doneLabel = _a.CreateLabel();

            // 先比较高 32 位（按比较符号性排序）
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, aSlot - 4));
            _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, bSlot - 4));
            _a.Cmp(X64Size.Dword, X64Register.EAX, X64Register.ECX);
            _a.Jcc(unsigned ? X64CondCode.Below : X64CondCode.Less, lessLabel);
            _a.Jcc(unsigned ? X64CondCode.Above : X64CondCode.Greater, greaterLabel);

            // 再比较低 32 位（无符号——相等时高位已一致，低位按位宽无符号即可）
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, aSlot));
            _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, bSlot));
            _a.Cmp(X64Size.Dword, X64Register.EAX, X64Register.ECX);
            _a.Jcc(X64CondCode.Below, lessLabel);
            _a.Jcc(X64CondCode.Above, greaterLabel);

            // 相等
            _a.Mov(X64Size.Dword, X64Register.EAX, 0);
            _a.Jmp(doneLabel);
            _a.MarkLabel(lessLabel);
            _a.Mov(X64Size.Dword, X64Register.EAX, -1);
            _a.Jmp(doneLabel);
            _a.MarkLabel(greaterLabel);
            _a.Mov(X64Size.Dword, X64Register.EAX, 1);
            _a.MarkLabel(doneLabel);

            _pendingCmp64Trichotomy = true;
        }

        private void EmitSetcc(LirInstruction instruction)
        {
            var cond = (LirCond)instruction.A.Imm;
            if (_pendingCmp64Trichotomy)
            {
                // x86 Cmp64 三路结果在 EAX（-1/0/+1）：cmp eax,0 后按条件 setcc——
                // 哨兵已规范化，无符号条件按有符号哨兵解释（Below→Less、BelowOrEqual→LessOrEqual、
                // Above→Greater、AboveOrEqual→GreaterOrEqual），否则 setb/setbe 对哨兵 eax 判 CF 错。
                _a.Cmp(X64Size.Dword, X64Register.EAX, 0);
                _pendingCmp64Trichotomy = false;
                cond = SentinelCond(cond);
            }

            _a.Setcc(MapCond(cond), X64Register.RAX);
            _a.Movzx(X64Size.Dword, X64Register.RAX, X64Register.RAX);
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        /// <summary>三路哨兵（-1/0/+1）的有符号条件映射：无符号条件按哨兵解释（哨兵符号即比较方向）。</summary>
        private static LirCond SentinelCond(LirCond cond) => cond switch
        {
            LirCond.Below => LirCond.Less,
            LirCond.BelowOrEqual => LirCond.LessOrEqual,
            LirCond.Above => LirCond.Greater,
            LirCond.AboveOrEqual => LirCond.GreaterOrEqual,
            _ => cond,
        };

        // ------------------------------------------------------------------
        // 调用/返回
        // ------------------------------------------------------------------

        private void EmitCall(LirInstruction instruction)
        {
            _sysArgs.Clear();

            var aligned = false;

            if (instruction.A.Kind == LirOperandKind.Runtime)
            {
                aligned = EmitAlign(0);
                EmitRuntimeCall((string)instruction.A.Symbol!);
            }
            else if (instruction.A.Kind == LirOperandKind.Import)
            {
                // S2（native-s1）：跨模块库调用（栈 ABI，ReserveArgs/FreeArgs 对齐由调用两侧一致处理）→ call [IAT 槽]
                _a.CallRip(_importSlots[(LirImport)instruction.A.Symbol!]);
            }
            else
            {
        // 数据移动
                _a.Call(GetFunctionLabel((LirFunction)instruction.A.Symbol!));
            }

            if (aligned)
            {
                _a.Add(X64Size.Qword, X64Register.RSP, 8);
                _stackDepth--;
            }

            if (instruction.Dst != null)
            {
                StoreCallResult(instruction.Dst);
            }
        }

        private void EmitCallReg(LirInstruction instruction)
        {
            _sysArgs.Clear();

            LoadSlot(X64Register.EAX, instruction.B.Register!, RegisterSize(instruction.B.Register!));
            var aligned = EmitAlign(0);

            _a.Call(X64Register.RAX);

            if (aligned)
            {
                _a.Add(X64Size.Qword, X64Register.RSP, 8);
                _stackDepth--;
            }

            if (instruction.Dst != null)
            {
                StoreCallResult(instruction.Dst);
            }
        }

        /// <summary>调用后把返回值存入虚拟寄存器：x86 8 字节返回为 EDX:EAX，拆分存入双 dword 槽。</summary>
        private void StoreCallResult(LirVirtualRegister dst)
        {
            if (!_isX64 && RegisterSize(dst) == 8)
            {
                var slot = GetSlotOffset(dst);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot), X64Register.EAX);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot - 4), X64Register.EDX);
                return;
            }

            StoreSlot(dst, X64Register.EAX);
        }

        /// <summary>x64 对齐补丁（sub rsp, 8）——仅用于运行时调用（无参数区，补丁自包自恢复）。</summary>
        private bool EmitAlign(int count)
        {
            if (!_isX64)
            {
                return false;
            }

            if ((_stackDepth + count) % 2 != 0)
            {
                _a.Sub(X64Size.Qword, X64Register.RSP, 8);
                _stackDepth++;
                return true;
            }

            return false;
        }

        /// <summary>参数区预留（字节数）：x64 每参 8 字节，x86 按类型 4/8 字节累计。
        /// 对齐补丁（sub rsp, 8）在预留前发射（与参数区同属一个调用单元），恢复由配对的 FreeArgs 完成。</summary>
        private void EmitReserveArgs(LirInstruction instruction)
        {
            var bytes = (int)instruction.A.Imm;
            var slots = bytes / _slotSize;
            var patch = _isX64 && (_stackDepth + slots) % 2 != 0;

            // 实参区先落位（[rsp+offset] 即各实参，callee [rbp+16+] 一一对应）；
            // 对齐 pad 置于保留块上方（更高地址、调用方侧），绝不挤移实参布局。
            // （旧实现 pad 先推 → 触发对齐补位时实参整体 +8 错位，属潜伏缺陷，C4-c 间接调用首度踩中。）
            _a.Sub(SlotSize, X64Register.RSP, bytes);
            _stackDepth += slots;
            _alignStack.Push(patch);

            if (patch)
            {
                _a.Sub(X64Size.Qword, X64Register.RSP, 8);
                _stackDepth++;
            }
        }

        private void EmitFreeArgs(LirInstruction instruction)
        {
            var bytes = (int)instruction.A.Imm;
            var slots = bytes / _slotSize;
            var patched = _alignStack.Pop();

            _a.Add(SlotSize, X64Register.RSP, bytes);
            _stackDepth -= slots;

            if (patched)
            {
                _a.Add(X64Size.Qword, X64Register.RSP, 8);
                _stackDepth--;
            }
        }

        private void EmitRet(int endLabelId)
        {
            var returnSize = _currentFunction!.ReturnSize;
            if (returnSize > 0)
            {
                if (!_isX64 && returnSize == 8)
                {
                    // x86 8 字节返回值：EDX:EAX（低 dword 在 EAX）→ 槽低 dword 在 [rbp-8]，高 dword 在 [rbp-4]。
                    _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, -8));
                    _a.Mov(X64Size.Dword, X64Register.EDX, new X64MemoryOperand(X64Register.RBP, -4));
                }
                else
                {
                    var operand = new X64MemoryOperand(X64Register.RBP, -_slotSize);
                    _a.Mov(ToSize(returnSize), X64Register.EAX, operand);
                }
            }

            if (_currentFunction.Name == _program.EntryFunctionName)
            {
                // 入口返回 = 进程退出码：int main 用返回值；void main 默认 0。
                // （Loader 直接进入 main，无 C runtime 包装，故此处显式退出进程。）
                // T3：退出码经 ABI 描述符首个参数寄存器（Win64=ecx；SysV=edi）传 ExitProcess。
                var exitArg = AbiToRegister(_abi.ArgumentRegisters[0], prefer32: true);
                if (returnSize > 0)
                {
                    _a.Mov(X64Size.Dword, exitArg, X64Register.EAX);
                }
                else
                {
                    _a.Xor(X64Size.Dword, exitArg, exitArg);
                }

                var aligned = EmitAlign(0);
                EmitRuntimeCall("ExitProcess");
                if (aligned)
                {
                    _a.Add(X64Size.Qword, X64Register.RSP, 8);
                    _stackDepth--;
                }

                return;
            }

            _a.Mov(SlotSize, X64Register.RSP, X64Register.RBP);
            _a.Pop(X64Register.RBP);
            _a.Ret();
        }

        private void EmitStoreRet(LirInstruction instruction)
        {
            var size = RegisterSize(instruction.A.Register!);
            if (!_isX64 && size == 8)
            {
                // x86 8 字节返回值：槽低 dword 在 [rbp-8]，高 dword 在 [rbp-4]（与 EmitRet 的 EDX:EAX 约定对应）。
                var slot = GetSlotOffset(instruction.A.Register!);
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, -8), X64Register.EAX);
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot - 4));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, -4), X64Register.EAX);
                return;
            }

            LoadSlot(X64Register.EAX, instruction.A.Register!, size);
            var operand = new X64MemoryOperand(X64Register.RBP, -_slotSize);
            _a.Mov(ToSize(size), operand, X64Register.EAX);
        }

        private void EmitStoreArg(LirInstruction instruction)
        {
            var size = RegisterSize(instruction.B.Register!);
            var offset = (int)instruction.A.Imm;
            if (!_isX64 && size == 8)
            {
                StoreArg8X86(instruction.B.Register!, offset);
                return;
            }

            LoadSlot(X64Register.EAX, instruction.B.Register!, size);
            var operand = new X64MemoryOperand(X64Register.RSP, offset);
            _a.Mov(ToSize(size), operand, X64Register.EAX);
        }

        /// <summary>x86：把双 dword 槽的 8 字节 double 搬到参数区（字节偏移 offset，低 dword 在前）。</summary>
        private void StoreArg8X86(LirVirtualRegister src, int offset)
        {
            var slot = GetSlotOffset(src);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RSP, offset), X64Register.EAX);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot - 4));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RSP, offset + 4), X64Register.EAX);
        }

        private void EmitSetArg(LirInstruction instruction)
        {
            _sysArgs.Add(instruction.B.Register!);

            var size = ToSize(RegisterSize(instruction.B.Register!));
            LoadSlot(X64Register.EAX, instruction.B.Register!, RegisterSize(instruction.B.Register!));
            var ordinal = (int)instruction.A.Imm;
            if (ordinal < _abi.ArgumentRegisterCount)
            {
                // T1：参数寄存器序经 ABI 描述符（x64: rcx,rdx,r8,r9；x86: ecx,edx,esi,edi）
                var dest = AbiToRegister(_abi.ArgumentRegisters[ordinal]);
                _a.Mov(size, dest, X64Register.RAX);
            }
        }

        // ------------------------------------------------------------------
        // 浮点（double）
        // 值在槽中按 64 位位模式存放：x64 占 8 字节槽；x86 占 4 字节槽（低地址=低 32 位）。
        // 数据移动
        // ------------------------------------------------------------------

        private void EmitFConst(LirInstruction instruction)
        {
            var key = (string)instruction.A.Symbol!;
            if (instruction.SinglePrecision)
            {
                _a.MovssRip(X64Register.XMM0, _dataSymbols[key]);
                StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single: true);
                return;
            }

            _a.MovsdRip(X64Register.XMM0, _dataSymbols[key]);
            StoreSlotXmm(instruction.Dst!, X64Register.XMM0);
        }

        private void EmitFMove(LirInstruction instruction)
        {
            LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, instruction.SinglePrecision);
            StoreSlotXmm(instruction.Dst!, X64Register.XMM0, instruction.SinglePrecision);
        }

        private void EmitFBinary(LirInstruction instruction)
        {
            var single = instruction.SinglePrecision;
            LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, single);
            LoadSlotXmm(X64Register.XMM1, instruction.B.Register!, single);

            switch (instruction.OpCode)
            {
                case LirOpCode.FAdd:
                    if (single) { _a.Addss(X64Register.XMM0, X64Register.XMM1); } else { _a.Addsd(X64Register.XMM0, X64Register.XMM1); }
                    break;
                case LirOpCode.FSub:
                    if (single) { _a.Subss(X64Register.XMM0, X64Register.XMM1); } else { _a.Subsd(X64Register.XMM0, X64Register.XMM1); }
                    break;
                case LirOpCode.FMul:
                    if (single) { _a.Mulss(X64Register.XMM0, X64Register.XMM1); } else { _a.Mulsd(X64Register.XMM0, X64Register.XMM1); }
                    break;
                case LirOpCode.FDiv:
                    if (single) { _a.Divss(X64Register.XMM0, X64Register.XMM1); } else { _a.Divsd(X64Register.XMM0, X64Register.XMM1); }
                    break;
            }

            StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single);
        }

        private void EmitFNeg(LirInstruction instruction)
        {
            var dstSlot = GetSlotOffset(instruction.Dst!);
            if (instruction.SinglePrecision)
            {
                // 单精度：4 字节槽直接翻转符号位
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot));
                _a.Xor(X64Size.Dword, X64Register.EAX, unchecked((int)0x80000000));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
                return;
            }

            if (_isX64)
            {
                _a.Mov(X64Size.Qword, X64Register.RAX, new X64MemoryOperand(X64Register.RBP, dstSlot));
                _a.Mov(X64Register.RCX, unchecked((long)0x8000000000000000UL));
                _a.Xor(X64Size.Qword, X64Register.RAX, X64Register.RCX);
                _a.Mov(X64Size.Qword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.RAX);
            }
            else
            {
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot));
                _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Xor(X64Size.Dword, X64Register.ECX, unchecked((int)0x80000000));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.ECX);
            }
        }

        private void EmitFCmp(LirInstruction instruction)
        {
            LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, instruction.SinglePrecision);
            LoadSlotXmm(X64Register.XMM1, instruction.B.Register!, instruction.SinglePrecision);
            if (instruction.SinglePrecision)
            {
                _a.Ucomiss(X64Register.XMM0, X64Register.XMM1);
            }
            else
            {
                _a.Ucomisd(X64Register.XMM0, X64Register.XMM1);
            }
        }

        /// <summary>浮点单参数学（SSE）：值已在槽中，载入 XMM0 计算后写回槽。</summary>
        private void EmitFUnary(LirInstruction instruction)
        {
            var single = instruction.SinglePrecision;
            LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, single);

            switch (instruction.OpCode)
            {
                case LirOpCode.FSqrt:
                    if (single) { _a.Sqrtss(X64Register.XMM0, X64Register.XMM0); } else { _a.Sqrtsd(X64Register.XMM0, X64Register.XMM0); }
                    break;
                case LirOpCode.FFloor:
                    if (single) { _a.Roundss(X64Register.XMM0, X64Register.XMM0, 0x01); } else { _a.Roundsd(X64Register.XMM0, X64Register.XMM0, 0x01); }
                    break;
                case LirOpCode.FCeiling:
                    if (single) { _a.Roundss(X64Register.XMM0, X64Register.XMM0, 0x02); } else { _a.Roundsd(X64Register.XMM0, X64Register.XMM0, 0x02); }
                    break;
                case LirOpCode.FTruncate:
                    if (single) { _a.Roundss(X64Register.XMM0, X64Register.XMM0, 0x03); } else { _a.Roundsd(X64Register.XMM0, X64Register.XMM0, 0x03); }
                    break;
                case LirOpCode.FRound:
                    if (single) { _a.Roundss(X64Register.XMM0, X64Register.XMM0, 0x00); } else { _a.Roundsd(X64Register.XMM0, X64Register.XMM0, 0x00); }
                    break;
            }

            StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single);
        }

        private void EmitFCvtSI(LirInstruction instruction)
        {
            LoadSlot(X64Register.EAX, instruction.A.Register!, RegisterSize(instruction.A.Register!));
            if (instruction.SinglePrecision)
            {
                _a.Cvtsi2ss(X64Register.XMM0, X64Register.EAX);
                StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single: true);
            }
            else
            {
                _a.Cvtsi2sd(X64Register.XMM0, X64Register.EAX);
                StoreSlotXmm(instruction.Dst!, X64Register.XMM0);
            }
        }

        private void EmitFCvtSD(LirInstruction instruction)
        {
            LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, instruction.SinglePrecision);
            if (instruction.SinglePrecision)
            {
                _a.Cvttss2si(X64Register.EAX, X64Register.XMM0);
            }
            else
            {
                _a.Cvttsd2si(X64Register.EAX, X64Register.XMM0);
            }

            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        /// <summary>float 与 double 精度转换（6e-M21 Phase 5b）。</summary>
        private void EmitFCvtDS(LirInstruction instruction)
        {
            // double → float：读双槽位模式，cvtsd2ss，写 4 字节槽
            LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, single: false);
            _a.Cvtsd2ss(X64Register.XMM0, X64Register.XMM0);
            StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single: true);
        }

        private void EmitFCvtSSD(LirInstruction instruction)
        {
            // float → double：movss 读 4 字节槽，cvtss2sd，写双槽位模式
            LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, single: true);
            _a.Cvtss2sd(X64Register.XMM0, X64Register.XMM0);
            StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single: false);
        }

        /// <summary>long → double/float。x64：cvtsi2sd/cvtsi2ss r64；x86：fild qword + fstp qword/dword（双槽位模式直读）。</summary>
        private void EmitFCvtSI64(LirInstruction instruction)
        {
            var single = instruction.SinglePrecision;
            if (_isX64)
            {
                LoadSlot(X64Register.RAX, instruction.A.Register!, 8);
                if (single)
                {
                    // cvtsi2ss r64：经 double 中转（Cvtsi2sd64 + Cvtsd2ss），避免新增 REX.W 变体封装
                    _a.Cvtsi2sd64(X64Register.XMM0, X64Register.RAX);
                    _a.Cvtsd2ss(X64Register.XMM0, X64Register.XMM0);
                    StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single: true);
                }
                else
                {
                    _a.Cvtsi2sd64(X64Register.XMM0, X64Register.RAX);
                    StoreSlotXmm(instruction.Dst!, X64Register.XMM0);
                }

                return;
            }

        // 数据移动
            // 先把 long 以小端形式放到 [dstSlot-4..dstSlot]（低32位@[dstSlot-4]，高32位@[dstSlot]），
            // 再 fild/fstp，最后把结果重排回槽约定（低32位@[dstSlot]，高32位@[dstSlot-4]）。
            var srcSlot = GetSlotOffset(instruction.A.Register!);
            var dstSlot = GetSlotOffset(instruction.Dst!);

            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.EAX);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot - 4));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);

            _a.FildM64(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
            if (single)
            {
                _a.FstpM32(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
            }
            else
            {
                _a.FstpM64(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));

                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, dstSlot));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.ECX);
            }
        }
        /// <summary>
        /// 6e-M21 Phase 7：u64 → double/float 精确转换（覆盖>2^63 大值）。        /// 恒等式：(double)u = (double)(u − MSB) + hiBit·2^63，各步均精确可表示。        /// x64：shl1/shr1 清 MSB + movabs 常量 2^63（无分支）；x86：FPU 无分支两段和（常量写帧专用槽）。        /// </summary>
        private void EmitFCvtSI64U(LirInstruction instruction)
        {
            var single = instruction.SinglePrecision;
            var srcSlot = GetSlotOffset(instruction.A.Register!);
            var dstSlot = GetSlotOffset(instruction.Dst!);

            if (_isX64)
            {
                LoadSlot(X64Register.RAX, instruction.A.Register!, 8);
                _a.Mov(X64Size.Qword, X64Register.RCX, X64Register.RAX);
                _a.Shr(X64Size.Qword, X64Register.RCX, 63);                 // hiBit (logical)
                _a.Mov(X64Size.Qword, X64Register.RDX, X64Register.RAX);
                _a.Shl(X64Size.Qword, X64Register.RDX, 1);                  // 左移去MSB
                _a.Shr(X64Size.Qword, X64Register.RDX, 1);                  // 右移补0 清除MSB
        // 数据移动
                _a.Cvtsi2sd64(X64Register.XMM1, X64Register.RCX);           // hiBit as double
                _a.Mov(X64Register.RDX, unchecked((long)0x43E0000000000000));
        // 浮点（double）
                _a.Mulsd(X64Register.XMM1, X64Register.XMM2);
                _a.Addsd(X64Register.XMM0, X64Register.XMM1);
                if (single)
                {
                    _a.Cvtsd2ss(X64Register.XMM0, X64Register.XMM0);
                }

                StoreSlotXmm(instruction.Dst!, X64Register.XMM0, single);
                return;
            }

        // 数据移动
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.EAX);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot - 4));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);

            var bitBuf = new X64MemoryOperand(X64Register.RBP, -_frameBytes);       // hiBit 暂存（本函数不用 cw）
            var constLo = new X64MemoryOperand(X64Register.RBP, -_frameBytes + 8);  // double 2^63 低 dword
            var constHi = new X64MemoryOperand(X64Register.RBP, -_frameBytes + 12); // 高 dword

            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot));
            _a.Mov(X64Size.Dword, X64Register.ECX, X64Register.EAX);
            _a.Shr(X64Size.Dword, X64Register.ECX, 31);                             // hiBit
            _a.Mov(X64Size.Dword, bitBuf, X64Register.ECX);
            _a.And(X64Size.Dword, X64Register.EAX, 0x7FFFFFFF);
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
            _a.Mov(X64Size.Dword, constLo, 0);
            _a.Mov(X64Size.Dword, constHi, unchecked((int)0x43E00000));

            _a.FildM32(bitBuf);                                                     // st0 = hiBit (0.0/1.0)
            _a.FldM64(constLo);                                                    // st0 = 2^63, st1 = hiBit
            _a.Fmulp();                                                            // st0 = hiBit*2^63
            _a.FildM64(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));       // st0 = 尾数
        // 数据移动
            if (single)
            {
                _a.FstpM32(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
            }
            else
            {
                _a.FstpM64(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
                _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, dstSlot));
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
                _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.ECX);
            }
        }
        private void EmitFCvtSD64(LirInstruction instruction)
        {
            var single = instruction.SinglePrecision;
            if (_isX64)
            {
                LoadSlotXmm(X64Register.XMM0, instruction.A.Register!, single);
                if (single)
                {
                    // cvttss2si r64 经 double 中转（Cvtss2sd + Cvttsd2si64）
                    _a.Cvtss2sd(X64Register.XMM0, X64Register.XMM0);
                    _a.Cvttsd2si64(X64Register.RAX, X64Register.XMM0);
                }
                else
                {
                    _a.Cvttsd2si64(X64Register.RAX, X64Register.XMM0);
                }

                StoreSlot(instruction.Dst!, X64Register.RAX);
                return;
            }

            var srcSlot = GetSlotOffset(instruction.A.Register!);
            var dstSlot = GetSlotOffset(instruction.Dst!);

        // 数据移动
            // 先以小端形式放到 [dstSlot-4..dstSlot]（低32位@[dstSlot-4]，高32位@[dstSlot]）。
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.EAX);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot - 4));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);

            if (single)
            {
                // float 单精度：fld m32（D9 /0）读 4 字节
                _a.FldM32(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
            }
            else
            {
                _a.FldM64(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
            }

            // 控制字缓冲：帧底专用槽（-frameBytes，与 LeaSlot 缓冲/变量槽隔离）；保存原始 cw，置 RC=11（截断），转换后恢复。
            var cwBuf = new X64MemoryOperand(X64Register.RBP, -_frameBytes);

            _a.FnstcwM16(cwBuf);
            _a.Movzx(X64Size.Dword, X64Register.EAX, cwBuf);
            _a.Mov(X64Size.Dword, X64Register.ECX, X64Register.EAX); // 保存原始 cw
            _a.Or(X64Size.Dword, X64Register.EAX, 0x0C00);
            _a.Mov(X64Size.Word, cwBuf, X64Register.EAX);
            _a.FldcwM16(cwBuf);

            _a.FistpM64(new X64MemoryOperand(X64Register.RBP, dstSlot - 4));

            // 恢复原始控制字
            _a.Mov(X64Size.Word, cwBuf, X64Register.ECX);
            _a.FldcwM16(cwBuf);

            // [dstSlot-4..dstSlot] 现为小端 long（低32位@[dstSlot-4]，高32位@[dstSlot]），重排为槽约定。
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, dstSlot - 4));
            _a.Mov(X64Size.Dword, X64Register.ECX, new X64MemoryOperand(X64Register.RBP, dstSlot));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.ECX);
        }

        /// <summary>int/enum → long 符号扩展。x64：movsxd；x86：cdq 后低 dword 存高槽。</summary>
        private void EmitMovsx64(LirInstruction instruction)
        {
            if (_isX64)
            {
                LoadSlot(X64Register.EAX, instruction.A.Register!, RegisterSize(instruction.A.Register!));
                _a.Movsxd(X64Register.RAX, X64Register.EAX);
                StoreSlot(instruction.Dst!, X64Register.RAX);
                return;
            }

            var srcSlot = GetSlotOffset(instruction.A.Register!);
            var dstSlot = GetSlotOffset(instruction.Dst!);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
            _a.Cdq();
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), X64Register.EDX);
        }

        /// <summary>byte/char → long 零扩展（原 32 位值无符号）。x64：mov eax,[slot] 自动清高 32；x86：写低 dword、高 dword 置 0。</summary>
        private void EmitMovzx64(LirInstruction instruction)
        {
            var srcSlot = GetSlotOffset(instruction.A.Register!);
            if (_isX64)
            {
                // 32 位加载零扩展高 32 位，全 qword 写入目标槽
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
                StoreSlot(instruction.Dst!, X64Register.RAX);
                return;
            }

            var dstSlot = GetSlotOffset(instruction.Dst!);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot - 4), 0);
        }

        /// <summary>long → int 的 32 位截断。x64：qword 清高；x86：仅写低 dword。</summary>
        private void EmitTrunc64(LirInstruction instruction)
        {
            var srcSlot = GetSlotOffset(instruction.A.Register!);
            if (_isX64)
            {
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
                StoreSlot(instruction.Dst!, X64Register.RAX);
                return;
            }

            var dstSlot = GetSlotOffset(instruction.Dst!);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, srcSlot));
            _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, dstSlot), X64Register.EAX);
        }

        /// <summary>double 运行时参数：x64 用 64 位寄存器（rcx/rdx/r8/r9）；x86 拆 low/high 两个 32 位寄存器。</summary>
        private void EmitSetArg64(LirInstruction instruction)
        {
            var ordinal = (int)instruction.A.Imm;
            var register = instruction.B.Register!;
            var slot = GetSlotOffset(register);

            if (_isX64)
            {
                // T3：double 参数经 ABI 描述符寄存器序（Win64 rcx,rdx,r8,r9；SysV rdi,rsi,rdx,rcx），
                // 与 EmitInitRegArg 对称——此前硬编码 Windows 序导致 Linux 下 double 落到 rcx 却从 rdi 读。
                var target = AbiToRegister(_abi.ArgumentRegisters[ordinal]);
                _a.Mov(X64Size.Qword, X64Register.RAX, new X64MemoryOperand(X64Register.RBP, slot));
                _a.Mov(X64Size.Qword, target, X64Register.RAX);
                return;
            }

            var low = ordinal switch
            {
                0 => X64Register.ECX,
                1 => X64Register.EDX,
                2 => X64Register.ESI,
                _ => throw new Exception($"x86 运行时函数不支持第 {(ordinal + 1)} 个 double 参数"),
            };
            var high = ordinal switch
            {
                0 => X64Register.EDX,
                1 => X64Register.ESI,
                _ => throw new Exception($"x86 运行时函数不支持第 {(ordinal + 2)} 个寄存器参数"),
            };
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot));
            _a.Mov(X64Size.Dword, low, X64Register.EAX);
            _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot - 4));
            _a.Mov(X64Size.Dword, high, X64Register.EAX);
        }

        // ------------------------------------------------------------------
        // 系统调用（平台化模板）
        // ------------------------------------------------------------------

        private void EmitSysCall(LirInstruction instruction)
        {
            var import = (LirImport)instruction.A.Symbol!;
            var importSlot = _importSlots[import];
            var argCount = (int)instruction.B.Imm;
            var dst = instruction.Dst;

            if (_isX64)
            {
                // fastcall + shadow space：0x20 shadow + argCount-4 栈槽；调用时 RSP 须 16 对齐——
                // frameSize 向上取整到 16（5 参 0x30、6 参 0x30、7 参 0x38→0x40），否则被调函数内部 SSE（movaps）崩 0xC0000005
                var stackSlots = argCount > 4 ? Math.Max(2, argCount - 4) : 2;
                var frameSize = 0x20 + stackSlots * 8;
                if ((frameSize & 0xF) != 0)
                {
                    frameSize += 8;
                }
                var aligned = EmitAlign(0);
                _a.Sub(X64Size.Qword, X64Register.RSP, frameSize);
                _stackDepth += frameSize / 8;

                // N4：寄存器实参按类型独立计数装载——整数/指针挑 ABI 整数寄存器，双精度挑 ABI 浮点寄存器
                // （SysV xmm0-7 / Win64 xmm0-3）。Windows 纯整型调用发射序列与既有字节逐条一致。
                var intReg = 0;
                var floatReg = 0;
                for (var i = 0; i < argCount; i++)
                {
                    var arg = _sysArgs.Count > i ? _sysArgs[i] : null;
                    if (arg == null)
                    {
                        break;
                    }

                    if (arg.Type == LirType.F64 || arg.Type == LirType.F32)
                    {
                        if (floatReg < _abi.FloatArgRegisterCount)
                        {
                            var xmm = (X64Register)((int)X64Register.XMM0 + floatReg++);
                            LoadSlotXmm(xmm, arg, arg.Type == LirType.F32);
                            continue;
                        }
                    }
                    else if (intReg < _abi.ArgumentRegisterCount)
                    {
                        LoadSlot(X64Register.EAX, arg, RegisterSize(arg));
                        _a.Mov(ToSize(RegisterSize(arg)), AbiToRegister(_abi.ArgumentRegisters[intReg++]), X64Register.EAX);
                        continue;
                    }

                    // 寄存器溢出：由下方按位置进栈（逐参 0 填充语义保持既有行为）。
                }

                // 栈参（第 5 参起，[RSP+0x20 + (i-4)*8]）——循环装载，任意参数量
                for (var i = 4; i < argCount; i++)
                {
                    var stackOffset = 0x20 + (i - 4) * 8;
                    if (_sysArgs.Count > i)
                    {
                        LoadSlot(X64Register.EAX, _sysArgs[i], RegisterSize(_sysArgs[i]));
                        _a.Mov(ToSize(RegisterSize(_sysArgs[i])), new X64MemoryOperand(X64Register.RSP, stackOffset), X64Register.RAX);
                    }
                    else
                    {
                        _a.Mov(X64Size.Qword, new X64MemoryOperand(X64Register.RSP, stackOffset), 0);
                    }
                }

                _a.CallRip(importSlot);
                _a.Add(X64Size.Qword, X64Register.RSP, frameSize);
                _stackDepth -= frameSize / 8;

                if (aligned)
                {
                    _a.Add(X64Size.Qword, X64Register.RSP, 8);
                    _stackDepth--;
                }
            }
            else
            {
        // 数据移动
                var pushed = 0;
                for (var i = argCount - 1; i >= 0; i--)
                {
                    pushed += PushSysCallArg(i);
                }
                _stackDepth += pushed;

                _a.CallRip(importSlot);
                _stackDepth -= pushed;

                if (import.Cdecl && pushed > 0)
                {
                    _a.Add(X64Size.Dword, X64Register.ESP, pushed * 4);
                }
            }

            if (dst != null)
            {
                if (_isX64 && (dst.Type == LirType.F64 || dst.Type == LirType.F32))
                {
                    // N4：x64 浮点返回值经 XMM0（SysV/Win64 ABI）→ 槽。
                    StoreSlotXmm(dst, X64Register.XMM0, dst.Type == LirType.F32);
                }
                else if (!_isX64 && RegisterSize(dst) == 8)
                {
                    // x86 8 字节返回值：I64 用 EDX:EAX 双槽；Addr（32 位指针）只 EAX 低 dword，高 4 字节清零
                    // （EDX 对 32 位返回是垃圾，写高槽会把指针高 32 位污染 → 0xC0000005）。
                    var slot = GetSlotOffset(dst);
                    _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot), X64Register.EAX);
                    _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot - 4),
                        dst.Type == LirType.I64 ? X64Register.EDX : X64Register.EAX);
                    if (dst.Type != LirType.I64)
                    {
                        _a.Mov(X64Size.Dword, new X64MemoryOperand(X64Register.RBP, slot - 4), 0);
                    }
                }
                else
                {
                    StoreSlot(dst, X64Register.EAX);
                }
            }

            _sysArgs.Clear();
        }

        /// <summary>
        /// Linux 裸系统调用（Syscall &lt;dst?&gt; &lt;syscallNumber&gt; &lt;argCount&gt;，T3）：
        /// 参数经 SetArg 进 _sysArgs，按 SysV syscall 寄存器序 rdi,rsi,rdx,r10,r8,r9 装载（arg4 用 r10 而非函数 ABI 的 rcx），
        /// 最后 rax=号并执行 `syscall`；返回值经 rax → 槽。无 shadow space、无栈参（本交付 ≤6 参）。
        /// 16 字节栈对齐对 syscall 指令本身非必需（内核入口处理），无需对齐垫片。
        /// </summary>
        private void EmitLinuxSyscall(LirInstruction instruction)
        {
            var syscallNumber = (int)instruction.A.Imm;
            var argCount = (int)instruction.B.Imm;
            var dst = instruction.Dst;

            if (argCount > 6)
            {
                throw new Exception($"Linux syscall with {argCount} arguments is not supported (max 6).");
            }

            var syscallRegs = new[]
            {
                X64Register.RDI, X64Register.RSI, X64Register.RDX, X64Register.R10, X64Register.R8, X64Register.R9,
            };

            for (var i = 0; i < argCount && i < _sysArgs.Count; i++)
            {
                LoadSlot(X64Register.RAX, _sysArgs[i], RegisterSize(_sysArgs[i]));
                _a.Mov(X64Size.Qword, syscallRegs[i], X64Register.RAX);
            }

            _a.Mov(X64Size.Qword, X64Register.RAX, syscallNumber);
            _a.Syscall();

            if (dst != null)
            {
                StoreSlot(dst, X64Register.EAX);
            }

            _sysArgs.Clear();
        }

        /// <summary>
        /// x86（cdecl/stdcall）SysCall 参数压栈：真 8 字节值（I64）压两个 dword（高 dword 先压、低 dword 后压，
        /// 对齐 cdecl 8 字节参数布局）；Addr/I32/F32 压单 dword（x86 32 位指针/窄值只低 4 字节有意义）。
        /// 此前一律只 Push EAX 或一律双 push 都会导致参数错位/栈不平衡。返回压入的 dword 数。
        /// </summary>
        private int PushSysCallArg(int index)
        {
            if (index < _sysArgs.Count)
            {
                var reg = _sysArgs[index];
                var slot = GetSlotOffset(reg);
                if (reg.Type == LirType.I64)
                {
                    _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot - 4)); // 高 dword
                    _a.Push(X64Register.EAX);
                    _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot)); // 低 dword
                    _a.Push(X64Register.EAX);
                    return 2;
                }

                // Addr（x86 32 位指针）/ I32 / F32：单 dword（读低槽）
                _a.Mov(X64Size.Dword, X64Register.EAX, new X64MemoryOperand(X64Register.RBP, slot));
                _a.Push(X64Register.EAX);
                return 1;
            }

            _a.Push(0);
            return 1;
        }

        // ------------------------------------------------------------------
        // 栈操作检查
        // ------------------------------------------------------------------

        private void EmitStackCheck()
        {
            // T3：Linux-x64 无 TEB（GS 段不存在）→ RequiresStackCheck=false 时跳过（否则 GS+0 解引用崩）。
            if (!_abi.RequiresStackCheck)
            {
                return;
            }

            // x64 必须用 Qword 比较完整 64 位栈指针（原 Dword 只比低 32 位，
            // 栈地址跨 4GB 边界或 ECX+0x10000 回绕时会误判）。x86 保持 32 位。
            if (_isX64)
            {
                _a.MovGs(X64Register.RCX, _stackLimitOffset);
                _a.Add(X64Size.Qword, X64Register.RCX, 0x10000);
                _a.Cmp(X64Size.Qword, X64Register.RSP, X64Register.RCX);
            }
            else
            {
                _a.MovGs(X64Register.ECX, _stackLimitOffset);
                _a.Add(X64Size.Dword, X64Register.ECX, 0x10000);
                _a.Cmp(X64Size.Dword, X64Register.ESP, X64Register.ECX);
            }

            _a.Jcc(X64CondCode.Below, RuntimeTrapLabel("StackOverflow"));
        }

        private void EmitPush(LirInstruction instruction)
        {
            LoadSlot(X64Register.EAX, instruction.A.Register!, RegisterSize(instruction.A.Register!));
            _a.Push(X64Register.RAX);
            _stackDepth++;
        }

        private void EmitPop(LirInstruction instruction)
        {
            _a.Pop(X64Register.RAX);
            _stackDepth--;
            StoreSlot(instruction.Dst!, X64Register.EAX);
        }

        // ------------------------------------------------------------------
        // 操作数大小
        // ------------------------------------------------------------------

        private int RegisterSize(LirVirtualRegister register) => _currentFunction!.RegisterSize(register);

    }
}
