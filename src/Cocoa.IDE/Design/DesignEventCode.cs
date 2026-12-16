using System;

namespace Cocoa.IDE.Design;

/// <summary>
/// 设计器事件与代码文件的同步辅助（纯文本逻辑）：
/// 校验处理器标识符、查找已有处理器、在指定窗体类体内插入空处理器桩。
/// </summary>
public static class DesignEventCode
{
    public static bool IsValidIdentifier(string? name)
    {
        var text = (name ?? "").Trim();
        if (text.Length == 0) return false;
        if (!(char.IsLetter(text[0]) || text[0] == '_')) return false;
        for (var i = 1; i < text.Length; i++)
        {
            if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                return false;
        }
        return true;
    }

    public static bool HasHandler(string? code, string? handler)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(handler)) return false;
        return ExtractHandlerNames(code).Contains(handler.Trim(), StringComparer.Ordinal);
    }

    /// <summary>事件处理器签名预览（向导/代码生成共用）。</summary>
    public static string HandlerSignature(string functionName) =>
        "private function " + functionName + "(sender: Object, e: System.UI.EventArgs): void";

    /// <summary>扫描代码中的函数名（跳过注释与字符串/字符字面量），按出现顺序去重。</summary>
    public static IReadOnlyList<string> ExtractHandlerNames(string? code)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(code)) return names;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        var length = code!.Length;
        while (i < length)
        {
            var c = code[i];
            if (c == '/' && i + 1 < length && code[i + 1] == '/')
            {
                var lineEnd = code.IndexOf('\n', i + 2);
                if (lineEnd < 0) break;
                i = lineEnd + 1;
                continue;
            }
            if (c == '/' && i + 1 < length && code[i + 1] == '*')
            {
                var blockEnd = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (blockEnd < 0) break;
                i = blockEnd + 2;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                var quote = c;
                i++;
                while (i < length)
                {
                    if (code[i] == '\\') { i += 2; continue; }
                    if (code[i] == quote) { i++; break; }
                    i++;
                }
                continue;
            }
            if (c == 'f' && i + 8 <= length && string.CompareOrdinal(code, i, "function", 0, 8) == 0 &&
                (i == 0 || (!char.IsLetterOrDigit(code[i - 1]) && code[i - 1] != '_')) &&
                (i + 8 >= length || (!char.IsLetterOrDigit(code[i + 8]) && code[i + 8] != '_')))
            {
                var j = i + 8;
                while (j < length && (code[j] == ' ' || code[j] == '\t' || code[j] == '\r' || code[j] == '\n')) j++;
                var start = j;
                if (j < length && (char.IsLetter(code[j]) || code[j] == '_'))
                {
                    j++;
                    while (j < length && (char.IsLetterOrDigit(code[j]) || code[j] == '_')) j++;
                    var end = j;
                    var k = j;
                    while (k < length && (code[k] == ' ' || code[k] == '\t' || code[k] == '\r' || code[k] == '\n')) k++;
                    if (k < length && code[k] == '(')
                    {
                        var name = code.Substring(start, end - start);
                        if (seen.Add(name)) names.Add(name);
                    }
                }
                i = j;
                continue;
            }
            i++;
        }
        return names;
    }

    /// <summary>查找 `class ClassName` 声明，要求类名后不是标识符字符（避免 Form1 命中 Form12）。</summary>
    public static int FindClassDeclaration(string code, string? className)
    {
        var name = (className ?? "").Trim();
        if (name.Length == 0) return -1;
        var needle = "class " + name;
        var start = 0;
        while (start < code.Length)
        {
            var index = code.IndexOf(needle, start, StringComparison.Ordinal);
            if (index < 0) return -1;
            var after = index + needle.Length;
            if (after >= code.Length ||
                (!char.IsLetterOrDigit(code[after]) && code[after] != '_'))
                return index;
            start = after;
        }
        return -1;
    }

    /// <summary>生成空处理器桩文本（按原文件换行风格）。</summary>
    public static string HandlerStub(string functionName, string newline) =>
        newline + "    private function " + functionName +
        "(sender: Object, e: System.UI.EventArgs): void" + newline +
        "    {" + newline + "    }" + newline;

    /// <summary>
    /// 在 className 类体末尾插入一个空处理器（若已存在或类不存在返回 false）。
    /// 扫描类体时跳过注释与字符串/字符字面量中的大括号。
    /// </summary>
    public static bool AddHandlerStub(string code, string? className, string? functionName, out string updated)
    {
        updated = code;
        var name = (functionName ?? "").Trim();
        if (!IsValidIdentifier(name) || HasHandler(code, name)) return false;

        var classIndex = FindClassDeclaration(code, className);
        if (classIndex < 0) return false;
        var openIndex = code.IndexOf('{', classIndex);
        if (openIndex < 0) return false;

        var depth = 0;
        var insertAt = -1;
        var i = openIndex;
        while (i < code.Length)
        {
            var c = code[i];
            if (c == '/' && i + 1 < code.Length && code[i + 1] == '/')
            {
                var lineEnd = code.IndexOf('\n', i + 2);
                if (lineEnd < 0) break;
                i = lineEnd + 1;
                continue;
            }
            if (c == '/' && i + 1 < code.Length && code[i + 1] == '*')
            {
                var blockEnd = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (blockEnd < 0) break;
                i = blockEnd + 2;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                var quote = c;
                i++;
                while (i < code.Length)
                {
                    if (code[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }
                    if (code[i] == quote)
                    {
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    insertAt = i;
                    break;
                }
            }
            i++;
        }

        if (insertAt < 0) return false;
        // 若类体结束花括号独占一行，在其行首插入，保留原缩进与空行格式。
        var lineStart = code.LastIndexOf('\n', Math.Max(0, insertAt - 1)) + 1;
        if (lineStart <= insertAt)
        {
            var onlyIndent = true;
            for (var j = lineStart; j < insertAt; j++)
            {
                if (code[j] != ' ' && code[j] != '\t')
                {
                    onlyIndent = false;
                    break;
                }
            }
            if (onlyIndent) insertAt = lineStart;
        }
        var newline = code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        updated = code.Insert(insertAt, HandlerStub(name, newline));
        return true;
    }
}
