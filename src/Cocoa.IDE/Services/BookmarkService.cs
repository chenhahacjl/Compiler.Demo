namespace Cocoa.IDE.Services;

public sealed record BookmarkEntry(string FilePath, int Line);

/// <summary>单文件书签表：按文件维护有序行号，支持切换/删除/查找相邻书签。</summary>
public sealed class BookmarkService
{
    private readonly Dictionary<string, SortedSet<int>> _bookmarks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>书签增删改（UI 线程）。</summary>
    public event Action<string?>? Changed;

    public IReadOnlyList<BookmarkEntry> All
        => _bookmarks
            .SelectMany(kv => kv.Value.Select(line => new BookmarkEntry(kv.Key, line)))
            .OrderBy(b => b.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Line)
            .ToList();

    public IReadOnlyList<int> GetLines(string filePath)
        => _bookmarks.TryGetValue(filePath, out var set) ? set.ToArray() : Array.Empty<int>();

    public bool HasBookmark(string filePath, int line)
        => _bookmarks.TryGetValue(filePath, out var set) && set.Contains(line);

    /// <summary>切换书签，返回切换后该行是否仍有书签。</summary>
    public bool Toggle(string filePath, int line)
    {
        if (string.IsNullOrEmpty(filePath) || line <= 0) return false;

        if (!_bookmarks.TryGetValue(filePath, out var set))
        {
            set = new SortedSet<int>();
            _bookmarks[filePath] = set;
        }

        var added = set.Add(line);
        if (!added)
        {
            set.Remove(line);
            if (set.Count == 0) _bookmarks.Remove(filePath);
        }

        Changed?.Invoke(filePath);
        return added;
    }

    public bool Remove(string filePath, int line)
    {
        if (!_bookmarks.TryGetValue(filePath, out var set) || !set.Remove(line))
            return false;
        if (set.Count == 0) _bookmarks.Remove(filePath);
        Changed?.Invoke(filePath);
        return true;
    }

    public void ClearFile(string filePath)
    {
        if (!_bookmarks.Remove(filePath)) return;
        Changed?.Invoke(filePath);
    }

    public void ClearAll()
    {
        if (_bookmarks.Count == 0) return;
        _bookmarks.Clear();
        Changed?.Invoke(null);
    }

    public void RemoveFile(string filePath)
    {
        if (_bookmarks.Remove(filePath))
            Changed?.Invoke(filePath);
    }

    /// <summary>文件重命名时迁移书签。</summary>
    public void RenameFile(string oldPath, string newPath)
    {
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
        if (!_bookmarks.Remove(oldPath, out var set)) return;
        if (!_bookmarks.TryGetValue(newPath, out var target))
        {
            target = new SortedSet<int>();
            _bookmarks[newPath] = target;
        }
        foreach (var line in set) target.Add(line);
        Changed?.Invoke(oldPath);
        Changed?.Invoke(newPath);
    }

    /// <summary>寻找相对 (filePath, line) 的下一个/上一个书签（跨文件环绕）。</summary>
    public BookmarkEntry? FindAdjacent(string? currentFile, int currentLine, int direction)
    {
        var all = All;
        if (all.Count == 0) return null;
        if (direction == 0) direction = 1;

        if (!string.IsNullOrEmpty(currentFile) && _bookmarks.TryGetValue(currentFile, out var sameFile))
        {
            if (direction > 0)
            {
                foreach (var line in sameFile)
                    if (line > currentLine) return new BookmarkEntry(currentFile, line);
            }
            else
            {
                foreach (var line in sameFile.Reverse())
                    if (line < currentLine) return new BookmarkEntry(currentFile, line);
            }
        }

        var index = all.ToList().FindIndex(b =>
            string.Equals(b.FilePath, currentFile, StringComparison.OrdinalIgnoreCase) && b.Line == currentLine);
        if (index < 0)
        {
            if (string.IsNullOrEmpty(currentFile)) return direction > 0 ? all[0] : all[^1];
            // 当前行不在书签里：按文件/行号定位到相邻位置。
            for (var i = 0; i < all.Count; i++)
            {
                var b = all[i];
                if (string.Equals(b.FilePath, currentFile, StringComparison.OrdinalIgnoreCase))
                {
                    if (direction > 0 && b.Line > currentLine) return b;
                    if (direction < 0 && b.Line < currentLine) return b;
                }
            }
            return direction > 0 ? all[0] : all[^1];
        }

        var next = (index + direction + all.Count) % all.Count;
        return all[next];
    }
}
