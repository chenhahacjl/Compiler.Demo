using Cocoa.CodeAnalysis.Syntax;

namespace Cocoa.IDE.LanguageServices;

/// <summary>R9.31：匹配到的一对括号（偏移为文档绝对偏移，Open 在 Close 之前）。</summary>
public sealed record BracketMatch(int OpenOffset, int CloseOffset, char OpenChar, char CloseChar);

/// <summary>
/// R9.31 括号匹配：根据词法 token 定位 <c>()</c> / <c>[]</c> / <c>{}</c> 配对，自动忽略字符串与注释内的括号。
/// 光标位于括号字符上或紧邻括号右侧时返回匹配对。
/// </summary>
public static class BracketMatcher
{
    public static BracketMatch? Find(string? text, int caretOffset)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (caretOffset < 0 || caretOffset > text!.Length) return null;

        int targetOffset;
        if (caretOffset < text.Length && IsBracket(text[caretOffset]))
            targetOffset = caretOffset;
        else if (caretOffset > 0 && IsBracket(text[caretOffset - 1]))
            targetOffset = caretOffset - 1;
        else
            return null;

        // 词法 token 已跳过注释/字符串等 trivia，只保留真实语法括号。
        var brackets = new List<(int Offset, char Char)>();
        foreach (var token in SyntaxTree.ParseTokens(text))
        {
            if (token.IsMissing) continue;
            var ch = token.Kind switch
            {
                SyntaxKind.OpenParenthesisToken => '(',
                SyntaxKind.CloseParenthesisToken => ')',
                SyntaxKind.OpenBraceToken => '{',
                SyntaxKind.CloseBraceToken => '}',
                SyntaxKind.OpenBracketToken => '[',
                SyntaxKind.CloseBracketToken => ']',
                _ => '\0',
            };
            if (ch == '\0') continue;
            brackets.Add((token.Position, ch));
        }

        if (!brackets.Any(b => b.Offset == targetOffset))
            return null;

        // 使用栈配对；遇到不匹配的闭括号时丢弃栈顶未闭合的开括号后继续配对。
        var openToClose = new Dictionary<int, int>();
        var openStack = new List<(int Offset, char Char)>();
        foreach (var bracket in brackets)
        {
            if (bracket.Char is '(' or '[' or '{')
            {
                openStack.Add(bracket);
                continue;
            }

            var expectedOpen = bracket.Char switch
            {
                ')' => '(',
                ']' => '[',
                '}' => '{',
                _ => '\0',
            };
            if (expectedOpen == '\0') continue;

            var matchIndex = openStack.FindLastIndex(b => b.Char == expectedOpen);
            if (matchIndex < 0) continue; // 孤立闭括号
            var open = openStack[matchIndex];
            openStack.RemoveRange(matchIndex, openStack.Count - matchIndex);
            openToClose[open.Offset] = bracket.Offset;
        }

        if (openToClose.TryGetValue(targetOffset, out var closeOffset))
        {
            var openChar = text[targetOffset];
            var closeChar = text[closeOffset];
            return new BracketMatch(targetOffset, closeOffset, openChar, closeChar);
        }

        foreach (var pair in openToClose)
        {
            if (pair.Value == targetOffset)
            {
                var openChar = text[pair.Key];
                var closeChar = text[targetOffset];
                return new BracketMatch(pair.Key, targetOffset, openChar, closeChar);
            }
        }
        return null;
    }

    private static bool IsBracket(char ch) => ch is '(' or ')' or '[' or ']' or '{' or '}';
}
