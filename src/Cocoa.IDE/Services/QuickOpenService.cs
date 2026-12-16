namespace Cocoa.IDE.Services;

public sealed record QuickOpenMatch(string FilePath, string DisplayPath, int Score);

/// <summary>快速打开（Ctrl+P）的文件模糊匹配：支持路径分段/子序列匹配并按文件名命中优先排序。</summary>
public static class QuickOpenService
{
    public static IReadOnlyList<QuickOpenMatch> Filter(
        IEnumerable<string> files,
        string? query,
        string? baseDirectory = null,
        int max = 100,
        IReadOnlyCollection<string>? recentPaths = null)
    {
        var trimmed = (query ?? "").Trim().Replace('\\', '/');
        var results = new List<QuickOpenMatch>();

        Dictionary<string, int>? recentRank = null;
        if (recentPaths != null)
        {
            recentRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var rank = 0;
            foreach (var path in recentPaths)
            {
                if (!string.IsNullOrEmpty(path) && !recentRank.ContainsKey(path))
                    recentRank[path] = rank++;
            }
        }

        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var display = MakeDisplay(file, baseDirectory);
            var score = Score(display, file, trimmed);
            if (score < 0) continue;

            if (recentRank != null && recentRank.TryGetValue(file, out var recentIndex))
            {
                // 最近打开项优先（空查询时形成最近列表，有查询时作为小幅加成）。
                score += (trimmed.Length == 0 ? 500 : 40) + Math.Max(0, 100 - recentIndex);
            }

            results.Add(new QuickOpenMatch(file, display, score));
        }

        return results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.DisplayPath.Length)
            .ThenBy(r => r.DisplayPath, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, max))
            .ToList();
    }

    public static string MakeDisplay(string filePath, string? baseDirectory)
    {
        if (!string.IsNullOrEmpty(baseDirectory))
        {
            try
            {
                var relative = Path.GetRelativePath(baseDirectory, filePath);
                if (!relative.StartsWith("..", StringComparison.Ordinal))
                    return relative.Replace('\\', '/');
            }
            catch
            {
                // 回退为原路径
            }
        }
        return filePath.Replace('\\', '/');
    }

    /// <summary>返回匹配分数；-1 表示不匹配。空查询返回基础分。</summary>
    public static int Score(string displayPath, string fullPath, string query)
    {
        if (query.Length == 0)
            return 1;

        var fileName = Path.GetFileName(fullPath) ?? fullPath;
        var normalizedDisplay = displayPath.ToLowerInvariant();
        var normalizedFile = fileName.ToLowerInvariant();
        var q = query.ToLowerInvariant();

        // 完整文件名/路径包含：高分。
        if (string.Equals(normalizedFile, q, StringComparison.Ordinal))
            return 10000;
        if (normalizedFile.StartsWith(q, StringComparison.Ordinal))
            return 8000 - normalizedFile.Length;
        if (normalizedFile.Contains(q, StringComparison.Ordinal))
            return 6000 - normalizedFile.IndexOf(q, StringComparison.Ordinal) * 5;

        // 子序列匹配文件名优先，其次完整路径。
        var fileScore = SubsequenceScore(normalizedFile, q);
        if (fileScore > 0) return 3000 + fileScore;

        var pathContains = normalizedDisplay.IndexOf(q, StringComparison.Ordinal);
        if (pathContains >= 0) return 2000 - pathContains * 2;

        var pathScore = SubsequenceScore(normalizedDisplay, q);
        return pathScore > 0 ? pathScore : -1;
    }

    private static int SubsequenceScore(string text, string query)
    {
        var score = 0;
        var qi = 0;
        var lastMatch = -1;
        for (var i = 0; i < text.Length && qi < query.Length; i++)
        {
            if (text[i] != query[qi]) continue;
            score += 10;
            if (lastMatch == i - 1) score += 6; // 连续匹配加分
            if (i == 0 || text[i - 1] is '/' or '\\' or '_' or '-') score += 4; // 词首加分
            lastMatch = i;
            qi++;
        }
        return qi == query.Length ? score : 0;
    }
}
