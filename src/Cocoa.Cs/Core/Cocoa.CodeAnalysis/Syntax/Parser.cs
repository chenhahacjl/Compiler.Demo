using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;
using Cocoa.Text;
using System.Collections.Immutable;

namespace Cocoa.CodeAnalysis.Syntax
{
    /// <summary>
    /// 严格 Cocoa 解析器（`.co`）：自包含（sealed），所有 Allow* 以 CO 值内联，
    /// 所有 virtual/abstract 方法替换为具体实现；无继承、无 virtual 方法。
    /// S-5 P2-1：产出 Cocoa 语言节点（<c>Cocoa.CodeAnalysis.Syntax</c>），token 判断保留共享 <see cref="SyntaxKind"/>。
    /// </summary>
    internal sealed partial class Parser
    {
        private readonly DiagnosticBag _diagnostics = new DiagnosticBag();
        private readonly SyntaxTree _syntaxTree;
        private readonly SourceText _text;
        private readonly ImmutableArray<SyntaxToken> _tokens;
        private int _position;
        private int _cmpCounter; // 链式比较捕获中间值的隐藏局部唯一序号

        /// <summary>`>>` 拆分出的合成 token 队列（嵌套泛型 `List<List<int>>`；仅在泛型实参表解析窗口内非空）。</summary>
        private readonly Queue<SyntaxToken> _syntheticTokens = new Queue<SyntaxToken>();

        public Parser(SyntaxTree syntaxTree)
        {
            var tokens = new List<SyntaxToken>();
            var badTokens = new List<SyntaxToken>();

            var lexer = new Lexer(syntaxTree);
            SyntaxToken token;

            do
            {
                token = lexer.Lex();

                if (token.Kind == SyntaxKind.BadToken)
                {
                    badTokens.Add(token);
                }
                else
                {
                    if (badTokens.Count > 0)
                    {
                        var leadingTrivia = token.LeadingTrivia.ToBuilder();
                        var index = 0;

                        foreach (var badToken in badTokens)
                        {
                            foreach (var lt in badToken.LeadingTrivia)
                            {
                                leadingTrivia.Insert(index++, lt);
                            }

                            var trivia = new SyntaxTrivia(syntaxTree, SyntaxKind.SkippedTextTrivia, badToken.Position, badToken.Text);

                            leadingTrivia.Insert(index++, trivia);

                            foreach (var tt in badToken.TrailingTrivia)
                            {
                                leadingTrivia.Insert(index++, tt);
                            }
                        }

                        badTokens.Clear();

                        token = new SyntaxToken(token.SyntaxTree, token.Kind, token.Position, token.Text, token.Value, leadingTrivia.ToImmutable(), token.TrailingTrivia);
                    }

                    tokens.Add(token);
                }

            } while (token.Kind != SyntaxKind.EndOfFileToken);

            _syntaxTree = syntaxTree;
            _text = syntaxTree.Text;
            _tokens = tokens.ToImmutableArray();
            _diagnostics.AddRange(lexer.Diagnostics);
        }

        /// <summary>用预词法 token 构造 Parser（插值洞的子解析；token 属同一 SyntaxTree，Span 绝对定位）。</summary>
        public Parser(SyntaxTree syntaxTree, ImmutableArray<SyntaxToken> tokens)
        {
            _syntaxTree = syntaxTree;
            _text = syntaxTree.Text;
            _tokens = tokens;
        }

        private Parser CreateSubParser(ImmutableArray<SyntaxToken> tokens)
        {
            return new Parser(_syntaxTree, tokens);
        }

        public DiagnosticBag Diagnostics => _diagnostics;

        /// <summary>前瞻扫描上限（1b/B7）：防病态不平衡输入死循环；旧 128 会静默截断长参数表探测。</summary>
        private const int MaxLookahead = 4096;


        private SyntaxToken Peek(int offset)
        {
            var index = _position + offset;
            if (index >= _tokens.Length)
            {
                return _tokens[_tokens.Length - 1];
            }

            return _tokens[index];
        }

        private SyntaxToken Current => _syntheticTokens.Count > 0 ? _syntheticTokens.Peek() : Peek(0);

        private SyntaxToken NextToken()
        {
            if (_syntheticTokens.Count > 0)
            {
                return _syntheticTokens.Dequeue();
            }

            var current = Current;
            _position++;

            return current;
        }

        private SyntaxToken MatchToken(SyntaxKind kind)
        {
            if (Current.Kind == kind)
            {
                return NextToken();
            }

            _diagnostics.ReportUnexpectedToken(Current.Location, Current.Kind, kind);
            return new SyntaxToken(_syntaxTree, kind, Current.Position, null, null, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
        }

        private void ReportError(TextLocation location, string message) => _diagnostics.ReportError(location, message);

        public SyntaxNode ParseCompilationUnit()
        {
            var members = ParseMembers();
            var endOfFileToken = MatchToken(SyntaxKind.EndOfFileToken);

            return new CompilationUnitSyntax(_syntaxTree, members, endOfFileToken);
        }

        private ImmutableArray<MemberSyntax> ParseMembers()
        {
            var members = ImmutableArray.CreateBuilder<MemberSyntax>();

            while (Current.Kind != SyntaxKind.EndOfFileToken)
            {
                if (Current.Kind == SyntaxKind.SemicolonToken)
                {
                    NextToken();
                    continue;
                }

                var startToken = Current;

                var member = ParseMember();
                members.Add(member);

                if (Current == startToken)
                {
                    NextToken();
                }
            }

            return members.ToImmutable();
        }

        // ==================== Expressions ====================

        private ExpressionSyntax ParseAssignmentExpression()
        {
            if (Peek(0).Kind == SyntaxKind.IdentifierToken)
            {
                switch (Peek(1).Kind)
                {
                    case SyntaxKind.PlusEqualsToken:
                    case SyntaxKind.MinusEqualsToken:
                    case SyntaxKind.StarEqualsToken:
                    case SyntaxKind.SlashEqualsToken:
                    case SyntaxKind.PercentEqualsToken:
                    case SyntaxKind.ShiftLeftEqualsToken:
                    case SyntaxKind.ShiftRightEqualsToken:
                    case SyntaxKind.AmpersandEqualsToken:
                    case SyntaxKind.PipeEqualsToken:
                    case SyntaxKind.HatEqualsToken:
                    case SyntaxKind.QuestionQuestionEqualsToken:
                    case SyntaxKind.EqualsToken:
                    {
                        var identifierToken = NextToken();
                        var operatorToken = NextToken();
                        var right = ParseAssignmentExpression();
                        var target = new NameExpressionSyntax(_syntaxTree, identifierToken);

                        return new AssignmentExpressionSyntax(_syntaxTree, target, operatorToken, right);
                    }
                }
            }

            var expression = ParseBinaryExpression();

            switch (Current.Kind)
            {
                case SyntaxKind.PlusEqualsToken:
                case SyntaxKind.MinusEqualsToken:
                case SyntaxKind.StarEqualsToken:
                case SyntaxKind.SlashEqualsToken:
                case SyntaxKind.PercentEqualsToken:
                case SyntaxKind.ShiftLeftEqualsToken:
                case SyntaxKind.ShiftRightEqualsToken:
                case SyntaxKind.AmpersandEqualsToken:
                case SyntaxKind.PipeEqualsToken:
                case SyntaxKind.HatEqualsToken:
                case SyntaxKind.QuestionQuestionEqualsToken:
                case SyntaxKind.EqualsToken:
                {
                    var operatorToken = NextToken();
                    var right = ParseAssignmentExpression();

                    return new AssignmentExpressionSyntax(_syntaxTree, expression, operatorToken, right);
                }
            }

            if (Current.Kind == SyntaxKind.QuestionToken)
            {
                return ParseConditionalExpression(expression);
            }

            return expression;
        }

        private ExpressionSyntax ParseConditionalExpression(ExpressionSyntax condition)
        {
            var questionToken = MatchToken(SyntaxKind.QuestionToken);
            var whenTrue = ParseExpression();
            var colonToken = MatchToken(SyntaxKind.ColonToken);
            var whenFalse = ParseExpression();

            return new ConditionalExpressionSyntax(_syntaxTree, condition, questionToken, whenTrue, colonToken, whenFalse);
        }

        /// <summary>严格顺序关系运算符（链式比较参与运算的一类）。</summary>
        private static bool IsRelationalKind(SyntaxKind k) =>
            k == SyntaxKind.LessToken || k == SyntaxKind.LessOrEqualsToken ||
            k == SyntaxKind.GreaterToken || k == SyntaxKind.GreaterOrEqualsToken;

        private ExpressionSyntax ParseBinaryExpression(int parentPrecedence = 0)
        {
            ExpressionSyntax left;
            var unaryOperatorPrecedence = Current.Kind.GetUnaryOperatorPrecedence();
            if (unaryOperatorPrecedence != 0 && unaryOperatorPrecedence >= parentPrecedence)
            {
                var operatorToken = NextToken();
                var operand = ParseBinaryExpression(unaryOperatorPrecedence);
                left = new UnaryExpressionSyntax(_syntaxTree, operatorToken, operand);
            }
            else
            {
                left = ParsePrimaryExpression();
                left = ParsePostfixExpressions(left);

                // switch 表达式（语言后置件）：`x switch { 1 => a, _ => b }` 降级为嵌套条件表达式。
                // 仅 `switch` 后紧跟 `{` 才按表达式；switch 语句 `switch (expr)`（后跟 `(`）是语句级，不在此触发。
                if (Current.Kind == SyntaxKind.SwitchKeyword && Peek(1).Kind == SyntaxKind.OpenBraceToken)
                {
                    left = ParseSwitchExpression(left);
                }
            }

            while (true)
            {
                var precedence = Current.Kind.GetBinaryOperatorPrecedence();
                if (precedence == 0 || precedence <= parentPrecedence)
                {
                    break;
                }

                if (Current.Kind == SyntaxKind.IsKeyword)
                {
                    var isKeyword = NextToken();

                    // 检查是否是声明模式（类型 + 变量名）：is int n
                    if (Current.Kind == SyntaxKind.IdentifierToken && Peek(1).Kind == SyntaxKind.IdentifierToken)
                    {
                        var pattern = ParsePattern();
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, null, pattern);
                    }
                    // 检查是否是关系模式：is > 0 / is <= 10
                    else if (Current.Kind == SyntaxKind.GreaterToken ||
                             Current.Kind == SyntaxKind.GreaterOrEqualsToken ||
                             Current.Kind == SyntaxKind.LessToken ||
                             Current.Kind == SyntaxKind.LessOrEqualsToken)
                    {
                        var pattern = ParsePattern();
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, null, pattern);
                    }
                    // 检查是否是 not 模式：is not null
                    else if (Current.Kind == SyntaxKind.NotKeyword)
                    {
                        var pattern = ParsePattern();
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, null, pattern);
                    }
                    // 常量模式：is null / is 0 / is "hello"
                    else if (Current.Kind == SyntaxKind.NullKeyword ||
                             Current.Kind == SyntaxKind.NumberToken ||
                             Current.Kind == SyntaxKind.DoubleToken ||
                             Current.Kind == SyntaxKind.StringToken ||
                             Current.Kind == SyntaxKind.TrueKeyword ||
                             Current.Kind == SyntaxKind.FalseKeyword)
                    {
                        var pattern = ParsePattern();
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, null, pattern);
                    }
                    // 属性模式：is { Length: > 0 }
                    else if (Current.Kind == SyntaxKind.OpenBraceToken)
                    {
                        var pattern = ParsePattern();
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, null, pattern);
                    }
                    // 括号模式（分组）：is (1 or 2) / is (> 0 and < 10)
                    // `is` 后面的分派是**逐个 lookahead 硬列**的（C# 的模式起始符种类多，
                    // 这里没有用「默认都交给 ParsePattern」）。漏掉 `(` 会直接掉到下面的
                    // 类型测试分支，报 Unexpected token <OpenParenthesisToken>。
                    else if (Current.Kind == SyntaxKind.OpenParenthesisToken)
                    {
                        var pattern = ParsePattern();
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, null, pattern);
                    }
                    // 列表模式：is [1, 2, 3] / is [1, .., 3] / is []
                    else if (Current.Kind == SyntaxKind.OpenBracketToken)
                    {
                        var pattern = ParsePattern();
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, null, pattern);
                    }
                    else
                    {
                        // 类型测试：is TypeName
                        var isTypeName = MatchToken(SyntaxKind.IdentifierToken);
                        left = new IsExpressionSyntax(_syntaxTree, left, isKeyword, isTypeName);
                    }
                    continue;
                }

                if (Current.Kind == SyntaxKind.AsKeyword)
                {
                    var asKeyword = NextToken();
                    var asTypeName = MatchToken(SyntaxKind.IdentifierToken);
                    left = new AsExpressionSyntax(_syntaxTree, left, asKeyword, asTypeName);
                    continue;
                }

                var operatorToken = NextToken();
                var right = ParseBinaryExpression(precedence);

                // 链式比较：a < b < c → (a < $cmp0(b)) && ($cmp0 < c)。
                // 每个被复用的中间表达式包成 CaptureTemp —— binder 求值一次存入隐藏局部，
                // 后续比较只读该局部，保证副作用只发生一次（Python 语义）。
                if (IsRelationalKind(operatorToken.Kind) && IsRelationalKind(Current.Kind))
                {
                    var capName = "$cmp" + _cmpCounter++;
                    var capTok = new SyntaxToken(_syntaxTree, SyntaxKind.IdentifierToken,
                        operatorToken.Position, capName, capName, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                    var capture = new CaptureTempExpressionSyntax(_syntaxTree, capTok, right);
                    var bin = new BinaryExpressionSyntax(_syntaxTree, left, operatorToken, capture);
                    var chain = (ExpressionSyntax)bin;
                    var prevName = capTok;
                    while (IsRelationalKind(Current.Kind))
                    {
                        var op2 = NextToken();
                        var right2 = ParseBinaryExpression(precedence);
                        var vref = new NameExpressionSyntax(_syntaxTree, prevName);
                        ExpressionSyntax rhs = right2;
                        if (IsRelationalKind(Current.Kind))
                        {
                            var capName2 = "$cmp" + _cmpCounter++;
                            var capTok2 = new SyntaxToken(_syntaxTree, SyntaxKind.IdentifierToken,
                                op2.Position, capName2, capName2, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                            rhs = new CaptureTempExpressionSyntax(_syntaxTree, capTok2, right2);
                            prevName = capTok2;
                        }

                        var cmp2 = new BinaryExpressionSyntax(_syntaxTree, vref, op2, rhs);
                        var andTok = new SyntaxToken(_syntaxTree, SyntaxKind.AmpersandAmpersandToken,
                            op2.Position, "&&", "&&", ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                        chain = new BinaryExpressionSyntax(_syntaxTree, chain, andTok, cmp2);
                    }

                    left = chain;
                }
                else
                {
                    left = new BinaryExpressionSyntax(_syntaxTree, left, operatorToken, right);
                }
            }

            return left;
        }

        private ExpressionSyntax ParsePrimaryExpression()
        {
            switch (Current.Kind)
            {
                case SyntaxKind.OpenParenthesisToken:
                    if (IsLambdaParenStart())
                    {
                        return ParseLambdaExpression();
                    }

                    if (IsCastStart())
                    {
                        return ParseCastExpression();
                    }

                    return ParseParenthesizedExpression();

                case SyntaxKind.NewKeyword:
                    return ParseArrayCreationExpression();

                case SyntaxKind.OpenBracketToken:
                    // 集合表达式（C# 12）：`[1, 2, 3]` / `[..a, 4]`。左括号 primary 入口。
                    return ParseCollectionExpression();

                case SyntaxKind.FalseKeyword:
                case SyntaxKind.TrueKeyword:
                    return ParseBooleanLiteral();

                case SyntaxKind.NullKeyword:
                    return ParseNullLiteral();

                case SyntaxKind.NumberToken:
                case SyntaxKind.DoubleToken:
                    return ParseNumberLiteral();

                case SyntaxKind.StringToken:
                case SyntaxKind.VerbatimStringToken:
                case SyntaxKind.RawStringToken:
                    return ParseStringLiteral();

                case SyntaxKind.InterpolatedStringToken:
                    return ParseInterpolatedStringExpression();

                case SyntaxKind.CharToken:
                    return ParseCharLiteral();

                case SyntaxKind.ThisKeyword:
                    return new ThisExpressionSyntax(_syntaxTree, NextToken());

                case SyntaxKind.OutKeyword:
                case SyntaxKind.RefKeyword:
                    return ParseByRefArgumentExpression();

                case SyntaxKind.BaseKeyword:
                    return new BaseExpressionSyntax(_syntaxTree, NextToken());

                    case SyntaxKind.NameofKeyword:
                        return ParseNameofExpression();

                    case SyntaxKind.TypeofKeyword:
                    case SyntaxKind.SizeofKeyword:
                        return ParseTypeOperatorExpression();

                    case SyntaxKind.IdentifierToken:
                default:
                    return ParseNameOrCallExpression();
            }
        }

        private ExpressionSyntax ParseByRefArgumentExpression()
        {
            var keyword = NextToken();

            // out var <id>：内联声明实参（6e-M23 后续切片）——`out` + 声明表达式 `var v`，类型由绑定层按形参推断
            if (keyword.Kind == SyntaxKind.OutKeyword &&
                Current.Kind == SyntaxKind.VarKeyword &&
                Peek(1).Kind == SyntaxKind.IdentifierToken)
            {
                var varToken = NextToken();
                var identifier = NextToken();
                return new ByRefArgumentExpressionSyntax(_syntaxTree, keyword,
                    new DeclarationExpressionSyntax(_syntaxTree, varToken, identifier));
            }

            var expression = ParseBinaryExpression(6);

            return new ByRefArgumentExpressionSyntax(_syntaxTree, keyword, expression);
        }

        /// <summary>switch 表达式（语言后置件）：`x switch { 1 => a, _ => b }` 降级为嵌套条件表达式（零 binder/发射改动）。</summary>
        private ExpressionSyntax ParseSwitchExpression(ExpressionSyntax operand)
        {
            MatchToken(SyntaxKind.SwitchKeyword);
            MatchToken(SyntaxKind.OpenBraceToken);

            var arms = new List<(ExpressionSyntax? Condition, ExpressionSyntax Result)>();
            while (Current.Kind != SyntaxKind.CloseBraceToken && Current.Kind != SyntaxKind.EndOfFileToken)
            {
                ExpressionSyntax? condition = null;

                if (Current.Kind == SyntaxKind.IdentifierToken && Current.Text == "_")
                {
                    NextToken(); // default arm `_`
                }
                else if (Current.Kind == SyntaxKind.IsKeyword)
                {
                    // is 模式 arm：`is int n` / `is null` / `is > 0`
                    var isKeyword = NextToken();
                    var pattern = ParsePattern();
                    var isExpr = new IsExpressionSyntax(_syntaxTree, operand, isKeyword, null, pattern);
                    condition = isExpr;
                }
                else if (Current.Kind == SyntaxKind.OpenBraceToken)
                {
                    // 属性模式 arm：`{ Length: > 0 }`
                    var pattern = ParsePattern();
                    var isKeyword = new SyntaxToken(_syntaxTree, SyntaxKind.IsKeyword, pattern.Span.Start, "is", null,
                        ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                    var isExpr = new IsExpressionSyntax(_syntaxTree, operand, isKeyword, null, pattern);
                    condition = isExpr;
                }
                else if (Current.Kind == SyntaxKind.NotKeyword ||
                         Current.Kind == SyntaxKind.GreaterToken ||
                         Current.Kind == SyntaxKind.GreaterOrEqualsToken ||
                         Current.Kind == SyntaxKind.LessToken ||
                         Current.Kind == SyntaxKind.LessOrEqualsToken)
                {
                    // 关系/not 模式 arm：`> 0` / `not null`
                    var pattern = ParsePattern();
                    var isKeyword = new SyntaxToken(_syntaxTree, SyntaxKind.IsKeyword, pattern.Span.Start, "is", null,
                        ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                    var isExpr = new IsExpressionSyntax(_syntaxTree, operand, isKeyword, null, pattern);
                    condition = isExpr;
                }
                else
                {
                    // 常量匹配 arm：`1` / `"hello"` → 降级为 `operand == case`
                    condition = ParseExpression();
                }

                MatchToken(SyntaxKind.FatArrowToken);
                var result = ParseExpression();
                arms.Add((condition, result));

                if (Current.Kind == SyntaxKind.CommaToken)
                {
                    NextToken();
                }
            }

            MatchToken(SyntaxKind.CloseBraceToken);

            // 降级：自后向前构造 `condition ? result : rest` 链；default(`_`) 为最终兜底
            ExpressionSyntax? resultExpr = null;
            for (var i = arms.Count - 1; i >= 0; i--)
            {
                var (cond, armResult) = arms[i];
                if (cond == null)
                {
                    resultExpr = armResult;
                    continue;
                }

                // 对常量匹配（非 is 表达式），降级为 `operand == case`
                ExpressionSyntax condition;
                if (cond is not IsExpressionSyntax)
                {
                    var equals = new SyntaxToken(_syntaxTree, SyntaxKind.EqualsEqualsToken, cond.Span.Start, "==", null,
                        ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                    condition = new BinaryExpressionSyntax(_syntaxTree, operand, equals, cond);
                }
                else
                {
                    condition = cond;
                }

                var question = new SyntaxToken(_syntaxTree, SyntaxKind.QuestionToken, armResult.Span.Start, "?", null,
                    ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                var colon = new SyntaxToken(_syntaxTree, SyntaxKind.ColonToken, armResult.Span.Start, ":", null,
                    ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                resultExpr = new ConditionalExpressionSyntax(_syntaxTree, condition, question, armResult, colon, resultExpr ?? armResult);
            }

            return resultExpr ?? new LiteralExpressionSyntax(_syntaxTree, new SyntaxToken(_syntaxTree, SyntaxKind.NumberToken, operand.Span.Start, "0", 0, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty));
        }

        private bool IsLambdaParenStart()
        {
            if (Peek(0).Kind != SyntaxKind.OpenParenthesisToken)
            {
                return false;
            }

            var depth = 0;
            var i = 0;

            while (i < MaxLookahead)
            {
                switch (Peek(i).Kind)
                {
                    case SyntaxKind.OpenParenthesisToken:
                        depth++;
                        i++;
                        break;

                    case SyntaxKind.CloseParenthesisToken:
                        depth--;
                        i++;
                        if (depth == 0)
                        {
                            return Peek(i).Kind == SyntaxKind.FatArrowToken;
                        }

                        break;

                    case SyntaxKind.IdentifierToken:
                    case SyntaxKind.CommaToken:
                    case SyntaxKind.ColonToken:
                    case SyntaxKind.LessToken:
                    case SyntaxKind.GreaterToken:
                    case SyntaxKind.ShiftRightToken:
                    case SyntaxKind.OpenBracketToken:
                    case SyntaxKind.CloseBracketToken:
                    case SyntaxKind.OutKeyword:
                    case SyntaxKind.RefKeyword:
                        i++;
                        break;

                    default:
                        return false;
                }
            }

            return false;
        }

        private ExpressionSyntax ParseLambdaExpression()
        {
            var nodesAndSeparators = ImmutableArray.CreateBuilder<SyntaxNode>();
            SyntaxToken? openParenthesisToken = null;
            SyntaxToken? closeParenthesisToken = null;
            var hasExplicitParameterTypes = true;

            if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                openParenthesisToken = NextToken();
                var sawExplicit = false;
                var sawImplicit = false;

                if (Current.Kind != SyntaxKind.CloseParenthesisToken)
                {
                    while (true)
                    {
                        if (Current.Kind == SyntaxKind.IdentifierToken &&
                            (Peek(1).Kind == SyntaxKind.CommaToken ||
                             Peek(1).Kind == SyntaxKind.CloseParenthesisToken))
                        {
                            ReportError(Current.Location, "lambda 参数须显式标注类型，如 '(x: int) => …'。");

                            sawImplicit = true;
                            var identifier = MatchToken(SyntaxKind.IdentifierToken);
                            var missingType = new TypeClauseSyntax(
                                _syntaxTree,
                                null,
                                new SyntaxToken(_syntaxTree, SyntaxKind.IdentifierToken, Current.Position, null, null, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty));
                            nodesAndSeparators.Add(new ParameterSyntax(_syntaxTree, identifier, missingType));
                        }
                        else
                        {
                            sawExplicit = true;
                            var lambdaParameter = ParseParameter();
                            var lambdaModifier = lambdaParameter.Modifier;
                            if (lambdaModifier != null)
                            {
                                ReportError(lambdaModifier.Location, "lambda 形参不支持 out/ref 修饰符。");
                            }
                            nodesAndSeparators.Add(lambdaParameter);
                        }

                        if (Current.Kind == SyntaxKind.CommaToken)
                        {
                            nodesAndSeparators.Add(NextToken());
                            continue;
                        }

                        break;
                    }
                }

                if (sawExplicit && sawImplicit)
                {
                    ReportError(openParenthesisToken.Location, "lambda 参数须全部显式标注或全部隐式，不可混用。");
                }

                hasExplicitParameterTypes = !sawImplicit;
                closeParenthesisToken = MatchToken(SyntaxKind.CloseParenthesisToken);
            }
            else
            {
                ReportError(Current.Location, "Cocoa lambda 参数须用括号包裹（如 '(x: int) => …'），不支持免括号写法。");
                var identifier = MatchToken(SyntaxKind.IdentifierToken);
                var missingType = new TypeClauseSyntax(
                    _syntaxTree,
                    null,
                    new SyntaxToken(_syntaxTree, SyntaxKind.IdentifierToken, Current.Position, null, null, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty));
                nodesAndSeparators.Add(new ParameterSyntax(_syntaxTree, identifier, missingType));
            }

            var arrowToken = MatchToken(SyntaxKind.FatArrowToken);

            SyntaxNode body = Current.Kind == SyntaxKind.OpenBraceToken
                ? ParseBlockStatement()
                : ParseExpression();

            return new LambdaExpressionSyntax(
                _syntaxTree,
                openParenthesisToken,
                new SeparatedSyntaxList<ParameterSyntax>(nodesAndSeparators.ToImmutable()),
                closeParenthesisToken,
                hasExplicitParameterTypes,
                arrowToken,
                body);
        }

        private bool IsCastStart()
        {
            if (Peek(1).Kind != SyntaxKind.IdentifierToken || Peek(2).Kind != SyntaxKind.CloseParenthesisToken)
            {
                return false;
            }

            switch (Peek(3).Kind)
            {
                case SyntaxKind.IdentifierToken:
                case SyntaxKind.NumberToken:
                case SyntaxKind.DoubleToken:
                case SyntaxKind.StringToken:
                case SyntaxKind.VerbatimStringToken:
                case SyntaxKind.RawStringToken:
                case SyntaxKind.InterpolatedStringToken:
                case SyntaxKind.CharToken:
                case SyntaxKind.OpenParenthesisToken:
                case SyntaxKind.NewKeyword:
                case SyntaxKind.TrueKeyword:
                case SyntaxKind.FalseKeyword:
                case SyntaxKind.NullKeyword:
                case SyntaxKind.BangToken:
                case SyntaxKind.MinusToken:
                case SyntaxKind.PlusToken:
                case SyntaxKind.TildeToken:
                    return true;
                default:
                    return false;
            }
        }

        private ExpressionSyntax ParseCastExpression()
        {
            var openParenthesisToken = NextToken();
            var typeName = NextToken();
            var closeParenthesisToken = MatchToken(SyntaxKind.CloseParenthesisToken);
            var expression = ParseBinaryExpression(6);
            return new CastExpressionSyntax(_syntaxTree, openParenthesisToken, typeName, closeParenthesisToken, expression);
        }

        private ExpressionSyntax ParseParenthesizedExpression()
        {
            var left = MatchToken(SyntaxKind.OpenParenthesisToken);
            var expression = ParseExpression();
            if (Current.Kind == SyntaxKind.CommaToken)
            {
                // 元组（语言后置件）：`(a, b, ...)` —— 括号内首个表达式后紧跟逗号即元组。
                var nodesAndSeparators = ImmutableArray.CreateBuilder<SyntaxNode>();
                nodesAndSeparators.Add(expression);
                while (Current.Kind == SyntaxKind.CommaToken)
                {
                    var comma = MatchToken(SyntaxKind.CommaToken);
                    nodesAndSeparators.Add(comma);
                    var element = ParseExpression();
                    nodesAndSeparators.Add(element);
                }

                var tupleRight = MatchToken(SyntaxKind.CloseParenthesisToken);
                var elements = new SeparatedSyntaxList<ExpressionSyntax>(nodesAndSeparators.ToImmutable());
                return new TupleExpressionSyntax(_syntaxTree, left, elements, tupleRight);
            }

            var right = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new ParenthesizedExpressionSyntax(_syntaxTree, left, expression, right);
        }

        private ExpressionSyntax ParseBooleanLiteral()
        {
            var isTrue = Current.Kind == SyntaxKind.TrueKeyword;
            var keywordToken = isTrue ? MatchToken(SyntaxKind.TrueKeyword) : MatchToken(SyntaxKind.FalseKeyword);

            return new LiteralExpressionSyntax(_syntaxTree, keywordToken, isTrue);
        }

        private ExpressionSyntax ParseNullLiteral()
        {
            var keywordToken = MatchToken(SyntaxKind.NullKeyword);
            return new LiteralExpressionSyntax(_syntaxTree, keywordToken, (object)null!);
        }

        private ExpressionSyntax ParseNameofExpression()
        {
            var nameofKeyword = MatchToken(SyntaxKind.NameofKeyword);
            var openParen = MatchToken(SyntaxKind.OpenParenthesisToken);
            var argument = ParseExpression();
            var closeParen = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new NameofExpressionSyntax(_syntaxTree, nameofKeyword, openParen, argument, closeParen);
        }

        /// <summary>类型运算：<c>typeof(T)</c> / <c>sizeof(T)</c>——括号内是**前缀类型**（非 <c>名称: 类型</c> 形态）。</summary>
        private ExpressionSyntax ParseTypeOperatorExpression()
        {
            var operatorToken = NextToken();
            var openParen = MatchToken(SyntaxKind.OpenParenthesisToken);
            var type = ParsePrefixTypeClause();
            var closeParen = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new TypeOperatorExpressionSyntax(_syntaxTree, operatorToken, openParen, type, closeParen);
        }

        private ExpressionSyntax ParseNumberLiteral()
        {
            var numberToken = Current.Kind == SyntaxKind.DoubleToken
                ? MatchToken(SyntaxKind.DoubleToken)
                : MatchToken(SyntaxKind.NumberToken);

            return new LiteralExpressionSyntax(_syntaxTree, numberToken);
        }

        private ExpressionSyntax ParseStringLiteral()
        {
            var stringToken = Current.Kind is SyntaxKind.StringToken or SyntaxKind.VerbatimStringToken or SyntaxKind.RawStringToken
                ? NextToken()
                : MatchToken(SyntaxKind.StringToken);

            return new LiteralExpressionSyntax(_syntaxTree, stringToken);
        }

        private ExpressionSyntax ParseInterpolatedStringExpression()
        {
            var interpolatedToken = NextToken();
            var parts = (InterpolatedStringPart[])interpolatedToken.Value!;
            var contents = ImmutableArray.CreateBuilder<InterpolatedStringContentSyntax>();

            foreach (var part in parts)
            {
                if (part.Kind == InterpolatedStringPartKind.Literal)
                {
                    var textToken = new SyntaxToken(_syntaxTree, SyntaxKind.StringToken, part.Start, part.Text, part.Text, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                    contents.Add(new InterpolatedStringTextSyntax(_syntaxTree, textToken));
                }
                else
                {
                    contents.Add(ParseHoleExpression(part.Start, part.End));
                }
            }

            return new InterpolatedStringExpressionSyntax(_syntaxTree, interpolatedToken, contents.ToImmutable());
        }

        private InterpolationSyntax ParseHoleExpression(int start, int end)
        {
            var lexer = new Lexer(_syntaxTree, start);
            var tokens = new List<SyntaxToken>();
            SyntaxToken token;
            do
            {
                token = lexer.Lex();
                tokens.Add(token);
            } while (token.Kind != SyntaxKind.EndOfFileToken && token.Position < end);

            if (tokens.Count == 0 || tokens[^1].Kind != SyntaxKind.EndOfFileToken)
            {
                tokens.Add(new SyntaxToken(_syntaxTree, SyntaxKind.EndOfFileToken, end, "\0", null, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty));
            }

            var holeParser = CreateSubParser(tokens.ToImmutableArray());
            var expression = holeParser.ParseExpression();

            SyntaxToken? commaToken = null;
            ExpressionSyntax? alignment = null;
            SyntaxToken? colonToken = null;
            SyntaxToken? formatToken = null;

            if (holeParser.Current.Kind == SyntaxKind.CommaToken)
            {
                commaToken = holeParser.NextToken();
                alignment = holeParser.ParseAlignment();
            }

            if (holeParser.Current.Kind == SyntaxKind.ColonToken)
            {
                colonToken = holeParser.NextToken();
                formatToken = ParseFormatSpecifier(holeParser, end);
            }

            _diagnostics.AddRange(holeParser.Diagnostics);
            return new InterpolationSyntax(_syntaxTree, expression, commaToken, alignment, colonToken, formatToken);
        }

        private ExpressionSyntax ParseAlignment()
        {
            var negate = Current.Kind == SyntaxKind.MinusToken;
            if (negate)
            {
                NextToken();
            }

            if (Current.Kind != SyntaxKind.NumberToken)
            {
                return new LiteralExpressionSyntax(_syntaxTree, MatchToken(SyntaxKind.NumberToken));
            }

            var numberToken = NextToken();
            var value = (int)numberToken.Value!;
            if (negate)
            {
                value = -value;
            }

            return new LiteralExpressionSyntax(_syntaxTree, numberToken, value);
        }

        private SyntaxToken ParseFormatSpecifier(Parser holeParser, int end)
        {
            var formatStart = holeParser.Current.Position;
            var length = end - formatStart;
            if (length > 0 && _text[end - 1] == '}')
            {
                length--;
            }

            var formatText = length > 0 ? _text.ToString(formatStart, length) : "";
            formatText = formatText.Trim();
            return new SyntaxToken(_syntaxTree, SyntaxKind.StringToken, formatStart, formatText, formatText, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
        }

        private ExpressionSyntax ParseCharLiteral()
        {
            var charToken = MatchToken(SyntaxKind.CharToken);

            return new LiteralExpressionSyntax(_syntaxTree, charToken);
        }

        private ExpressionSyntax ParseNameOrCallExpression()
        {
            if (Peek(1).Kind == SyntaxKind.LessToken)
            {
                var afterAngles = ScanBalancedAngleSuffix(1);
                if (afterAngles > 0 && Peek(afterAngles).Kind == SyntaxKind.DotToken)
                {
                    return ParseGenericNameExpression();
                }

                if (afterAngles > 0 && Peek(afterAngles).Kind == SyntaxKind.OpenParenthesisToken)
                {
                    return ParseGenericCallExpression();
                }
            }

            if (Peek(0).Kind == SyntaxKind.IdentifierToken && Peek(1).Kind == SyntaxKind.OpenParenthesisToken)
            {
                return ParseCallExpression();
            }

            return ParseNameExpression();
        }

        /// <summary>Instantiated generic type as a static-member receiver: `ImmutableArray&lt;i32&gt;.Create(...)`.</summary>
        private ExpressionSyntax ParseGenericNameExpression()
        {
            var identifier = MatchToken(SyntaxKind.IdentifierToken);
            var typeArguments = ParseTypeArgumentList();
            return new GenericNameExpressionSyntax(_syntaxTree, identifier, typeArguments);
        }

        private ExpressionSyntax ParseGenericCallExpression()
        {
            var identifier = MatchToken(SyntaxKind.IdentifierToken);
            var typeArguments = ParseTypeArgumentList();
            var openParenthesisToken = MatchToken(SyntaxKind.OpenParenthesisToken);
            var arguments = ParseArguments();
            var closeParenthesisToken = MatchToken(SyntaxKind.CloseParenthesisToken);

            return new CallExpressionSyntax(_syntaxTree, identifier, typeArguments, openParenthesisToken, arguments, closeParenthesisToken);
        }

        private ExpressionSyntax ParseCallExpression()
        {
            var identifier = MatchToken(SyntaxKind.IdentifierToken);
            var openParenthesisToken = MatchToken(SyntaxKind.OpenParenthesisToken);
            var arguments = ParseArguments();
            var closeParenthesisToken = MatchToken(SyntaxKind.CloseParenthesisToken);

            return new CallExpressionSyntax(_syntaxTree, identifier, typeArguments: null, openParenthesisToken, arguments, closeParenthesisToken);
        }

        private SeparatedSyntaxList<ExpressionSyntax> ParseArguments()
        {
            var nodesAndSeparators = ImmutableArray.CreateBuilder<SyntaxNode>();

            var parseNextArgument = true;
            while (parseNextArgument &&
                Current.Kind != SyntaxKind.CloseParenthesisToken &&
                Current.Kind != SyntaxKind.EndOfFileToken)
            {
                ExpressionSyntax expression;
                if (Current.Kind == SyntaxKind.IdentifierToken && Peek(1).Kind == SyntaxKind.ColonToken)
                {
                    // 命名实参（语言后置件）：`名: 值` —— 实参位标识符后紧跟冒号即命名参数。
                    var name = MatchToken(SyntaxKind.IdentifierToken);
                    var colon = MatchToken(SyntaxKind.ColonToken);
                    var value = ParseExpression();
                    expression = new NamedArgumentExpressionSyntax(_syntaxTree, name, colon, value);
                }
                else
                {
                    expression = ParseExpression();
                }

                nodesAndSeparators.Add(expression);

                if (Current.Kind == SyntaxKind.CommaToken)
                {
                    var comma = MatchToken(SyntaxKind.CommaToken);
                    nodesAndSeparators.Add(comma);
                }
                else
                {
                    parseNextArgument = false;
                }
            }

            return new SeparatedSyntaxList<ExpressionSyntax>(nodesAndSeparators.ToImmutable());
        }

        private ExpressionSyntax ParseNameExpression()
        {
            var identifierToken = MatchToken(SyntaxKind.IdentifierToken);

            return new NameExpressionSyntax(_syntaxTree, identifierToken);
        }

        private ExpressionSyntax ParsePostfixExpressions(ExpressionSyntax expression)
        {
            while (true)
            {
                if (Current.Kind == SyntaxKind.OpenBracketToken)
                {
                    var openBracketToken = NextToken();

                    // Parse range expression: [start..end] / [start..] / [..end] / [..]
                    ExpressionSyntax? rangeLeft = null;
                    if (Current.Kind != SyntaxKind.DotDotToken)
                    {
                        rangeLeft = ParseExpression();
                    }

                    if (Current.Kind == SyntaxKind.DotDotToken)
                    {
                        var dotDotToken = NextToken();
                        ExpressionSyntax? rangeRight = null;
                        if (Current.Kind != SyntaxKind.CloseBracketToken)
                        {
                            rangeRight = ParseExpression();
                        }
                        var index = new RangeExpressionSyntax(_syntaxTree, rangeLeft, dotDotToken, rangeRight);
                        var closeBracketToken = MatchToken(SyntaxKind.CloseBracketToken);
                        expression = new ElementAccessExpressionSyntax(_syntaxTree, expression, openBracketToken, index, closeBracketToken);
                    }
                    else
                    {
                        var index = rangeLeft!;
                        var closeBracketToken = MatchToken(SyntaxKind.CloseBracketToken);
                        expression = new ElementAccessExpressionSyntax(_syntaxTree, expression, openBracketToken, index, closeBracketToken);
                    }
                }
                else if (Current.Kind == SyntaxKind.DotToken)
                {
                    var dotToken = NextToken();
                    var identifierToken = MatchToken(SyntaxKind.IdentifierToken);

                    TypeArgumentListSyntax? memberTypeArguments = null;
                    if (Current.Kind == SyntaxKind.LessToken)
                    {
                        var afterAngles = ScanBalancedAngleSuffix(0);
                        if (afterAngles > 0 && Peek(afterAngles).Kind == SyntaxKind.OpenParenthesisToken)
                        {
                            memberTypeArguments = ParseTypeArgumentList();
                        }
                    }

                    if (Current.Kind == SyntaxKind.OpenParenthesisToken)
                    {
                        var openParenthesisToken = NextToken();
                        var arguments = ParseArguments();
                        var closeParenthesisToken = MatchToken(SyntaxKind.CloseParenthesisToken);
                        expression = new MemberCallExpressionSyntax(_syntaxTree, expression, dotToken, identifierToken, memberTypeArguments, openParenthesisToken, arguments, closeParenthesisToken);
                    }
                    else if (memberTypeArguments != null)
                    {
                        _diagnostics.ReportUnexpectedToken(Current.Location, Current.Kind, SyntaxKind.OpenParenthesisToken);
                        expression = new MemberAccessExpressionSyntax(_syntaxTree, expression, dotToken, identifierToken);
                    }
                    else
                    {
                        expression = new MemberAccessExpressionSyntax(_syntaxTree, expression, dotToken, identifierToken);
                    }
                }
                else if (Current.Kind == SyntaxKind.QuestionDotToken)
                {
                    var questionDotToken = NextToken();
                    var identifierToken = MatchToken(SyntaxKind.IdentifierToken);
                    ExpressionSyntax whenNotNull;
                    if (Current.Kind == SyntaxKind.OpenParenthesisToken)
                    {
                        var openParenthesisToken = NextToken();
                        var arguments = ParseArguments();
                        var closeParenthesisToken = MatchToken(SyntaxKind.CloseParenthesisToken);
                        whenNotNull = new MemberCallExpressionSyntax(_syntaxTree,
                            new NameExpressionSyntax(_syntaxTree, identifierToken),
                            SyntheticToken(SyntaxKind.DotToken, identifierToken.Span.Start, "."),
                            identifierToken, null, openParenthesisToken, arguments, closeParenthesisToken);
                    }
                    else
                    {
                        // ?. 后的成员名作为简单标识符，由 Binder 识别为对 Expression 的成员访问
                        whenNotNull = new NameExpressionSyntax(_syntaxTree, identifierToken);
                    }
                    expression = new ConditionalAccessExpressionSyntax(_syntaxTree, expression, questionDotToken, whenNotNull);
                }
                else if (Current.Kind == SyntaxKind.PlusPlusToken ||
                         Current.Kind == SyntaxKind.MinusMinusToken)
                {
                    var operatorToken = NextToken();
                    expression = new PostfixIncrementExpressionSyntax(_syntaxTree, expression, operatorToken);
                }
                else if (Current.Kind == SyntaxKind.WithKeyword)
                {
                    var withKeyword = NextToken();
                    var openBraceToken = MatchToken(SyntaxKind.OpenBraceToken);

                    var assignments = ImmutableArray.CreateBuilder<SyntaxNode>();
                    while (Current.Kind != SyntaxKind.CloseBraceToken && Current.Kind != SyntaxKind.EndOfFileToken)
                    {
                        // with 赋值项：`成员 = 表达式`（左为裸标识符，由 Binder 对照接收者位置字段解析）
                        var identifier = MatchToken(SyntaxKind.IdentifierToken);
                        var left = new NameExpressionSyntax(_syntaxTree, identifier);
                        var equalsToken = MatchToken(SyntaxKind.EqualsToken);
                        var value = ParseExpression();
                        assignments.Add(new AssignmentExpressionSyntax(_syntaxTree, left, equalsToken, value));

                        if (Current.Kind == SyntaxKind.CommaToken)
                        {
                            assignments.Add(NextToken());
                        }
                        else
                        {
                            break;
                        }
                    }

                    var closeBraceToken = MatchToken(SyntaxKind.CloseBraceToken);
                    expression = new WithExpressionSyntax(_syntaxTree, expression, withKeyword, openBraceToken,
                        new SeparatedSyntaxList<ExpressionSyntax>(assignments.ToImmutable()), closeBraceToken);
                }
                else
                {
                    break;
                }
            }

            return expression;
        }

        private ExpressionSyntax ParseCollectionExpression()
        {
            var openBracketToken = MatchToken(SyntaxKind.OpenBracketToken);
            var elements = ImmutableArray.CreateBuilder<SyntaxNode>();

            while (Current.Kind != SyntaxKind.CloseBracketToken && Current.Kind != SyntaxKind.EndOfFileToken)
            {
                // spread `..a`：范围展开元素 → RangeExpression（`..` 后接元素），绑定侧识别现场展开
                if (Current.Kind == SyntaxKind.DotDotToken)
                {
                    var dotDotToken = NextToken();
                    var spreadExpr = ParseExpression();
                    elements.Add(new RangeExpressionSyntax(_syntaxTree, left: null, dotDotToken, right: spreadExpr));
                }
                else
                {
                    elements.Add(ParseExpression());
                }

                if (Current.Kind == SyntaxKind.CommaToken)
                {
                    elements.Add(NextToken());
                }
                else
                {
                    break;
                }
            }

            var closeBracketToken = MatchToken(SyntaxKind.CloseBracketToken);
            return new CollectionExpressionSyntax(_syntaxTree, openBracketToken,
                new SeparatedSyntaxList<ExpressionSyntax>(elements.ToImmutable()), closeBracketToken);
        }

        private ExpressionSyntax ParseArrayCreationExpression()
        {
            var newKeyword = MatchToken(SyntaxKind.NewKeyword);
            var identifier = MatchToken(SyntaxKind.IdentifierToken);
            while (Current.Kind == SyntaxKind.DotToken &&
                   Peek(1).Kind == SyntaxKind.IdentifierToken)
            {
                var dot = NextToken();
                var next = MatchToken(SyntaxKind.IdentifierToken);
                var combinedText = identifier.Text + "." + next.Text;
                identifier = new SyntaxToken(_syntaxTree, SyntaxKind.IdentifierToken,
                    identifier.Position, combinedText, combinedText,
                    identifier.LeadingTrivia, next.TrailingTrivia);
            }

            TypeArgumentListSyntax? typeArguments = null;
            if (Current.Kind == SyntaxKind.LessToken)
            {
                typeArguments = ParseTypeArgumentList();
            }

            if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                var openParenthesisToken = MatchToken(SyntaxKind.OpenParenthesisToken);
                var arguments = ParseArgumentList();
                var closeParenthesisToken = MatchToken(SyntaxKind.CloseParenthesisToken);

                return new ObjectCreationExpressionSyntax(_syntaxTree, newKeyword, identifier, typeArguments, openParenthesisToken, arguments, closeParenthesisToken);
            }

            if (typeArguments != null)
            {
                _diagnostics.ReportError(typeArguments.Location, "泛型数组创建 `new T<n>[...]` 暂不支持。");
            }

            var openBracketToken = MatchToken(SyntaxKind.OpenBracketToken);
            ExpressionSyntax? size = null;

            if (Current.Kind != SyntaxKind.CloseBracketToken)
            {
                size = ParseExpression();
            }

            var closeBracketToken = MatchToken(SyntaxKind.CloseBracketToken);
            SyntaxToken? openBraceToken = null;
            var elements = new SeparatedSyntaxList<ExpressionSyntax>(ImmutableArray<SyntaxNode>.Empty);
            SyntaxToken? closeBraceToken = null;

            if (Current.Kind == SyntaxKind.OpenBraceToken)
            {
                openBraceToken = MatchToken(SyntaxKind.OpenBraceToken);
                elements = ParseArrayInitializerElements();
                closeBraceToken = MatchToken(SyntaxKind.CloseBraceToken);
            }

            return new ArrayCreationExpressionSyntax(_syntaxTree, newKeyword, identifier, openBracketToken, size, closeBracketToken, openBraceToken, elements, closeBraceToken);
        }

        private SeparatedSyntaxList<ExpressionSyntax> ParseArgumentList()
        {
            var nodesAndSeparators = ImmutableArray.CreateBuilder<SyntaxNode>();

            var parseNextArgument = true;
            while (parseNextArgument &&
                Current.Kind != SyntaxKind.CloseParenthesisToken &&
                Current.Kind != SyntaxKind.EndOfFileToken)
            {
                ExpressionSyntax argument;
                if (Current.Kind == SyntaxKind.IdentifierToken && Peek(1).Kind == SyntaxKind.ColonToken)
                {
                    // 命名实参（语言后置件）：`名: 值` —— 实参位标识符后紧跟冒号即命名参数。
                    var name = MatchToken(SyntaxKind.IdentifierToken);
                    var colon = MatchToken(SyntaxKind.ColonToken);
                    var value = ParseExpression();
                    argument = new NamedArgumentExpressionSyntax(_syntaxTree, name, colon, value);
                }
                else
                {
                    argument = ParseExpression();
                }

                nodesAndSeparators.Add(argument);

                if (Current.Kind == SyntaxKind.CommaToken)
                {
                    var comma = MatchToken(SyntaxKind.CommaToken);
                    nodesAndSeparators.Add(comma);
                }
                else
                {
                    parseNextArgument = false;
                }
            }

            return new SeparatedSyntaxList<ExpressionSyntax>(nodesAndSeparators.ToImmutable());
        }

        private SeparatedSyntaxList<ExpressionSyntax> ParseArrayInitializerElements()
        {
            var nodesAndSeparators = ImmutableArray.CreateBuilder<SyntaxNode>();

            var parseNextElement = true;
            while (parseNextElement &&
                Current.Kind != SyntaxKind.CloseBraceToken &&
                Current.Kind != SyntaxKind.EndOfFileToken)
            {
                var element = ParseExpression();
                nodesAndSeparators.Add(element);

                if (Current.Kind == SyntaxKind.CommaToken)
                {
                    var comma = MatchToken(SyntaxKind.CommaToken);
                    nodesAndSeparators.Add(comma);
                }
                else
                {
                    parseNextElement = false;
                }
            }

            return new SeparatedSyntaxList<ExpressionSyntax>(nodesAndSeparators.ToImmutable());
        }

        /// <summary>
        /// 解析模式：声明模式 / 关系模式 / 逻辑模式 / 常量模式
        /// </summary>
        private PatternSyntax ParsePattern()
        {
            // 括号模式（纯分组）：is (1 or 2) / is (> 0 and < 10)
            // 括号在模式里不产生任何语义，等同于去掉，所以这里**拆封**返回内层模式，
            // 不新建语法节点类型——ParsePatternRest 仍会正常把 or/and 接上。
            // 代价：语法树上看不到这对括号（高亮/诊断会少一对），语义无影响。
            if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                NextToken();
                var innerPattern = ParsePattern();
                MatchToken(SyntaxKind.CloseParenthesisToken);
                return ParsePatternRest(innerPattern);
            }

            // 属性模式：{ Length: > 0 } / { Name: "hello", Age: > 18 }
            if (Current.Kind == SyntaxKind.OpenBraceToken)
            {
                return ParsePropertyPattern();
            }

            // 列表模式：is [1, 2, 3] / is [1, .., 3] / is [] / is [..]
            if (Current.Kind == SyntaxKind.OpenBracketToken)
            {
                var listPattern = ParseListPattern();
                return ParsePatternRest(listPattern);
            }

            // not 模式：is not null / is not 0
            if (Current.Kind == SyntaxKind.NotKeyword)
            {
                var notKeyword = NextToken();
                var pattern = ParsePattern();
                return new LogicalPatternSyntax(_syntaxTree, notKeyword, pattern);
            }

            // 关系模式：is > 0 / is <= 10
            if (Current.Kind == SyntaxKind.GreaterToken ||
                Current.Kind == SyntaxKind.GreaterOrEqualsToken ||
                Current.Kind == SyntaxKind.LessToken ||
                Current.Kind == SyntaxKind.LessOrEqualsToken)
            {
                var opToken = NextToken();
                var value = ParsePrimaryExpression();
                var relationalPattern = new RelationalPatternSyntax(_syntaxTree, opToken, value);
                return ParsePatternRest(relationalPattern);
            }

            // 常量模式：null / 0 / "hello" / true / false
            if (Current.Kind == SyntaxKind.NullKeyword ||
                Current.Kind == SyntaxKind.NumberToken ||
                Current.Kind == SyntaxKind.DoubleToken ||
                Current.Kind == SyntaxKind.StringToken ||
                Current.Kind == SyntaxKind.TrueKeyword ||
                Current.Kind == SyntaxKind.FalseKeyword)
            {
                var constant = ParsePrimaryExpression();
                var constantPattern = new ConstantPatternSyntax(_syntaxTree, (ExpressionSyntax)constant);
                return ParsePatternRest(constantPattern);
            }

            // 声明模式：int n / string s（类型标识符 + 变量标识符）
            if (Current.Kind == SyntaxKind.IdentifierToken && Peek(1).Kind == SyntaxKind.IdentifierToken)
            {
                var typeToken = NextToken();
                var variableToken = NextToken();
                var declPattern = new DeclarationPatternSyntax(_syntaxTree, typeToken, variableToken);
                return ParsePatternRest(declPattern);
            }

            // 回退：单个标识符
            if (Current.Kind == SyntaxKind.IdentifierToken)
            {
                var typeToken = NextToken();
                var underscore = new SyntaxToken(_syntaxTree, SyntaxKind.IdentifierToken, typeToken.Span.End, "_", null, ImmutableArray<SyntaxTrivia>.Empty, ImmutableArray<SyntaxTrivia>.Empty);
                return new DeclarationPatternSyntax(_syntaxTree, typeToken, underscore);
            }

            // 回退：解析为表达式常量模式
            var fallback = ParsePrimaryExpression();
            return new ConstantPatternSyntax(_syntaxTree, (SyntaxNode)fallback);
        }

        /// <summary>
        /// 解析属性模式：{ Name: pattern, Age: > 18 }
        /// </summary>
        private PatternSyntax ParsePropertyPattern()
        {
            var openBrace = MatchToken(SyntaxKind.OpenBraceToken);
            var subpatterns = ImmutableArray.CreateBuilder<PropertySubpatternSyntax>();

            while (Current.Kind != SyntaxKind.CloseBraceToken && Current.Kind != SyntaxKind.EndOfFileToken)
            {
                var nameToken = MatchToken(SyntaxKind.IdentifierToken);
                var colonToken = MatchToken(SyntaxKind.ColonToken);
                var pattern = ParsePattern();
                subpatterns.Add(new PropertySubpatternSyntax(_syntaxTree, nameToken, colonToken, pattern));

                if (Current.Kind == SyntaxKind.CommaToken)
                    NextToken();
            }

            var closeBrace = MatchToken(SyntaxKind.CloseBraceToken);
            return new PropertyPatternSyntax(_syntaxTree, openBrace, subpatterns.ToImmutable(), closeBrace);
        }

        /// <summary>列表模式：`[p1, p2, ..]` / `[p1, .., p2]` / `[]` / `[..rest]`。
        /// `..` 用 RangeExpressionSyntax 标记（Right 可含 slice 声明变量名，暂缓绑定）。</summary>
        private PatternSyntax ParseListPattern()
        {
            var openBracket = MatchToken(SyntaxKind.OpenBracketToken);
            var elements = ImmutableArray.CreateBuilder<SyntaxNode>();

            while (Current.Kind != SyntaxKind.CloseBracketToken && Current.Kind != SyntaxKind.EndOfFileToken)
            {
                if (Current.Kind == SyntaxKind.DotDotToken)
                {
                    // `..` 或 `..rest`：rest 为标识符（声明变量）或模式（暂只收标识符）
                    var dotDot = NextToken();
                    SyntaxNode? right = null;
                    if (Current.Kind == SyntaxKind.IdentifierToken)
                    {
                        var identifier = NextToken();
                        right = new NameExpressionSyntax(_syntaxTree, identifier);
                    }
                    else if (Current.Kind == SyntaxKind.ConstantPattern || Current.Kind == SyntaxKind.NumberToken ||
                             Current.Kind == SyntaxKind.StringToken || Current.Kind == SyntaxKind.NullKeyword)
                    {
                        right = (SyntaxNode)ParsePattern();
                    }

                    elements.Add(new RangeExpressionSyntax(_syntaxTree, null, dotDot, (ExpressionSyntax?)right));
                }
                else
                {
                    elements.Add(ParsePattern());
                }

                if (Current.Kind == SyntaxKind.CommaToken)
                {
                    NextToken();
                }
            }

            var closeBracket = MatchToken(SyntaxKind.CloseBracketToken);
            return new ListPatternSyntax(_syntaxTree, openBracket, elements.ToImmutable(), closeBracket);
        }

        /// <summary>
        /// 解析模式 rest：and/or 组合
        /// </summary>
        private PatternSyntax ParsePatternRest(PatternSyntax left)
        {
            if (Current.Kind == SyntaxKind.AndKeyword)
            {
                var andToken = NextToken();
                var right = ParsePattern();
                return new LogicalPatternSyntax(_syntaxTree, left, andToken, right);
            }

            if (Current.Kind == SyntaxKind.OrKeyword)
            {
                var orToken = NextToken();
                var right = ParsePattern();
                return new LogicalPatternSyntax(_syntaxTree, left, orToken, right);
            }

            // when 子句：C# 绑定强于 and/or，故置于 and/or 之后（`is A a when ... and ...`）
            if (Current.Kind == SyntaxKind.WhenKeyword)
            {
                var whenToken = NextToken();
                var condition = ParseExpression();
                return new WhenPatternSyntax(_syntaxTree, left, whenToken, condition);
            }

            return left;
        }

    }
}
