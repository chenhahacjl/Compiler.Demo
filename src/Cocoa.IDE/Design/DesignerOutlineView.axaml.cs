using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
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

/// <summary>
/// 设计器“大纲”工具窗口：只显示文档大纲层级（与“属性”分开停靠）。
/// 数据与选择命令由 <see cref="DesignerView"/> 注入。
/// </summary>
public partial class DesignerOutlineView : UserControl
{
    private static readonly ControlTheme ListItemTheme = CreateListItemTheme();

    private bool _syncingHierarchy;

    /// <summary>大纲选中行变化（0 = 窗体根节点，控件 = index + 1）。</summary>
    public event Action<int>? HierarchySelectionChanged;

    /// <summary>大纲右键控件行（用于宿主弹出上下文菜单）。</summary>
    public event Action<DesignerOutlineRow>? HierarchyContextRequested;

    internal ListBox HierarchyList => Hierarchy;

    public DesignerOutlineView()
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
}
