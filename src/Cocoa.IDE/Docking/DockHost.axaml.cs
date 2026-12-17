using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Cocoa.IDE.Docking;

/// <summary>
/// 自研 IDE 停靠外壳（不依赖第三方停靠库）：中央固定文档区 + 左/上/右/下四侧工具窗口组。
/// 每侧按模型渲染页签条与活动内容，支持页签拖动到目标边缘停靠、右键/组菜单停靠与关闭、
/// 关闭后通过视图菜单重新显示、四侧分隔条拖动、工具箱/属性等任意工具窗口跨侧移动。
/// 内容控件由 <see cref="Register"/> 以持久宿主复用，不随重排重建内部状态。
/// </summary>
public partial class DockHost : UserControl
{
    private const double SplitterThickness = 4;
    private const double TabDragThreshold = 5;
    private const double MinCenterWidth = 240;
    private const double MinCenterHeight = 140;
    private const double DragHintWidth = 180;
    private const double DragHintHeight = 130;

    private readonly DockLayout _layout;
    private readonly Dictionary<string, ContentControl> _itemHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ContentControl _centerHost = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
    };
    private readonly SideView[] _sides = new SideView[4];
    private readonly Border[] _splitters = new Border[4];
    private readonly Border _dropHint;
    private readonly TextBlock _dropLabel;

    private string? _dragCandidateId;
    private bool _dragActive;
    private Point _dragStartPoint;
    private DockSide _dropSide = DockSide.Left;

    private bool _resizing;
    private DockSide _resizeSide;
    private double _resizeStartPos;
    private double _resizeStartSize;
    private double _resizeCurrentSize;

    public DockHost()
        : this(new DockLayout(Array.Empty<DockItemDefinition>()))
    {
    }

    public DockHost(DockLayout layout)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        InitializeComponent();

        _dropLabel = new TextBlock();
        _dropLabel.Classes.Add("dockDropLabel");
        _dropHint = new Border
        {
            Child = _dropLabel,
            IsVisible = false,
            IsHitTestVisible = false,
        };
        _dropHint.Classes.Add("dockDropHint");

        InitChrome();
        _layout.Changed += OnLayoutChanged;
        RebuildCore(notify: false);
    }

    public DockLayout Layout => _layout;

    /// <summary>中央固定文档区（不参与停靠的文档标签容器，如 EditorPane）。</summary>
    public Control? Center
    {
        get => _centerHost.Content as Control;
        set => _centerHost.Content = value;
    }

    /// <summary>
    /// 为模型中的工具窗口注册内容控件（同 id 重复注册会替换）。控件以专用 ContentControl
    /// 宿主长期持有，停靠/换侧时只移动宿主，内部列表、搜索框和展开状态保持不变。
    /// </summary>
    public void Register(string id, Control content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (_layout.TryGet(id) == null) return;

        _itemHosts[id] = new ContentControl
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        RebuildCore(notify: false);
    }

    /// <summary>按当前模型立即重绘（不触发额外事件）。</summary>
    public void RefreshLayout() => RebuildCore(notify: false);

    private void InitChrome()
    {
        Grid.SetRow(_centerHost, 2);
        Grid.SetColumn(_centerHost, 2);
        RootGrid.Children.Add(_centerHost);

        foreach (var side in Enum.GetValues<DockSide>())
        {
            var view = BuildSideView(side);
            _sides[(int)side] = view;
            ApplySidePlacement(view.Root, side);
            RootGrid.Children.Add(view.Root);

            var splitter = BuildSplitter(side);
            _splitters[(int)side] = splitter;
            ApplySplitterPlacement(splitter, side);
            RootGrid.Children.Add(splitter);
        }

        Grid.SetRow(_dropHint, 0);
        Grid.SetRowSpan(_dropHint, 5);
        Grid.SetColumn(_dropHint, 0);
        Grid.SetColumnSpan(_dropHint, 5);
        _dropHint.ZIndex = 100;
        RootGrid.Children.Add(_dropHint);
    }

    private SideView BuildSideView(DockSide side)
    {
        var view = new SideView { Side = side };
        view.Root = new Border();
        ThemeBrushes.Bind(view.Root, Border.BackgroundProperty, "PanelBrush");

        view.Header = new Border();
        view.Header.Classes.Add("dockHeader");
        var headerDock = new DockPanel();

        var menuButton = new Button { Content = "▾", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
        menuButton.Classes.Add("dockMenu");
        ToolTip.SetTip(menuButton, "停靠选项");
        menuButton.Click += (_, _) => OpenSideMenu(menuButton, side);
        DockPanel.SetDock(menuButton, Dock.Right);
        headerDock.Children.Add(menuButton);

        view.Tabs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        view.TabScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Content = view.Tabs,
        };
        view.TabScroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            var max = Math.Max(0, view.TabScroll.Extent.Width - view.TabScroll.Viewport.Width);
            if (max <= 0) return;
            var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            if (delta == 0) return;
            var x = Math.Clamp(view.TabScroll.Offset.X - delta * 48, 0, max);
            view.TabScroll.Offset = new Vector(x, 0);
            e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        headerDock.Children.Add(view.TabScroll);
        view.Header.Child = headerDock;
        DockPanel.SetDock(view.Header, Dock.Top);

        view.Content = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };

        var body = new DockPanel();
        body.Children.Add(view.Header);
        body.Children.Add(view.Content);
        view.Root.Child = body;
        return view;
    }

    private Border BuildSplitter(DockSide side)
    {
        var splitter = new Border();
        ThemeBrushes.Bind(splitter, Border.BackgroundProperty, "SeparatorBrush");
        splitter.Cursor = new Cursor(side is DockSide.Left or DockSide.Right
            ? StandardCursorType.SizeWestEast
            : StandardCursorType.SizeNorthSouth);

        splitter.PointerPressed += (_, e) => OnSplitterPressed(side, splitter, e);
        splitter.PointerMoved += (_, e) => OnSplitterMoved(side, e);
        splitter.PointerReleased += (_, e) => OnSplitterReleased(side, e);
        splitter.PointerCaptureLost += (_, _) => OnSplitterCaptureLost(side);
        return splitter;
    }

    private static void ApplySidePlacement(Border root, DockSide side)
    {
        switch (side)
        {
            case DockSide.Left:
                Grid.SetColumn(root, 0);
                Grid.SetRow(root, 0);
                Grid.SetRowSpan(root, 5);
                break;
            case DockSide.Right:
                Grid.SetColumn(root, 4);
                Grid.SetRow(root, 0);
                Grid.SetRowSpan(root, 5);
                break;
            case DockSide.Top:
                Grid.SetColumn(root, 2);
                Grid.SetRow(root, 0);
                break;
            case DockSide.Bottom:
                Grid.SetColumn(root, 2);
                Grid.SetRow(root, 4);
                break;
        }
    }

    private static void ApplySplitterPlacement(Border splitter, DockSide side)
    {
        switch (side)
        {
            case DockSide.Left:
                Grid.SetColumn(splitter, 1);
                Grid.SetRow(splitter, 0);
                Grid.SetRowSpan(splitter, 5);
                break;
            case DockSide.Right:
                Grid.SetColumn(splitter, 3);
                Grid.SetRow(splitter, 0);
                Grid.SetRowSpan(splitter, 5);
                break;
            case DockSide.Top:
                Grid.SetColumn(splitter, 2);
                Grid.SetRow(splitter, 1);
                break;
            case DockSide.Bottom:
                Grid.SetColumn(splitter, 2);
                Grid.SetRow(splitter, 3);
                break;
        }
    }

    private void OnLayoutChanged() => RebuildCore(notify: true);

    private void RebuildCore(bool notify)
    {
        // 先统一释放各侧内容宿主，再把同一批持久宿主挂到新的页签组（跨侧移动不会出现双父级）。
        foreach (var side in Enum.GetValues<DockSide>())
        {
            var view = _sides[(int)side];
            if (view == null) continue;
            view.Content.Content = null;
            view.Tabs.Children.Clear();
            view.Root.IsVisible = false;
        }

        var hasLeft = PopulateSide(DockSide.Left);
        var hasTop = PopulateSide(DockSide.Top);
        var hasRight = PopulateSide(DockSide.Right);
        var hasBottom = PopulateSide(DockSide.Bottom);

        RootGrid.ColumnDefinitions[0].Width = hasLeft ? new GridLength(_layout.LeftWidth) : new GridLength(0);
        RootGrid.ColumnDefinitions[1].Width = hasLeft ? new GridLength(SplitterThickness) : new GridLength(0);
        RootGrid.ColumnDefinitions[3].Width = hasRight ? new GridLength(SplitterThickness) : new GridLength(0);
        RootGrid.ColumnDefinitions[4].Width = hasRight ? new GridLength(_layout.RightWidth) : new GridLength(0);

        RootGrid.RowDefinitions[0].Height = hasTop ? new GridLength(_layout.TopHeight) : new GridLength(0);
        RootGrid.RowDefinitions[1].Height = hasTop ? new GridLength(SplitterThickness) : new GridLength(0);
        RootGrid.RowDefinitions[3].Height = hasBottom ? new GridLength(SplitterThickness) : new GridLength(0);
        RootGrid.RowDefinitions[4].Height = hasBottom ? new GridLength(_layout.BottomHeight) : new GridLength(0);

        _splitters[(int)DockSide.Left].IsVisible = hasLeft;
        _splitters[(int)DockSide.Top].IsVisible = hasTop;
        _splitters[(int)DockSide.Right].IsVisible = hasRight;
        _splitters[(int)DockSide.Bottom].IsVisible = hasBottom;

        if (!notify)
            _dropHint.IsVisible = false;
    }

    private bool PopulateSide(DockSide side)
    {
        var view = _sides[(int)side];
        var items = _layout.ItemsOn(side);
        if (items.Count == 0)
        {
            view.Root.IsVisible = false;
            return false;
        }

        view.Root.IsVisible = true;
        view.TabScroll.Offset = new Vector(0, 0);
        foreach (var item in items)
            view.Tabs.Children.Add(BuildTab(side, item));

        var active = _layout.ActiveItem(side);
        if (active != null && _itemHosts.TryGetValue(active.Id, out var host))
            view.Content.Content = host;
        return true;
    }

    private Border BuildTab(DockSide side, DockItemState item)
    {
        var tab = new Border();
        tab.Classes.Add("dockTab");
        if (item.IsActive)
            tab.Classes.Add("active");

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new TextBlock { Text = item.Title };
        text.Classes.Add("dockTabText");
        row.Children.Add(text);

        var close = new Button { Content = "✕" };
        close.Classes.Add("dockTabClose");
        ToolTip.SetTip(close, "关闭");
        close.Click += (_, e) =>
        {
            e.Handled = true;
            _layout.Hide(item.Id);
        };
        row.Children.Add(close);

        tab.Child = row;
        tab.ContextMenu = BuildDockMenu(item.Id, item.Side);
        tab.PointerPressed += (_, e) => OnTabPointerPressed(item.Id, tab, e);
        tab.PointerMoved += (_, e) => OnTabPointerMoved(item.Id, tab, e);
        tab.PointerReleased += (_, e) => OnTabPointerReleased(item.Id, tab, e);
        tab.PointerCaptureLost += (_, _) => OnTabCaptureLost(item.Id);
        return tab;
    }

    private void OpenSideMenu(Button anchor, DockSide side)
    {
        var active = _layout.ActiveItem(side);
        var menu = BuildDockMenu(active?.Id, side);
        menu.Open(anchor);
    }

    private ContextMenu BuildDockMenu(string? id, DockSide? currentSide = null)
    {
        var menu = new ContextMenu();
        if (id != null)
        {
            var moveTo = new MenuItem { Header = "停靠到" };
            foreach (var side in new[] { DockSide.Left, DockSide.Top, DockSide.Right, DockSide.Bottom })
            {
                var target = side;
                var entry = new MenuItem
                {
                    Header = SideTitle(side),
                    IsEnabled = currentSide != side,
                };
                entry.Click += (_, _) => _layout.Dock(id, target);
                moveTo.Items.Add(entry);
            }
            menu.Items.Add(moveTo);
            menu.Items.Add(new Separator());

            var close = new MenuItem { Header = "关闭" };
            close.Click += (_, _) => _layout.Hide(id);
            menu.Items.Add(close);
            menu.Items.Add(new Separator());
        }

        var reset = new MenuItem { Header = "重置窗口布局" };
        reset.Click += (_, _) => _layout.Reset();
        menu.Items.Add(reset);
        return menu;
    }

    private static string SideTitle(DockSide side) => side switch
    {
        DockSide.Left => "左侧",
        DockSide.Top => "顶部",
        DockSide.Right => "右侧",
        _ => "底部",
    };

    // ─── 页签拖动与停靠提示 ───

    private void OnTabPointerPressed(string id, Border tab, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && IsInsideButton(source, tab)) return;

        var point = e.GetCurrentPoint(tab);
        if (point.Properties.IsMiddleButtonPressed)
        {
            _layout.Hide(id);
            e.Handled = true;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;

        _dragCandidateId = id;
        _dragActive = false;
        _dragStartPoint = e.GetPosition(this);
        _dropSide = _layout.TryGet(id)?.Side ?? DockSide.Left;
        e.Pointer.Capture(tab);
        e.Handled = true;
    }

    private void OnTabPointerMoved(string id, Border tab, PointerEventArgs e)
    {
        if (_dragCandidateId != id) return;
        if (!e.GetCurrentPoint(tab).Properties.IsLeftButtonPressed) return;

        var position = e.GetPosition(this);
        if (!_dragActive)
        {
            var dx = position.X - _dragStartPoint.X;
            var dy = position.Y - _dragStartPoint.Y;
            if (dx * dx + dy * dy < TabDragThreshold * TabDragThreshold) return;
            _dragActive = true;
        }

        UpdateDropHint(position);
        e.Handled = true;
    }

    private void OnTabPointerReleased(string id, Border tab, PointerReleasedEventArgs e)
    {
        if (_dragCandidateId != id) return;

        var dragged = _dragActive;
        var target = _dropSide;
        _dragCandidateId = null;
        _dragActive = false;
        _dropHint.IsVisible = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        if (dragged)
        {
            var item = _layout.TryGet(id);
            if (item != null && item.Side == target)
                _layout.Activate(id);
            else
                _layout.Dock(id, target);
        }
        else
            _layout.Activate(id);
    }

    private void OnTabCaptureLost(string id)
    {
        if (_dragCandidateId != id) return;
        _dragCandidateId = null;
        _dragActive = false;
        _dropHint.IsVisible = false;
    }

    private void UpdateDropHint(Point position)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0) return;

        var dl = Math.Max(0, position.X);
        var dr = Math.Max(0, width - position.X);
        var dt = Math.Max(0, position.Y);
        var db = Math.Max(0, height - position.Y);
        var min = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));

        DockSide side;
        if (min == dl) side = DockSide.Left;
        else if (min == dr) side = DockSide.Right;
        else if (min == dt) side = DockSide.Top;
        else side = DockSide.Bottom;

        _dropSide = side;
        _dropLabel.Text = "停靠到" + SideTitle(side);
        switch (side)
        {
            case DockSide.Left:
                _dropHint.Width = Math.Min(DragHintWidth, width * 0.5);
                _dropHint.Height = height;
                _dropHint.HorizontalAlignment = HorizontalAlignment.Left;
                _dropHint.VerticalAlignment = VerticalAlignment.Top;
                break;
            case DockSide.Right:
                _dropHint.Width = Math.Min(DragHintWidth, width * 0.5);
                _dropHint.Height = height;
                _dropHint.HorizontalAlignment = HorizontalAlignment.Right;
                _dropHint.VerticalAlignment = VerticalAlignment.Top;
                break;
            case DockSide.Top:
                _dropHint.Width = width;
                _dropHint.Height = Math.Min(DragHintHeight, height * 0.5);
                _dropHint.HorizontalAlignment = HorizontalAlignment.Left;
                _dropHint.VerticalAlignment = VerticalAlignment.Top;
                break;
            default:
                _dropHint.Width = width;
                _dropHint.Height = Math.Min(DragHintHeight, height * 0.5);
                _dropHint.HorizontalAlignment = HorizontalAlignment.Left;
                _dropHint.VerticalAlignment = VerticalAlignment.Bottom;
                break;
        }
        _dropHint.IsVisible = true;
    }

    private static bool IsInsideButton(Visual? source, Visual stop)
    {
        for (var current = source; current != null && !ReferenceEquals(current, stop); current = current.GetVisualParent())
        {
            if (current is Button)
                return true;
        }
        return false;
    }

    // ─── 四侧分隔条拖动 ───

    private void OnSplitterPressed(DockSide side, Border splitter, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(splitter).Properties.IsLeftButtonPressed) return;

        _resizing = true;
        _resizeSide = side;
        _resizeStartSize = _layout.GetSideSize(side);
        _resizeCurrentSize = _resizeStartSize;
        var position = e.GetPosition(RootGrid);
        _resizeStartPos = side is DockSide.Left or DockSide.Right ? position.X : position.Y;
        e.Pointer.Capture(splitter);
        e.Handled = true;
    }

    private void OnSplitterMoved(DockSide side, PointerEventArgs e)
    {
        if (!_resizing || _resizeSide != side) return;

        var position = e.GetPosition(RootGrid);
        var delta = (side is DockSide.Left or DockSide.Right ? position.X : position.Y) - _resizeStartPos;
        var raw = side switch
        {
            DockSide.Left => _resizeStartSize + delta,
            DockSide.Right => _resizeStartSize - delta,
            DockSide.Top => _resizeStartSize + delta,
            _ => _resizeStartSize - delta,
        };

        var min = side is DockSide.Left or DockSide.Right ? DockLayout.MinHorizontal : DockLayout.MinVertical;
        var max = side is DockSide.Left or DockSide.Right ? DockLayout.MaxHorizontal : DockLayout.MaxVertical;
        var width = Bounds.Width;
        var height = Bounds.Height;
        var leftVisible = _layout.ItemsOn(DockSide.Left).Count > 0;
        var rightVisible = _layout.ItemsOn(DockSide.Right).Count > 0;
        var topVisible = _layout.ItemsOn(DockSide.Top).Count > 0;
        var bottomVisible = _layout.ItemsOn(DockSide.Bottom).Count > 0;
        var availableMax = side switch
        {
            DockSide.Left => width - MinCenterWidth - SplitterThickness -
                             (rightVisible ? _layout.RightWidth + SplitterThickness : 0),
            DockSide.Right => width - MinCenterWidth - SplitterThickness -
                              (leftVisible ? _layout.LeftWidth + SplitterThickness : 0),
            DockSide.Top => height - MinCenterHeight - SplitterThickness -
                            (bottomVisible ? _layout.BottomHeight + SplitterThickness : 0),
            _ => height - MinCenterHeight - SplitterThickness -
                 (topVisible ? _layout.TopHeight + SplitterThickness : 0),
        };
        if (availableMax > min && availableMax < max)
            max = availableMax;

        var size = Math.Clamp(raw, min, Math.Max(min, max));
        _resizeCurrentSize = size;
        switch (side)
        {
            case DockSide.Left:
                RootGrid.ColumnDefinitions[0].Width = new GridLength(size);
                break;
            case DockSide.Right:
                RootGrid.ColumnDefinitions[4].Width = new GridLength(size);
                break;
            case DockSide.Top:
                RootGrid.RowDefinitions[0].Height = new GridLength(size);
                break;
            default:
                RootGrid.RowDefinitions[4].Height = new GridLength(size);
                break;
        }
        e.Handled = true;
    }

    private void OnSplitterReleased(DockSide side, PointerReleasedEventArgs e)
    {
        if (!_resizing || _resizeSide != side) return;

        _resizing = false;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (!_layout.SetSideSize(side, _resizeCurrentSize))
            RebuildCore(notify: false);
    }

    private void OnSplitterCaptureLost(DockSide side)
    {
        if (!_resizing || _resizeSide != side) return;
        _resizing = false;
        RebuildCore(notify: false);
    }

    private sealed class SideView
    {
        public DockSide Side;
        public Border Root = null!;
        public Border Header = null!;
        public StackPanel Tabs = null!;
        public ScrollViewer TabScroll = null!;
        public ContentControl Content = null!;
    }
}
