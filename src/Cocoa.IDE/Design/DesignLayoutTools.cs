namespace Cocoa.IDE.Design;

/// <summary>
/// 设计器对齐/分布/统一尺寸纯逻辑（便于测试）：跳过已锁定控件；
/// 若选区内没有足够的未锁定控件则不修改文档并返回 0。
/// </summary>
public static class DesignLayoutTools
{
    /// <summary>筛选出有效且未锁定的选区索引（升序去重）。</summary>
    public static List<int> EditableSelection(DesignDocument doc, IEnumerable<int> selection)
        => selection
            .Where(i => i >= 0 && i < doc.Count && !doc[i].IsLocked)
            .Distinct()
            .OrderBy(i => i)
            .ToList();

    /// <summary>子树（含自身）是否包含已锁定控件。</summary>
    public static bool SubtreeContainsLocked(DesignDocument doc, DesignItem item)
    {
        if (item.IsLocked) return true;
        foreach (var child in doc.ChildrenOf(item))
        {
            if (SubtreeContainsLocked(doc, child)) return true;
        }
        return false;
    }

    public static bool HasLockedSelection(DesignDocument doc, IEnumerable<int> selection)
        => selection.Any(i => i >= 0 && i < doc.Count && doc[i].IsLocked);

    /// <summary>对齐模式与旧工具栏一致：0 左、1 上、2 右、3 下、4 水平居中、5 垂直居中。</summary>
    public static int Align(DesignDocument doc, IEnumerable<int> selection, int mode)
    {
        var indices = EditableSelection(doc, selection);
        if (indices.Count < 2) return 0;

        var minL = indices.Min(i => doc[i].Left);
        var minT = indices.Min(i => doc[i].Top);
        var maxR = indices.Max(i => doc[i].Left + doc[i].Width);
        var maxB = indices.Max(i => doc[i].Top + doc[i].Height);
        foreach (var i in indices)
        {
            var item = doc[i];
            switch (mode)
            {
                case 0: item.Left = minL; break;
                case 1: item.Top = minT; break;
                case 2: item.Left = maxR - item.Width; break;
                case 3: item.Top = maxB - item.Height; break;
                case 4: item.Left = (minL + maxR - item.Width) / 2; break;
                case 5: item.Top = (minT + maxB - item.Height) / 2; break;
            }
        }
        return indices.Count;
    }

    public static int MakeSameWidth(DesignDocument doc, IEnumerable<int> selection, int primary = -1)
    {
        var indices = EditableSelection(doc, selection);
        if (indices.Count < 2) return 0;
        var reference = primary >= 0 && indices.Contains(primary) ? primary : indices[0];
        var width = doc[reference].Width;
        foreach (var i in indices) doc[i].Width = width;
        return indices.Count;
    }

    public static int MakeSameHeight(DesignDocument doc, IEnumerable<int> selection, int primary = -1)
    {
        var indices = EditableSelection(doc, selection);
        if (indices.Count < 2) return 0;
        var reference = primary >= 0 && indices.Contains(primary) ? primary : indices[0];
        var height = doc[reference].Height;
        foreach (var i in indices) doc[i].Height = height;
        return indices.Count;
    }

    public static int MakeSameSize(DesignDocument doc, IEnumerable<int> selection, int primary = -1)
    {
        var indices = EditableSelection(doc, selection);
        if (indices.Count < 2) return 0;
        var reference = primary >= 0 && indices.Contains(primary) ? primary : indices[0];
        var width = doc[reference].Width;
        var height = doc[reference].Height;
        foreach (var i in indices)
        {
            doc[i].Width = width;
            doc[i].Height = height;
        }
        return indices.Count;
    }

    /// <summary>水平/垂直等间距分布（选区至少 3 个未锁定控件）。</summary>
    public static int SpaceEvenly(DesignDocument doc, IEnumerable<int> selection, bool horizontal)
    {
        var indices = EditableSelection(doc, selection);
        if (indices.Count < 3) return 0;

        var ordered = indices
            .OrderBy(i => horizontal ? doc[i].Left : doc[i].Top)
            .ThenBy(i => i)
            .ToList();
        var first = doc[ordered[0]];
        var last = doc[ordered[^1]];
        var start = horizontal ? first.Left : first.Top;
        var end = horizontal ? last.Left + last.Width : last.Top + last.Height;
        var total = ordered.Sum(i => horizontal ? doc[i].Width : doc[i].Height);
        var gap = (end - start - total) / (ordered.Count - 1);

        var cursor = start;
        foreach (var index in ordered)
        {
            if (horizontal) doc[index].Left = cursor;
            else doc[index].Top = cursor;
            cursor += (horizontal ? doc[index].Width : doc[index].Height) + gap;
        }
        return ordered.Count;
    }
}
