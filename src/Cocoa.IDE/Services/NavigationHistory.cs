namespace Cocoa.IDE.Services;

/// <summary>导航位置（文件、1-based 行/列）。</summary>
public sealed record NavigationLocation(string FilePath, int Line, int Column);

/// <summary>IDE 导航历史：记录跳转（错误、断点、书签、查找结果、转到定义、转到行），支持后退/前进。</summary>
public sealed class NavigationHistory
{
    private readonly List<NavigationLocation> _back = new();
    private readonly List<NavigationLocation> _forward = new();

    public const int MaxEntries = 50;

    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;
    public int BackCount => _back.Count;
    public int ForwardCount => _forward.Count;

    /// <summary>记录一次“从 current 出发的跳转”：入后退栈并清空前进栈；连续重复位置忽略。</summary>
    public void Record(NavigationLocation current)
    {
        if (string.IsNullOrWhiteSpace(current.FilePath)) return;
        if (_back.Count > 0 && SameLocation(_back[^1], current))
        {
            _forward.Clear();
            return;
        }

        _back.Add(current);
        if (_back.Count > MaxEntries)
            _back.RemoveAt(0);
        _forward.Clear();
    }

    /// <summary>后退：把 current 压入前进栈并返回后退栈顶部；没有可后退位置时返回 null。</summary>
    public NavigationLocation? GoBack(NavigationLocation current)
    {
        if (_back.Count == 0) return null;
        var target = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        _forward.Add(current);
        if (_forward.Count > MaxEntries)
            _forward.RemoveAt(0);
        return target;
    }

    /// <summary>前进：把 current 压回后退栈并返回前进栈顶部；没有可前进位置时返回 null。</summary>
    public NavigationLocation? GoForward(NavigationLocation current)
    {
        if (_forward.Count == 0) return null;
        var target = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        _back.Add(current);
        if (_back.Count > MaxEntries)
            _back.RemoveAt(0);
        return target;
    }

    public void Clear()
    {
        _back.Clear();
        _forward.Clear();
    }

    private static bool SameLocation(NavigationLocation a, NavigationLocation b)
        => string.Equals(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase)
           && a.Line == b.Line && a.Column == b.Column;
}
