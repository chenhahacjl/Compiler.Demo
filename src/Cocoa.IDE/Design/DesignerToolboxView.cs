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
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Cocoa.IDE.Design;

/// <summary>
/// 可停靠的设计器工具箱视图：搜索、分类折叠、标准控件与项目 UserControl 列表。
/// 从 <see cref="DesignerView"/> 拆出后既可由主窗口停靠外壳托管（View &gt; 工具箱），
/// 也可在独立 <see cref="DesignerWindow"/> 的停靠外壳中使用；添加控件通过事件回到所属设计器。
/// </summary>
public sealed class DesignerToolboxView : UserControl
{
    private static readonly ControlTheme ListItemTheme = CreateListItemTheme();

    private readonly Func<IReadOnlyList<DesignToolboxEntry>> _loadEntries;
    private readonly TextBox _search = new();
    private readonly ListBox _list = new();
    private readonly List<DesignToolboxEntry> _items = new();
    private List<DesignToolboxEntry> _filtered = new();
    private readonly HashSet<string> _collapsedCategories = new(StringComparer.Ordinal);
    private DesignToolboxEntry? _dragEntry;
    private Point _dragStart;

    /// <summary>双击/回车添加工具箱条目（分组标题由本视图忽略，不触发）。</summary>
    public event Action<DesignToolboxEntry>? AddRequested;

    public DesignerToolboxView(Func<IReadOnlyList<DesignToolboxEntry>> loadEntries)
    {
        _loadEntries = loadEntries ?? throw new ArgumentNullException(nameof(loadEntries));

        // 列表行样式与设计器检查器一致，覆盖 Fluent 系统强调色。
        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.PaddingProperty, new Thickness(0)),
                new Setter(ListBoxItem.MinHeightProperty, 24.0),
                new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ListBoxItem.BorderThicknessProperty, new Thickness(0)),
            },
        });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":pointerover"))
        {
            Setters =
            {
                new Setter(ListBoxItem.BackgroundProperty, ThemeBrushes.Brush("InspectorRowHoverBrush")),
                new Setter(ListBoxItem.ForegroundProperty, ThemeBrushes.Brush("TextBrush")),
            },
        });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":selected"))
        {
            Setters =
            {
                new Setter(ListBoxItem.BackgroundProperty, ThemeBrushes.Brush("InspectorSelectedBrush")),
                new Setter(ListBoxItem.ForegroundProperty, ThemeBrushes.Brush("TabActiveTextBrush")),
            },
        });

        _search.Watermark = "搜索工具箱";
        _search.FontSize = IdeMetrics.BodyFontSize;
        _search.Height = IdeMetrics.CompactHeight;
        _search.MinHeight = 0;
        _search.Margin = new Thickness(0, 0, 0, 4);
        _search.TextChanged += (_, _) => ApplyFilter();

        _list.ItemContainerTheme = ListItemTheme;
        _list.ItemTemplate = new FuncDataTemplate<DesignToolboxEntry>((entry, _) => BuildRow(entry));
        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.DoubleTapped += (_, _) => AddSelected();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                AddSelected();
                e.Handled = true;
            }
        };
        ThemeBrushes.Bind(_list, TemplatedControl.ForegroundProperty, "TextBrush");

        var root = new DockPanel { Margin = new Thickness(8, 6, 8, 8) };
        DockPanel.SetDock(_search, Dock.Top);
        root.Children.Add(_search);
        root.Children.Add(_list);
        Content = root;

        Refresh();
    }

    /// <summary>重新读取条目（项目可能新增/删除 UserControl），保留搜索词与折叠状态。</summary>
    public void Refresh()
    {
        _items.Clear();
        _items.AddRange(_loadEntries());
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = _search.Text?.Trim() ?? "";
        _filtered = DesignToolbox.BuildRows(_items, query, _collapsedCategories);
        _list.ItemsSource = _filtered;
        _list.SelectedIndex = DesignToolbox.FirstSelectableIndex(_filtered);
    }

    private void ToggleCategory(string category)
    {
        DesignToolbox.ToggleCategory(_collapsedCategories, category);
        ApplyFilter();
    }

    private void AddSelected()
    {
        var index = _list.SelectedIndex;
        if (index < 0 || index >= _filtered.Count) return;
        var entry = _filtered[index];
        if (entry.IsHeader) return;
        AddRequested?.Invoke(entry);
    }

    private Control BuildRow(DesignToolboxEntry entry)
    {
        if (entry.IsHeader)
        {
            var collapsed = _collapsedCategories.Contains(entry.Category);
            var headText = new TextBlock
            {
                Text = (collapsed ? "▸ " : "▾ ") + entry.English + " (" + entry.Chinese + ")",
                FontSize = IdeMetrics.CaptionFontSize,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ThemeBrushes.Bind(headText, TextBlock.ForegroundProperty, "IdentifierBrush");
            var head = new Border
            {
                Height = 24,
                Padding = new Thickness(6, 0, 6, 0),
                Child = headText,
            };
            ThemeBrushes.Bind(head, Border.BackgroundProperty, "PanelHeaderBrush");
            head.PointerPressed += (_, e) =>
            {
                ToggleCategory(entry.Category);
                e.Handled = true;
            };
            return head;
        }

        var grid = new Grid
        {
            Height = 24,
            ColumnDefinitions = new ColumnDefinitions("24,*,Auto"),
            Margin = new Thickness(10, 0, 8, 0),
        };

        var icon = DesignIcons.Create(entry.Kind);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var english = new TextBlock
        {
            Text = entry.English,
            FontSize = IdeMetrics.BodyFontSize,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeBrushes.Bind(english, TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(english, 1);
        grid.Children.Add(english);

        var chinese = new TextBlock
        {
            Text = entry.Chinese,
            FontSize = IdeMetrics.CaptionFontSize,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeBrushes.Bind(chinese, TextBlock.ForegroundProperty, "SubtleTextBrush");
        Grid.SetColumn(chinese, 2);
        grid.Children.Add(chinese);

        // R9.30：拖拽工具箱项到设计器画布（文本前缀负载，由 DesignerView 的 Drop 处理）。
        ToolTip.SetTip(grid, "双击添加，或拖到画布放置");
        grid.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed)
            {
                _dragEntry = entry;
                _dragStart = e.GetPosition(this);
            }
        };
        grid.PointerMoved += (_, e) =>
        {
            if (_dragEntry == null) return;
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _dragStart.X) < 6 && Math.Abs(pos.Y - _dragStart.Y) < 6) return;
            if (!e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed)
            {
                _dragEntry = null;
                return;
            }
            var dragged = _dragEntry;
            _dragEntry = null;
            var data = new DataObject();
            data.Set(DataFormats.Text, DesignToolboxDrag.Encode(dragged.Kind, dragged.CustomType));
            _ = DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
        };
        grid.PointerReleased += (_, _) => _dragEntry = null;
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
