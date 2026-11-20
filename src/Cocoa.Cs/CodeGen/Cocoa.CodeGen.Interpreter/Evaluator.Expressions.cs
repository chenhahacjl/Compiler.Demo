using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Binding = Cocoa.CodeAnalysis.Binder;
using Symbols = Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Symbols;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;

namespace Cocoa.CodeGen.Interpreter
{
    // 注意：Evaluator 是活跃后端——REPL 求值、DebuggerSession、测试 Evaluate 均消费；仅当 REPL/调试迁向 IlEmitter 后再评估移除。
    /// <summary>
    /// 求值器
    /// </summary>
    internal sealed partial class Evaluator
    {
        private object EvaluateFunctionValue(BoundFunctionValueExpression node)
        {
            // 捕获 lambda：Receiver = 当前环境对象；方法组：Receiver = 接收者求值。
            object? receiver;
            if (node.EnvironmentClass != null)
            {
                receiver = _closureEnvironments.Count > 0 ? PeekClosureEnvironment() : null;
            }
            else if (node.Receiver != null)
            {
                receiver = EvaluateExpression(node.Receiver);
            }
            else
            {
                receiver = null;
            }

            return new EvaluatorFunctionValue(node.Function, receiver);
        }

        private object? EvaluateInvocation(BoundInvocationExpression node)
        {
            var target = EvaluateExpression(node.Callee);

            // 6e-M22 委托真实类型化：具名 delegate（调用列表）→ 快照遍历调用，非 void 返回最后结果
            if (target is EvaluatorDelegateValue multiTarget)
            {
                var argumentValues = node.Arguments.Select(EvaluateExpression).ToArray();
                object? result = null;
                foreach (var entry in multiTarget.Targets)
                {
                    if (entry.Function.ContainingClass != null && entry.Function.IsStatic)
                    {
                        EnsureStaticInit(entry.Function.ContainingClass);
                    }

                    // 契约（3.1）：lambda 环境函数的接收者即环境对象，调用时不作实例目标传参
                    var environment = Cocoa.CodeAnalysis.Contracts.FunctionValueContract.ReceiverIsEnvironment(entry.Function)
                        ? entry.Receiver as ClosureEnvironment : null;
                    result = InvokeFunction(entry.Function,
                        Cocoa.CodeAnalysis.Contracts.FunctionValueContract.ReceiverIsEnvironment(entry.Function) ? null : entry.Receiver,
                        argumentValues, environment);
                }

                return result;
            }

            if (target is not EvaluatorFunctionValue functionValue)
            {
                throw new Exception($"'{node.Callee.Type}' 不是可调用的函数值。");
            }

            if (functionValue.Function.ContainingClass != null && functionValue.Function.IsStatic)
            {
                EnsureStaticInit(functionValue.Function.ContainingClass);
            }

            var argumentValuesSingle = node.Arguments.Select(EvaluateExpression).ToArray();
            var environmentSingle = Cocoa.CodeAnalysis.Contracts.FunctionValueContract.ReceiverIsEnvironment(functionValue.Function)
                ? functionValue.Receiver as ClosureEnvironment : null;

            return InvokeFunction(functionValue.Function,
                Cocoa.CodeAnalysis.Contracts.FunctionValueContract.ReceiverIsEnvironment(functionValue.Function) ? null : functionValue.Receiver,
                argumentValuesSingle, environmentSingle);
        }

        private object? EvaluateVariableExpression(BoundVariableExpression variable)
        {
            if (variable.Variable.Kind == SymbolKind.GlobalVariable)
            {
                return ByRefBox.Deref(_globals[variable.Variable]);
            }

            // 6e-M22 C5：捕获变量读写环境对象字段。
            if (variable.Variable.IsCaptured)
            {
                return ByRefBox.Deref(PeekClosureEnvironment().Slots[variable.Variable]);
            }

            var locals = _locals.Peek();
            return ByRefBox.Deref(locals[variable.Variable]);
        }

        private object? EvaluateAssignmentExpression(BoundAssignmentExpression assignment)
        {
            var value = EvaluateExpression(assignment.Expression);

            // 6e-M19 M5-a：null 赋值合法（可空引用型变量）；其余仍视为内部缺陷
            Debug.Assert(value != null ||
                         assignment.Variable.Type is Symbols.NamedTypeSymbol ||
                         assignment.Variable.Type == TypeSymbol.String ||
                         assignment.Variable.Type == TypeSymbol.Object ||
                         assignment.Variable.Type.ElementType != null);

            Assign(assignment.Variable, value);

            return value;
        }

        private object? EvaluateUnaryExpression(BoundUnaryExpression unary)
        {
            // 用户定义一元运算符重载：静态调用（单参 = 操作数）
            if (unary.Op.IsUserDefined)
            {
                return EvaluateUserDefinedOperator(unary.Syntax, unary.Op.UserDefinedMethod!, unary.Operand);
            }

            var operand = EvaluateExpression(unary.Operand);

            Debug.Assert(operand != null);

            // 5.4b：运算语义单一来源（PrimitiveEval）；
            // 6e-M21 Phase 7：窄整型一元结果升 Int32——归位以结果类型为准
            return PrimitiveEval.Unary(unary.Op.Kind, unary.Op.OperandType, unary.Op.ResultType, operand);
        }

        /// <summary>用户定义运算符求值：包装为等价 <see cref="BoundCallExpression"/> 复用调用路径
        /// （含静态类 .cctor 首次触碰、闭包环境压栈、frame 压栈）。</summary>
        private object? EvaluateUserDefinedOperator(Cocoa.CodeAnalysis.Syntax.SyntaxNode syntax, FunctionSymbol method, params BoundExpression[] arguments)
        {
            return EvaluateCallExpression(new BoundCallExpression(syntax, method, ImmutableArray.Create(arguments)));
        }

        private object? EvaluateBinaryExpression(BoundBinaryExpression binary)
        {
            // 用户定义运算符重载：改走静态调用（复用调用表达式路径，参数 = 左后右）
            if (binary.Op.IsUserDefined)
            {
                return EvaluateUserDefinedOperator(binary.Syntax, binary.Op.UserDefinedMethod!, binary.Left, binary.Right);
            }

            // && / || 短路求值：先算左操作数，仅在需要时算右操作数（符合 C# 语义）。
            // 必须在下方两侧统一求值之前处理，否则右侧副作用会被无条件触发。
            if (binary.Op.Kind == BoundBinaryOperatorKind.LogicalAnd)
            {
                var lv = EvaluateExpression(binary.Left);
                if (!(bool)lv!)
                {
                    return false;
                }

                return (bool)EvaluateExpression(binary.Right)!;
            }

            if (binary.Op.Kind == BoundBinaryOperatorKind.LogicalOr)
            {
                var lv = EvaluateExpression(binary.Left);
                if ((bool)lv!)
                {
                    return true;
                }

                return (bool)EvaluateExpression(binary.Right)!;
            }

            var left = EvaluateExpression(binary.Left);
            var right = EvaluateExpression(binary.Right);

            // 6e-M19 M5-a：引用相等与字符串拼接允许单侧 null（null 字面量比较 / 空串拼接语义）
            Debug.Assert(left != null && right != null ||
                         binary.Op.Kind == BoundBinaryOperatorKind.Equals ||
                         binary.Op.Kind == BoundBinaryOperatorKind.NotEquals ||
                         binary.Op.Kind == BoundBinaryOperatorKind.ReferenceEquals ||
                         binary.Op.Kind == BoundBinaryOperatorKind.ReferenceNotEquals ||
                         (binary.Op.Kind == BoundBinaryOperatorKind.Addition && binary.Type == TypeSymbol.String));

            // 5.4b：运算语义单一来源（PrimitiveEval）；分派域取左操作数静态类型——
            // 算术经 6e-M21 Phase 1 提升后与公共计算类型一致，比较/相等即操作数域
            var status = PrimitiveEval.TryBinary(binary.Op.Kind, binary.Left.Type, left, right, out var result);
            if (status == PrimitiveEvalStatus.Computed)
            {
                return result;
            }

            if (status == PrimitiveEvalStatus.NotComputable)
            {
                // 整数模零：与既有 CLR 行为一致
                throw new DivideByZeroException();
            }

            // Unsupported：引用相等（6e-M19 M2-c）与 string+double 定点拼接由解释器自行处理
            // 6e-M22 委托真实类型化：具名 delegate 组合/移除/调用列表相等
            if (left is EvaluatorDelegateValue leftDelegate && right is EvaluatorDelegateValue rightDelegate)
            {
                switch (binary.Op.Kind)
                {
                    case BoundBinaryOperatorKind.Addition:
                        return leftDelegate.Combine(rightDelegate);
                    case BoundBinaryOperatorKind.Subtraction:
                        return leftDelegate.Remove(rightDelegate);
                    case BoundBinaryOperatorKind.ReferenceEquals:
                        return leftDelegate.Equals(rightDelegate);
                    case BoundBinaryOperatorKind.ReferenceNotEquals:
                        return !leftDelegate.Equals(rightDelegate);
                }
            }

            switch (binary.Op.Kind)
            {
                case BoundBinaryOperatorKind.Addition:
                    return (string)left! + (string)right!;
                case BoundBinaryOperatorKind.ReferenceEquals:
                    return ReferenceEquals(left, right);
                case BoundBinaryOperatorKind.ReferenceNotEquals:
                    return !ReferenceEquals(left, right);
                default:
                    throw new Exception($"Unexpected binary operator {binary.Op}");
            }
        }

        private object? EvaluateConditionalExpression(BoundConditionalExpression node)
        {
            var condition = (bool)EvaluateExpression(node.Condition)!;
            return EvaluateExpression(condition ? node.WhenTrue : node.WhenFalse);
        }

    }
}
