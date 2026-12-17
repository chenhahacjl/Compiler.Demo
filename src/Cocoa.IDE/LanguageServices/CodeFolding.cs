using Cocoa.CodeAnalysis.Syntax;

namespace Cocoa.IDE.LanguageServices;

/// <summary>R9.31：可折叠区域（偏移为文档绝对偏移；StartLine/EndLine 为 1-based 行号）。</summary>
public readonly record struct FoldRegion(int StartOffset, int EndOffset, int StartLine, int EndLine, string Name);

/// <summary>
/// R9.31 代码折叠纯逻辑：按词法 token 匹配跨行花括号块生成折叠区域，
/// 自动忽略字符串、字符、注释中的花括号以及同一行内的块。
/// </summary>
public static class CodeFolding
{
    public static IReadOnlyList<FoldRegion> Compute(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<FoldRegion>();
        var source = text!;

        var line = 1;
        var scanned = 0;
        int LineOf(int offset)
        {
            var limit = Math.Min(offset, source.Length);
            for (var i = scanned; i < limit; i++)
            {
                if (source[i] == '\n') line++;
            }
            scanned = Math.Max(scanned, limit);
            return line;
        }

        var stack = new Stack<(SyntaxToken Token, int Line)>();
        var regions = new List<FoldRegion>();

        foreach (var token in SyntaxTree.ParseTokens(source))
        {
            if (token.IsMissing) continue;

            if (token.Kind == SyntaxKind.OpenBraceToken)
            {
                stack.Push((token, LineOf(token.Position)));
            }
            else if (token.Kind == SyntaxKind.CloseBraceToken)
            {
                if (stack.Count == 0) continue;
                var open = stack.Pop();
                var endLine = LineOf(token.Position);
                if (endLine <= open.Line) continue; // 同一行内的 `{ ... }` 不折叠

                var startOffset = Math.Clamp(open.Token.Position, 0, source.Length);
                var endOffset = Math.Clamp(token.Position + token.Text.Length, 0, source.Length);
                regions.Add(new FoldRegion(startOffset, endOffset, open.Line, endLine, "{ … }"));
            }
        }

        regions.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return regions;
    }
}
