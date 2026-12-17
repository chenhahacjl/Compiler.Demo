namespace Cocoa.IDE.Models;

/// <summary>
/// R9.29：查找/替换历史（最多保留 20 条，忽略大小写去重并移到最前，写入 IdeSettings.SearchHistory）。
/// </summary>
public sealed class SearchHistory
{
    public const int MaxEntries = 20;

    public List<string> Searches { get; set; } = new();

    public List<string> Replacements { get; set; } = new();

    public void AddSearch(string? term) => AddCore(Searches, term);

    public void AddReplacement(string? term) => AddCore(Replacements, term);

    public void Clear()
    {
        Searches.Clear();
        Replacements.Clear();
    }

    private static void AddCore(List<string> list, string? term)
    {
        if (string.IsNullOrWhiteSpace(term)) return;
        var value = term.Trim();
        if (list == null) return;

        var existingIndex = list.FindIndex(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0) list.RemoveAt(existingIndex);
        list.Insert(0, value);
        if (list.Count > MaxEntries)
            list.RemoveRange(MaxEntries, list.Count - MaxEntries);
    }
}
