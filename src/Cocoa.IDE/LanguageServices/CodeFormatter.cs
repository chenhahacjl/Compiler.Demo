using System.Text;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Text;

namespace Cocoa.IDE.LanguageServices;

/// <summary>
/// 轻量级 Cocoa 源码格式化器（自研，基于语法树 token）：
/// 统一缩进（4 空格/层）、去除行尾空白、压缩连续空行到最多 1 行、文件末尾补一个换行。
/// 只改动行首空白与空行，不重排 token/换行；多行字符串/多行注释内部的行保持原样，避免破坏字面量内容。
/// </summary>
public static class CodeFormatter
{
    public static string Format(string? source, int indentSize = 4)
    {
        if (string.IsNullOrEmpty(source)) return source ?? "";
        if (indentSize < 1) indentSize = 4;

        var newline = source!.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var normalized = source.Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = normalized.Split('\n').ToList();

        // 末尾换行会制造一个空的尾元素；先移除，最后统一补一个换行。
        var hadTrailingNewline = normalized.EndsWith("\n", StringComparison.Ordinal);
        if (hadTrailingNewline && rawLines.Count > 0) rawLines.RemoveAt(rawLines.Count - 1);

        if (rawLines.Count == 0) return "";

        var lineStarts = new List<int>(rawLines.Count);
        var offset = 0;
        foreach (var line in rawLines)
        {
            lineStarts.Add(offset);
            offset += line.Length + 1;
        }

        var braceEvents = new Dictionary<int, List<bool>>(); // line -> true=open, false=close
        var protectedLines = new HashSet<int>();

        try
        {
            var tree = SyntaxTree.Parse(SourceText.From(normalized, ""));
            foreach (var token in tree.Root.DescendantTokens())
            {
                if (!token.IsMissing && token.Kind == SyntaxKind.OpenBraceToken)
                    AddEvent(braceEvents, LineOfOffset(lineStarts, token.Span.Start), true);
                else if (!token.IsMissing && token.Kind == SyntaxKind.CloseBraceToken)
                    AddEvent(braceEvents, LineOfOffset(lineStarts, token.Span.Start), false);

                MarkProtectedRanges(token.Span, lineStarts, protectedLines);
                foreach (var trivia in token.LeadingTrivia)
                    MarkProtectedRanges(trivia.Span, lineStarts, protectedLines);
                foreach (var trivia in token.TrailingTrivia)
                    MarkProtectedRanges(trivia.Span, lineStarts, protectedLines);
            }
        }
        catch
        {
            // 解析失败时仍做缩进/空白整理（不加花括号缩进）。
        }

        var output = new List<string>(rawLines.Count);
        var depth = 0;
        var pendingBlank = false;
        var hasContent = false;

        for (var lineIndex = 0; lineIndex < rawLines.Count; lineIndex++)
        {
            var raw = rawLines[lineIndex];

            if (protectedLines.Contains(lineIndex))
            {
                if (raw.Length == 0)
                {
                    // 受保护的多行字面量内部空行保持原样。
                    output.Add(raw);
                    hasContent = true;
                    pendingBlank = false;
                    continue;
                }

                output.Add(raw);
                hasContent = true;
                pendingBlank = false;
                continue;
            }

            var trimmedStart = raw.TrimStart(' ', '\t');
            var trimmed = trimmedStart.TrimEnd(' ', '\t');
            if (trimmed.Length == 0)
            {
                // 连续空行压缩为 1 行；开头不输出空行。
                if (hasContent) pendingBlank = true;
                continue;
            }

            if (pendingBlank)
            {
                output.Add("");
                pendingBlank = false;
            }

            var leadingCloses = trimmed.StartsWith("}", StringComparison.Ordinal) ? 1 : 0;
            var lineDepth = Math.Max(0, depth - leadingCloses);
            output.Add(new string(' ', lineDepth * indentSize) + trimmed);
            hasContent = true;

            if (braceEvents.TryGetValue(lineIndex, out var events))
            {
                foreach (var isOpen in events)
                    depth = Math.Max(0, depth + (isOpen ? 1 : -1));
            }
        }

        while (output.Count > 0 && output[^1].Length == 0)
            output.RemoveAt(output.Count - 1);

        if (output.Count == 0) return "";
        var builder = new StringBuilder();
        for (var i = 0; i < output.Count; i++)
        {
            if (i > 0) builder.Append(newline);
            builder.Append(output[i]);
        }
        builder.Append(newline);
        return builder.ToString();
    }

    private static void AddEvent(Dictionary<int, List<bool>> events, int line, bool isOpen)
    {
        if (!events.TryGetValue(line, out var list))
        {
            list = new List<bool>();
            events[line] = list;
        }
        list.Add(isOpen);
    }

    private static void MarkProtectedRanges(TextSpan span, List<int> lineStarts, HashSet<int> protectedLines)
    {
        if (span.Length == 0) return;
        var startLine = LineOfOffset(lineStarts, span.Start);
        var endLine = LineOfOffset(lineStarts, Math.Max(span.Start, span.End - 1));
        for (var line = startLine + 1; line <= endLine; line++)
            protectedLines.Add(line);
    }

    private static int LineOfOffset(List<int> lineStarts, int offset)
    {
        var lo = 0;
        var hi = lineStarts.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (lineStarts[mid] <= offset) lo = mid + 1;
            else hi = mid - 1;
        }
        return Math.Clamp(hi, 0, lineStarts.Count - 1);
    }
}
