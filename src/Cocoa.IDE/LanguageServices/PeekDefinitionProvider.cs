using System.Text;

namespace Cocoa.IDE.LanguageServices;

/// <summary>Peek 定义浮窗内容：目标文件/行列 + 带行号与目标标记的源码片段。</summary>
public sealed record PeekSnippet(string Title, string Text, string FilePath, int Line, int Column);

public static class PeekDefinitionProvider
{
    public static PeekSnippet? Build(string filePath, string? text, int line, int column, int contextLines = 4)
    {
        if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(text)) return null;
        var normalized = text!.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        if (line < 1 || line > lines.Length) return null;
        if (contextLines < 0) contextLines = 0;

        var start = Math.Max(1, line - contextLines);
        var end = Math.Min(lines.Length, line + contextLines);
        var width = end.ToString().Length;
        var builder = new StringBuilder();
        for (var current = start; current <= end; current++)
        {
            if (builder.Length > 0) builder.Append('\n');
            var marker = current == line ? '>' : ' ';
            builder.Append(marker).Append(' ')
                .Append(current.ToString().PadLeft(width)).Append(" | ")
                .Append(lines[current - 1]);
        }

        var title = $"{Path.GetFileName(filePath)}({line},{Math.Max(1, column)})";
        return new PeekSnippet(title, builder.ToString(), filePath, line, Math.Max(1, column));
    }
}
