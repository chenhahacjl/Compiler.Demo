using Cocoa.CodeAnalysis.Syntax.Green;

namespace Cocoa.CodeAnalysis.Syntax.Nodes
{
    /// <summary>
    /// 实例化泛型类型名表达式（`ImmutableArray&lt;i32&gt;.Create(...)` 中的 `ImmutableArray&lt;i32&gt;`）。
    /// 作为静态成员接收者：Binder 解析为 BoundStaticTypeExpression（实例化后的类符号）。
    /// </summary>
    public sealed partial class GenericNameExpressionSyntax : ExpressionSyntax
    {
        internal GenericNameExpressionSyntax(SyntaxTree syntaxTree, SyntaxToken identifierToken, TypeArgumentListSyntax typeArguments)
            : base(syntaxTree)
        {
            IdentifierToken = identifierToken;
            TypeArguments = typeArguments;
        }

        public override SyntaxKind Kind => SyntaxKind.GenericNameExpression;

        public SyntaxToken IdentifierToken { get; }
        public TypeArgumentListSyntax TypeArguments { get; }

        public override IEnumerable<SyntaxNode> GetChildren()
        {
            yield return IdentifierToken;
            yield return TypeArguments;
        }
    }
}
