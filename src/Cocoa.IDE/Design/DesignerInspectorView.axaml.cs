using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace Cocoa.IDE.Design;

/// <summary>设计器文档大纲中的一行（窗体根节点 + 控件层级）。</summary>
public sealed record DesignerOutlineRow(
    int Indent,
    string Name,
    string TypeName,
    DesignItemKind? Kind,
    DesignItem? Item = null);

/// <summary>设计器属性/事件网格中的一行：名称 + 编辑器控件 + 悬停说明。</summary>
public sealed record DesignerInspectorRow(string Name, Control Editor, string Description);

/// <summary>
/// 设计器右侧检查器：属性/事件 + 文档大纲。
/// 只负责视觉外壳、搜索/排序/悬停说明与大纲展示；数据读写和设计器命令由宿主
/// <see cref="DesignerView"/> 通过事件注入，因此既可由主窗体右栏托管，也可在独立设计器窗口复用。
/// </summary>
public partial class DesignerInspectorView : UserControl
{
    private static readonly ControlTheme ListItemTheme = CreateListItemTheme();

    private readonly List<DesignerInspectorRow> _rows = new();
    private DesignPropertySortMode _sortMode = DesignPropertySortMode.Category;
    private bool _showEvents;
    private bool _syncingHierarchy;
    private string _defaultDescription = "选择控件或窗体查看属性说明。";
    private string _emptyDescription = "选择控件或窗体查看属性说明。";

    /// <summary>顶部刷新按钮：请求宿主重新填充编辑器值。</summary>
    public event Action? RefreshRequested;

    /// <summary>切换“属性 / 事件”页签：参数 true 表示事件页。</summary>
    public event Action<bool>? PropertyTabRequested;

    /// <summary>点击“绑定向导…”按钮。</summary>
    public event Action? EventWizardRequested;

    /// <summary>大纲选中行变化（0 = 窗体根节点，控件 = index + 1）。</summary>
    public event Action<int>? HierarchySelectionChanged;

    /// <summary>大纲右键控件行（用于宿主弹出上下文菜单）。</summary>
    public event Action<DesignerOutlineRow>? HierarchyContextRequested;

    internal ListBox HierarchyList => Hierarchy;

    public bool ShowEvents => _showEvents;

    public DesignPropertySortMode SortMode => _sortMode;

    public DesignerInspectorView()
    {
        InitializeComponent();

        Hierarchy.ItemContainerTheme = ListItemTheme;
        Hierarchy.ItemTemplate = new FuncDataTemplate<DesignerOutlineRow>((row, _) => BuildOutlineRow(row));
        Hierarchy.SelectionChanged += (_, _) =>
        {
            if (_syncingHierarchy) return;
            HierarchySelectionChanged?.Invoke(Hierarchy.SelectedIndex);
        };
        Hierarchy.PointerPressed += OnHierarchyPointerPressed;

        PropSearch.TextChanged += (_, _) => RenderRows();

        SortButton.Click += (_, _) =>
        {
            _sortMode = DesignPropertyCatalog.NextMode(_sortMode);
            SortLabel.Text = DesignPropertyCatalog.ModeLabel(_sortMode);
            RenderRows();
        };
        RefreshButton.Click += (_, _) => RefreshRequested?.Invoke();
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

    /// <summary>更新文档大纲数据并同步选中行（不回调宿主，避免重入）。</summary>
    public void SetHierarchy(IReadOnlyList<DesignerOutlineRow> rows, int selectedIndex)
    {
        _syncingHierarchy = true;
        try
        {
            Hierarchy.ItemsSource = rows;
            Hierarchy.SelectedIndex = selectedIndex;
        }
        finally
        {
            _syncingHierarchy = false;
        }
    }

    /// <summary>从画布选择同步大纲高亮（不回调宿主）。</summary>
    public void SelectHierarchy(int index)
    {
        if (Hierarchy.SelectedIndex == index) return;
        _syncingHierarchy = true;
        try
        {
            Hierarchy.SelectedIndex = index;
        }
        finally
        {
            _syncingHierarchy = false;
        }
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
            },
        };

        var label = new TextBlock { Text = row.Name };
        label.Classes.Add("propLabel");
        row.Editor.SetValue(Grid.ColumnProperty, 1);
        row.Editor.MinHeight = 24;
        grid.Children.Add(label);
        grid.Children.Add(row.Editor);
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

    private void OnHierarchyPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(Hierarchy).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed)
            return;
        var visual = e.Source as Visual;
        while (visual != null && visual is not ListBoxItem)
            visual = visual.GetVisualParent();
        if (visual is not ListBoxItem { DataContext: DesignerOutlineRow row } || row.Item == null)
            return;
        HierarchyContextRequested?.Invoke(row);
        e.Handled = true;
    }

    /// <summary>文档大纲行：层级缩进引导线 + 图标 + 名称 + 类型。</summary>
    private static Control BuildOutlineRow(DesignerOutlineRow row)
    {
        var indent = 10 + row.Indent * 14;
        var grid = new Grid
        {
            Height = 24,
            ColumnDefinitions = new ColumnDefinitions($"{indent},22,*,Auto"),
        };

        // 层级引导线：竖线贯穿整行（相邻行首尾相接），再画一小段横向连接线。
        if (row.Indent > 0)
        {
            var indentArea = new Panel { ClipToBounds = true };
            var vertical = new Border
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(indent - 14, 0, 0, 0),
            };
            vertical.Classes.Add("outlineGuide");
            indentArea.Children.Add(vertical);
            var horizontal = new Border
            {
                Width = 7,
                Height = 1,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(indent - 14, 0, 0, 0),
            };
            horizontal.Classes.Add("outlineGuide");
            indentArea.Children.Add(horizontal);
            Grid.SetColumn(indentArea, 0);
            grid.Children.Add(indentArea);
        }

        var icon = row.Kind is { } kind ? DesignIcons.Create(kind) : DesignIcons.Window();
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        var isLocked = row.Item?.IsLocked == true;
        var name = new TextBlock { Text = isLocked ? row.Name + "（锁定）" : row.Name };
        name.Classes.Add(isLocked ? "outlineNameLocked" : "outlineName");
        if (isLocked)
            ToolTip.SetTip(name, "控件已锁定（右键解锁）");
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);

        var type = new TextBlock { Text = row.TypeName };
        type.Classes.Add("outlineType");
        Grid.SetColumn(type, 3);
        grid.Children.Add(type);
        return grid;
    }

    private static ControlTheme CreateListItemTheme()
    {
        var theme = new ControlTheme(typeof(ListBoxItem));
        theme.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(0)));
        theme.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        theme.Setters.Add(new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        theme.Setters.Add(new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        theme.Setters.Add(new Setter(Layoutable.HeightProperty, 24.0));
        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
            new FuncControlTemplate<ListBoxItem>((item, _) =>
            {
                var presenter = new ContentPresenter();
                presenter.Bind(ContentPresenter.ContentProperty,
                    new Binding(nameof(ContentControl.Content))
                    {
                        RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
                    });
                presenter.Bind(ContentPresenter.ContentTemplateProperty,
                    new Binding(nameof(ContentControl.ContentTemplate))
                    {
                        RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
                    });

                var border = new Border { Name = "PART_Root", Child = presenter };
                border.Bind(Border.BackgroundProperty,
                    new Binding(nameof(TemplatedControl.Background))
                    {
                        RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
                    });
                return border;
            })));
        return theme;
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
