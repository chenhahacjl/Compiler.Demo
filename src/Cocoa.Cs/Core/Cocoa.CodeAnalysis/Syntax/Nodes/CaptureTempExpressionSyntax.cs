using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Green;

namespace Cocoa.CodeAnalysis.Syntax.Nodes
{
    /// <summary>
    /// 链式比较中间值捕获：`$cmpN(value)` —— binder 把 value 求值一次存入合成局部变量，
    /// 返回该变量的引用，保证 `a &lt; b &lt; c` 中 b 只求值一次（Python 语义）。
    /// 仅由 Parser 在链式比较脱糖时合成，不出现在用户源码里。
    /// </summary>
    public sealed partial class CaptureTempExpressionSyntax : ExpressionSyntax
    {
        internal CaptureTempExpressionSyntax(SyntaxTree syntaxTree, SyntaxToken name, ExpressionSyntax expression)
            : base(syntaxTree)
        {
            Name = name;
            Expression = expression;
        }

        public override SyntaxKind Kind => SyntaxKind.CaptureTempExpression;

        public SyntaxToken Name { get; }        // 合成隐藏局部名（如 $cmp0）
        public ExpressionSyntax Expression { get; } // 被捕获求值的表达式

        public override IEnumerable<SyntaxNode> GetChildren()
        {
            yield return Name;
            yield return Expression;
        }
    }
}
