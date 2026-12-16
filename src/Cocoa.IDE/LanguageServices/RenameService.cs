namespace Cocoa.IDE.LanguageServices;

public sealed record RenamedFileContent(string FilePath, string NewText, int Occurrences);

public sealed record RenamePlan(IReadOnlyList<RenamedFileContent> Files, int TotalOccurrences, string? Error);

/// <summary>
/// 符号重命名的纯逻辑：标识符/关键字校验 + 按引用位置生成跨文件替换结果（不直接写盘）。
/// 应用层对打开文档更新内存内容（保留未保存标记），未打开文件写盘。
/// </summary>
public static class RenameService
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "and", "as", "base", "bool", "break", "byte", "case", "catch", "cdecl", "char",
        "checked", "class", "const", "constructor", "continue", "decimal", "default", "delegate", "do",
        "double", "else", "enum", "event", "explicit", "extends", "extern", "facade", "false", "field",
        "file", "finally", "float", "for", "foreach", "function", "get", "global", "if", "implicit",
        "import", "in", "init", "int", "interface", "internal", "is", "let", "lock", "long", "nameof",
        "namespace", "new", "not", "null", "object", "operator", "or", "out", "override", "params",
        "partial", "private", "property", "protected", "public", "readonly", "ref", "required", "return",
        "sbyte", "sealed", "set", "short", "sizeof", "static", "stdcall", "step", "string", "struct",
        "switch", "syscall", "this", "throw", "to", "true", "try", "typeof", "uint", "ulong",
        "unchecked", "ushort", "using", "var", "virtual", "void", "when", "where", "while", "with", "yield",
        // Cocoa 内置数值类型名同样不能作为标识符重命名目标
        "i8", "u8", "i16", "u16", "i32", "u32", "i64", "u64", "f16", "f32", "f64",
        "i128", "u128", "f128", "nint", "nuint",
    };

    public static bool IsValidIdentifier(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (!(char.IsLetter(name![0]) || name[0] == '_')) return false;
        for (var i = 1; i < name.Length; i++)
        {
            var c = name[i];
            if (!(char.IsLetterOrDigit(c) || c == '_')) return false;
        }
        return true;
    }

    public static bool ValidateNewName(string? newName, string oldName, out string? error)
    {
        var name = (newName ?? "").Trim();
        if (name.Length == 0)
        {
            error = "新名称不能为空";
            return false;
        }
        if (!IsValidIdentifier(name))
        {
            error = "无效的标识符：只能包含字母、数字、下划线，且不能以数字开头";
            return false;
        }
        if (Keywords.Contains(name))
        {
            error = $"\"{name}\" 是语言关键字，不能用作名称";
            return false;
        }
        if (string.Equals(name, oldName, StringComparison.Ordinal))
        {
            error = "新名称与原名称相同";
            return false;
        }
        error = null;
        return true;
    }

    /// <summary>按引用位置生成每个文件的新文本；引用位置失效/越界时返回错误（不做部分修改）。</summary>
    public static RenamePlan BuildPlan(
        IReadOnlyList<(string FilePath, string Content)> files,
        IReadOnlyList<ReferenceLocation> references,
        string oldName,
        string? newName)
    {
        if (!ValidateNewName(newName, oldName, out var validationError))
            return new RenamePlan(Array.Empty<RenamedFileContent>(), 0, validationError);
        if (references.Count == 0)
            return new RenamePlan(Array.Empty<RenamedFileContent>(), 0, "未找到可重命名的引用");

        var name = newName!.Trim();
        var contentByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (filePath, content) in files)
        {
            if (!string.IsNullOrEmpty(filePath))
                contentByPath[filePath] = content ?? "";
        }

        var results = new List<RenamedFileContent>();
        var total = 0;
        foreach (var group in references.GroupBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            if (!contentByPath.TryGetValue(group.Key, out var text))
                return new RenamePlan(Array.Empty<RenamedFileContent>(), 0, $"找不到引用所在文件：{group.Key}");

            var ordered = group.OrderByDescending(r => r.Offset).ToList();
            var lastOffset = int.MaxValue;
            var count = 0;
            foreach (var reference in ordered)
            {
                if (reference.Offset < 0 || reference.Length != oldName.Length ||
                    reference.Offset + reference.Length > text.Length)
                    return new RenamePlan(Array.Empty<RenamedFileContent>(), 0,
                        $"引用位置失效：{Path.GetFileName(reference.FilePath)}({reference.Line},{reference.Column})");
                if (!string.Equals(text.Substring(reference.Offset, reference.Length), oldName, StringComparison.Ordinal))
                    return new RenamePlan(Array.Empty<RenamedFileContent>(), 0,
                        $"引用内容已变化：{Path.GetFileName(reference.FilePath)}({reference.Line},{reference.Column})，请重新查找引用");
                if (reference.Offset + reference.Length > lastOffset)
                    return new RenamePlan(Array.Empty<RenamedFileContent>(), 0, "引用范围重叠，无法安全重命名");
                lastOffset = reference.Offset;

                text = text[..reference.Offset] + name + text[(reference.Offset + reference.Length)..];
                count++;
            }

            results.Add(new RenamedFileContent(group.First().FilePath, text, count));
            total += count;
        }

        return new RenamePlan(results, total, null);
    }
}
