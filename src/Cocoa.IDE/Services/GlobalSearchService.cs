using System.Text.RegularExpressions;

namespace Cocoa.IDE.Services;

public enum SearchScope
{
    CurrentDocument,
    CurrentProject,
    Solution,
}

public sealed class SearchOptions
{
    public bool MatchCase { get; set; }
    public bool WholeWord { get; set; }
    public bool UseRegex { get; set; }
}

public sealed record SearchMatch(
    string FilePath,
    int Line,
    int Column,
    int Length,
    string LineText,
    string MatchedText,
    int Offset);

public sealed record SearchTextResult(IReadOnlyList<SearchMatch> Matches, string? Error);

public sealed record ReplaceTextResult(string Text, int Count, string? Error);

/// <summary>全局查找/替换的纯文本逻辑：支持大小写、全词、正则，结果带 1-based 行列。</summary>
public static class GlobalSearchService
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public static SearchTextResult SearchInText(string filePath, string text, string pattern, SearchOptions options)
    {
        if (string.IsNullOrEmpty(pattern))
            return new SearchTextResult(Array.Empty<SearchMatch>(), null);

        if (!TryCreateRegex(pattern, options, out var regex, out var error))
            return new SearchTextResult(Array.Empty<SearchMatch>(), error);

        var matches = new List<SearchMatch>();
        try
        {
            foreach (Match match in regex!.Matches(text ?? ""))
            {
                if (!match.Success) continue;
                var (line, column) = GetLineColumn(text ?? "", match.Index);
                var lineText = GetLineText(text ?? "", line);
                matches.Add(new SearchMatch(filePath, line, column, match.Length, lineText, match.Value, match.Index));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new SearchTextResult(Array.Empty<SearchMatch>(), "正则表达式匹配超时");
        }

        return new SearchTextResult(matches, null);
    }

    public static ReplaceTextResult ReplaceInText(string text, string pattern, string replacement, SearchOptions options)
    {
        text ??= "";
        replacement ??= "";
        if (string.IsNullOrEmpty(pattern))
            return new ReplaceTextResult(text, 0, null);

        if (!TryCreateRegex(pattern, options, out var regex, out var error))
            return new ReplaceTextResult(text, 0, error);

        var count = 0;
        try
        {
            var updated = regex!.Replace(text, match =>
            {
                count++;
                if (options.UseRegex)
                {
                    try { return match.Result(replacement); }
                    catch (ArgumentException) { return replacement; }
                }
                return replacement;
            });
            return new ReplaceTextResult(updated, count, null);
        }
        catch (RegexMatchTimeoutException)
        {
            return new ReplaceTextResult(text, 0, "正则表达式匹配超时");
        }
    }

    /// <summary>替换指定偏移处的单个匹配（搜索结果列表“替换此项”）；位置不匹配时返回错误且不改动原文。</summary>
    public static ReplaceTextResult ReplaceMatchInText(
        string text,
        string pattern,
        string replacement,
        SearchOptions options,
        int offset)
    {
        text ??= "";
        replacement ??= "";
        if (string.IsNullOrEmpty(pattern))
            return new ReplaceTextResult(text, 0, null);

        if (!TryCreateRegex(pattern, options, out var regex, out var error))
            return new ReplaceTextResult(text, 0, error);

        if (offset < 0 || offset > text.Length)
            return new ReplaceTextResult(text, 0, "匹配位置无效，请重新查找");

        try
        {
            var match = regex!.Match(text, offset);
            if (!match.Success || match.Index != offset)
                return new ReplaceTextResult(text, 0, "该位置已不存在匹配，请重新查找");

            var inserted = replacement;
            if (options.UseRegex)
            {
                try { inserted = match.Result(replacement); }
                catch (ArgumentException) { inserted = replacement; }
            }

            var updated = text[..offset] + inserted + text[(offset + match.Length)..];
            return new ReplaceTextResult(updated, 1, null);
        }
        catch (RegexMatchTimeoutException)
        {
            return new ReplaceTextResult(text, 0, "正则表达式匹配超时");
        }
    }

    public static IReadOnlyList<SearchMatch> SearchFiles(
        IEnumerable<(string FilePath, string Content)> files,
        string pattern,
        SearchOptions options,
        out string? error)
    {
        error = null;
        var all = new List<SearchMatch>();
        foreach (var (filePath, content) in files)
        {
            var result = SearchInText(filePath, content ?? "", pattern, options);
            if (result.Error != null)
            {
                error = result.Error;
                return Array.Empty<SearchMatch>();
            }
            all.AddRange(result.Matches);
        }
        return all;
    }

    private static bool TryCreateRegex(string pattern, SearchOptions options, out Regex? regex, out string? error)
    {
        error = null;
        var builder = new System.Text.StringBuilder();
        if (options.UseRegex)
        {
            builder.Append(pattern);
        }
        else
        {
            builder.Append(Regex.Escape(pattern));
        }

        if (options.WholeWord)
        {
            var isWordStart = char.IsLetterOrDigit(pattern[0]) || pattern[0] == '_';
            var isWordEnd = char.IsLetterOrDigit(pattern[^1]) || pattern[^1] == '_';
            if (isWordStart) builder.Insert(0, @"(?<![\p{L}\p{N}_])");
            if (isWordEnd) builder.Append(@"(?![\p{L}\p{N}_])");
        }

        var regexOptions = RegexOptions.Multiline;
        if (!options.MatchCase) regexOptions |= RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        try
        {
            regex = new Regex(builder.ToString(), regexOptions, RegexTimeout);
            return true;
        }
        catch (ArgumentException ex)
        {
            regex = null;
            error = "无效的正则表达式：" + ex.Message;
            return false;
        }
    }

    public static (int Line, int Column) GetLineColumn(string text, int index)
    {
        if (index < 0) index = 0;
        if (index > text.Length) index = text.Length;
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        return (line, index - lineStart + 1);
    }

    public static string GetLineText(string text, int line)
    {
        if (string.IsNullOrEmpty(text) || line < 1) return "";
        var current = 1;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (current == line && (text[i] == '\r' || text[i] == '\n'))
                return text[start..i];
            if (text[i] == '\n')
            {
                if (current == line)
                    return text[start..i];
                current++;
                start = i + 1;
            }
        }
        return current == line ? text[start..] : "";
    }
}
