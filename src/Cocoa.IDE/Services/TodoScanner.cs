namespace Cocoa.IDE.Services;

/// <summary>注释中的任务标记（TODO/FIXME/HACK/XXX）。</summary>
public sealed record TodoItem(string FilePath, int Line, int Column, string Marker, string Text);

/// <summary>
/// 任务列表扫描器：只扫描注释（跳过字符串/字符字面量），识别 TODO/FIXME/HACK/XXX 标记
/// （大小写不敏感、整词匹配），返回文件/行列/标记/注释文本。
/// </summary>
public static class TodoScanner
{
    public static readonly string[] Markers = { "TODO", "FIXME", "HACK", "XXX" };

    public static IReadOnlyList<TodoItem> ScanFiles(IEnumerable<(string FilePath, string Content)> files)
    {
        var results = new List<TodoItem>();
        foreach (var (filePath, content) in files)
        {
            if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(content)) continue;
            results.AddRange(ScanText(filePath, content));
        }
        return results
            .OrderBy(i => i.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Line)
            .ThenBy(i => i.Column)
            .ToList();
    }

    public static IReadOnlyList<TodoItem> ScanText(string filePath, string? text)
    {
        var results = new List<TodoItem>();
        if (string.IsNullOrEmpty(text)) return results;

        var line = 1;
        var column = 1;
        var inLineComment = false;
        var inBlockComment = false;
        var inString = false;
        var inChar = false;
        var commentStartLine = 1;
        var commentStartColumn = 1;
        var comment = new System.Text.StringBuilder();

        void FlushComment(int endLine, string rawComment)
        {
            var cleaned = CleanComment(rawComment).Trim();
            if (cleaned.Length == 0) return;
            var marker = FindMarker(rawComment, out var markerIndex);
            if (marker == null) return;
            var columnAtMarker = Math.Max(1, commentStartColumn + markerIndex);
            results.Add(new TodoItem(filePath, endLine, columnAtMarker, marker, cleaned));
        }

        var i = 0;
        var content = text!;
        while (i < content.Length)
        {
            var ch = content[i];
            var next = i + 1 < content.Length ? content[i + 1] : '\0';

            if (inLineComment)
            {
                if (ch == '\n' || ch == '\r')
                {
                    FlushComment(line, comment.ToString());
                    comment.Clear();
                    inLineComment = false;
                    if (ch == '\r' && next == '\n') i++;
                    line++;
                    column = 1;
                    i++;
                    continue;
                }
                comment.Append(ch);
                column++;
                i++;
                continue;
            }

            if (inBlockComment)
            {
                if (ch == '*' && next == '/')
                {
                    FlushComment(line, comment.ToString());
                    comment.Clear();
                    inBlockComment = false;
                    i += 2;
                    column += 2;
                    continue;
                }
                if (ch == '\n' || ch == '\r')
                {
                    // 块注释逐行产出任务，避免多行注释合并成单个条目。
                    FlushComment(line, comment.ToString());
                    comment.Clear();
                    if (ch == '\r' && next == '\n') i++;
                    line++;
                    column = 1;
                    commentStartLine = line;
                    commentStartColumn = 1;
                    i++;
                    continue;
                }
                comment.Append(ch);
                column++;
                i++;
                continue;
            }

            if (inString)
            {
                if (ch == '\\' && next != '\0')
                {
                    i += 2;
                    column += 2;
                    continue;
                }
                if (ch == '"')
                {
                    inString = false;
                }
                if (ch == '\n')
                {
                    line++;
                    column = 0;
                }
                column++;
                i++;
                continue;
            }

            if (inChar)
            {
                if (ch == '\\' && next != '\0')
                {
                    i += 2;
                    column += 2;
                    continue;
                }
                if (ch == '\'') inChar = false;
                if (ch == '\n')
                {
                    line++;
                    column = 0;
                }
                column++;
                i++;
                continue;
            }

            if (ch == '"')
            {
                inString = true;
                i++;
                column++;
                continue;
            }
            if (ch == '\'')
            {
                inChar = true;
                i++;
                column++;
                continue;
            }
            if (ch == '/' && next == '/')
            {
                inLineComment = true;
                // 跳过 `//`，必要时保留 `///` 的第三斜杠无影响（CleanComment 会去掉）。
                commentStartLine = line;
                commentStartColumn = column + 2;
                i += 2;
                column += 2;
                continue;
            }
            if (ch == '/' && next == '*')
            {
                inBlockComment = true;
                commentStartLine = line;
                commentStartColumn = column + 2;
                i += 2;
                column += 2;
                continue;
            }
            if (ch == '\n')
            {
                line++;
                column = 1;
                i++;
                continue;
            }
            if (ch == '\r')
            {
                if (next == '\n') i++;
                line++;
                column = 1;
                i++;
                continue;
            }

            i++;
            column++;
        }

        if (inLineComment || inBlockComment)
            FlushComment(line, comment.ToString());

        return results;
    }

    private static string? FindMarker(string text, out int markerIndex)
    {
        var bestMarker = (string?)null;
        var bestIndex = int.MaxValue;
        foreach (var marker in Markers)
        {
            var index = 0;
            while ((index = text.IndexOf(marker, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var before = index > 0 ? text[index - 1] : ' ';
                var after = index + marker.Length < text.Length ? text[index + marker.Length] : ' ';
                if (!char.IsLetterOrDigit(before) && before != '_' &&
                    !char.IsLetterOrDigit(after) && after != '_')
                {
                    if (index < bestIndex)
                    {
                        bestIndex = index;
                        bestMarker = marker;
                    }
                    break;
                }
                index += marker.Length;
            }
        }
        markerIndex = bestMarker == null ? 0 : bestIndex;
        return bestMarker;
    }

    private static string CleanComment(string comment)
    {
        var trimmed = comment.Trim();
        while (trimmed.StartsWith("/", StringComparison.Ordinal)) trimmed = trimmed[1..].TrimStart();
        if (trimmed.StartsWith("*", StringComparison.Ordinal)) trimmed = trimmed[1..].TrimStart();
        return trimmed;
    }
}
