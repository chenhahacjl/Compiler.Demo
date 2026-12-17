using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Cocoa.IDE;

namespace Cocoa.IDE.Design;

/// <summary>设计器属性/事件网格中的一行：名称 + 编辑器控件 + 悬停说明（CanReset=false 时不显示重置按钮）。</summary>
public sealed record DesignerInspectorRow(string Name, Control Editor, string Description, bool CanReset = true);

/// <summary>
/// 设计器“属性”工具窗口：属性/事件网格 + 搜索/排序/悬停说明。
/// 只负责视觉外壳，数据读写与设计器命令由 <see cref="DesignerView"/> 通过事件注入。
/// </summary>
public partial class DesignerPropertyView : UserControl
{
    private readonly List<DesignerInspectorRow> _rows = new();
    private DesignPropertySortMode _sortMode = DesignPropertySortMode.Category;
    private bool _showEvents;
    private string _defaultDescription = "选择控件或窗体查看属性说明。";
    private string _emptyDescription = "选择控件或窗体查看属性说明。";

    /// <summary>顶部刷新按钮：请求宿主重新填充编辑器值。</summary>
    public event Action? RefreshRequested;

    /// <summary>切换“属性 / 事件”页签：参数 true 表示事件页。</summary>
    public event Action<bool>? PropertyTabRequested;

    /// <summary>点击“绑定向导…”按钮。</summary>
    public event Action? EventWizardRequested;

    /// <summary>R9.30：点击属性行重置按钮（参数为属性名）。</summary>
    public event Action<string>? ResetPropertyRequested;

    /// <summary>R9.30：点击“重置全部属性”按钮。</summary>
    public event Action? ResetAllRequested;

    public bool ShowEvents => _showEvents;

    public DesignPropertySortMode SortMode => _sortMode;

    public DesignerPropertyView()
    {
        InitializeComponent();

        PropSearch.TextChanged += (_, _) => RenderRows();

        SortButton.Click += (_, _) =>
        {
            _sortMode = DesignPropertyCatalog.NextMode(_sortMode);
            SortLabel.Text = DesignPropertyCatalog.ModeLabel(_sortMode);
            RenderRows();
        };
        RefreshButton.Click += (_, _) => RefreshRequested?.Invoke();
        ResetAllButton.Click += (_, _) => ResetAllRequested?.Invoke();
        WizardButton.Click += (_, _) => EventWizardRequested?.Invoke();

        PropertiesTab.PointerPressed += (_, e) => RequestTab(false, e);
        EventsTab.PointerPressed += (_, e) => RequestTab(true, e);

        SetActiveTab(false);
    }

    /// <summary>宿主提交当前属性/事件网格内容；搜索与排序在本控件内实时完成。</summary>
    public void ShowContent(
        string header,
        IReadOnlyList<DesignerInspectorRow> rows,
        string defaultDescription,
        string emptyDescription,
        bool events)
    {
        PropHeader.Text = header;
        _rows.Clear();
        _rows.AddRange(rows);
        _defaultDescription = defaultDescription;
        _emptyDescription = emptyDescription;
        SetActiveTab(events);
        RenderRows();
    }

    /// <summary>切换当前页签视觉状态（不触发事件，供宿主程序化切换时调用）。</summary>
    public void SetActiveTab(bool events)
    {
        _showEvents = events;
        SetClass(PropertiesTab, "active", !events);
        SetClass(EventsTab, "active", events);
    }

    private void RequestTab(bool events, PointerPressedEventArgs e)
    {
        e.Handled = true;
        if (_showEvents == events) return;
        SetActiveTab(events);
        PropertyTabRequested?.Invoke(events);
    }

    private void RenderRows()
    {
        PropRows.Children.Clear();
        var query = PropSearch.Text;
        var visible = _rows
            .Where(r => DesignPropertyCatalog.Matches(r.Name, r.Description, query))
            .ToList();
        if (visible.Count == 0)
        {
            var emptyText = string.IsNullOrWhiteSpace(query)
                ? (_showEvents ? "没有可显示的事件" : "没有可显示的属性")
                : (_showEvents ? "没有匹配的事件" : "没有匹配的属性");
            PropRows.Children.Add(CreateHint(emptyText));
            PropDescription.Text = _emptyDescription;
            return;
        }

        if (_sortMode == DesignPropertySortMode.Category)
        {
            foreach (var category in DesignPropertyCatalog.CategoryOrder)
            {
                var group = visible
                    .Where(r => string.Equals(DesignPropertyCatalog.GetCategory(r.Name), category,
                        StringComparison.Ordinal))
                    .ToList();
                if (group.Count == 0) continue;
                PropRows.Children.Add(CreateCategoryHeader($"{category} ({group.Count})"));
                foreach (var row in group)
                    PropRows.Children.Add(BuildPropertyRow(row));
            }
        }
        else
        {
            if (_sortMode == DesignPropertySortMode.Alphabetical)
                visible.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var row in visible)
                PropRows.Children.Add(BuildPropertyRow(row));
        }

        PropDescription.Text = _defaultDescription;
    }

    private Control BuildPropertyRow(DesignerInspectorRow row)
    {
        // 编辑器（TextBox 等）在多次重建间复用：先脱离旧父级，避免“已有 visual parent”异常。
        DetachFromParent(row.Editor);

        var border = new Border();
        border.Classes.Add("propRow");
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(100, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star),
                new ColumnDefinition(22, GridUnitType.Pixel),
            },
        };

        var label = new TextBlock { Text = row.Name };
        label.Classes.Add("propLabel");
        row.Editor.SetValue(Grid.ColumnProperty, 1);
        row.Editor.MinHeight = 24;
        grid.Children.Add(label);
        grid.Children.Add(row.Editor);

        var reset = new Button
        {
            Content = "↺",
            IsVisible = row.CanReset && !_showEvents,
            Focusable = false,
        };
        reset.Classes.Add("propReset");
        ToolTip.SetTip(reset, "重置为默认值");
        reset.SetValue(Grid.ColumnProperty, 2);
        reset.Click += (_, _) => ResetPropertyRequested?.Invoke(row.Name);
        grid.Children.Add(reset);

        border.Child = grid;

        border.PointerEntered += (_, _) => PropDescription.Text = row.Description;
        border.PointerPressed += (_, _) => PropDescription.Text = row.Description;
        return border;
    }

    private static Control CreateCategoryHeader(string text)
    {
        var title = new TextBlock { Text = text };
        title.Classes.Add("propCategoryText");
        var border = new Border { Child = title };
        border.Classes.Add("propCategory");
        return border;
    }

    private static Control CreateHint(string text)
    {
        var hint = new TextBlock { Text = text };
        hint.Classes.Add("propHint");
        return hint;
    }

    private static void DetachFromParent(Control control)
    {
        switch (control.Parent)
        {
            case Panel panel:
                panel.Children.Remove(control);
                break;
            case Decorator decorator:
                decorator.Child = null;
                break;
            case ContentControl content:
                content.Content = null;
                break;
        }
    }

    private static void SetClass(StyledElement control, string name, bool on)
    {
        if (on)
        {
            if (!control.Classes.Contains(name))
                control.Classes.Add(name);
        }
        else
        {
            control.Classes.Remove(name);
        }
    }
}
