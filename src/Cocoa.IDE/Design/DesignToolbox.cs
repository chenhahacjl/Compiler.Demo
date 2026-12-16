using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Cocoa.IDE.Design;

/// <summary>工具箱条目（标准控件或项目内发现的 UserControl）。</summary>
public sealed record DesignToolboxEntry(string English, string Chinese, DesignItemKind Kind,
    string? CustomType = null, string Category = "常用", bool IsHeader = false)
{
    public bool Matches(string query) =>
        English.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Chinese.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Category.Contains(query, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 设计器工具箱分组/搜索（纯逻辑，便于单元测试）：
/// 标准控件按类别分组（常用/数据/菜单与工具栏/容器/其他），支持分类折叠与关键字过滤。
/// </summary>
public static class DesignToolbox
{
    public static readonly DesignToolboxEntry[] StandardEntries =
    {
        new("Button", "按钮", DesignItemKind.Button, null, "常用"),
        new("Label", "标签", DesignItemKind.TextBlock, null, "常用"),
        new("TextBox", "文本框", DesignItemKind.TextBox, null, "常用"),
        new("CheckBox", "复选框", DesignItemKind.CheckBox, null, "常用"),
        new("RadioButton", "单选按钮", DesignItemKind.RadioButton, null, "常用"),
        new("ComboBox", "下拉框", DesignItemKind.ComboBox, null, "常用"),
        new("ListBox", "列表框", DesignItemKind.ListBox, null, "常用"),
        new("ListView", "列表视图", DesignItemKind.ListView, null, "数据"),
        new("DataGridView", "数据表格", DesignItemKind.DataGridView, null, "数据"),
        new("NumericUpDown", "数值框", DesignItemKind.NumericUpDown, null, "数据"),
        new("ProgressBar", "进度条", DesignItemKind.ProgressBar, null, "数据"),
        new("Slider", "滑块", DesignItemKind.Slider, null, "数据"),
        new("TreeView", "树形视图", DesignItemKind.TreeView, null, "数据"),
        new("MenuStrip", "菜单栏", DesignItemKind.MenuStrip, null, "菜单与工具栏"),
        new("ToolStrip", "工具栏", DesignItemKind.ToolStrip, null, "菜单与工具栏"),
        new("StatusStrip", "状态栏", DesignItemKind.StatusStrip, null, "菜单与工具栏"),
        new("ContextMenuStrip", "右键菜单", DesignItemKind.ContextMenuStrip, null, "菜单与工具栏"),
        new("Panel", "面板", DesignItemKind.Panel, null, "容器"),
        new("GroupBox", "分组框", DesignItemKind.GroupBox, null, "容器"),
        new("TabControl", "多页签", DesignItemKind.TabControl, null, "容器"),
        new("FlowLayoutPanel", "流式布局", DesignItemKind.FlowLayoutPanel, null, "容器"),
        new("SplitContainer", "分隔容器", DesignItemKind.SplitContainer, null, "容器"),
        new("ScrollViewer", "滚动容器", DesignItemKind.ScrollViewer, null, "容器"),
        new("Separator", "分隔线", DesignItemKind.Separator, null, "其他"),
    };

    /// <summary>按当前搜索与折叠状态生成显示行（分组标题行 + 控件行）。</summary>
    public static List<DesignToolboxEntry> BuildRows(IEnumerable<DesignToolboxEntry> entries,
        string? query, ISet<string>? collapsedCategories)
    {
        var q = (query ?? "").Trim();
        var rows = new List<DesignToolboxEntry>();
        foreach (var group in entries.GroupBy(e => e.Category))
        {
            var matched = group.Where(e => q.Length == 0 || e.Matches(q)).ToList();
            if (matched.Count == 0) continue;

            var collapsed = q.Length == 0 && collapsedCategories != null &&
                            collapsedCategories.Contains(group.Key);
            rows.Add(new DesignToolboxEntry(group.Key,
                matched.Count.ToString(CultureInfo.InvariantCulture),
                matched[0].Kind, null, group.Key, true));
            if (!collapsed)
                rows.AddRange(matched);
        }
        return rows;
    }

    /// <summary>切换分类折叠状态，返回切换后是否处于折叠状态。</summary>
    public static bool ToggleCategory(ISet<string> collapsedCategories, string category)
    {
        if (collapsedCategories.Contains(category))
        {
            collapsedCategories.Remove(category);
            return false;
        }
        collapsedCategories.Add(category);
        return true;
    }

    /// <summary>第一个非标题行的下标（没有则 -1）。</summary>
    public static int FirstSelectableIndex(IReadOnlyList<DesignToolboxEntry> rows)
    {
        for (var i = 0; i < rows.Count; i++)
            if (!rows[i].IsHeader)
                return i;
        return -1;
    }
}
