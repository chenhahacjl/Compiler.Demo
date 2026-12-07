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
        // N1：zero-catch try/finally 支持（catch 已由 NativeObjectModelValidator 编译期拒绝）。
        // native 无异常机制 → try/finally = "try 体执行完后执行 finally"；
        // 任何离开 try 体的控制流（return / 跳出体外 label 的 goto·条件跳转，含 lock 体中的 break/continue）
        // 先克隆执行被退出 try 的 finally（嵌套时内→外逐层），再执行原跳转。
        private readonly List<BoundStatement?> _finallyStack = new();
        private readonly List<HashSet<BoundLabel>> _tryLocalLabels = new();

        private void EmitStatement(BoundStatement node)
        {
            var instructions = _builder.CurrentFunction.Instructions;

            switch (node.Kind)
            {
                case BoundNodeKind.BlockStatement:
                    foreach (var statement in ((BoundBlockStatement)node).Statements)
                    {
                        EmitStatement(statement);
                    }
                    break;

                case BoundNodeKind.NopStatement:
                    break;

                case BoundNodeKind.SequencePointStatement:
                    EmitStatement(((BoundSequencePointStatement)node).Statement);
                    break;

                case BoundNodeKind.VariableDeclaration:
                    {
                        var declaration = (BoundVariableDeclaration)node;
                        var value = EmitExpression(declaration.Initializer);

                        // 6e-M22 C5：捕获变量声明 → 初始化值写入环境对象字段
                        if (declaration.Variable.IsCaptured && _builder.ClosureRegister != null)
                        {
                            var field = _builder.ClosureClass!.GetField(declaration.Variable.Name)!;
                            var offset = NativeObjectModel.BuildLayout(_builder.ClosureClass).Offsets[field];
                            var size = NativeObjectModel.FieldSize(field.Type);
                            Add(instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(_builder.ClosureRegister), LirOperand.Reg(value), offset, size));
                            break;
                        }

                        var variable = GetVariable(declaration.Variable);

                        // 阶段 2b：struct 值语义——用户 struct（SpecialType.None 排除基元）存独立副本。
                        if (declaration.Variable.Type is NamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None } && value is { } structValue)
                        {
                            value = IsNullStructLiteral(declaration.Initializer)
                                ? EmitDefaultStructValue((NamedTypeSymbol)declaration.Variable.Type)
                                : EmitCloneStructValue(structValue, (NamedTypeSymbol)declaration.Variable.Type);
                        }

                        Add(instructions, new LirInstruction(LirOpCode.Mov, variable, LirOperand.Reg(value)));
                        break;
                    }

                case BoundNodeKind.IfStatement:
                    {
                        var statement = (BoundIfStatement)node;
                        var elseLabel = AllocLabel();
                        var doneLabel = AllocLabel();
                        var condition = EmitExpression(statement.Condition);

                        Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(condition), LirOperand.Constant(0)));
                        Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(elseLabel)));

                        EmitStatement(statement.ThenStatement);
                        Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(doneLabel)));

                        Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(elseLabel)));
                        if (statement.ElseStatement != null)
                        {
                            EmitStatement(statement.ElseStatement);
                        }

                        Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(doneLabel)));
                        break;
                    }

                case BoundNodeKind.WhileStatement:
                    {
                        var statement = (BoundWhileStatement)node;
                        var loopLabel = AllocLabel();
                        var doneLabel = AllocLabel();

                        Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(loopLabel)));
                        var condition = EmitExpression(statement.Condition);
                        Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(condition), LirOperand.Constant(0)));
                        Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(doneLabel)));

                        EmitStatement(statement.Body);
                        Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(loopLabel)));

                        Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(doneLabel)));
                        break;
                    }

                case BoundNodeKind.DoWhileStatement:
                    {
                        var statement = (BoundDoWhileStatement)node;
                        var loopLabel = AllocLabel();

                        Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(loopLabel)));
                        EmitStatement(statement.Body);
                        var condition = EmitExpression(statement.Condition);
                        Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(condition), LirOperand.Constant(0)));
                        Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.NotEqual), LirOperand.Label(loopLabel)));
                        break;
                    }

                case BoundNodeKind.ForRangeStatement:
                    {
                        var statement = (BoundForRangeStatement)node;
                        var loopLabel = AllocLabel();
                        var doneLabel = AllocLabel();

                        var variable = GetVariable(statement.Variable);
                        Add(instructions, new LirInstruction(LirOpCode.Mov, variable, LirOperand.Reg(EmitExpression(statement.LowerBound))));

                        Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(loopLabel)));
                        var upper = EmitExpression(statement.UpperBound);
                        var less = AllocateRegister(4);
                        Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(variable), LirOperand.Reg(upper)));
                        // 步长方向：负数 → 降序（i > upper 继续）；非负或缺省 → 升序（i < upper 继续）
                        var descending = statement.Step?.ConstantValue?.Value is int stepConst && stepConst < 0;
                        Add(instructions, new LirInstruction(LirOpCode.Setcc, less, LirOperand.Constant((int)(descending ? LirCond.Greater : LirCond.Less))));
                        Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(less), LirOperand.Constant(0)));
                        Add(instructions, new LirInstruction(LirOpCode.Jcc, LirOperand.Constant((int)LirCond.Equal), LirOperand.Label(doneLabel)));

                        EmitStatement(statement.Body);

                        // 递增：i = i + step（无 step 时 + 1）
                        var stepExpression = statement.Step ?? new BoundLiteralExpression(statement.Syntax, 1);
                        var increment = new BoundBinaryExpression(
                            statement.Syntax,
                            new BoundVariableExpression(statement.Syntax, statement.Variable),
                            BoundBinaryOperator.Bind(SyntaxKind.PlusToken, TypeSymbol.Int32, TypeSymbol.Int32)!,
                            stepExpression);
                        EmitExpression(new BoundAssignmentExpression(statement.Syntax, statement.Variable, increment));

                        Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(loopLabel)));

                        Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(doneLabel)));
                        break;
                    }

                case BoundNodeKind.TryStatement:
                    EmitTryStatement((BoundTryStatement)node);
                    break;

                case BoundNodeKind.LabelStatement:
                    Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(GetLabel(((BoundLabelStatement)node).Label))));
                    break;

                case BoundNodeKind.GotoStatement:
                    {
                        var statement = (BoundGotoStatement)node;
                        if (IsEscapingJump(statement.Label))
                        {
                            EmitFinallyForEscape(statement.Label);
                        }

                        Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(GetLabel(statement.Label))));
                        break;
                    }

                case BoundNodeKind.ConditionalGotoStatement:
                    {
                        var statement = (BoundConditionalGotoStatement)node;
                        var condition = EmitExpression(statement.Condition);

                        if (IsEscapingJump(statement.Label))
                        {
                            // 跳转将发生 → 先执行被退出 try 的 finally 再跳；
                            // 跳转不发生 → 经 skipLabel 绕过 finally（条件只求值一次）
                            var skipLabel = AllocLabel();
                            Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(condition), LirOperand.Constant(0)));
                            Add(instructions, new LirInstruction(LirOpCode.Jcc,
                                LirOperand.Constant((int)(statement.JumpIfTrue ? LirCond.Equal : LirCond.NotEqual)),
                                LirOperand.Label(skipLabel)));
                            EmitFinallyForEscape(statement.Label);
                            Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(GetLabel(statement.Label))));
                            Add(instructions, new LirInstruction(LirOpCode.Label, LirOperand.Label(skipLabel)));
                            break;
                        }

                        Add(instructions, new LirInstruction(LirOpCode.Cmp, LirOperand.Reg(condition), LirOperand.Constant(0)));
                        Add(instructions, new LirInstruction(LirOpCode.Jcc,
                            LirOperand.Constant((int)(statement.JumpIfTrue ? LirCond.NotEqual : LirCond.Equal)),
                            LirOperand.Label(GetLabel(statement.Label))));
                        break;
                    }

                case BoundNodeKind.ReturnStatement:
                    {
                        var statement = (BoundReturnStatement)node;
                        if (statement.Expression != null)
                        {
                            var value = EmitExpression(statement.Expression);
                            Add(instructions, new LirInstruction(LirOpCode.StoreRet, LirOperand.Reg(value)));
                        }

                        // N1：return 离开全部活动 try → 先执行所有 finally（内→外），再跳函数尾
                        EmitAllFinallys();
                        Add(instructions, new LirInstruction(LirOpCode.Jmp, LirOperand.Label(_builder.CurrentFunction.EndLabelId)));
                        break;
                    }

                case BoundNodeKind.ExpressionStatement:
                    EmitExpression(((BoundExpressionStatement)node).Expression);
                    break;

                case BoundNodeKind.CheckedStatement:
                    // native 端整数算术本就无溢出检查概念（x64 语义即 unchecked），块标记无操作
                    EmitStatement(((BoundCheckedStatement)node).Body);
                    break;

                default:
                    throw new Exception($"Unexpected statement: {node.Kind}");
            }
        }

        // ------------------------------------------------------------------
        // N1：zero-catch try/finally（finally 克隆到每个出口）
        // ------------------------------------------------------------------

        private void EmitTryStatement(BoundTryStatement node)
        {
            var labels = new HashSet<BoundLabel>();
            CollectTryLabels(node.TryBlock, labels);

            _tryLocalLabels.Add(labels);
            _finallyStack.Add(node.FinallyBlock);
            EmitStatement(node.TryBlock);
            _finallyStack.RemoveAt(_finallyStack.Count - 1);
            _tryLocalLabels.RemoveAt(_tryLocalLabels.Count - 1);

            // 正常路径出口：try 体顺序执行完后执行 finally
            //（try 体若已含 return/跳出跳转，finally 已在出口处克隆执行，此处为不可达死代码，无害）
            if (node.FinallyBlock != null)
            {
                EmitStatement(node.FinallyBlock);
            }
        }

        /// <summary>收集 try 体内定义的全部 label（跳转到这些 label 不离开 try，无需先执行 finally）。</summary>
        private static void CollectTryLabels(BoundStatement statement, HashSet<BoundLabel> labels)
        {
            switch (statement.Kind)
            {
                case BoundNodeKind.LabelStatement:
                    labels.Add(((BoundLabelStatement)statement).Label);
                    break;

                case BoundNodeKind.BlockStatement:
                    foreach (var inner in ((BoundBlockStatement)statement).Statements)
                    {
                        CollectTryLabels(inner, labels);
                    }
                    break;

                case BoundNodeKind.SequencePointStatement:
                    CollectTryLabels(((BoundSequencePointStatement)statement).Statement, labels);
                    break;

                case BoundNodeKind.IfStatement:
                    var ifStatement = (BoundIfStatement)statement;
                    CollectTryLabels(ifStatement.ThenStatement, labels);
                    if (ifStatement.ElseStatement != null)
                    {
                        CollectTryLabels(ifStatement.ElseStatement, labels);
                    }
                    break;

                case BoundNodeKind.WhileStatement:
                    CollectTryLabels(((BoundWhileStatement)statement).Body, labels);
                    break;

                case BoundNodeKind.DoWhileStatement:
                    CollectTryLabels(((BoundDoWhileStatement)statement).Body, labels);
                    break;

                case BoundNodeKind.ForRangeStatement:
                    CollectTryLabels(((BoundForRangeStatement)statement).Body, labels);
                    break;

                case BoundNodeKind.TryStatement:
                    var tryStatement = (BoundTryStatement)statement;
                    CollectTryLabels(tryStatement.TryBlock, labels);
                    if (tryStatement.FinallyBlock != null)
                    {
                        CollectTryLabels(tryStatement.FinallyBlock, labels);
                    }
                    foreach (var catchClause in tryStatement.Catches)
                    {
                        CollectTryLabels(catchClause.Body, labels);
                    }
                    break;
            }
        }

        /// <summary>跳转目标不在最内层 try 体内 → 该跳转离开 try（需先执行其 finally）。</summary>
        private bool IsEscapingJump(BoundLabel target)
        {
            return _tryLocalLabels.Count > 0 && !_tryLocalLabels[^1].Contains(target);
        }

        /// <summary>执行被跳出 try 的 finally：从最内层向外，直到目标 label 属于某层 try 体内为止。</summary>
        private void EmitFinallyForEscape(BoundLabel target)
        {
            for (var i = _finallyStack.Count - 1; i >= 0; i--)
            {
                if (_tryLocalLabels[i].Contains(target))
                {
                    break;
                }

                if (_finallyStack[i] != null)
                {
                    EmitStatement(_finallyStack[i]!);
                }
            }
        }

        /// <summary>return 离开全部活动 try：按内→外执行所有 finally。</summary>
        private void EmitAllFinallys()
        {
            for (var i = _finallyStack.Count - 1; i >= 0; i--)
            {
                if (_finallyStack[i] != null)
                {
                    EmitStatement(_finallyStack[i]!);
                }
            }
        }

        // ------------------------------------------------------------------
        // 表达式
        // ------------------------------------------------------------------

        private LirVirtualRegister EmitExpression(BoundExpression node)
        {
            if (node.ConstantValue != null)
            {
                return EmitConstant(node);
            }

            switch (node.Kind)
            {
                case BoundNodeKind.LiteralExpression:
                    return EmitLiteralExpression((BoundLiteralExpression)node);

                case BoundNodeKind.VariableExpression:
                    {
                        var variable = ((BoundVariableExpression)node).Variable;

                        // 6e-M22 C5：捕获变量读环境对象字段
                        if (variable.IsCaptured && _builder.ClosureRegister != null)
                        {
                            var field = _builder.ClosureClass!.GetField(variable.Name)!;
                            var offset = NativeObjectModel.BuildLayout(_builder.ClosureClass).Offsets[field];
                            var size = NativeObjectModel.FieldSize(field.Type);
                            var result = AllocateRegister(TypeOf(field.Type));
                            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Load, result, LirOperand.Reg(_builder.ClosureRegister), LirOperand.None, offset, size));
                            return result;
                        }

                        var value = GetVariable(variable);

                        // 6e-M23 R7：byref 形参读 = 解引用（寄存器持指针）
                        if (variable is ParameterSymbol { IsByRef: true } byRefParameter)
                        {
                            var loaded = AllocateRegister(TypeOf(byRefParameter.Type));
                            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Load, loaded, LirOperand.Reg(value), LirOperand.None, 0, ReturnSize(byRefParameter.Type)));
                            return loaded;
                        }

                        return value;
                    }

                case BoundNodeKind.AssignmentExpression:
                    {
                        var assignment = (BoundAssignmentExpression)node;
                        var value = EmitExpression(assignment.Expression);

                        // 6e-M22 C5：捕获变量写环境对象字段
                        if (assignment.Variable.IsCaptured && _builder.ClosureRegister != null)
                        {
                            var field = _builder.ClosureClass!.GetField(assignment.Variable.Name)!;
                            var offset = NativeObjectModel.BuildLayout(_builder.ClosureClass).Offsets[field];
                            var size = NativeObjectModel.FieldSize(field.Type);
                            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(_builder.ClosureRegister), LirOperand.Reg(value), offset, size));
                            return value;
                        }

                        // 6e-M23 R7：byref 形参写 = 穿透指针
                        if (assignment.Variable is ParameterSymbol { IsByRef: true })
                        {
                            var pointer = GetVariable(assignment.Variable);
                            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Store, null, LirOperand.Reg(pointer), LirOperand.Reg(value), 0, ReturnSize(assignment.Variable.Type)));
                            return value;
                        }

                        var variable = GetVariable(assignment.Variable);

                        // 阶段 2b：struct 值语义——用户 struct（SpecialType.None 排除基元）赋值存独立副本。
                        if (assignment.Variable.Type is NamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None } && value is { } assignedStructValue)
                        {
                            value = IsNullStructLiteral(assignment.Expression)
                                ? EmitDefaultStructValue((NamedTypeSymbol)assignment.Variable.Type)
                                : EmitCloneStructValue(assignedStructValue, (NamedTypeSymbol)assignment.Variable.Type);
                        }

                        Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Mov, variable, LirOperand.Reg(value)));
                        return variable;
                    }

                case BoundNodeKind.UnaryExpression:
                    return EmitUnaryExpression((BoundUnaryExpression)node);

                case BoundNodeKind.BinaryExpression:
                    return EmitBinaryExpression((BoundBinaryExpression)node);

                case BoundNodeKind.ConditionalExpression:
                    return EmitConditionalExpression((BoundConditionalExpression)node);

                case BoundNodeKind.CallExpression:
                    return EmitCallExpression((BoundCallExpression)node);

                case BoundNodeKind.ConversionExpression:
                    return EmitConversionExpression((BoundConversionExpression)node);

                case BoundNodeKind.ArrayCreationExpression:
                    return EmitArrayCreationExpression((BoundArrayCreationExpression)node);

                case BoundNodeKind.ElementAccessExpression:
                    return EmitElementAccessExpression((BoundElementAccessExpression)node);

                case BoundNodeKind.ElementAssignmentExpression:
                    return EmitElementAssignmentExpression((BoundElementAssignmentExpression)node);

                case BoundNodeKind.MemberAccessExpression:
                    return EmitMemberAccessExpression((BoundMemberAccessExpression)node);

                case BoundNodeKind.MemberCallExpression:
                    return EmitMemberCallExpression((BoundMemberCallExpression)node);

                case BoundNodeKind.ThisExpression:
                    return _builder.ThisRegister ?? throw new Exception("'this' used outside instance context");

                case BoundNodeKind.BaseExpression:
                    // base 与 this 同一对象表示（字段布局含基类区、直调基类实现由调用端处理）
                    return _builder.ThisRegister ?? throw new Exception("'base' used outside instance context");

                case BoundNodeKind.ObjectCreationExpression:
                    return EmitObjectCreationExpression((BoundObjectCreationExpression)node);

                case BoundNodeKind.ConstructorChainExpression:
                    return EmitConstructorChainExpression((BoundConstructorChainExpression)node);

                case BoundNodeKind.MemberAssignmentExpression:
                    return EmitMemberAssignmentExpression((BoundMemberAssignmentExpression)node);

                case BoundNodeKind.FormatExpression:
                    return EmitFormatExpression((BoundFormatExpression)node);

                case BoundNodeKind.IsExpression:
                    return EmitIsExpression((BoundIsExpression)node);

  case BoundNodeKind.AsExpression:
    return EmitAsExpression((BoundAsExpression)node);

   case BoundNodeKind.TypeOperatorExpression:
     // native 后端无 System.Type / RuntimeTypeHandle 运行时设施；
     // 静默给个错值比报错更糟，明确报不支持
     var typeOperator = (BoundTypeOperatorExpression)node;
     throw new Exception(
   "native 后端暂不支持 " + (typeOperator.IsTypeOf ? "typeof" : "sizeof") +
    $"({typeOperator.TypeArgument.Name})。");

                // 6e-M22 C4-c：函数值对象与间接调用
                case BoundNodeKind.FunctionValueExpression:
                    return EmitFunctionValueExpression((BoundFunctionValueExpression)node);

                case BoundNodeKind.InvocationExpression:
                    return EmitInvocationExpression((BoundInvocationExpression)node);

                case BoundNodeKind.ByRefArgument:
                    return EmitByRefArgument((BoundByRefArgument)node);

                case BoundNodeKind.DeclarationPattern:
                    return EmitDeclarationPattern((BoundDeclarationPattern)node);

                case BoundNodeKind.ErrorExpression:
                    return EmitConst(0);

                default:
                    throw new Exception($"Unexpected expression: {node.Kind}");
            }
        }

        private LirVirtualRegister EmitConstant(BoundExpression node)
        {
            var value = node.ConstantValue!.Value;

            if (value == null)
            {
                var register = AllocateRegister(LirType.Addr);
                Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Const, register, LirOperand.Constant(0)));
                return register;
            }

            if (value is string stringValue)
            {
                return EmitStringLiteral(stringValue);
            }

            if (value is int intValue)
            {
                return EmitConst(intValue);
            }

            // 6e-M21 Phase 5：8/16/32 位整数常量统一按 32 位槽发射
            if (value is sbyte or short or byte or ushort or uint)
            {
                return EmitConst((int)System.Convert.ToInt64(value));
            }

            if (value is long longConstValue)
            {
                return EmitLongConst(longConstValue);
            }

            if (value is ulong ulongConstValue)
            {
                return EmitLongConst(unchecked((long)ulongConstValue));
            }

            if (value is bool boolValue)
            {
                return EmitConst(boolValue ? 1 : 0);
            }

            if (value is char charValue)
            {
                return EmitConst(charValue);
            }

            if (value is double doubleValue)
            {
                return EmitDoubleConst(doubleValue);
            }

            if (value is float floatConst)
            {
                return EmitFloatConst(floatConst);
            }

            throw new Exception($"Unexpected constant: {value}");
        }

        private LirVirtualRegister EmitLiteralExpression(BoundLiteralExpression node)
        {
            var value = node.Value;

            if (value == null)
            {
                var register = AllocateRegister(LirType.Addr);
                Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Const, register, LirOperand.Constant(0)));
                return register;
            }

            if (value is string stringValue)
            {
                return EmitStringLiteral(stringValue);
            }

            if (value is int intValue)
            {
                return EmitConst(intValue);
            }

            // 6e-M21 Phase 5：8/16/32 位整数常量统一按 32 位槽发射
            if (value is sbyte or short or byte or ushort or uint)
            {
                return EmitConst((int)System.Convert.ToInt64(value));
            }

            if (value is long longValue)
            {
                return EmitLongConst(longValue);
            }

            if (value is ulong ulongLiteral)
            {
                return EmitLongConst(unchecked((long)ulongLiteral));
            }

            if (value is bool boolValue)
            {
                return EmitConst(boolValue ? 1 : 0);
            }

            if (value is double doubleValue)
            {
                return EmitDoubleConst(doubleValue);
            }

            if (value is float floatLiteral)
            {
                return EmitFloatConst(floatLiteral);
            }

            throw new Exception($"Unexpected literal: {value}");
        }

        private LirVirtualRegister EmitConst(int value)
        {
            var register = AllocateRegister(4);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Const, register, LirOperand.Constant(value)));
            return register;
        }

        /// <summary>64 位整型常量：8 字节槽（x86 由 LirToAssembler 拆低/高两个 dword 立即数）。</summary>
        private LirVirtualRegister EmitLongConst(long value)
        {
            var register = AllocateRegister(LirType.I64);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.Const, register, LirOperand.Constant(value)));
            return register;
        }

        private LirVirtualRegister EmitStringLiteral(string text)
        {
            var key = _irProgram.InternString(text);
            var register = AllocateRegister(LirType.Addr);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.LeaData, register, LirOperand.Data(key)));
            return register;
        }

        private LirVirtualRegister EmitDoubleConst(double value)
        {
            var bits = unchecked((long)BitConverter.DoubleToInt64Bits(value));
            var key = "d:" + unchecked((ulong)bits).ToString("X16");
            _irProgram.AddData(LirDataItem.ByteArray(key, new[]
            {
                (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24),
                (byte)(bits >> 32), (byte)(bits >> 40), (byte)(bits >> 48), (byte)(bits >> 56),
            }));
            var register = AllocateRegister(LirType.F64);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.FConst, register, LirOperand.Data(key)));
            return register;
        }

        /// <summary>float 常量：4 字节数据段 + FConst（single 标志 → movss 装载）（6e-M21 Phase 5b）。</summary>
        private LirVirtualRegister EmitFloatConst(float value)
        {
            var bits = BitConverter.SingleToInt32Bits(value);
            var key = "f:" + unchecked((uint)bits).ToString("X8");
            _irProgram.AddData(LirDataItem.ByteArray(key, new[]
            {
                (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24),
            }));
            var register = AllocateRegister(4);
            Add(_builder.CurrentFunction.Instructions, new LirInstruction(LirOpCode.FConst, register, LirOperand.Data(key), LirOperand.None, 0, 0, true));
            return register;
        }

        private int ElementSize(TypeSymbol type)
        {
            // nint/nuint（原生整型）：元素宽 = 平台指针宽（x64 8 / x86 4）。
            if (type == TypeSymbol.NativeInt32 || type == TypeSymbol.NativeUInt32)
            {
                return _isX64 ? 8 : 4;
            }

            if (type == TypeSymbol.Boolean || type == TypeSymbol.UInt8 || type == TypeSymbol.Int8)
            {
                return 1;
            }

            if (type == TypeSymbol.Char || type == TypeSymbol.UInt16 || type == TypeSymbol.Int16)
            {
                return 2;
            }

            if (type is NamedTypeSymbol { TypeKind: TypeKind.Enum })
            {
                return 4;
            }

            if (type == TypeSymbol.Int64 || type == TypeSymbol.UInt64 || type == TypeSymbol.Double)
            {
                return 8;
            }

            if (type == TypeSymbol.Float)
            {
                return 4;
            }

            return type == TypeSymbol.Int32 || type == TypeSymbol.UInt32 ? 4 : 8;
        }

        // ------------------------------------------------------------------
        // 数组
        // ------------------------------------------------------------------

    }
}
