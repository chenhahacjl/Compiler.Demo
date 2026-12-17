namespace Cocoa.IDE.LanguageServices;

/// <summary>R9.31：文本替换编辑（起始偏移、替换长度、替换文本、编辑后的光标偏移）。</summary>
public readonly record struct TextEdit(int Start, int Length, string Replacement, int CaretOffset);

/// <summary>
/// R9.31 自动缩进纯逻辑：
/// 回车继承当前行缩进、在 <c>{ ( [</c> 后增加一级缩进、在 <c>{|}</c> 之间回车自动拆成三行；
/// 输入 <c>}</c> 时若当前行仅有缩进则自动退一级缩进。
/// </summary>
public static class CodeIndentation
{
    public const int DefaultIndentSize = 4;

    public static string DetectNewLine(string? text)
        => text != null && text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    public static string GetLineIndent(string? lineText)
    {
        if (string.IsNullOrEmpty(lineText)) return "";
        var count = 0;
        while (count < lineText!.Length && (lineText[count] == ' ' || lineText[count] == '\t')) count++;
        return lineText.Substring(0, count);
    }

    public static int GetIndentWidth(string? whitespace, int tabSize = DefaultIndentSize)
    {
        if (string.IsNullOrEmpty(whitespace)) return 0;
        if (tabSize < 1) tabSize = DefaultIndentSize;
        var width = 0;
        foreach (var ch in whitespace!)
        {
            if (ch == '\t') width += tabSize;
            else if (ch == ' ') width++;
            else break;
        }
        return width;
    }

    /// <summary>无选区回车：等价于选区长度为 0 的 <see cref="OnEnter(string?,int,int,int)"/>。</summary>
    public static TextEdit? OnEnter(string? text, int caretOffset, int indentSize = DefaultIndentSize)
        => OnEnter(text, caretOffset, 0, indentSize);

    /// <summary>回车编辑：用新行 + 计算缩进替换选区（选区为空时仅插入）。</summary>
    public static TextEdit? OnEnter(string? text, int selectionStart, int selectionLength, int indentSize = DefaultIndentSize)
    {
        if (text == null) return null;
        if (indentSize < 1) indentSize = DefaultIndentSize;

        var start = Math.Clamp(selectionStart, 0, text.Length);
        var length = Math.Clamp(selectionLength, 0, text.Length - start);
        var end = start + length;

        var lineStart = start;
        while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r') lineStart--;

        // 当前行（选区起点所在行）的行首缩进；无选区且光标位于缩进内部时只取光标前的空白。
        var indentEnd = lineStart;
        while (indentEnd < text.Length && (text[indentEnd] == ' ' || text[indentEnd] == '\t')) indentEnd++;
        var baseIndentEnd = length > 0 ? indentEnd : Math.Min(indentEnd, start);
        var baseIndentLength = Math.Max(0, baseIndentEnd - lineStart);
        var baseIndent = text.Substring(lineStart, baseIndentLength);

        var left = text.Substring(lineStart, start - lineStart).TrimEnd(' ', '\t');

        var lineEnd = end;
        while (lineEnd < text.Length && text[lineEnd] != '\r' && text[lineEnd] != '\n') lineEnd++;
        var right = text.Substring(end, lineEnd - end);

        var newLine = DetectNewLine(text);
        var nextIndent = baseIndent;
        var openChar = left.Length > 0 ? left[^1] : '\0';
        var isOpening = openChar is '{' or '(' or '[';
        var closeChar = openChar switch
        {
            '{' => '}',
            '(' => ')',
            '[' => ']',
            _ => '\0',
        };
        if (isOpening)
            nextIndent = baseIndent + new string(' ', indentSize);

        // 光标位于 `{|}` 之间：拆分为 `{` / 缩进空行 / `}` 三行，光标落在中间行缩进处。
        if (isOpening && closeChar != '\0')
        {
            var rightTrimmed = right.TrimStart(' ', '\t');
            if (rightTrimmed.Length > 0 && rightTrimmed[0] == closeChar)
            {
                var skippedWhitespace = right.Length - rightTrimmed.Length;
                var replacement = newLine + nextIndent + newLine + baseIndent;
                var caret = start + newLine.Length + nextIndent.Length;
                return new TextEdit(start, length + skippedWhitespace, replacement, caret);
            }
        }

        var inserted = newLine + nextIndent;
        return new TextEdit(start, length, inserted, start + inserted.Length);
    }

    /// <summary>
    /// 输入 <c>}</c> 时的自动退格缩进：仅当光标前整行均为空白且缩进至少一级时生效，
    /// 返回用退一级后的缩进 + <c>}</c> 替换该行行首空白的编辑。
    /// </summary>
    public static TextEdit? OnClosingBrace(string? text, int caretOffset, int indentSize = DefaultIndentSize)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (indentSize < 1) indentSize = DefaultIndentSize;

        var caret = Math.Clamp(caretOffset, 0, text!.Length);
        var lineStart = caret;
        while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r') lineStart--;
        for (var i = lineStart; i < caret; i++)
        {
            if (text[i] != ' ' && text[i] != '\t') return null;
        }

        var prefix = text.Substring(lineStart, caret - lineStart);
        if (prefix.Length == 0) return null;
        if (GetIndentWidth(prefix, indentSize) < indentSize) return null;

        var newPrefix = RemoveOneIndent(prefix, indentSize);
        if (newPrefix.Length == prefix.Length) return null;

        var replacement = newPrefix + "}";
        return new TextEdit(lineStart, caret - lineStart, replacement, lineStart + replacement.Length);
    }

    private static string RemoveOneIndent(string whitespace, int indentSize)
    {
        if (whitespace.EndsWith("\t", StringComparison.Ordinal))
            return whitespace[..^1];

        var remove = 0;
        for (var i = whitespace.Length - 1; i >= 0 && remove < indentSize && whitespace[i] == ' '; i--)
            remove++;
        return remove > 0 ? whitespace[..^remove] : whitespace;
    }
}
