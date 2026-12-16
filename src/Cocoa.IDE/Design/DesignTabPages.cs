using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Cocoa.IDE.Design;

/// <summary>
/// TabControl 页签管理（纯模型操作）：
/// 增删、重命名、上下移动页签，并同步子控件的 TabPageIndex 与当前 SelectedIndex。
/// </summary>
public static class DesignTabPages
{
    public static List<string> GetPages(DesignItem tab) => DesignCodec.ParseTabPages(tab.Text);

    /// <summary>在页签列表末尾（或指定位置）添加新页并选中，返回新页下标。</summary>
    public static int AddPage(DesignDocument doc, DesignItem tab, string? header = null, int? insertAt = null)
    {
        if (tab.Kind != DesignItemKind.TabControl) return -1;
        var pages = GetPages(tab);
        var index = insertAt.HasValue ? Math.Clamp(insertAt.Value, 0, pages.Count) : pages.Count;
        var title = string.IsNullOrWhiteSpace(header)
            ? NextDefaultTitle(pages)
            : UniqueTitle(pages, Sanitize(header, NextDefaultTitle(pages)));
        pages.Insert(index, title);

        foreach (var child in doc.ChildrenOf(tab))
        {
            if (child.TabPageIndex >= index)
                child.TabPageIndex++;
        }

        tab.Text = string.Join(";", pages);
        tab.SelectedIndex = index;
        return index;
    }

    /// <summary>删除指定页（至少保留 1 页）；该页上的子控件移到相邻页，返回是否成功。</summary>
    public static bool RemovePage(DesignDocument doc, DesignItem tab, int pageIndex)
    {
        if (tab.Kind != DesignItemKind.TabControl) return false;
        var pages = GetPages(tab);
        if (pages.Count <= 1 || pageIndex < 0 || pageIndex >= pages.Count) return false;

        pages.RemoveAt(pageIndex);
        foreach (var child in doc.ChildrenOf(tab))
        {
            if (child.TabPageIndex == pageIndex)
                child.TabPageIndex = Math.Min(pageIndex, pages.Count - 1);
            else if (child.TabPageIndex > pageIndex)
                child.TabPageIndex--;
            child.TabPageIndex = Math.Clamp(child.TabPageIndex, 0, pages.Count - 1);
        }

        var selected = Math.Clamp(tab.SelectedIndex, 0, pages.Count);
        if (selected == pageIndex)
            selected = Math.Min(pageIndex, pages.Count - 1);
        else if (selected > pageIndex)
            selected--;
        tab.SelectedIndex = Math.Clamp(selected, 0, pages.Count - 1);
        tab.Text = string.Join(";", pages);
        return true;
    }

    /// <summary>移动页签位置；子控件所属页与当前选中页随之重映射。</summary>
    public static bool MovePage(DesignDocument doc, DesignItem tab, int fromIndex, int toIndex)
    {
        if (tab.Kind != DesignItemKind.TabControl) return false;
        var pages = GetPages(tab);
        if (fromIndex < 0 || fromIndex >= pages.Count ||
            toIndex < 0 || toIndex >= pages.Count ||
            fromIndex == toIndex) return false;

        var page = pages[fromIndex];
        pages.RemoveAt(fromIndex);
        pages.Insert(toIndex, page);

        foreach (var child in doc.ChildrenOf(tab))
            child.TabPageIndex = Math.Clamp(Remap(child.TabPageIndex, fromIndex, toIndex), 0, pages.Count - 1);

        tab.SelectedIndex = Math.Clamp(Remap(tab.SelectedIndex, fromIndex, toIndex), 0, pages.Count - 1);
        tab.Text = string.Join(";", pages);
        return true;
    }

    /// <summary>重命名页签；空标题回退到默认名，返回内容是否发生变化。</summary>
    public static bool RenamePage(DesignItem tab, int pageIndex, string? header)
    {
        if (tab.Kind != DesignItemKind.TabControl) return false;
        var pages = GetPages(tab);
        if (pageIndex < 0 || pageIndex >= pages.Count) return false;

        var title = Sanitize(header, "Tab " + (pageIndex + 1).ToString(CultureInfo.InvariantCulture));
        if (string.Equals(pages[pageIndex], title, StringComparison.Ordinal))
            return false;

        pages[pageIndex] = title;
        tab.Text = string.Join(";", pages);
        return true;
    }

    private static int Remap(int page, int from, int to)
    {
        if (page == from) return to;
        if (from < to && page > from && page <= to) return page - 1;
        if (from > to && page >= to && page < from) return page + 1;
        return page;
    }

    private static string Sanitize(string? header, string fallback)
    {
        var text = (header ?? "").Trim().Replace(';', ',');
        return text.Length == 0 ? fallback : text;
    }

    private static string NextDefaultTitle(IReadOnlyList<string> pages)
    {
        var n = pages.Count + 1;
        while (pages.Any(p => string.Equals(p, "Tab " + n.ToString(CultureInfo.InvariantCulture),
                   StringComparison.OrdinalIgnoreCase)))
            n++;
        return "Tab " + n.ToString(CultureInfo.InvariantCulture);
    }

    private static string UniqueTitle(IReadOnlyList<string> pages, string title)
    {
        if (!pages.Any(p => string.Equals(p, title, StringComparison.OrdinalIgnoreCase)))
            return title;

        var n = 2;
        while (pages.Any(p => string.Equals(p, title + " " + n.ToString(CultureInfo.InvariantCulture),
                   StringComparison.OrdinalIgnoreCase)))
            n++;
        return title + " " + n.ToString(CultureInfo.InvariantCulture);
    }
}
