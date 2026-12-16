using System.Text;

namespace Cocoa.IDE.LanguageServices;

public sealed record SnippetExpansion(
    string Shortcut,
    string Title,
    int StartOffset,
    int Length,
    string Replacement,
    int CaretOffset);

/// <summary>
/// Tab 代码片段展开：光标前输入片段缩写（如 `if`/`for`/`func`）后按 Tab，
/// 用模板替换该缩写；`$0` 标记生成后的光标位置，并自动沿用当前行缩进到后续行。
/// </summary>
public static class SnippetService
{
    private sealed record Definition(string Shortcut, string Title, string Body);

    private static readonly Definition[] Definitions =
    {
        new("if", "if 语句", "if ($0)\n{\n    \n}"),
        new("for", "for 循环", "for (var i = 0; i < $0; i++)\n{\n    \n}"),
        new("foreach", "foreach 循环", "foreach (var item in $0)\n{\n    \n}"),
        new("while", "while 循环", "while ($0)\n{\n    \n}"),
        new("func", "函数", "function $0(): void\n{\n    \n}"),
        new("main", "Main 入口函数", "function Main(): i32\n{\n    $0\n    return 0\n}"),
        new("class", "类", "public class $0\n{\n    \n}"),
        new("prop", "属性", "public property $0: i32 { get set }"),
        new("try", "try/catch", "try\n{\n    $0\n}\ncatch (e: Exception)\n{\n    \n}"),
        new("cw", "Console.WriteLine", "Console.WriteLine($0)"),
    };

    private static readonly Dictionary<string, Definition> ByShortcut =
        Definitions.ToDictionary(d => d.Shortcut, StringComparer.Ordinal);

    public static IReadOnlyList<string> Shortcuts => Definitions.Select(d => d.Shortcut).ToArray();

    public static bool IsShortcut(string? shortcut) =>
        !string.IsNullOrEmpty(shortcut) && ByShortcut.ContainsKey(shortcut!);

    public static bool TryExpand(string? text, int caretOffset, out SnippetExpansion? expansion)
    {
        expansion = null;
        if (string.IsNullOrEmpty(text)) return false;

        var caret = Math.Clamp(caretOffset, 0, text!.Length);
        // 光标后紧跟标识符字符时不展开（例如光标停在 `ifx` 中间）。
        if (caret < text.Length && IsIdentifierPart(text[caret])) return false;

        var start = caret;
        while (start > 0 && IsIdentifierPart(text[start - 1])) start--;
        if (start == caret) return false;

        var shortcut = text.Substring(start, caret - start);
        if (!ByShortcut.TryGetValue(shortcut, out var definition)) return false;

        // 只处理独占一行缩进前缀的情况（前面是行首空白），保留该缩进并应用到多行片段。
        var lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        if (start == 0) lineStart = 0;
        var prefix = text.Substring(lineStart, start - lineStart);
        if (prefix.Any(ch => ch != ' ' && ch != '\t')) prefix = "";

        var body = definition.Body.Replace("$0", "");
        var markerIndex = definition.Body.IndexOf("$0", StringComparison.Ordinal);
        if (markerIndex < 0) markerIndex = body.Length;

        // 计算标记前的换行数，用于换算替换后光标偏移（每行前缀插入会影响偏移）。
        var newlineCountBefore = 0;
        for (var i = 0; i < markerIndex; i++)
            if (definition.Body[i] == '\n') newlineCountBefore++;
        // 标记前正文（不含 $0）长度
        var beforeMarkerLength = markerIndex;
        var replacement = prefix.Length == 0
            ? body
            : body.Replace("\n", "\n" + prefix);
        var caretInReplacement = beforeMarkerLength + newlineCountBefore * prefix.Length;

        expansion = new SnippetExpansion(
            shortcut,
            definition.Title,
            start,
            caret - start,
            replacement,
            start + caretInReplacement);
        return true;
    }

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
