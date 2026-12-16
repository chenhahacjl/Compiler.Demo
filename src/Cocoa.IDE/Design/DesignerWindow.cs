using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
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

/// <summary>
/// IDE 内窗体设计器（Avalonia/C#）：加载/保存 `.Design.co`，工具箱、层级、画布拖拽、
/// 属性编辑、对齐、网格吸附、撤销/重做。与 Co 侧 System.UI.Design 的代码格式互通。
/// 既作为标签页内容（本类），也可由 <see cref="DesignerWindow"/> 独立弹出。
/// </summary>
public sealed class DesignerView : UserControl
{
    private static readonly IBrush CanvasBg = new SolidColorBrush(Color.Parse("#1E1E1E"));
    private static readonly IBrush ItemFill = new SolidColorBrush(Color.Parse("#3A3A3A"));
    private static readonly IBrush ItemFillSelected = new SolidColorBrush(Color.Parse("#35507A"));
    private static readonly IBrush ItemStroke = new SolidColorBrush(Color.Parse("#606060"));
    private static readonly IBrush ItemStrokeSelected = new SolidColorBrush(Color.Parse("#4C9AFF"));

    private readonly DesignDocument _doc = new();
    private readonly DesignHistory _history = new();
    private readonly Canvas _canvas = new();
    private readonly ListBox _hierarchy = new();
    private readonly List<DesignItemPreview> _borders = new();
    private readonly HashSet<int> _selection = new();
    private readonly TextBox _nameBox = new();
    private readonly TextBox _leftBox = new();
    private readonly TextBox _topBox = new();
    private readonly TextBox _wBox = new();
    private readonly TextBox _hBox = new();
    private readonly TextBox _textBox = new();
    private readonly TextBox _columnsBox = new();
    private readonly TextBox _selBox = new();
    private readonly TextBox _minBox = new();
    private readonly TextBox _maxBox = new();
    private readonly TextBox _valueBox = new();
    private readonly TextBox _marginBox = new();
    private readonly TextBox _minWBox = new();
    private readonly TextBox _maxWBox = new();
    private readonly TextBox _minHBox = new();
    private readonly TextBox _maxHBox = new();
    private readonly TextBox _commandBox = new();
    private readonly TextBox _toolTipBox = new();
    private readonly TextBox _maxLengthBox = new();
    private readonly TextBox _dialogResultBox = new();
    private readonly TextBox _foregroundBox = new();
    private readonly TextBox _backgroundBox = new();
    private readonly TextBox _fontSizeBox = new();
    private readonly TextBox _tabIndexBox = new();
    private readonly ComboBox _dockBox = new() { FontSize = 12 };
    private readonly ComboBox _anchorBox = new() { FontSize = 12 };
    private readonly ComboBox _parentBox = new() { FontSize = 12 };
    private readonly List<(string Label, DesignItem? Parent)> _parentOptions = new();
    private bool _syncingLayoutEditors;
    private readonly Dictionary<int, (int X, int Y, int W, int H)> _displayBounds = new();

    private static readonly string[] DockLabels = { "None", "Top", "Bottom", "Left", "Right", "Fill" };

    private static readonly (string Label, int Value)[] AnchorPresets =
    {
        ("Top, Left", 5),
        ("Top, Right", 9),
        ("Bottom, Left", 6),
        ("Bottom, Right", 10),
        ("Top, Bottom", 3),
        ("Left, Right", 12),
        ("Top, Bottom, Left", 7),
        ("Top, Bottom, Right", 11),
        ("Top, Left, Right", 13),
        ("Bottom, Left, Right", 14),
        ("Top, Bottom, Left, Right", 15),
        ("Top", 1),
        ("Bottom", 2),
        ("Left", 4),
        ("Right", 8),
        ("None", 0),
    };
    private Control _foregroundEditor = null!;
    private Control _backgroundEditor = null!;
    private readonly Dictionary<TextBox, Border> _colorSwatches = new();
    private readonly CheckBox _focusBox = new() { Content = "Focusable", IsChecked = true };
    private readonly CheckBox _visibleBox = new() { Content = "Visible", IsChecked = true };
    private readonly CheckBox _lockedBox = new() { Content = "Locked" };
    private readonly CheckBox _enabledBox = new() { Content = "Enabled", IsChecked = true };
    private readonly CheckBox _checkedBox = new() { Content = "Checked" };
    private readonly CheckBox _isIntegerBox = new() { Content = "IsInteger" };
    private readonly ComboBox _flowDirectionBox = new();
    private readonly CheckBox _wrapContentsBox = new() { Content = "WrapContents", IsChecked = true };
    private readonly ComboBox _splitOrientationBox = new();
    private readonly TextBox _splitterDistanceBox = new();
    private readonly TextBox _splitterWidthBox = new();
    private readonly CheckBox _multilineBox = new() { Content = "Multiline" };
    private readonly CheckBox _readOnlyBox = new() { Content = "ReadOnly" };
    private readonly TextBox _passwordCharBox = new();
    private readonly CheckBox _listCheckBoxesBox = new() { Content = "CheckBoxes" };
    private readonly ComboBox _contextMenuBox = new() { FontSize = 12 };
    private bool _syncingAuxEditors;
    private string _filePath = "Form1.Design.co";
    private readonly TextBlock _status = new() { Text = "ready" };

    private int _primary = -1;
    private bool _snap = true;
    private int _grid = 5;
    private bool _dragActive;
    private bool _dragMoved;
    private Point _dragStart;
    private int _dragPrimaryOrigX;
    private int _dragPrimaryOrigY;
    private readonly Dictionary<int, (int X, int Y)> _dragOrig = new();
    private bool _syncing;
    // Refresh() 会重建属性网格；编辑器因重建失焦时会再次触发提交，必须防重入。
    private bool _applyingProperties;
    private bool _foreignFormat;

    private readonly TextBox _toolboxSearch = new();
    private readonly TextBox _propSearch = new();
    private readonly ListBox _toolbox = new();
    private readonly TextBlock _propHeader = new()
    {
        FontSize = 13,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(8, 6, 8, 6),
    };
    private readonly StackPanel _propRows = new();
    private readonly TextBlock _propDescription = new()
    {
        Text = "选择控件或窗体查看属性说明。",
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(8, 4, 8, 6),
        Foreground = new SolidColorBrush(Color.Parse("#B0B0B0")),
    };
    private readonly TextBox _formTitleBox = new();
    private readonly TextBox _formWBox = new();
    private readonly TextBox _formHBox = new();
    private readonly TextBox _formPaddingBox = new();
    private readonly TextBox _formBackgroundBox = new();
    private Control _formBackgroundEditor = null!;
    private DesignPropertySortMode _propertySortMode = DesignPropertySortMode.Category;
    private double _zoom = 1.0;
    private LayoutTransformControl? _formScale;
    private readonly List<DesignItem> _clipboard = new();
    private readonly Dictionary<DesignItem, DesignItem?> _clipboardSourceParents = new();
    private int _pasteOffset;

    private bool _marqueeActive;
    private Point _marqueeStart;
    private Border? _marqueeRect;
    private readonly List<int> _marqueeBase = new();
    private bool _marqueeAdditive;

    private ToggleButton? _snapButton;
    private ComboBox? _zoomBox;
    private Border? _propTabProperties;
    private Border? _propTabEvents;
    private readonly TextBlock _propTabPropertiesLabel = new();
    private readonly TextBlock _propTabEventsLabel = new();
    private TextBlock? _sortLabel;
    private bool _showEvents;
    private readonly Dictionary<string, TextBox> _eventBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _eventIndicators = new(StringComparer.OrdinalIgnoreCase);
    private DesignDocument? _dragBefore;
    private DesignDocument? _resizeBefore;
    private DesignDocument? _formResizeBefore;

    private ToggleButton? _tabOrderButton;
    private bool _tabOrderMode;
    private readonly Dictionary<int, Border> _tabBadges = new();
    private readonly HashSet<int> _tabOrderVisited = new();
    private int _tabOrderNext;
    private bool _tabOrderUndoPushed;
    private readonly TextBlock _formTitle = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(10, 0, 0, 0),
        FontSize = 12,
        Foreground = new SolidColorBrush(Color.Parse("#E6E6E6")),
    };

    private List<DesignToolboxEntry> _toolboxFiltered = new();
    private readonly List<DesignToolboxEntry> _toolboxItems = new();
    private readonly HashSet<string> _collapsedToolboxCategories = new(StringComparer.Ordinal);
    private UserControlPreviewResolver? _userControlResolver;

    /// <summary>重建工具箱：标准控件 + 项目内发现的 UserControl。</summary>
    private void ReloadToolboxItems()
    {
        _toolboxItems.Clear();
        _toolboxItems.AddRange(DesignToolbox.StandardEntries);
        _userControlResolver = new UserControlPreviewResolver(_filePath);
        var currentCode = CodeFilePath();
        foreach (var info in UserControlSupport.Discover(_filePath))
        {
            if (currentCode != null && string.Equals(info.CodePath, currentCode, StringComparison.OrdinalIgnoreCase))
                continue;
            _toolboxItems.Add(new DesignToolboxEntry(info.Name, "用户控件", DesignItemKind.UserControl,
                info.Name, "用户控件"));
        }
    }

    /// <summary>
    /// 供 IDE 在切换回设计器标签时刷新工具箱（项目可能新增了 UserControl），
    /// 并重绘 UserControl 合成预览（其 `.Design.co` 可能已在其他标签中修改并保存）。
    /// </summary>
    public void RefreshToolbox()
    {
        ReloadToolboxItems();
        ApplyToolboxFilter();
        if (_doc.Count > 0)
            Refresh();
    }

    private sealed record OutlineRow(int Indent, string Name, string TypeName, DesignItemKind? Kind, DesignItem? Item = null);

    private static readonly IBrush HandleFill = new SolidColorBrush(Color.Parse("#4C9AFF"));
    private static readonly IBrush GuideBrush = new SolidColorBrush(Color.Parse("#FFD166"));
    private static readonly IBrush SpacingGuideBrush = new SolidColorBrush(Color.Parse("#4EC9B0"));
    /// <summary>每个选中控件一套 8 个手柄（多选时每个都显示控制框）。</summary>
    private readonly Dictionary<int, Border[]> _handleSets = new();
    private readonly List<Control> _guideLines = new();
    private bool _resizeActive;
    private int _resizeIndex = -1;
    private int _resizeHandle;
    private (int Left, int Top, int Width, int Height) _resizeOrig;
    private Point _resizeStart;

    private Border? _formSurface;
    private Canvas? _formHandleLayer;
    private Border? _formSelectionRect;
    private readonly List<Border> _formHandles = new();
    private bool _formResizeActive;
    private int _formResizeHandle;
    private (int Width, int Height) _formResizeOrig;
    private Point _formResizeStart;

    private const int TitleBarHeight = 28;
    /// <summary>指针移动超过该像素距离才算拖动，避免点击选中时轻微抖动把控件挪动/吸附。</summary>
    private const double DragThreshold = 3.0;

    /// <summary>自绘 ListBoxItem 容器主题：背景直连 Background 属性，选中/悬停颜色完全由设计器控制，
    /// 不受系统强调色（Fluent 默认选中色）影响。</summary>
    private static readonly ControlTheme ListItemTheme = CreateListItemTheme();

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

    /// <summary>F7：请求打开对应窗体代码（`X.Design.co` → `X.co`）。</summary>
    public event Action<string>? CodeRequested;

    /// <summary>双击控件/事件：请求打开代码文件并定位到处理器函数。</summary>
    public event Action<string, string>? CodeNavigateRequested;

    /// <summary>Tab 顺序模式进入/退出（含点完自动退出），供 IDE 菜单同步勾选状态。</summary>
    public event Action? TabOrderModeChanged;

    /// <summary>宿主（IDE）有真实代码编辑器：代码模式切到代码标签，而不是内嵌文本框。</summary>
    public bool ExternalCodeEditor { get; set; }

    public DesignerView(string? designFilePath = null)
    {
        // 工具箱 / 文档大纲的悬停与选中样式（VS 风格高亮）。
        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.PaddingProperty, new Thickness(0)),
                new Setter(ListBoxItem.MinHeightProperty, 22.0),
                new Setter(ListBoxItem.HorizontalContentAlignmentProperty, Avalonia.Layout.HorizontalAlignment.Stretch),
                new Setter(ListBoxItem.BorderThicknessProperty, new Thickness(0)),
            },
        });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":pointerover"))
        {
            Setters =
            {
                new Setter(ListBoxItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#2E3440"))),
                new Setter(ListBoxItem.ForegroundProperty, new SolidColorBrush(Color.Parse("#FFFFFF"))),
            },
        });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":selected"))
        {
            Setters =
            {
                new Setter(ListBoxItem.BackgroundProperty, new SolidColorBrush(Color.Parse("#35507A"))),
                new Setter(ListBoxItem.ForegroundProperty, new SolidColorBrush(Color.Parse("#FFFFFF"))),
            },
        });

        var root = new DockPanel();

        _status.FontSize = 11;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Foreground = new SolidColorBrush(Color.Parse("#9C9C9C"));
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.MaxWidth = 120;

        // 左：工具箱（垂直铺满）。
        var left = new DockPanel { Margin = new Thickness(8, 0, 4, 8), Width = 210 };
        var toolboxHeader = new TextBlock
        {
            Text = "工具箱",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(2, 0, 0, 4),
        };
        DockPanel.SetDock(toolboxHeader, Dock.Top);
        left.Children.Add(toolboxHeader);
        _toolboxSearch.Watermark = "搜索工具箱";
        _toolboxSearch.TextChanged += (_, _) => ApplyToolboxFilter();
        DockPanel.SetDock(_toolboxSearch, Dock.Top);
        left.Children.Add(_toolboxSearch);
        _toolbox.DoubleTapped += (_, _) => AddSelectedTool();
        _toolbox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { AddSelectedTool(); e.Handled = true; }
        };
        left.Children.Add(_toolbox);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(left);

        // 右：属性（上）+ 文档大纲（下）——VS 同款右侧布局。
        var right = new Grid
        {
            Margin = new Thickness(4, 0, 8, 8),
            Width = 288,
            RowDefinitions = new RowDefinitions("1.25*,5,1*"),
        };

        var propPanel = new DockPanel();

        // 对象头 + 操作（A-Z 排序 / 刷新）合并成一行，省掉原来单独的一排按钮。
        var headerRow = new DockPanel
        {
            Background = new SolidColorBrush(Color.Parse("#2D2D30")),
        };

        var propTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _sortLabel = new TextBlock
        {
            Text = DesignPropertyCatalog.ModeLabel(_propertySortMode),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.Parse("#4C9AFF")),
        };
        var sortButton = MakeHeaderButton(_sortLabel, "排序切换：分类 / A-Z / 原序", () =>
        {
            _propertySortMode = DesignPropertyCatalog.NextMode(_propertySortMode);
            _sortLabel.Text = DesignPropertyCatalog.ModeLabel(_propertySortMode);
            RefreshPropertyGrid();
        });
        propTools.Children.Add(sortButton);
        propTools.Children.Add(MakeHeaderButton(
            new TextBlock
            {
                Text = "⟳",
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            },
            "刷新属性",
            UpdatePropertyFields));
        DockPanel.SetDock(propTools, Dock.Right);
        headerRow.Children.Add(propTools);
        headerRow.Children.Add(_propHeader);
        DockPanel.SetDock(headerRow, Dock.Top);
        propPanel.Children.Add(headerRow);

        // 属性 / 事件：VS 风格下划线页签（不再用整块橙色填充按钮）+ 事件绑定向导入口。
        _propTabProperties = MakePropTab("属性", _propTabPropertiesLabel, () => SetPropertyTab(false));
        _propTabEvents = MakePropTab("事件", _propTabEventsLabel, () => SetPropertyTab(true));
        var propTabStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
        };
        propTabStack.Children.Add(_propTabProperties);
        propTabStack.Children.Add(_propTabEvents);
        var wizardOverride = new Button
        {
            Content = "绑定向导…",
            FontSize = 10,
            Padding = new Thickness(6, 2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.Parse("#9CDCFE")),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(wizardOverride, "事件绑定向导：选择事件，新建处理器或绑定到已有函数");
        wizardOverride.Click += async (_, _) => await OpenEventBindingWizardAsync();
        var propTabs = new DockPanel
        {
            Margin = new Thickness(6, 4, 6, 0),
        };
        DockPanel.SetDock(wizardOverride, Dock.Right);
        propTabs.Children.Add(wizardOverride);
        propTabs.Children.Add(propTabStack);
        DockPanel.SetDock(propTabs, Dock.Top);
        propPanel.Children.Add(propTabs);

        // 属性/事件搜索框：按名称、说明或分类过滤当前网格。
        _propSearch.Watermark = "搜索属性 / 事件";
        _propSearch.FontSize = 11;
        _propSearch.Margin = new Thickness(6, 4, 6, 2);
        _propSearch.TextChanged += (_, _) => RefreshPropertyGrid();
        DockPanel.SetDock(_propSearch, Dock.Top);
        propPanel.Children.Add(_propSearch);

        var tabSeparator = new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.Parse("#3F3F46")),
            Margin = new Thickness(6, 0, 6, 4),
        };
        DockPanel.SetDock(tabSeparator, Dock.Top);
        propPanel.Children.Add(tabSeparator);
        UpdatePropertyTabVisuals(_showEvents);

        var propDesc = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#252526")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3F3F46")),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = _propDescription,
        };
        DockPanel.SetDock(propDesc, Dock.Bottom);
        propPanel.Children.Add(propDesc);

        propPanel.Children.Add(new ScrollViewer
        {
            Content = _propRows,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        });
        Grid.SetRow(propPanel, 0);
        right.Children.Add(propPanel);

        var rowsSplitter = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Rows,
            Background = new SolidColorBrush(Color.Parse("#3F3F46")),
            Height = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(rowsSplitter, 1);
        right.Children.Add(rowsSplitter);

        var outlinePanel = new DockPanel();
        var outlineHeader = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#2D2D30")),
            Child = new TextBlock
            {
                Text = "文档大纲",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(8, 4, 8, 4),
            },
        };
        DockPanel.SetDock(outlineHeader, Dock.Top);
        outlinePanel.Children.Add(outlineHeader);
        _hierarchy.SelectionChanged += (_, _) => OnHierarchySelectionChanged();
        outlinePanel.Children.Add(_hierarchy);
        Grid.SetRow(outlinePanel, 2);
        right.Children.Add(outlinePanel);

        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(right);

        // 窗体外观：标题栏 + 边框 + 客户区画布（VS 设计器里 Form 的样子）。
        var titleBar = new Grid { Height = 28, Background = new SolidColorBrush(Color.Parse("#3A3A3A")) };
        titleBar.Children.Add(_formTitle);
        var captionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
            Margin = new Thickness(0, 0, 10, 0),
        };
        foreach (var glyph in new[] { "—", "□", "✕" })
            captionButtons.Children.Add(new TextBlock
            {
                Text = glyph,
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.Parse("#B0B0B0")),
                VerticalAlignment = VerticalAlignment.Center,
            });
        titleBar.Children.Add(captionButtons);

        // 点窗体标题栏 = 选中窗体根节点；双击 = 生成/跳转 Load。
        titleBar.PointerPressed += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                AutoGenerateFormEvent("Load");
                return;
            }

            ClearSelection();
        };

        _formSurface = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#202020")),
            BorderBrush = new SolidColorBrush(Color.Parse("#7A7A7A")),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    titleBar,
                    _canvas,
                },
            },
        };

        _formHandleLayer = new Canvas { IsHitTestVisible = true };
        var formWrapper = new Grid
        {
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        formWrapper.Children.Add(_formSurface);
        formWrapper.Children.Add(_formHandleLayer);
        // 窗体选中框画在手柄层（不参与布局，避免改变边框粗细导致窗体内容位移）。
        _formSelectionRect = new Border
        {
            BorderBrush = ItemStrokeSelected,
            BorderThickness = new Thickness(2),
            IsHitTestVisible = false,
            IsVisible = false,
        };
        _formHandleLayer.Children.Add(_formSelectionRect);
        CreateFormHandles();

        _formScale = new LayoutTransformControl
        {
            Child = formWrapper,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };

        var canvasHost = new Border
        {
            Margin = new Thickness(4, 0, 4, 4),
            Background = CanvasBg,
            BorderBrush = new SolidColorBrush(Color.Parse("#333333")),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Children = { _formScale },
                },
            },
        };
        _canvas.Background = CanvasBg;
        _canvas.Width = _doc.Width;
        _canvas.Height = _doc.Height;
        _canvas.PointerPressed += OnCanvasPointerPressed;
        _canvas.PointerMoved += OnCanvasPointerMoved;
        _canvas.PointerReleased += OnCanvasPointerReleased;

        // 画布列：顶部设计器工具栏，中间画布，底部缩放/状态条（不横跨工具箱与属性栏）。
        var center = new DockPanel();

        var toolbarHost = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#252526")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3F3F46")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(4, 0, 4, 0),
            Child = BuildToolbar(),
        };
        DockPanel.SetDock(toolbarHost, Dock.Top);
        center.Children.Add(toolbarHost);

        var zoomBar = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#252526")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3F3F46")),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(2, 1, 2, 1),
            Margin = new Thickness(4, 0, 4, 0),
            Child = BuildZoomBar(),
        };
        DockPanel.SetDock(zoomBar, Dock.Bottom);
        center.Children.Add(zoomBar);

        center.Children.Add(canvasHost);
        root.Children.Add(center);

        Content = root;

        // 外观属性：颜色用 #RRGGBB/#AARRGGBB 文本 + 右侧色块；字号为空 = 主题默认。
        _foregroundBox.Watermark = "#RRGGBB 或 #AARRGGBB（留空 = 默认）";
        _backgroundBox.Watermark = "#RRGGBB 或 #AARRGGBB（留空 = 默认）";
        _fontSizeBox.Watermark = "如 15（留空 = 默认）";
        _tabIndexBox.Watermark = "0";
        _formBackgroundBox.Watermark = "#RRGGBB（留空 = 主题 WindowBg）";
        _foregroundEditor = BuildColorEditor(_foregroundBox);
        _backgroundEditor = BuildColorEditor(_backgroundBox);
        _formBackgroundEditor = BuildColorEditor(_formBackgroundBox);

        _dockBox.ItemsSource = DockLabels;
        _anchorBox.ItemsSource = AnchorPresets.Select(p => p.Label).ToArray();
        _dockBox.SelectionChanged += (_, _) => OnLayoutEditorChanged();
        _anchorBox.SelectionChanged += (_, _) => OnLayoutEditorChanged();
        _parentBox.SelectionChanged += (_, _) => OnParentEditorChanged();

        _flowDirectionBox.ItemsSource = new[] { "LeftToRight", "TopDown", "RightToLeft", "BottomUp" };
        _splitOrientationBox.ItemsSource = new[] { "Vertical（左右）", "Horizontal（上下）" };
        _flowDirectionBox.SelectionChanged += (_, _) => { if (!_syncingAuxEditors) ApplyProperties(); };
        _splitOrientationBox.SelectionChanged += (_, _) => { if (!_syncingAuxEditors) ApplyProperties(); };
        _contextMenuBox.SelectionChanged += (_, _) => { if (!_syncingAuxEditors) ApplyProperties(); };
        _passwordCharBox.Watermark = "如 *（留空 = 不掩码）";
        _splitterDistanceBox.Watermark = "100";
        _splitterWidthBox.Watermark = "4";

        // 属性编辑：回车 / 失焦即提交（VS 行为），不再需要 Apply 按钮。
        foreach (var box in new[] { _nameBox, _leftBox, _topBox, _wBox, _hBox, _textBox, _columnsBox, _selBox, _minBox, _maxBox, _valueBox, _marginBox, _minWBox, _maxWBox, _minHBox, _maxHBox, _commandBox, _toolTipBox, _maxLengthBox, _passwordCharBox, _splitterDistanceBox, _splitterWidthBox, _dialogResultBox, _foregroundBox, _backgroundBox, _fontSizeBox, _tabIndexBox })
        {
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                ApplyProperties();
                e.Handled = true;
            };
            box.LostFocus += (_, _) => ApplyProperties();
        }
        foreach (var box in new[] { _focusBox, _visibleBox, _lockedBox, _enabledBox, _checkedBox, _isIntegerBox, _wrapContentsBox, _multilineBox, _readOnlyBox, _listCheckBoxesBox })
            box.Click += (_, _) => ApplyProperties();

        foreach (var box in new[] { _formTitleBox, _formWBox, _formHBox, _formPaddingBox, _formBackgroundBox })
        {
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                ApplyFormProperties();
                e.Handled = true;
            };
            box.LostFocus += (_, _) => ApplyFormProperties();
        }

        _toolbox.ItemContainerTheme = ListItemTheme;
        _hierarchy.ItemContainerTheme = ListItemTheme;
        _toolbox.ItemTemplate = new FuncDataTemplate<DesignToolboxEntry>((entry, _) => BuildToolboxRow(entry));
        _hierarchy.ItemTemplate = new FuncDataTemplate<OutlineRow>((row, _) => BuildOutlineRow(row));
        _hierarchy.PointerPressed += OnHierarchyPointerPressed;

        if (!string.IsNullOrWhiteSpace(designFilePath))
            _filePath = designFilePath;
        ReloadToolboxItems();
        ApplyToolboxFilter();
        Refresh();
        // Ctrl+S 用隧道事件，避免焦点在属性文本框时被 TextBox 吞掉。
        AddHandler(KeyDownEvent, OnDesignerSaveKeyDown, RoutingStrategies.Tunnel);
        KeyDown += OnDesignerKeyDown;

        // 让设计器本身拿焦点，F7 等快捷键无需先点一下画布。
        Focusable = true;
        AttachedToVisualTree += (_, _) => Focus();

        // 从解决方案树打开时：载入指定 `.Design.co`（不存在的路径仅预填，便于新建另存）。
        if (!string.IsNullOrWhiteSpace(designFilePath))
        {
            if (File.Exists(designFilePath))
                Load();
            else
                _status.Text = "新文件：" + designFilePath;
        }
    }

    /// <summary>Ctrl+S（隧道）：先提交未回车的属性输入，再写回 `.Design.co`。</summary>
    private void OnDesignerSaveKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.S || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        CommitPendingProperties();
        Save();
        e.Handled = true;
    }

    private void CommitPendingProperties()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox focused) return;
        // Tab 顺序模式下属性面板可能仍停留在旧值，不能用它覆盖刚设置的顺序。
        if (_tabOrderMode) return;
        if (_showEvents)
        {
            foreach (var pair in _eventBoxes)
            {
                if (!ReferenceEquals(pair.Value, focused)) continue;
                if (_primary >= 0 && _primary < _doc.Count) CommitEvent(pair.Key);
                else CommitFormEvent(pair.Key);
                return;
            }
            return;
        }
        if (_primary >= 0 && _primary < _doc.Count) ApplyProperties();
        else ApplyFormProperties();
    }

    /// <summary>F7：从设计器跳到对应窗体代码（`X.Design.co` → `X.co`）。</summary>
    private void OnDesignerKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        // Tab 顺序模式：Esc 退出；撤销/重做先退出模式；禁止误删控件。
        if (_tabOrderMode)
        {
            if (e.Key == Key.Escape)
            {
                ExitTabOrderMode();
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.Z)
            {
                Undo();
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.Y)
            {
                Redo();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                e.Handled = true;
            }
            return;
        }

        // 设计器常用快捷键：Delete / Ctrl+Z / Ctrl+Y / 方向键微调（Shift ×10）。
        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            DeleteSelected();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Z)
        {
            Undo();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Y)
        {
            Redo();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.C)
        {
            CopySelection();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.V)
        {
            PasteSelection();
            e.Handled = true;
            return;
        }

        if (_primary >= 0 && _primary < _doc.Count &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
            var dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
            var dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
            var moving = new HashSet<int>();
            var selectedIndices = _selection.Count > 0 ? _selection : new HashSet<int> { _primary };
            foreach (var index in selectedIndices)
            {
                if (index < 0 || index >= _doc.Count) continue;
                if (DesignLayoutTools.SubtreeContainsLocked(_doc, _doc[index])) continue;
                // 选中容器时子控件随容器一起微调。
                var end = _doc.SubtreeEnd(index);
                for (var j = index; j < end; j++) moving.Add(j);
            }
            if (moving.Count == 0)
            {
                _status.Text = "控件已锁定，无法移动";
                e.Handled = true;
                return;
            }
            _history.Record(_doc);
            foreach (var index in moving)
            {
                _doc[index].Left += dx;
                _doc[index].Top += dy;
            }
            e.Handled = true;
            Refresh();
            return;
        }

        if (e.Key != Key.F7 || e.KeyModifiers != KeyModifiers.None)
            return;

        OpenCodeBehind();
        e.Handled = true;
    }

    /// <summary>F7：打开执行代码（`X.co`）。`.Design.co` 本身的文本可直接在解决方案树里双击打开。</summary>
    private void OpenCodeBehind()
    {
        var path = CodeFilePath();
        if (path != null) CodeRequested?.Invoke(path);
    }

    private string? CodeFilePath()
    {
        var path = _filePath.Trim();
        if (string.IsNullOrEmpty(path))
            return null;

        return path.EndsWith(".Design.co", StringComparison.OrdinalIgnoreCase)
            ? path[..^".Design.co".Length] + ".co"
            : path;
    }

    private static TextBlock Category(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeight.SemiBold,
        Foreground = new SolidColorBrush(Color.Parse("#4C9AFF")),
        Margin = new Thickness(0, 8, 0, 2),
    };

    private void ApplyToolboxFilter()
    {
        var query = _toolboxSearch.Text?.Trim() ?? "";
        _toolboxFiltered = DesignToolbox.BuildRows(_toolboxItems, query, _collapsedToolboxCategories);
        _toolbox.ItemsSource = _toolboxFiltered;
        _toolbox.SelectedIndex = DesignToolbox.FirstSelectableIndex(_toolboxFiltered);
    }

    /// <summary>点击工具箱分组标题折叠/展开该分类。</summary>
    private void ToggleToolboxCategory(string category)
    {
        DesignToolbox.ToggleCategory(_collapsedToolboxCategories, category);
        ApplyToolboxFilter();
    }

    /// <summary>工具箱行：分组标题或 图标 + 英文类型名 + 中文名。</summary>
    private Control BuildToolboxRow(DesignToolboxEntry entry)
    {
        if (entry.IsHeader)
        {
            var collapsed = _collapsedToolboxCategories.Contains(entry.Category);
            var head = new Border
            {
                Height = 24,
                Background = new SolidColorBrush(Color.Parse("#252526")),
                Padding = new Thickness(4, 0, 6, 0),
                Child = new TextBlock
                {
                    Text = (collapsed ? "▸ " : "▾ ") + entry.English + " (" + entry.Chinese + ")",
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#9CDCFE")),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            head.PointerPressed += (_, e) =>
            {
                ToggleToolboxCategory(entry.Category);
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
        icon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var english = new TextBlock
        {
            Text = entry.English,
            FontSize = 12,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(english, 1);
        grid.Children.Add(english);

        var chinese = new TextBlock
        {
            Text = entry.Chinese,
            FontSize = 12,
            Margin = new Thickness(8, 0, 0, 0),
            Foreground = new SolidColorBrush(Color.Parse("#9C9C9C")),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(chinese, 2);
        grid.Children.Add(chinese);

        return grid;
    }

    /// <summary>文档大纲行：层级缩进引导线 + 图标 + 名称 + 类型。</summary>
    private static Control BuildOutlineRow(OutlineRow row)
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
            var guide = new SolidColorBrush(Color.Parse("#3F3F46"));
            var indentArea = new Panel { ClipToBounds = true };
            indentArea.Children.Add(new Border
            {
                Width = 1,
                Background = guide,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                Margin = new Thickness(indent - 14, 0, 0, 0),
            });
            indentArea.Children.Add(new Border
            {
                Width = 7,
                Height = 1,
                Background = guide,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Margin = new Thickness(indent - 14, 0, 0, 0),
            });
            Grid.SetColumn(indentArea, 0);
            grid.Children.Add(indentArea);
        }

        var icon = row.Kind is { } kind ? DesignIcons.Create(kind) : DesignIcons.Window();
        icon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        var isLocked = row.Item?.IsLocked == true;
        var name = new TextBlock
        {
            Text = isLocked ? row.Name + "  🔒" : row.Name,
            FontSize = 12,
            Foreground = isLocked ? new SolidColorBrush(Color.Parse("#FFD166")) : null,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        if (isLocked)
            ToolTip.SetTip(name, "控件已锁定（右键解锁）");
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);

        var type = new TextBlock
        {
            Text = row.TypeName,
            FontSize = 11,
            Margin = new Thickness(8, 0, 8, 0),
            Foreground = new SolidColorBrush(Color.Parse("#8A8A8A")),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(type, 3);
        grid.Children.Add(type);

        return grid;
    }

    private void AddSelectedTool()
    {
        var index = _toolbox.SelectedIndex;
        if (index >= 0 && index < _toolboxFiltered.Count)
        {
            var entry = _toolboxFiltered[index];
            if (entry.IsHeader) return;
            Add(entry.Kind, entry.CustomType);
        }
    }

    /// <summary>属性头右侧的小工具按钮（A-Z / 刷新）。</summary>
    private static Button MakeHeaderButton(Control content, string tip, Action action)
    {
        var button = new Button
        {
            Content = content,
            Width = 24,
            Height = 22,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>属性/事件下划线页签。</summary>
    private static Border MakePropTab(string label, TextBlock text, Action onClick)
    {
        text.Text = label;
        text.FontSize = 12;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Foreground = new SolidColorBrush(Color.Parse("#9C9C9C"));

        var tab = new Border
        {
            Padding = new Thickness(8, 4, 8, 3),
            BorderThickness = new Thickness(0, 0, 0, 2),
            BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent,
            Child = text,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
        };
        tab.PointerPressed += (_, e) =>
        {
            onClick();
            e.Handled = true;
        };
        return tab;
    }

    private static Control MakeSeparator() => new Border
    {
        Width = 1,
        Height = 16,
        Margin = new Thickness(2, 0, 2, 0),
        Background = new SolidColorBrush(Color.Parse("#3F3F46")),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>设计器工具栏：挂在画布列顶部（不横跨工具箱/属性栏）。</summary>
    private Control BuildToolbar()
    {
        var row = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        row.Children.Add(MakeToolButton(DesignToolIcons.AlignLeft(), "左对齐", () => Align(0)));
        row.Children.Add(MakeToolButton(DesignToolIcons.AlignTop(), "上对齐", () => Align(1)));
        row.Children.Add(MakeToolButton(DesignToolIcons.AlignRight(), "右对齐", () => Align(2)));
        row.Children.Add(MakeToolButton(DesignToolIcons.AlignBottom(), "下对齐", () => Align(3)));
        row.Children.Add(MakeToolButton(DesignToolIcons.AlignCenterH(), "水平居中", () => Align(4)));
        row.Children.Add(MakeToolButton(DesignToolIcons.AlignCenterV(), "垂直居中", () => Align(5)));
        row.Children.Add(MakeSeparator());
        row.Children.Add(MakeToolButton(DesignToolIcons.SameWidth(), "同宽", MakeSameWidth));
        row.Children.Add(MakeToolButton(DesignToolIcons.SameHeight(), "同高", MakeSameHeight));
        row.Children.Add(MakeToolButton(DesignToolIcons.SameSize(), "同尺寸", MakeSameSize));
        row.Children.Add(MakeSeparator());
        row.Children.Add(MakeToolButton(DesignToolIcons.SpaceHorizontal(), "水平间距", () => SpaceEvenly(true)));
        row.Children.Add(MakeToolButton(DesignToolIcons.SpaceVertical(), "垂直间距", () => SpaceEvenly(false)));
        row.Children.Add(MakeSeparator());
        _snapButton = MakeToolToggle(DesignToolIcons.Snap(), "吸附 / 智能参考线（对齐与等间距）", _snap, ToggleSnap);
        row.Children.Add(_snapButton);
        row.Children.Add(MakeSeparator());
        _tabOrderButton = MakeToolToggle(DesignToolIcons.TabOrder(), "Tab 顺序", false, ToggleTabOrder);
        row.Children.Add(_tabOrderButton);
        return row;
    }

    /// <summary>画布底部：左侧状态，右侧缩放下拉。</summary>
    private Control BuildZoomBar()
    {
        var zoomBox = new ComboBox
        {
            ItemsSource = new[] { "50%", "75%", "100%", "125%", "150%" },
            SelectedIndex = _zoom switch
            {
                0.5 => 0,
                0.75 => 1,
                1.0 => 2,
                1.25 => 3,
                _ => 4,
            },
            Width = 82,
            Height = 22,
            MinHeight = 22,
            FontSize = 12,
            Padding = new Thickness(7, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(zoomBox, "设计画布缩放");
        zoomBox.SelectionChanged += (_, _) => SetZoom(zoomBox.SelectedIndex);
        _zoomBox = zoomBox;

        _status.Margin = new Thickness(2, 0, 8, 0);
        _status.MaxWidth = double.PositiveInfinity;

        var bar = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(zoomBox, Dock.Right);
        bar.Children.Add(zoomBox);
        bar.Children.Add(_status);
        return bar;
    }

    /// <summary>设计器工具栏图标按钮（透明底、悬停高亮，与 IDE 主工具栏一致）。</summary>
    private static Button MakeToolButton(Control icon, string tip, Action action)
    {
        var button = new Button
        {
            Content = icon,
            Width = 24,
            Height = 24,
            Margin = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>文字/字形按钮（撤销、重做、保存等没有矢量图标时使用）。</summary>
    private static Button MakeGlyphButton(string glyph, string tip, Action action, double fontSize = 15)
    {
        var text = new TextBlock
        {
            Text = glyph,
            FontSize = fontSize,
            Foreground = new SolidColorBrush(Color.Parse("#E6E6E6")),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return MakeToolButton(text, tip, action);
    }

    private static ToggleButton MakeToolToggle(Control icon, string tip, bool isChecked, Action action)
    {
        var button = new ToggleButton
        {
            Content = icon,
            IsChecked = isChecked,
            Width = 24,
            Height = 24,
            Margin = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, tip);
        // 用 Checked/Unchecked（而非 Click）：Click 先于 IsChecked 翻转触发，读到的会是旧状态。
        button.Checked += (_, _) => action();
        button.Unchecked += (_, _) => action();
        return button;
    }

    private Control Field(string label, TextBox box)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 11 });
        panel.Children.Add(box);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            ApplyProperties();
            e.Handled = true;
        };
        return panel;
    }

    private void Add(DesignItemKind kind, string? customType = null)
    {
        _history.Record(_doc);
        var hasTabOrder = _doc.HasExplicitTabOrder;
        // 当前选中容器时新控件直接加入容器（VS 设计器行为）；否则放在窗体画布上。
        var parent = _primary >= 0 && _primary < _doc.Count && _doc[_primary].IsContainer
            ? _doc[_primary]
            : null;
        var item = _doc.AddItem(kind, parent, customType);
        if (parent is { Kind: DesignItemKind.TabControl })
            item.TabPageIndex = TabPageIndexFor(parent, parent.SelectedIndex);
        if (hasTabOrder && item.IsFocusControl && item.Focusable)
        {
            item.TabIndex = _doc.NextTabIndex();
            item.TabIndexSet = true;
        }
        _primary = _doc.IndexOf(item);
        _selection.Clear();
        _selection.Add(_primary);
        Refresh();
    }

    private void DeleteSelected()
    {
        if (_selection.Count == 0) return;

        // 选中容器时连同其子树一起删除；同时选中父子时只删顶层根项。锁定控件（或包含锁定子项的容器）跳过。
        var selectedItems = _selection
            .Where(i => i >= 0 && i < _doc.Count && !_doc[i].IsLocked)
            .Select(i => _doc[i])
            .ToList();
        var lockedSelected = DesignLayoutTools.HasLockedSelection(_doc, _selection);
        var selectedSet = new HashSet<DesignItem>(selectedItems);
        var roots = selectedItems
            .Where(it =>
            {
                var p = it.Parent;
                while (p != null)
                {
                    if (selectedSet.Contains(p)) return false;
                    p = p.Parent;
                }
                return true;
            })
            .Where(it => !DesignLayoutTools.SubtreeContainsLocked(_doc, it))
            .Select(it => _doc.IndexOf(it))
            .Where(i => i >= 0)
            .OrderByDescending(i => i)
            .ToList();
        if (roots.Count == 0)
        {
            if (lockedSelected || _selection.Count > 0)
                _status.Text = "控件已锁定（或包含已锁定子控件），无法删除";
            return;
        }

        _history.Record(_doc);
        foreach (var index in roots)
            _doc.RemoveSubtreeAt(index);
        // 删除右键菜单组件后清理其他控件上的悬空绑定。
        var menuNames = new HashSet<string>(
            _doc.Items.Where(it => it.Kind == DesignItemKind.ContextMenuStrip)
                .Select(it => it.Name),
            StringComparer.OrdinalIgnoreCase);
        foreach (var item in _doc.Items)
        {
            if (!string.IsNullOrEmpty(item.ContextMenuName) && !menuNames.Contains(item.ContextMenuName))
                item.ContextMenuName = "";
        }
        ClearSelection();
        Refresh();
    }

    /// <summary>撤销设计器操作（工具栏/菜单/Ctrl+Z 共用）。</summary>
    public void Undo()
    {
        if (_tabOrderMode) ExitTabOrderMode();
        var prev = _history.Undo(_doc);
        if (prev == null) { _status.Text = "nothing to undo"; return; }
        Replace(prev);
        _status.Text = "undo";
    }

    /// <summary>重做设计器操作（工具栏/菜单/Ctrl+Y 共用）。</summary>
    public void Redo()
    {
        if (_tabOrderMode) ExitTabOrderMode();
        var next = _history.Redo(_doc);
        if (next == null) { _status.Text = "nothing to redo"; return; }
        Replace(next);
        _status.Text = "redo";
    }

    private void Replace(DesignDocument doc)
    {
        _doc.Namespace = doc.Namespace;
        _doc.ClassName = doc.ClassName;
        _doc.Title = doc.Title;
        _doc.IsUserControl = doc.IsUserControl;
        _doc.Width = doc.Width;
        _doc.Height = doc.Height;
        _doc.Background = doc.Background;
        _doc.Padding = doc.Padding;
        _doc.Events.Clear();
        foreach (var pair in doc.Events)
            _doc.Events[pair.Key] = pair.Value;
        _doc.CopyItemsFrom(doc);
        ClearSelection();
        Refresh();
    }

    private void ToggleSnap()
    {
        _snap = _snapButton?.IsChecked ?? !_snap;
        if (_snapButton != null)
            ToolTip.SetTip(_snapButton, _snap ? "吸附 / 智能参考线：开" : "吸附 / 智能参考线：关");
        _status.Text = _snap ? "snap on" : "snap off";
    }

    // ─── Tab 顺序（VS WinForms 设计器的 View > Tab Order） ───

    /// <summary>当前 Tab 键焦点顺序：按 TabIndex 稳定排序，相同值保持视觉树顺序。</summary>
    private List<int> TabOrderSequence() =>
        Enumerable.Range(0, _doc.Count)
            .Where(i => _doc[i].IsFocusControl && _doc[i].Focusable && IsItemVisibleInSelectedPage(_doc[i]))
            .OrderBy(i => _doc[i].TabIndex)
            .ThenBy(i => i)
            .ToList();

    /// <summary>当前是否处于 Tab 顺序点击模式。</summary>
    public bool IsTabOrderMode => _tabOrderMode;

    /// <summary>菜单/快捷键切换 Tab 顺序模式。</summary>
    public void ToggleTabOrderMode()
    {
        if (_tabOrderMode) ExitTabOrderMode();
        else EnterTabOrderMode();
    }

    private void ToggleTabOrder()
    {
        var wanted = _tabOrderButton?.IsChecked == true;
        if (wanted == _tabOrderMode) return;
        if (wanted) EnterTabOrderMode();
        else ExitTabOrderMode();
    }

    private void EnterTabOrderMode()
    {
        var order = TabOrderSequence();
        if (order.Count == 0)
        {
            _status.Text = "没有可设置 Tab 顺序的控件（Focusable = false 的控件不参与）";
            if (_tabOrderButton != null)
                _tabOrderButton.IsChecked = false;
            return;
        }

        _tabOrderMode = true;
        _tabOrderVisited.Clear();
        _tabOrderNext = 0;
        _tabOrderUndoPushed = false;
        if (_tabOrderButton != null && _tabOrderButton.IsChecked != true)
            _tabOrderButton.IsChecked = true;
        UpdateHandles();
        RebuildTabBadges();
        _status.Text = $"Tab 顺序：按 Tab 键顺序依次点击控件（0/{order.Count}，Esc 退出）";
        TabOrderModeChanged?.Invoke();
    }

    private void ExitTabOrderMode()
    {
        if (!_tabOrderMode)
        {
            ClearTabBadges();
            return;
        }

        _tabOrderMode = false;
        ClearTabBadges();
        if (_tabOrderButton != null && _tabOrderButton.IsChecked == true)
            _tabOrderButton.IsChecked = false;
        UpdateHandles();
        UpdatePropertyFields();
        _status.Text = "Tab 顺序已更新（Ctrl+S 保存）";
        TabOrderModeChanged?.Invoke();
    }

    /// <summary>
    /// 点击控件时把它排到下一个 Tab 位置；其余控件保持相对顺序。
    /// 与 VS 一样，点击顺序即 Tab 顺序，全部点完自动退出。
    /// </summary>
    private void AssignTabOrder(int index)
    {
        if (!_tabOrderMode || index < 0 || index >= _doc.Count) return;
        if (!_doc[index].IsFocusControl || !_doc[index].Focusable)
        {
            _status.Text = "TextBlock / 容器 / Focusable = false 的控件不参与 Tab 顺序";
            return;
        }
        if (_tabOrderVisited.Contains(index))
        {
            _status.Text = "该控件已设置；请点击下一个控件（Esc 退出）";
            return;
        }

        if (!_tabOrderUndoPushed)
        {
            _history.Record(_doc);
            _tabOrderUndoPushed = true;
        }

        var order = TabOrderSequence();
        order.Remove(index);
        order.Insert(Math.Min(_tabOrderNext, order.Count), index);
        for (var i = 0; i < order.Count; i++)
        {
            var item = _doc[order[i]];
            item.TabIndex = i;
            item.TabIndexSet = true;
        }

        _tabOrderVisited.Add(index);
        _tabOrderNext++;
        RebuildTabBadges();

        if (_tabOrderVisited.Count >= order.Count)
        {
            ExitTabOrderMode();
            _status.Text = "Tab 顺序设置完成（Ctrl+S 保存）";
            return;
        }

        _status.Text = $"Tab 顺序：已设置 {_tabOrderVisited.Count}/{order.Count}（Esc 退出）";
    }

    /// <summary>
    /// 计算画布上每个控件的显示矩形：DockStyle 按运行时 Canvas 规则重新排布，
    /// 停靠容器里的子控件随父容器的显示位置平移；Anchor 在设计期不改变位置。
    /// </summary>
    private void ComputeDisplayBounds()
    {
        _displayBounds.Clear();
        var bounds = DesignLayout.ComputeDisplayBounds(_doc);
        for (var i = 0; i < bounds.Count; i++)
            _displayBounds[i] = bounds[i];
    }

    private (int X, int Y, int W, int H) DisplayRect(int index)
    {
        if (index >= 0 && index < _doc.Count && _displayBounds.TryGetValue(index, out var rect))
            return rect;
        if (index < 0 || index >= _doc.Count) return (0, 0, 0, 0);
        var item = _doc[index];
        return (item.Left, item.Top, item.Width, item.Height);
    }

    /// <summary>在画布上为每个可聚焦控件画一个编号徽标（不拦截鼠标）。</summary>
    private void RebuildTabBadges()
    {
        ClearTabBadges();
        var order = TabOrderSequence();
        for (var pos = 0; pos < order.Count; pos++)
        {
            var index = order[pos];
            var item = _doc[index];
            var badge = new Border
            {
                Width = 20,
                Height = 16,
                Background = new SolidColorBrush(Color.Parse(pos == _tabOrderNext ? "#FFD166" : "#4C9AFF")),
                BorderBrush = new SolidColorBrush(Color.Parse("#1E1E1E")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = pos.ToString(CultureInfo.InvariantCulture),
                    FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var badgeRect = DisplayRect(index);
            Canvas.SetLeft(badge, badgeRect.X + 1);
            Canvas.SetTop(badge, badgeRect.Y + 1);
            _canvas.Children.Add(badge);
            _tabBadges[index] = badge;
        }
    }

    private void ClearTabBadges()
    {
        foreach (var badge in _tabBadges.Values)
            _canvas.Children.Remove(badge);
        _tabBadges.Clear();
    }

    private void MakeSameWidth()
    {
        if (DesignLayoutTools.EditableSelection(_doc, _selection).Count < 2)
        {
            _status.Text = DesignLayoutTools.HasLockedSelection(_doc, _selection)
                ? "select 2+ unlocked controls"
                : "select 2+ controls";
            return;
        }
        _history.Record(_doc);
        DesignLayoutTools.MakeSameWidth(_doc, _selection, _primary);
        _status.Text = "same width";
        Refresh();
    }

    private void MakeSameHeight()
    {
        if (DesignLayoutTools.EditableSelection(_doc, _selection).Count < 2)
        {
            _status.Text = DesignLayoutTools.HasLockedSelection(_doc, _selection)
                ? "select 2+ unlocked controls"
                : "select 2+ controls";
            return;
        }
        _history.Record(_doc);
        DesignLayoutTools.MakeSameHeight(_doc, _selection, _primary);
        _status.Text = "same height";
        Refresh();
    }

    private void MakeSameSize()
    {
        if (DesignLayoutTools.EditableSelection(_doc, _selection).Count < 2)
        {
            _status.Text = DesignLayoutTools.HasLockedSelection(_doc, _selection)
                ? "select 2+ unlocked controls"
                : "select 2+ controls";
            return;
        }
        _history.Record(_doc);
        DesignLayoutTools.MakeSameSize(_doc, _selection, _primary);
        _status.Text = "same size";
        Refresh();
    }

    /// <summary>水平/垂直等距（VS 布局工具栏的 Space Evenly），跳过已锁定控件。</summary>
    private void SpaceEvenly(bool horizontal)
    {
        if (DesignLayoutTools.EditableSelection(_doc, _selection).Count < 3)
        {
            _status.Text = DesignLayoutTools.HasLockedSelection(_doc, _selection)
                ? "select 3+ unlocked controls"
                : "select 3+ controls";
            return;
        }

        _history.Record(_doc);
        DesignLayoutTools.SpaceEvenly(_doc, _selection, horizontal);
        _status.Text = horizontal ? "space horizontally" : "space vertically";
        Refresh();
    }

    /// <summary>锁定/解锁当前选中的控件（锁定后不可拖动/缩放/删除/对齐/分布）。</summary>
    private void SetSelectionLocked(bool locked)
    {
        if (_selection.Count == 0) return;
        var before = _doc.Clone();
        var changed = 0;
        foreach (var index in _selection)
        {
            if (index < 0 || index >= _doc.Count) continue;
            if (_doc[index].IsLocked == locked) continue;
            _doc[index].IsLocked = locked;
            changed++;
        }
        if (changed == 0) return;
        CommitHistoryIfChanged(before);
        _status.Text = locked ? $"已锁定 {changed} 个控件" : $"已解锁 {changed} 个控件";
        Refresh();
    }

    private void SetZoom(int index)
    {
        _zoom = index switch
        {
            0 => 0.5,
            1 => 0.75,
            2 => 1.0,
            3 => 1.25,
            _ => 1.5,
        };
        if (_formScale != null)
            _formScale.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        _status.Text = $"zoom {_zoom * 100:0}%";
    }

    private void CopySelection()
    {
        _clipboard.Clear();
        _clipboardSourceParents.Clear();
        _pasteOffset = 0;
        var selectedItems = _selection
            .Where(i => i >= 0 && i < _doc.Count)
            .Select(i => _doc[i])
            .ToList();
        var selectedSet = new HashSet<DesignItem>(selectedItems);
        var roots = selectedItems
            .Where(it =>
            {
                var p = it.Parent;
                while (p != null)
                {
                    if (selectedSet.Contains(p)) return false;
                    p = p.Parent;
                }
                return true;
            })
            .OrderBy(it => _doc.IndexOf(it))
            .ToList();
        foreach (var root in roots)
        {
            var clone = CloneIntoClipboard(root, null, _clipboard);
            _clipboardSourceParents[clone] = root.Parent;
        }
        _status.Text = $"copied {_clipboard.Count}";
    }

    private DesignItem CloneIntoClipboard(DesignItem source, DesignItem? parentClone, List<DesignItem> target)
    {
        var copy = source.Clone();
        copy.Parent = parentClone;
        target.Add(copy);
        foreach (var child in _doc.ChildrenOf(source))
            CloneIntoClipboard(child, copy, target);
        return copy;
    }

    private void CutSelection()
    {
        if (_selection.Count == 0) return;
        if (DesignLayoutTools.EditableSelection(_doc, _selection).Count == 0)
        {
            _status.Text = "控件已锁定，无法剪切";
            return;
        }
        CopySelection();
        DeleteSelected();
        _status.Text = $"cut {_clipboard.Count}";
    }

    /// <summary>右键菜单：置顶/置底、选择/更改父容器、剪切/复制/粘贴/删除。</summary>
    private void ShowItemContextMenu(Control target)
    {
        var menu = new ContextMenu();

        var front = new MenuItem { Header = "置于顶层" };
        front.Click += (_, _) => MoveSelectionOrder(true);
        menu.Items.Add(front);

        var back = new MenuItem { Header = "置于底层" };
        back.Click += (_, _) => MoveSelectionOrder(false);
        menu.Items.Add(back);

        menu.Items.Add(new Separator());

        var selectParent = new MenuItem
        {
            Header = "选择父容器",
            IsEnabled = _primary >= 0 && _primary < _doc.Count && _doc[_primary].Parent != null,
        };
        selectParent.Click += (_, _) => SelectParentOfSelection();
        menu.Items.Add(selectParent);

        var roots = SelectedRootItems();
        var parentMenu = new MenuItem { Header = "父容器" };
        var toForm = new MenuItem
        {
            Header = "移出到窗体",
            IsEnabled = roots.Any(it => it.Parent != null),
        };
        toForm.Click += (_, _) => ReparentSelectionTo(null);
        parentMenu.Items.Add(toForm);
        foreach (var container in EligibleParentContainers(roots))
        {
            var containerTarget = container;
            var item = new MenuItem { Header = "移入 " + containerTarget.Name };
            item.Click += (_, _) => ReparentSelectionTo(containerTarget);
            parentMenu.Items.Add(item);
        }
        menu.Items.Add(parentMenu);

        menu.Items.Add(new Separator());

        var cut = new MenuItem { Header = "剪切" };
        cut.Click += (_, _) => CutSelection();
        menu.Items.Add(cut);

        var copy = new MenuItem { Header = "复制" };
        copy.Click += (_, _) => CopySelection();
        menu.Items.Add(copy);

        var paste = new MenuItem { Header = "粘贴", IsEnabled = _clipboard.Count > 0 };
        paste.Click += (_, _) => PasteSelection();
        menu.Items.Add(paste);

        var delete = new MenuItem { Header = "删除" };
        delete.Click += (_, _) => DeleteSelected();
        menu.Items.Add(delete);

        menu.Items.Add(new Separator());

        var primaryItem = _primary >= 0 && _primary < _doc.Count ? _doc[_primary] : null;
        var toggleLock = new MenuItem
        {
            Header = primaryItem?.IsLocked == true ? "解锁控件" : "锁定控件",
            IsEnabled = primaryItem != null,
        };
        toggleLock.Click += (_, _) => SetSelectionLocked(primaryItem?.IsLocked != true);
        menu.Items.Add(toggleLock);

        var wizard = new MenuItem { Header = "事件绑定向导…" };
        wizard.Click += async (_, _) => await OpenEventBindingWizardAsync();
        menu.Items.Add(wizard);

        menu.Items.Add(new Separator());

        var properties = new MenuItem { Header = "属性" };
        properties.Click += (_, _) => SetPropertyTab(false);
        menu.Items.Add(properties);

        menu.Open(target);
    }

    /// <summary>把选中控件在同级兄弟中移到最前/最后（保持多选之间的相对顺序；子树随父移动）。</summary>
    private void MoveSelectionOrder(bool toFront)
    {
        if (_selection.Count == 0) return;

        var selectedItems = _selection
            .Where(i => i >= 0 && i < _doc.Count)
            .Select(i => _doc[i])
            .ToList();
        if (selectedItems.Count == 0) return;
        var selected = new HashSet<DesignItem>(selectedItems);
        var primaryItem = _primary >= 0 && _primary < _doc.Count ? _doc[_primary] : null;

        _history.Record(_doc);
        _doc.ReorderSiblings(selectedItems, toFront);

        _selection.Clear();
        foreach (var item in selectedItems)
        {
            var index = _doc.IndexOf(item);
            if (index >= 0) _selection.Add(index);
        }

        _primary = primaryItem != null ? _doc.IndexOf(primaryItem) : -1;
        if (_primary < 0 && _selection.Count > 0)
            _primary = _selection.Max();

        Refresh();
        _status.Text = toFront ? "置于顶层" : "置于底层";
    }

    private int IndexOf(DesignItem item)
    {
        for (var i = 0; i < _doc.Count; i++)
            if (ReferenceEquals(_doc[i], item))
                return i;
        return -1;
    }

    private void PasteSelection()
    {
        if (_clipboard.Count == 0) return;

        // 粘贴目标：选中容器 → 容器内；选中普通控件 → 其父容器（同级）；否则窗体画布。
        DesignItem? targetParent = null;
        if (_primary >= 0 && _primary < _doc.Count)
        {
            var selected = _doc[_primary];
            if (selected.IsContainer)
                targetParent = selected;
            else if (selected.Parent != null && _doc.IndexOf(selected.Parent) >= 0)
                targetParent = selected.Parent;
        }
        _history.Record(_doc);
        _pasteOffset += 10;
        var hasTabOrder = _doc.HasExplicitTabOrder || _clipboard.Any(c => c.IsFocusControl && c.TabIndexSet);
        var nextTab = _doc.HasExplicitTabOrder ? _doc.NextTabIndex() : 0;

        // 每个剪贴板根项（Parent == null）连同其后代一起平移；嵌套项保持相对偏移。
        var rootDelta = new Dictionary<DesignItem, (int X, int Y)>();
        var rootIndex = 0;
        foreach (var root in _clipboard.Where(c => c.Parent == null))
        {
            int newLeft;
            int newTop;
            var originalParent = _clipboardSourceParents.TryGetValue(root, out var p) ? p : null;
            if (targetParent != null && !ReferenceEquals(originalParent, targetParent))
            {
                var origin = targetParent.ContentOrigin;
                newLeft = origin.X + 10 + rootIndex * 8;
                newTop = origin.Y + 10 + rootIndex * 8;
            }
            else
            {
                newLeft = root.Left + _pasteOffset;
                newTop = root.Top + _pasteOffset;
            }
            rootDelta[root] = (newLeft - root.Left, newTop - root.Top);
            rootIndex++;
        }

        DesignItem ClipboardRoot(DesignItem item)
        {
            var r = item;
            while (r.Parent != null) r = r.Parent;
            return r;
        }

        var map = new Dictionary<DesignItem, DesignItem>();
        var pastedRoots = new List<DesignItem>();
        foreach (var source in _clipboard)
        {
            var copy = source.Clone();
            copy.Name = MakeUniqueName(copy.Name);
            if (source.Parent != null && map.TryGetValue(source.Parent, out var parentClone))
            {
                copy.Parent = parentClone;
            }
            else
            {
                copy.Parent = targetParent;
                copy.TabPageIndex = targetParent is { Kind: DesignItemKind.TabControl }
                    ? TabPageIndexFor(targetParent, targetParent.SelectedIndex)
                    : 0;
            }

            var delta = rootDelta.TryGetValue(ClipboardRoot(source), out var d) ? d : (X: 0, Y: 0);
            copy.Left += delta.X;
            copy.Top += delta.Y;
            if (hasTabOrder && copy.IsFocusControl && copy.Focusable)
            {
                copy.TabIndex = nextTab;
                copy.TabIndexSet = true;
                nextTab++;
            }

            map[source] = copy;
            if (source.Parent == null)
                pastedRoots.Add(copy);
            _doc.AddTree(copy);
        }

        _selection.Clear();
        foreach (var root in pastedRoots)
        {
            var index = _doc.IndexOf(root);
            if (index >= 0) _selection.Add(index);
        }
        _primary = pastedRoots.Count > 0 ? _doc.IndexOf(pastedRoots[^1]) : -1;
        Refresh();
        _status.Text = $"pasted {_clipboard.Count}";
    }

    private string MakeUniqueName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            name = "item";

        var candidate = name;
        var suffix = 2;
        while (_doc.Items.Any(it => string.Equals(it.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = name + suffix;
            suffix++;
        }
        return candidate;
    }

    private void Align(int mode)
    {
        if (DesignLayoutTools.EditableSelection(_doc, _selection).Count < 2)
        {
            _status.Text = DesignLayoutTools.HasLockedSelection(_doc, _selection)
                ? "select 2+ unlocked for align"
                : "select 2+ for align";
            return;
        }
        _history.Record(_doc);
        DesignLayoutTools.Align(_doc, _selection, mode);
        _status.Text = "aligned";
        Refresh();
    }

    private void OnLayoutEditorChanged()
    {
        if (_syncingLayoutEditors || _applyingProperties) return;
        if (_primary < 0 || _primary >= _doc.Count) return;
        ApplyProperties();
    }

    /// <summary>TabControl 的页签下标钳制到有效范围。</summary>
    private static int TabPageIndexFor(DesignItem tabControl, int pageIndex) =>
        DesignLayout.TabPageIndexFor(tabControl, pageIndex);

    /// <summary>控件是否位于其祖先 TabControl 的当前选中页（未选中的页在设计画布中隐藏）。</summary>
    private bool IsItemVisibleInSelectedPage(DesignItem item) =>
        DesignLayout.IsItemVisibleInSelectedPage(item);

    /// <summary>选中被隐藏页中的控件时，把祖先 TabControl 切到对应页签。</summary>
    private static bool EnsureAncestorTabsShowSelection(DesignItem item)
    {
        var changed = false;
        var child = item;
        var parent = item.Parent;
        while (parent != null)
        {
            if (parent.Kind == DesignItemKind.TabControl)
            {
                var page = TabPageIndexFor(parent, child.TabPageIndex);
                if (parent.SelectedIndex != page)
                {
                    parent.SelectedIndex = page;
                    changed = true;
                }
            }
            child = parent;
            parent = parent.Parent;
        }
        return changed;
    }

    /// <summary>判断 parent 能否作为 item 的新父容器（必须是文档内的 Panel/GroupBox/TabControl，且不能形成环）。</summary>
    private bool IsValidParent(DesignItem item, DesignItem? parent)
    {
        if (parent == null) return true;
        if (!parent.IsContainer || _doc.IndexOf(parent) < 0) return false;
        if (ReferenceEquals(parent, item)) return false;
        if (DesignDocument.IsDescendantOf(parent, item)) return false;
        return true;
    }

    /// <summary>刷新属性面板的 Parent 下拉列表（窗体 + 所有合法容器）。</summary>
    private void UpdateParentEditor()
    {
        _parentOptions.Clear();
        if (_primary < 0 || _primary >= _doc.Count)
        {
            _syncingLayoutEditors = true;
            try
            {
                _parentBox.ItemsSource = Array.Empty<string>();
                _parentBox.SelectedIndex = -1;
            }
            finally
            {
                _syncingLayoutEditors = false;
            }
            return;
        }

        var item = _doc[_primary];
        _parentOptions.Add(("(窗体)", null));
        foreach (var container in _doc.Items)
        {
            if (container.IsContainer && IsValidParent(item, container))
                _parentOptions.Add((container.Name, container));
        }

        var selected = 0;
        for (var i = 0; i < _parentOptions.Count; i++)
        {
            if (ReferenceEquals(_parentOptions[i].Parent, item.Parent))
            {
                selected = i;
                break;
            }
        }

        _syncingLayoutEditors = true;
        try
        {
            _parentBox.ItemsSource = _parentOptions.Select(o => o.Label).ToArray();
            _parentBox.SelectedIndex = selected;
        }
        finally
        {
            _syncingLayoutEditors = false;
        }
    }

    private void OnParentEditorChanged()
    {
        if (_syncingLayoutEditors || _applyingProperties) return;
        if (_primary < 0 || _primary >= _doc.Count) return;
        var choice = _parentBox.SelectedIndex;
        if (choice < 0 || choice >= _parentOptions.Count) return;

        var item = _doc[_primary];
        var target = _parentOptions[choice].Parent;
        if (ReferenceEquals(item.Parent, target)) return;
        if (!IsValidParent(item, target))
        {
            _status.Text = "不能移动到自身或子控件";
            UpdateParentEditor();
            return;
        }

        _history.Record(_doc);
        item.TabPageIndex = target is { Kind: DesignItemKind.TabControl }
            ? TabPageIndexFor(target, target.SelectedIndex)
            : 0;
        _doc.Reparent(item, target);
        _primary = _doc.IndexOf(item);
        _selection.Clear();
        if (_primary >= 0) _selection.Add(_primary);
        _status.Text = target == null ? "父容器：窗体" : "父容器：" + target.Name;
        Refresh();
    }

    /// <summary>当前选中的顶层项（同时选中父子时只保留最上层，按文档顺序）。</summary>
    private List<DesignItem> SelectedRootItems()
    {
        var selectedItems = _selection
            .Where(i => i >= 0 && i < _doc.Count)
            .Select(i => _doc[i])
            .ToList();
        var selectedSet = new HashSet<DesignItem>(selectedItems);
        var roots = new List<DesignItem>();
        foreach (var item in selectedItems)
        {
            var ancestor = item.Parent;
            var hasSelectedAncestor = false;
            while (ancestor != null)
            {
                if (selectedSet.Contains(ancestor))
                {
                    hasSelectedAncestor = true;
                    break;
                }
                ancestor = ancestor.Parent;
            }
            if (!hasSelectedAncestor)
                roots.Add(item);
        }
        return roots.OrderBy(it => _doc.IndexOf(it)).ToList();
    }

    /// <summary>可作为选中项新父容器的合法容器（排除选中项及其子树）。</summary>
    private List<DesignItem> EligibleParentContainers(List<DesignItem> movingRoots)
    {
        var result = new List<DesignItem>();
        foreach (var container in _doc.Items)
        {
            if (!container.IsContainer) continue;
            var invalid = false;
            foreach (var root in movingRoots)
            {
                if (ReferenceEquals(container, root) || DesignDocument.IsDescendantOf(container, root))
                {
                    invalid = true;
                    break;
                }
            }
            if (!invalid)
                result.Add(container);
        }
        return result;
    }

    /// <summary>把选中的顶层项及其子树移到指定父容器；保持绝对坐标（屏幕位置不变）。</summary>
    private void ReparentSelectionTo(DesignItem? newParent)
    {
        var roots = SelectedRootItems();
        if (roots.Count == 0) return;
        var primaryItem = _primary >= 0 && _primary < _doc.Count ? _doc[_primary] : null;
        var valid = roots
            .Where(it => !it.IsLocked && !DesignLayoutTools.SubtreeContainsLocked(_doc, it))
            .Where(it => IsValidParent(it, newParent) && !ReferenceEquals(it.Parent, newParent))
            .ToList();
        if (valid.Count == 0)
        {
            _status.Text = roots.Any(it => it.IsLocked || DesignLayoutTools.SubtreeContainsLocked(_doc, it))
                ? "控件已锁定，无法移动父容器"
                : newParent == null ? "已经在窗体根层级" : "已经在 " + newParent.Name + " 中";
            return;
        }

        _history.Record(_doc);
        foreach (var root in valid)
        {
            root.TabPageIndex = newParent is { Kind: DesignItemKind.TabControl }
                ? TabPageIndexFor(newParent, newParent.SelectedIndex)
                : 0;
            _doc.Reparent(root, newParent);
        }

        _selection.Clear();
        foreach (var root in roots)
        {
            var index = _doc.IndexOf(root);
            if (index >= 0) _selection.Add(index);
        }
        _primary = primaryItem != null ? _doc.IndexOf(primaryItem) : -1;
        if (_primary < 0 && _selection.Count > 0)
            _primary = _selection.Max();
        _status.Text = newParent == null ? "移出到窗体" : "移入 " + newParent.Name;
        Refresh();
    }

    /// <summary>选中当前主选控件的父容器。</summary>
    private void SelectParentOfSelection()
    {
        if (_primary < 0 || _primary >= _doc.Count) return;
        var parent = _doc[_primary].Parent;
        if (parent == null)
        {
            _status.Text = "控件位于窗体根层级（无父容器）";
            return;
        }
        var index = _doc.IndexOf(parent);
        if (index < 0) return;
        _selection.Clear();
        _selection.Add(index);
        _primary = index;
        ApplySelectionVisuals();
        UpdatePropertyFields();
        _status.Text = "已选择父容器 " + parent.Name;
    }

    private void OnHierarchyPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_hierarchy).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed)
            return;
        var visual = e.Source as Visual;
        while (visual != null && visual is not ListBoxItem)
            visual = visual.GetVisualParent();
        if (visual is not ListBoxItem { DataContext: OutlineRow row } || row.Item == null)
            return;
        var index = _doc.IndexOf(row.Item);
        if (index < 0) return;
        _selection.Clear();
        _selection.Add(index);
        _primary = index;
        ApplySelectionVisuals();
        UpdatePropertyFields();
        ShowItemContextMenu(_hierarchy);
        e.Handled = true;
    }

    private static int AnchorPresetIndex(int anchor)
    {
        for (var i = 0; i < AnchorPresets.Length; i++)
            if (AnchorPresets[i].Value == anchor) return i;
        return 0;
    }

    /// <summary>判断设计文档自快照以来是否发生变化（按生成代码比较，覆盖所有持久化属性）。</summary>
    private bool HasDocumentChanged(DesignDocument before) =>
        !string.Equals(DesignCodec.Write(before), DesignCodec.Write(_doc), StringComparison.Ordinal);

    /// <summary>有变化时才把修改前快照压入撤销栈，避免空操作污染撤销/重做。</summary>
    private bool CommitHistoryIfChanged(DesignDocument before)
    {
        if (!HasDocumentChanged(before)) return false;
        _history.RecordSnapshot(before);
        return true;
    }

    private static Button MakeMiniButton(string content, string tip, Action action, bool enabled = true)
    {
        var button = new Button
        {
            Content = content,
            Height = 22,
            MinHeight = 22,
            Padding = new Thickness(6, 0, 6, 0),
            FontSize = 11,
            IsEnabled = enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>TabControl 属性页里的页签管理编辑器：切换当前页 / 添加 / 删除 / 上移 / 下移 / 重命名。</summary>
    private Control BuildTabPageManager(DesignItem tab)
    {
        var pages = DesignTabPages.GetPages(tab);
        var selected = Math.Clamp(tab.SelectedIndex, 0, pages.Count - 1);

        var list = new ListBox
        {
            ItemsSource = pages,
            SelectedIndex = selected,
            Height = Math.Min(104, Math.Max(48, pages.Count * 22 + 4)),
            FontSize = 12,
        };

        var renameBox = new TextBox
        {
            Text = pages[selected],
            FontSize = 12,
            Watermark = "页签标题（回车或点重命名）",
        };

        void SwitchPage(int index)
        {
            if (index < 0 || index >= pages.Count || index == tab.SelectedIndex) return;
            var before = _doc.Clone();
            tab.SelectedIndex = index;
            CommitHistoryIfChanged(before);
            _status.Text = "当前页签：" + pages[index];
            Refresh();
        }

        list.SelectionChanged += (_, _) => SwitchPage(list.SelectedIndex);

        var add = MakeMiniButton("＋", "添加页签（追加到末尾并选中）", () =>
        {
            var before = _doc.Clone();
            var index = DesignTabPages.AddPage(_doc, tab);
            CommitHistoryIfChanged(before);
            _status.Text = index >= 0 ? "已添加页签：" + DesignTabPages.GetPages(tab)[index] : "无法添加页签";
            Refresh();
        });

        var remove = MakeMiniButton("－", "删除当前页签（至少保留 1 页；该页控件移到相邻页）", () =>
        {
            var before = _doc.Clone();
            if (!DesignTabPages.RemovePage(_doc, tab, Math.Clamp(tab.SelectedIndex, 0, pages.Count - 1)))
            {
                _status.Text = "至少保留 1 个页签";
                return;
            }
            CommitHistoryIfChanged(before);
            _status.Text = "已删除页签";
            Refresh();
        }, pages.Count > 1);

        var up = MakeMiniButton("↑", "当前页签上移", () =>
        {
            var before = _doc.Clone();
            if (!DesignTabPages.MovePage(_doc, tab, tab.SelectedIndex, tab.SelectedIndex - 1)) return;
            CommitHistoryIfChanged(before);
            _status.Text = "页签已上移";
            Refresh();
        }, selected > 0);

        var down = MakeMiniButton("↓", "当前页签下移", () =>
        {
            var before = _doc.Clone();
            if (!DesignTabPages.MovePage(_doc, tab, tab.SelectedIndex, tab.SelectedIndex + 1)) return;
            CommitHistoryIfChanged(before);
            _status.Text = "页签已下移";
            Refresh();
        }, selected < pages.Count - 1);

        void RenameCurrent()
        {
            var before = _doc.Clone();
            var index = Math.Clamp(tab.SelectedIndex, 0, DesignTabPages.GetPages(tab).Count - 1);
            if (!DesignTabPages.RenamePage(tab, index, renameBox.Text))
            {
                _status.Text = "页签名称未变化";
                return;
            }
            CommitHistoryIfChanged(before);
            _status.Text = "页签已重命名";
            Refresh();
        }

        var rename = MakeMiniButton("重命名", "把输入框文字应用到当前页签", RenameCurrent);
        renameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            RenameCurrent();
            e.Handled = true;
        };

        var buttonBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Children = { add, remove, up, down },
        };
        var renameRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(rename, Dock.Right);
        renameRow.Children.Add(rename);
        renameRow.Children.Add(renameBox);

        return new StackPanel
        {
            Spacing = 3,
            Children = { list, buttonBar, renameRow },
        };
    }

    private void ApplyProperties()
    {
        if (_primary < 0 || _primary >= _doc.Count) { _status.Text = "no selection"; return; }
        if (_applyingProperties) return;

        // 外观值先校验，避免其他字段已写入后才发现颜色/字号无效。
        if (!DesignCodec.TryParseColor(_foregroundBox.Text, out var foreground))
        {
            _status.Text = "Foreground 格式无效：用 #RRGGBB / #AARRGGBB，或留空";
            return;
        }
        if (!DesignCodec.TryParseColor(_backgroundBox.Text, out var background))
        {
            _status.Text = "Background 格式无效：用 #RRGGBB / #AARRGGBB，或留空";
            return;
        }
        if (!TryParseFontSize(_fontSizeBox.Text, out var fontSize))
        {
            _status.Text = "FontSize 需为非负数字（像素），或留空";
            return;
        }

        var selectedItem = _doc[_primary];
        var before = _doc.Clone();
        var splitterDistance = selectedItem.SplitterDistance;
        var splitterWidth = selectedItem.SplitterWidth;
        if (selectedItem.Kind == DesignItemKind.SplitContainer)
        {
            if (!TryParseNumber(_splitterDistanceBox.Text, selectedItem.SplitterDistance, out splitterDistance) ||
                splitterDistance < 0 ||
                !TryParseNumber(_splitterWidthBox.Text, selectedItem.SplitterWidth, out splitterWidth) ||
                splitterWidth < 1)
            {
                _status.Text = "SplitterDistance 需为非负数字，SplitterWidth 需为不小于 1 的数字";
                return;
            }
        }

        if (!TryParseMargin(_marginBox.Text, out var marginL, out var marginT, out var marginR, out var marginB))
        {
            _status.Text = "Margin 格式无效：用 L,T,R,B（也支持单值或 水平,垂直），非负数字";
            return;
        }
        if (!TryParseSize(_minWBox.Text, out var minW) ||
            !TryParseSize(_maxWBox.Text, out var maxW) ||
            !TryParseSize(_minHBox.Text, out var minH) ||
            !TryParseSize(_maxHBox.Text, out var maxH))
        {
            _status.Text = "Min/MaxWidth/Height 需为非负数字（留空或 0 = 不限制）";
            return;
        }
        if (maxW > 0 && minW > maxW)
        {
            _status.Text = "MinWidth 不能大于 MaxWidth";
            return;
        }
        if (maxH > 0 && minH > maxH)
        {
            _status.Text = "MinHeight 不能大于 MaxHeight";
            return;
        }

        double pendingMin = 0;
        double pendingMax = 0;
        double pendingValue = 0;
        if (selectedItem.Kind is DesignItemKind.NumericUpDown or DesignItemKind.Slider
            or DesignItemKind.ProgressBar)
        {
            if (!TryParseNumber(_valueBox.Text, selectedItem.Value, out pendingValue))
            {
                _status.Text = "Value 需为数字";
                return;
            }

            if (selectedItem.Kind == DesignItemKind.NumericUpDown)
            {
                if (!TryParseNumber(_minBox.Text, selectedItem.Minimum, out pendingMin) ||
                    !TryParseNumber(_maxBox.Text, selectedItem.Maximum, out pendingMax))
                {
                    _status.Text = "Minimum/Maximum 需为整数";
                    return;
                }

                pendingMin = Math.Round(pendingMin);
                pendingMax = Math.Round(pendingMax);
                if (pendingMin > pendingMax)
                {
                    _status.Text = "Minimum 不能大于 Maximum";
                    return;
                }

                pendingValue = Math.Clamp(Math.Round(pendingValue), pendingMin, pendingMax);
            }
            else if (selectedItem.Kind == DesignItemKind.Slider)
            {
                if (!TryParseNumber(_minBox.Text, selectedItem.Minimum, out pendingMin) ||
                    !TryParseNumber(_maxBox.Text, selectedItem.Maximum, out pendingMax))
                {
                    _status.Text = "Minimum/Maximum 需为数字";
                    return;
                }

                if (pendingMin > pendingMax)
                {
                    _status.Text = "Minimum 不能大于 Maximum";
                    return;
                }

                pendingValue = Math.Clamp(pendingValue, pendingMin, pendingMax);
                if (_isIntegerBox.IsChecked == true)
                    pendingValue = Math.Round(pendingValue);
            }
            else
            {
                pendingValue = Math.Clamp(pendingValue, 0.0, 1.0);
            }
        }

        _applyingProperties = true;
        try
        {
            var item = _doc[_primary];
            if (!string.IsNullOrWhiteSpace(_nameBox.Text)) item.Name = _nameBox.Text!.Trim();
            var origin = item.Parent != null ? item.Parent.ContentOrigin : (X: 0, Y: 0);
            item.Left = origin.X + ParseInt(_leftBox.Text, item.Left - origin.X);
            item.Top = origin.Y + ParseInt(_topBox.Text, item.Top - origin.Y);
            item.Width = Math.Max(16, ParseInt(_wBox.Text, item.Width));
            item.Height = Math.Max(12, ParseInt(_hBox.Text, item.Height));
            item.MarginLeft = marginL;
            item.MarginTop = marginT;
            item.MarginRight = marginR;
            item.MarginBottom = marginB;
            item.MinWidth = minW;
            item.MaxWidth = maxW;
            item.MinHeight = minH;
            item.MaxHeight = maxH;
            if (_dockBox.SelectedIndex >= 0 && _dockBox.SelectedIndex <= 5)
                item.Dock = (DesignDockStyle)_dockBox.SelectedIndex;
            if (_anchorBox.SelectedIndex >= 0 && _anchorBox.SelectedIndex < AnchorPresets.Length)
                item.Anchor = AnchorPresets[_anchorBox.SelectedIndex].Value;
            item.Text = _textBox.Text ?? "";
            if (item.Kind is DesignItemKind.ListView or DesignItemKind.DataGridView)
                item.Columns = _columnsBox.Text ?? "";
            if (item.Kind == DesignItemKind.TabControl)
            {
                var pages = DesignCodec.ParseTabPages(item.Text);
                item.Text = string.Join(";", pages);
                item.SelectedIndex = Math.Clamp(ParseInt(_selBox.Text, item.SelectedIndex), 0, pages.Count - 1);
                foreach (var child in _doc.ChildrenOf(item))
                    child.TabPageIndex = Math.Clamp(child.TabPageIndex, 0, pages.Count - 1);
            }
            else
            {
                item.SelectedIndex = ParseInt(_selBox.Text, item.SelectedIndex);
            }
            if (item.Kind == DesignItemKind.NumericUpDown)
            {
                item.Minimum = pendingMin;
                item.Maximum = pendingMax;
                item.Value = pendingValue;
                item.IsInteger = false;
            }
            else if (item.Kind == DesignItemKind.Slider)
            {
                item.Minimum = pendingMin;
                item.Maximum = pendingMax;
                item.Value = pendingValue;
                item.IsInteger = _isIntegerBox.IsChecked == true;
            }
            else if (item.Kind == DesignItemKind.ProgressBar)
            {
                item.Value = pendingValue;
            }
            item.Command = _commandBox.Text?.Trim() ?? "";
            if (item.IsFocusControl)
            {
                item.Focusable = _focusBox.IsChecked == true;
                // 已存在显式 Tab 顺序时，首次开启 Focusable 的控件接着编号（如 UserControl 实例）。
                if (item.Focusable && _doc.HasExplicitTabOrder && !item.TabIndexSet)
                {
                    item.TabIndex = _doc.NextTabIndex();
                    item.TabIndexSet = true;
                    _tabIndexBox.Text = item.TabIndex.ToString(CultureInfo.InvariantCulture);
                }
                var tabIndex = Math.Max(0, ParseInt(_tabIndexBox.Text, item.TabIndex));
                if (tabIndex != item.TabIndex || item.TabIndexSet)
                    item.TabIndexSet = true;
                item.TabIndex = tabIndex;
            }
            else if (item.IsContainer)
            {
                item.Focusable = false;
            }
            item.Visible = _visibleBox.IsChecked == true;
            item.IsLocked = _lockedBox.IsChecked == true;
            item.Enabled = _enabledBox.IsChecked == true;
            item.Checked = _checkedBox.IsChecked == true;
            item.ToolTip = _toolTipBox.Text?.Trim() ?? "";
            if (item.Kind == DesignItemKind.TextBox)
            {
                item.MaxLength = Math.Max(0, ParseInt(_maxLengthBox.Text, item.MaxLength));
                item.Multiline = _multilineBox.IsChecked == true;
                item.ReadOnly = _readOnlyBox.IsChecked == true;
                var pwd = _passwordCharBox.Text?.Trim() ?? "";
                item.PasswordChar = pwd.Length > 0 ? pwd.Substring(0, 1) : "";
            }
            if (item.Kind == DesignItemKind.DataGridView)
                item.ReadOnly = _readOnlyBox.IsChecked == true;
            if (item.Kind == DesignItemKind.ListView)
                item.ListCheckBoxes = _listCheckBoxesBox.IsChecked == true;
            if (item.Kind == DesignItemKind.FlowLayoutPanel)
            {
                item.FlowDirection = _flowDirectionBox.SelectedIndex is >= 0 and <= 3
                    ? (DesignFlowDirection)_flowDirectionBox.SelectedIndex
                    : DesignFlowDirection.LeftToRight;
                item.WrapContents = _wrapContentsBox.IsChecked == true;
            }
            if (item.Kind == DesignItemKind.SplitContainer)
            {
                item.SplitVertical = _splitOrientationBox.SelectedIndex != 1;
                item.SplitterDistance = splitterDistance;
                item.SplitterWidth = splitterWidth;
            }
            if (item.Kind == DesignItemKind.Button)
                item.DialogResult = DesignCodec.NormalizeDialogResult(_dialogResultBox.Text);
            if (item.Kind != DesignItemKind.ContextMenuStrip)
            {
                var choice = _contextMenuBox.SelectedItem as string;
                item.ContextMenuName = string.IsNullOrEmpty(choice) || choice == "(无)" ? "" : choice;
            }
            item.Foreground = foreground;
            item.Background = background;
            item.FontSize = fontSize;
            var changed = CommitHistoryIfChanged(before);
            _status.Text = "applied";
            if (changed)
                Refresh();
        }
        finally
        {
            _applyingProperties = false;
        }
    }

    /// <summary>Ctrl+S / 工具栏保存：把设计写回 `.Design.co`。</summary>
    public void SaveFile() => Save();

    private void Save()
    {
        if (_foreignFormat)
        {
            _status.Text = "该文件不是设计器格式（手写布局），已阻止保存以免覆盖";
            return;
        }

        var path = string.IsNullOrWhiteSpace(_filePath) ? "Form1.Design.co" : _filePath.Trim();
        File.WriteAllText(path, DesignCodec.Write(_doc));
        _status.Text = "saved " + path;
    }

    private void Load()
    {
        var path = string.IsNullOrWhiteSpace(_filePath) ? "Form1.Design.co" : _filePath.Trim();
        if (!File.Exists(path)) { _status.Text = path + " not found"; return; }
        var text = File.ReadAllText(path);
        // 设计器生成的格式以 Canvas 为根；手写 DockPanel/Grid 布局无法往返，禁止保存覆盖。
        _foreignFormat = !text.Contains("Content = canvas", StringComparison.Ordinal) &&
                         !text.Contains("new Canvas()", StringComparison.Ordinal);

        // 基类（Window / UserControl）来自配对代码文件 X.co；设计器据此切换根属性/标题/事件。
        var codePath = CodeFilePath();
        var siblingCode = codePath != null && File.Exists(codePath) ? File.ReadAllText(codePath) : "";
        var isUserControl = UserControlSupport.IsUserControlSource(siblingCode);
        ReloadToolboxItems();
        var userControlNames = _toolboxItems
            .Where(t => t.Kind == DesignItemKind.UserControl && !string.IsNullOrEmpty(t.CustomType))
            .Select(t => t.CustomType!)
            .ToList();
        var doc = DesignCodec.Read(text, userControlNames);
        doc.IsUserControl = isUserControl;
        if (isUserControl)
            doc.Title = doc.ClassName;
        _history.Clear();
        Replace(doc);
        _status.Text = _foreignFormat
            ? "已加载（手写布局，只读预览）: " + path
            : "loaded " + path;
    }

    private void Refresh()
    {
        _canvas.Width = _doc.Width;
        _canvas.Height = _doc.Height;
        _canvas.Background = _doc.Background == 0
            ? CanvasBg
            : new SolidColorBrush(DesignColors.ToColor(_doc.Background));
        _formTitle.Text = _doc.IsUserControl ? _doc.ClassName : _doc.Title;
        _canvas.Children.Clear();
        _borders.Clear();
        _handleSets.Clear();
        _tabBadges.Clear();
        _guideLines.Clear();
        _marqueeActive = false;
        _marqueeRect = null;
        ComputeDisplayBounds();

        if (_doc.Padding > 0)
        {
            var pad = (int)Math.Round(_doc.Padding);
            var guide = new Border
            {
                Width = Math.Max(0, _doc.Width - pad * 2),
                Height = Math.Max(0, _doc.Height - pad * 2),
                BorderBrush = new SolidColorBrush(Color.Parse("#4C9AFF")),
                BorderThickness = new Thickness(1),
                Opacity = 0.35,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(guide, pad);
            Canvas.SetTop(guide, pad);
            _canvas.Children.Add(guide);
        }

        for (var i = 0; i < _doc.Count; i++)
        {
            var index = i;
            var item = _doc[i];
            var rect = DisplayRect(i);
            var preview = new DesignItemPreview(item, _userControlResolver)
            {
                Width = rect.W,
                Height = rect.H,
                IsSelected = _selection.Contains(i),
            };
            if (item.Parent != null && !IsItemVisibleInSelectedPage(item))
                preview.IsVisible = false;
            Canvas.SetLeft(preview, rect.X);
            Canvas.SetTop(preview, rect.Y);
            preview.PointerPressed += (_, e) => OnItemPressed(index, preview, e);
            preview.PointerMoved += (_, e) => { if (_dragActive) UpdateDrag(e); };
            preview.PointerEntered += (_, _) => preview.IsHovered = true;
            preview.PointerExited += (_, _) => preview.IsHovered = false;
            preview.PointerReleased += (_, e) =>
            {
                e.Pointer.Capture(null);
                FinishItemDrag();
            };
            _canvas.Children.Add(preview);
            _borders.Add(preview);
        }

        UpdateHandles();

        var rows = new List<OutlineRow>
        {
            new(0, _doc.ClassName, _doc.IsUserControl ? "UserControl" : "Window",
                _doc.IsUserControl ? DesignItemKind.UserControl : null),
        };
        for (var i = 0; i < _doc.Count; i++)
        {
            var it = _doc[i];
            rows.Add(new OutlineRow(_doc.GetDepth(i) + 1, it.Name, it.TypeName, it.Kind, it));
        }

        _syncing = true;
        _hierarchy.ItemsSource = rows;
        _hierarchy.SelectedIndex = _primary >= 0 && _primary < _doc.Count ? _primary + 1 : 0;
        _syncing = false;

        UpdatePropertyFields();

        if (_tabOrderMode)
            RebuildTabBadges();
    }

    private void UpdatePropertyFields()
    {
        if (_primary < 0 || _primary >= _doc.Count)
        {
            _formTitleBox.Text = _doc.IsUserControl ? _doc.ClassName : _doc.Title;
            _formWBox.Text = _doc.Width.ToString(CultureInfo.InvariantCulture);
            _formHBox.Text = _doc.Height.ToString(CultureInfo.InvariantCulture);
            _formPaddingBox.Text = _doc.Padding > 0
                ? _doc.Padding.ToString("0.####", CultureInfo.InvariantCulture)
                : "";
            _formBackgroundBox.Text = DesignCodec.ColorToHex(_doc.Background);
            UpdateColorSwatch(_formBackgroundBox);
            RefreshPropertyGrid();
            return;
        }

        var item = _doc[_primary];
        _nameBox.Text = item.Name;
        var origin = item.Parent != null ? item.Parent.ContentOrigin : (X: 0, Y: 0);
        _leftBox.Text = (item.Left - origin.X).ToString(CultureInfo.InvariantCulture);
        _topBox.Text = (item.Top - origin.Y).ToString(CultureInfo.InvariantCulture);
        _wBox.Text = item.Width.ToString(CultureInfo.InvariantCulture);
        _hBox.Text = item.Height.ToString(CultureInfo.InvariantCulture);
        _textBox.Text = item.Text;
        _columnsBox.Text = item.Columns;
        _selBox.Text = item.SelectedIndex.ToString(CultureInfo.InvariantCulture);
        _commandBox.Text = item.Command;
        _focusBox.IsChecked = item.Focusable;
        _tabIndexBox.Text = item.TabIndex.ToString(CultureInfo.InvariantCulture);
        _minBox.Text = FormatNumberValue(item, item.Minimum);
        _maxBox.Text = FormatNumberValue(item, item.Maximum);
        _valueBox.Text = FormatNumberValue(item, item.Value);
        _marginBox.Text = FormatMargin(item);
        _minWBox.Text = FormatPositiveSize(item.MinWidth);
        _maxWBox.Text = FormatPositiveSize(item.MaxWidth);
        _minHBox.Text = FormatPositiveSize(item.MinHeight);
        _maxHBox.Text = FormatPositiveSize(item.MaxHeight);
        _isIntegerBox.IsChecked = item.IsInteger;
        _visibleBox.IsChecked = item.Visible;
        _lockedBox.IsChecked = item.IsLocked;
        _enabledBox.IsChecked = item.Enabled;
        _checkedBox.IsChecked = item.Checked;
        // 锁定时几何输入框只读（可在 Locked 复选框/右键解锁后再编辑）。
        _leftBox.IsEnabled = !item.IsLocked;
        _topBox.IsEnabled = !item.IsLocked;
        _wBox.IsEnabled = !item.IsLocked;
        _hBox.IsEnabled = !item.IsLocked;
        _marginBox.IsEnabled = !item.IsLocked;
        _toolTipBox.Text = item.ToolTip;
        _maxLengthBox.Text = item.MaxLength.ToString(CultureInfo.InvariantCulture);
        _passwordCharBox.Text = item.PasswordChar;
        _multilineBox.IsChecked = item.Multiline;
        _readOnlyBox.IsChecked = item.ReadOnly;
        _listCheckBoxesBox.IsChecked = item.ListCheckBoxes;
        _wrapContentsBox.IsChecked = item.WrapContents;
        _splitterDistanceBox.Text = item.SplitterDistance.ToString("0.####", CultureInfo.InvariantCulture);
        _splitterWidthBox.Text = item.SplitterWidth.ToString("0.####", CultureInfo.InvariantCulture);
        _dialogResultBox.Text = item.DialogResult;
        _foregroundBox.Text = DesignCodec.ColorToHex(item.Foreground);
        _backgroundBox.Text = DesignCodec.ColorToHex(item.Background);
        _fontSizeBox.Text = item.FontSize > 0
            ? item.FontSize.ToString("0.##", CultureInfo.InvariantCulture)
            : "";
        UpdateColorSwatch(_foregroundBox);
        UpdateColorSwatch(_backgroundBox);
        _syncingLayoutEditors = true;
        _syncingAuxEditors = true;
        try
        {
            _dockBox.SelectedIndex = item.Dock is >= DesignDockStyle.None and <= DesignDockStyle.Fill
                ? (int)item.Dock
                : 0;
            _anchorBox.SelectedIndex = AnchorPresetIndex(item.Anchor);
            _flowDirectionBox.SelectedIndex = (int)item.FlowDirection is >= 0 and <= 3
                ? (int)item.FlowDirection
                : 0;
            _splitOrientationBox.SelectedIndex = item.SplitVertical ? 0 : 1;

            // 右键菜单绑定下拉：列出文档里的 ContextMenuStrip（不含自身）。
            var menuNames = new List<string> { "(无)" };
            foreach (var other in _doc.Items)
            {
                if (other.Kind != DesignItemKind.ContextMenuStrip) continue;
                if (ReferenceEquals(other, item)) continue;
                menuNames.Add(other.Name);
            }
            _contextMenuBox.ItemsSource = menuNames;
            var menuIndex = 0;
            if (!string.IsNullOrWhiteSpace(item.ContextMenuName))
            {
                for (var i = 1; i < menuNames.Count; i++)
                {
                    if (string.Equals(menuNames[i], item.ContextMenuName, StringComparison.OrdinalIgnoreCase))
                    {
                        menuIndex = i;
                        break;
                    }
                }
            }
            _contextMenuBox.SelectedIndex = menuIndex;
        }
        finally
        {
            _syncingLayoutEditors = false;
            _syncingAuxEditors = false;
        }
        UpdateParentEditor();
        RefreshPropertyGrid();
    }

    /// <summary>按 VS 属性窗口的方式重建属性行：对象头 + A-Z/分类排序 + 底部说明。</summary>
    private void RefreshPropertyGrid()
    {
        if (_propRows == null) return;
        _propRows.Children.Clear();

        if (_showEvents)
        {
            RefreshEventGrid();
            return;
        }

        var rows = new List<(string Name, Control Editor, string Description)>();

        if (_primary >= 0 && _primary < _doc.Count)
        {
            var item = _doc[_primary];
            _propHeader.Text = item.Kind == DesignItemKind.UserControl
                ? $"{item.Name}  {item.TypeName} (UserControl)"
                : $"{item.Name}  System.UI.Controls.{item.TypeName}";

            rows.Add(("(Name)", _nameBox, "控件字段名（生成到 .Design.co 的 private field）。"));
            rows.Add(("Parent", _parentBox,
                "父容器（窗体 / Panel / GroupBox）；更改保持屏幕位置并改写 .Design.co 的 Children.Add。"));
            rows.Add(("Locked", _lockedBox,
                "锁定控件：禁止在画布上拖动、缩放、删除与对齐/分布（仅设计期；保存到 .Design.co 注释）。"));
            rows.Add(("Left", _leftBox,
                item.Parent != null ? "相对父容器内容区左边距（像素）。" : "相对窗体客户区左边距（像素）。"));
            rows.Add(("Top", _topBox,
                item.Parent != null ? "相对父容器内容区上边距（像素）。" : "相对窗体客户区上边距（像素）。"));
            rows.Add(("Width", _wBox, "控件宽度（像素）。"));
            rows.Add(("Height", _hBox, "控件高度（像素）。"));
            rows.Add(("Margin", _marginBox,
                "外边距 L,T,R,B（像素）；也支持单值或 水平,垂直；生成 Margin = new Thickness(...)。"));
            rows.Add(("MinWidth", _minWBox, "最小宽度（像素；留空/0 = 不限制）。"));
            rows.Add(("MaxWidth", _maxWBox, "最大宽度（像素；留空/0 = 不限制）。"));
            rows.Add(("MinHeight", _minHBox, "最小高度（像素；留空/0 = 不限制）。"));
            rows.Add(("MaxHeight", _maxHBox, "最大高度（像素；留空/0 = 不限制）。"));
            rows.Add(("Anchor", _anchorBox,
                "锚定边（WinForms AnchorStyles；容器尺寸变化时按锚定边移动/拉伸）。"));
            rows.Add(("Dock", _dockBox,
                "停靠方式（WinForms DockStyle；由父容器/窗体布局引擎处理）。"));
            rows.Add(("Background", _backgroundEditor,
                item.Kind == DesignItemKind.Panel
                    ? "面板背景色（#RRGGBB / #AARRGGBB；留空 = 透明）。"
                    : "背景色（#RRGGBB / #AARRGGBB；留空 = 主题默认，TextBlock 为透明）。"));
            if (item.Kind is not (DesignItemKind.Panel or DesignItemKind.GroupBox or DesignItemKind.TabControl
                    or DesignItemKind.UserControl or DesignItemKind.ProgressBar or DesignItemKind.Separator
                    or DesignItemKind.FlowLayoutPanel or DesignItemKind.SplitContainer))
            {
                rows.Add(("FontSize", _fontSizeBox,
                    item.Kind == DesignItemKind.ScrollViewer
                        ? "内容文本字号（像素；留空 = 默认 15）。"
                        : "字号（像素；留空 = 主题默认 15）。"));
                rows.Add(("Foreground", _foregroundEditor,
                    item.Kind == DesignItemKind.ScrollViewer
                        ? "内容文本颜色（#RRGGBB / #AARRGGBB；留空 = 默认）。"
                        : "文字颜色（#RRGGBB / #AARRGGBB；留空 = 主题默认）。"));
            }

            if (item.Kind is DesignItemKind.TextBlock or DesignItemKind.TextBox or DesignItemKind.Button
                or DesignItemKind.CheckBox or DesignItemKind.RadioButton)
            {
                rows.Add(("Text", _textBox, "显示文本（Button 为 Content）。"));
            }
            else if (item.Kind == DesignItemKind.GroupBox)
            {
                rows.Add(("Header", _textBox, "分组标题（生成 Header）。"));
            }

            if (item.Kind is DesignItemKind.ComboBox or DesignItemKind.ListBox)
            {
                rows.Add(("Items", _textBox, "候选项，用 ';' 分隔。"));
                rows.Add(("SelectedIndex", _selBox, "默认选中项下标（0 起）。"));
            }
            else if (item.Kind == DesignItemKind.TabControl)
            {
                rows.Add(("TabPages", BuildTabPageManager(item),
                    "页签管理：点击切换当前页（画布随之切换）；＋ 添加、－ 删除、↑/↓ 排序、改名。"));
                rows.Add(("Pages", _textBox, "页签标题，用 ';' 分隔（至少 1 页；也可用上方页签管理增删改排序）。"));
                rows.Add(("SelectedIndex", _selBox, "当前选中的页签下标（0 起；设计预览与运行时共用）。"));
            }
            else if (item.Kind is DesignItemKind.ListView or DesignItemKind.DataGridView)
            {
                rows.Add(("Columns", _columnsBox,
                    item.Kind == DesignItemKind.ListView
                        ? "列标题，用 ';' 分隔（留空则按单列显示）。"
                        : "列标题，用 ';' 分隔（留空则按数据列推断）。"));
                rows.Add((item.Kind == DesignItemKind.ListView ? "Items" : "Rows", _textBox,
                    "行数据：';' 分隔多行，单元格用 '|' 分隔（如 A|1;B|2）。"));
                rows.Add(("SelectedIndex", _selBox, "默认选中行下标（0 起；-1 = 无选中）。"));
                if (item.Kind == DesignItemKind.ListView)
                    rows.Add(("CheckBoxes", _listCheckBoxesBox, "每行左侧显示复选框（点击切换并触发 ItemChecked）。"));
                else
                    rows.Add(("ReadOnly", _readOnlyBox, "只读：禁止在表格中编辑单元格。"));
            }
            else if (item.Kind == DesignItemKind.FlowLayoutPanel)
            {
                rows.Add(("FlowDirection", _flowDirectionBox, "流式排列方向：LeftToRight/TopDown/RightToLeft/BottomUp。"));
                rows.Add(("WrapContents", _wrapContentsBox, "内容超出可用空间时自动换行/换列。"));
            }
            else if (item.Kind == DesignItemKind.SplitContainer)
            {
                rows.Add(("Orientation", _splitOrientationBox, "分隔条方向：Vertical（左右分栏）/ Horizontal（上下分栏）。"));
                rows.Add(("SplitterDistance", _splitterDistanceBox, "分隔条位置（像素）。"));
                rows.Add(("SplitterWidth", _splitterWidthBox, "分隔条宽度（像素，至少 1）。"));
            }
            else if (item.Kind is DesignItemKind.MenuStrip or DesignItemKind.ToolStrip
                     or DesignItemKind.StatusStrip or DesignItemKind.ContextMenuStrip)
            {
                rows.Add(("Items", _textBox,
                    item.Kind == DesignItemKind.MenuStrip
                        ? "条目用 ';' 分隔；'-' 分隔线；'File>New|Open|-|Exit' 二级子菜单；'\\t' 后为快捷键提示。"
                        : item.Kind == DesignItemKind.ContextMenuStrip
                            ? "菜单项用 ';' 分隔；'-' 为分隔线；'\\t' 后为快捷键提示（如 Cut\\tCtrl+X;Copy\\tCtrl+C;-;Paste）。"
                            : "条目文本，用 ';' 分隔（如 File;Edit;View）。"));
                rows.Add(("SelectedIndex", _selBox, "默认选中条目下标（0 起；-1 = 无选中）。"));
            }

            if (item.Kind == DesignItemKind.NumericUpDown)
            {
                rows.Add(("Minimum", _minBox, "最小值（整数）。"));
                rows.Add(("Maximum", _maxBox, "最大值（整数；默认 100）。"));
                rows.Add(("Value", _valueBox, "当前值（整数，自动钳制到 Min..Max）。"));
            }
            else if (item.Kind == DesignItemKind.Slider)
            {
                rows.Add(("Label", _textBox, "右侧说明文字（生成 Label）。"));
                rows.Add(("Minimum", _minBox, "最小值（f32）。"));
                rows.Add(("Maximum", _maxBox, "最大值（f32；默认 1）。"));
                rows.Add(("Value", _valueBox, "当前值（f32，自动钳制到 Min..Max）。"));
                rows.Add(("IsInteger", _isIntegerBox, "整数模式：值/键盘步长按整数处理。"));
            }
            else if (item.Kind == DesignItemKind.ProgressBar)
            {
                rows.Add(("Value", _valueBox, "完成比例（0..1，自动钳制）。"));
            }
            else if (item.Kind == DesignItemKind.TreeView)
            {
                rows.Add(("Nodes", _textBox, "节点：';' 分隔，前导 '>' 表示层级，如 Root;>Child;>>Leaf;Second。"));
            }

            if (item.Kind is DesignItemKind.CheckBox or DesignItemKind.RadioButton)
                rows.Add(("Checked", _checkedBox, "默认勾选状态（生成 IsChecked = true）。"));

            if (item.Kind == DesignItemKind.TextBox)
            {
                rows.Add(("Multiline", _multilineBox, "多行输入：Enter 换行，上下键换行移动。"));
                rows.Add(("ReadOnly", _readOnlyBox, "只读：禁止编辑，仍可选中/复制。"));
                rows.Add(("PasswordChar", _passwordCharBox, "密码掩码字符（单个字符，如 *；留空 = 不掩码）。"));
                rows.Add(("MaxLength", _maxLengthBox, "最大字符数（运行时默认 128）。"));
            }

            if (item.Kind == DesignItemKind.Button)
                rows.Add(("DialogResult", _dialogResultBox,
                    "None/OK/Cancel/Abort/Retry/Ignore/Yes/No；None 时不生成。"));

            if (item.Kind != DesignItemKind.ContextMenuStrip)
                rows.Add(("ContextMenu", _contextMenuBox,
                    "右键菜单：绑定文档中的 ContextMenuStrip（生成 控件.ContextMenuStrip = contextMenuStrip1）。"));
            if (item.Kind is not (DesignItemKind.Panel or DesignItemKind.FlowLayoutPanel))
                rows.Add(("ToolTip", _toolTipBox, "鼠标悬停提示（生成 ToolTip）。"));
            if (item.IsFocusControl)
                rows.Add(("TabIndex", _tabIndexBox, "Tab 键焦点顺序（0 起；数字小的先获得焦点）。"));
            rows.Add(("Visible", _visibleBox, "运行时是否显示；设计画布仍会显示以便继续编辑。"));

            if (item.Kind != DesignItemKind.TextBlock)
            {
                if (item.Kind is not (DesignItemKind.Panel or DesignItemKind.ProgressBar or DesignItemKind.Separator
                        or DesignItemKind.FlowLayoutPanel or DesignItemKind.SplitContainer))
                    rows.Add(("Enabled", _enabledBox, "取消后生成 IsEnabled = false。"));
                if (item.IsFocusControl)
                    rows.Add(("Focusable", _focusBox,
                        item.Kind == DesignItemKind.Button
                            ? "false 时按钮不抢焦点，键盘统一由窗体处理。"
                            : "控件是否可获得键盘焦点。"));
            }
        }
        else
        {
            var baseType = _doc.IsUserControl ? "System.UI.Controls.UserControl" : "System.UI.Window";
            _propHeader.Text = $"{_doc.ClassName}  {baseType}";
            if (!_doc.IsUserControl)
                rows.Add(("Title", _formTitleBox, "窗体标题。"));
            rows.Add(("Width", _formWBox, _doc.IsUserControl ? "UserControl 宽度（像素）。" : "窗体客户区宽度（像素）。"));
            rows.Add(("Height", _formHBox, _doc.IsUserControl ? "UserControl 高度（像素）。" : "窗体客户区高度（像素）。"));
            rows.Add(("Padding", _formPaddingBox,
                _doc.IsUserControl
                    ? "UserControl 内容区内边距（像素，四边相同；留空 = 0）。"
                    : "窗体内容区内边距（像素，四边相同；留空 = 0）。"));
            rows.Add(("Background", _formBackgroundEditor,
                _doc.IsUserControl
                    ? "UserControl 背景色（#RRGGBB / #AARRGGBB；留空 = 透明）。"
                    : "窗体背景色（#RRGGBB / #AARRGGBB；留空 = 主题 WindowBg）。"));
        }

        var query = _propSearch.Text;
        rows = rows.Where(r => DesignPropertyCatalog.Matches(r.Name, r.Description, query)).ToList();

        if (rows.Count == 0)
        {
            _propRows.Children.Add(Hint(string.IsNullOrWhiteSpace(query) ? "没有可显示的属性" : "没有匹配的属性"));
            _propDescription.Text = "未找到匹配的属性；清空搜索框可恢复显示全部属性。";
            return;
        }

        if (_propertySortMode == DesignPropertySortMode.Category)
        {
            foreach (var category in DesignPropertyCatalog.CategoryOrder)
            {
                var group = rows
                    .Where(r => string.Equals(DesignPropertyCatalog.GetCategory(r.Name), category, StringComparison.Ordinal))
                    .ToList();
                if (group.Count == 0) continue;
                _propRows.Children.Add(PropertyCategoryHeader($"{category} ({group.Count})"));
                foreach (var row in group)
                    _propRows.Children.Add(PropertyRow(row.Name, row.Editor, row.Description));
            }
        }
        else
        {
            if (_propertySortMode == DesignPropertySortMode.Alphabetical)
                rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var row in rows)
                _propRows.Children.Add(PropertyRow(row.Name, row.Editor, row.Description));
        }

        _propDescription.Text = _primary >= 0 && _primary < _doc.Count
            ? "编辑后按 Enter 或点击别处提交；拖动控件可移动，拖白色/蓝色手柄可改尺寸。"
            : _doc.IsUserControl
                ? "UserControl 根节点：可直接改尺寸和背景，拖四周白色手柄也可缩放；运行时由使用它的窗体实例化。"
                : "窗体根节点：可直接改标题和客户区尺寸，拖四周白色手柄也可缩放窗体。";
    }

    private static Control PropertyCategoryHeader(string text) => new Border
    {
        Background = new SolidColorBrush(Color.Parse("#2D2D30")),
        Margin = new Thickness(0, 3, 0, 1),
        Padding = new Thickness(6, 2),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#B0B0B0")),
        },
    };

    private void SetPropertyTab(bool events)
    {
        _showEvents = events;
        UpdatePropertyTabVisuals(events);
        RefreshPropertyGrid();
    }

    /// <summary>属性/事件页签的选中态（白色文字 + 蓝色下划线）。</summary>
    private void UpdatePropertyTabVisuals(bool events)
    {
        var accent = new SolidColorBrush(Color.Parse("#4C9AFF"));
        if (_propTabProperties != null)
            _propTabProperties.BorderBrush = events ? Brushes.Transparent : accent;
        if (_propTabEvents != null)
            _propTabEvents.BorderBrush = events ? accent : Brushes.Transparent;
        _propTabPropertiesLabel.Foreground = new SolidColorBrush(Color.Parse(events ? "#9C9C9C" : "#FFFFFF"));
        _propTabEventsLabel.Foreground = new SolidColorBrush(Color.Parse(events ? "#FFFFFF" : "#9C9C9C"));
    }

    /// <summary>事件页：填函数名，生成 `控件.事件 += 函数名`（签名 sender/e）。</summary>
    private void RefreshEventGrid()
    {
        _eventBoxes.Clear();
        _eventIndicators.Clear();
        var codeText = ReadCodeFileText();
        var rows = new List<(string Name, Control Editor, string Description)>();
        string description;

        if (_primary >= 0 && _primary < _doc.Count)
        {
            var item = _doc[_primary];
            _propHeader.Text = item.Kind == DesignItemKind.UserControl
                ? $"{item.Name}  {item.TypeName} (UserControl)"
                : $"{item.Name}  System.UI.Controls.{item.TypeName}";

            foreach (var (eventName, eventDescription) in EventsFor(item.Kind))
            {
                var initialHandler = item.Events.TryGetValue(eventName, out var bound) ? bound : "";
                var box = new TextBox
                {
                    Text = initialHandler,
                    Watermark = "函数名，如 " + DefaultHandlerName(item, eventName),
                    FontSize = 12,
                };
                var name = eventName;
                var indicator = CreateEventIndicator(name, codeText, initialHandler);
                box.TextChanged += (_, _) => UpdateEventIndicator(name, box.Text ?? "", codeText);
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    CommitEvent(name);
                    e.Handled = true;
                };
                box.LostFocus += (_, _) => CommitEvent(name);
                box.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
                {
                    if (e.ClickCount != 2) return;
                    if (string.IsNullOrWhiteSpace(box.Text))
                    {
                        box.Text = DefaultHandlerName(item, name);
                        CommitEvent(name);
                    }
                    else if (!CodeHasHandler(ReadCodeFileText(), box.Text!.Trim()))
                    {
                        EnsureHandler(box.Text!.Trim());
                        UpdateEventIndicator(name, box.Text!.Trim());
                    }
                    NavigateToHandler(box.Text?.Trim());
                    e.Handled = true;
                }, RoutingStrategies.Tunnel);
                _eventBoxes[name] = box;
                rows.Add((eventName, WrapEventEditor(box, indicator), eventDescription));
            }

            if (rows.Count == 0)
                rows.Add(("事件", Hint("该控件暂无事件"), "当前设计模型没有该控件的公开事件。"));

            description = "事件页：只填函数名，生成 `控件.事件 += 函数名`，签名 (sender: Object, e: EventArgs)。✓ 表示代码文件中已存在该处理器。";
        }
        else
        {
            _propHeader.Text = _doc.IsUserControl
                ? $"{_doc.ClassName}  System.UI.Controls.UserControl"
                : $"{_doc.ClassName}  System.UI.Window";
            var formEvents = _doc.IsUserControl ? UserControlEvents : FormEvents;
            foreach (var (eventName, eventDescription) in formEvents)
            {
                var initialHandler = _doc.Events.TryGetValue(eventName, out var bound) ? bound : "";
                var box = new TextBox
                {
                    Text = initialHandler,
                    Watermark = "函数名，如 OnForm" + eventName,
                    FontSize = 12,
                };
                var name = eventName;
                var indicator = CreateEventIndicator(name, codeText, initialHandler);
                box.TextChanged += (_, _) => UpdateEventIndicator(name, box.Text ?? "", codeText);
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    CommitFormEvent(name);
                    e.Handled = true;
                };
                box.LostFocus += (_, _) => CommitFormEvent(name);
                box.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
                {
                    if (e.ClickCount != 2) return;
                    if (string.IsNullOrWhiteSpace(box.Text))
                    {
                        box.Text = DefaultFormHandlerName(_doc.ClassName, name);
                        CommitFormEvent(name);
                    }
                    else if (!CodeHasHandler(ReadCodeFileText(), box.Text!.Trim()))
                    {
                        EnsureHandler(box.Text!.Trim());
                        UpdateEventIndicator(name, box.Text!.Trim());
                    }
                    NavigateToHandler(box.Text?.Trim());
                    e.Handled = true;
                }, RoutingStrategies.Tunnel);
                _eventBoxes[name] = box;
                rows.Add((eventName, WrapEventEditor(box, indicator), eventDescription));
            }
            description = _doc.IsUserControl
                ? "事件页：UserControl 根事件只填函数名，生成 `事件 += 函数名`，签名 (sender: Object, e: EventArgs)。"
                : "事件页：窗体事件只填函数名，生成 `事件 += 函数名`，签名 (sender: Object, e: EventArgs)。";
        }

        var query = _propSearch.Text;
        var filtered = rows
            .Where(r => DesignPropertyCatalog.Matches(r.Name, r.Description, query))
            .ToList();
        if (filtered.Count == 0)
        {
            _propRows.Children.Add(Hint(string.IsNullOrWhiteSpace(query) ? "没有可显示的事件" : "没有匹配的事件"));
        }
        else
        {
            foreach (var row in filtered)
                _propRows.Children.Add(PropertyRow(row.Name, row.Editor, row.Description));
        }
        _propDescription.Text = description;
    }

    private string? ReadCodeFileText()
    {
        var path = CodeFilePath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            return File.ReadAllText(path);
        }
        catch
        {
            return null;
        }
    }

    private static bool CodeHasHandler(string? code, string handler) =>
        DesignEventCode.HasHandler(code, handler);

    private TextBlock CreateEventIndicator(string eventName, string? codeText, string handler)
    {
        var indicator = new TextBlock
        {
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        _eventIndicators[eventName] = indicator;
        UpdateEventIndicator(eventName, handler, codeText);
        return indicator;
    }

    private void UpdateEventIndicator(string eventName, string handler, string? codeText = null)
    {
        if (!_eventIndicators.TryGetValue(eventName, out var indicator)) return;
        if (string.IsNullOrWhiteSpace(handler))
        {
            indicator.Text = "";
            ToolTip.SetTip(indicator, null);
            return;
        }

        if (codeText == null)
            codeText = ReadCodeFileText();
        if (codeText == null)
        {
            indicator.Text = "○";
            indicator.Foreground = new SolidColorBrush(Color.Parse("#9C9C9C"));
            ToolTip.SetTip(indicator, "代码文件尚未创建：" + handler);
            return;
        }

        if (CodeHasHandler(codeText, handler))
        {
            indicator.Text = "✓";
            indicator.Foreground = new SolidColorBrush(Color.Parse("#4EC9B0"));
            ToolTip.SetTip(indicator, "代码中已存在处理器 " + handler);
        }
        else
        {
            indicator.Text = "缺失";
            indicator.Foreground = new SolidColorBrush(Color.Parse("#FFD166"));
            ToolTip.SetTip(indicator, "代码文件中还没有 " + handler + "，提交时会自动生成空处理器");
        }
    }

    private static Control WrapEventEditor(TextBox box, TextBlock indicator)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        };
        box.SetValue(Grid.ColumnProperty, 0);
        indicator.SetValue(Grid.ColumnProperty, 1);
        grid.Children.Add(box);
        grid.Children.Add(indicator);
        return grid;
    }

    private static (string Name, string Description)[] EventsFor(DesignItemKind kind)
    {
        var events = new List<(string Name, string Description)>(6);
        switch (kind)
        {
            case DesignItemKind.Button:
                events.Add(("Click", "点击事件：生成 `btn.Click += 函数名`，签名 (sender: Object, e: EventArgs)。"));
                break;
            case DesignItemKind.TextBox:
                events.Add(("TextChanged", "文本变化事件（sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.CheckBox:
            case DesignItemKind.RadioButton:
                events.Add(("CheckedChanged", "勾选/选中状态变化事件（sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.ComboBox:
            case DesignItemKind.ListBox:
                events.Add(("SelectedIndexChanged", "选中项变化事件（sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.NumericUpDown:
            case DesignItemKind.Slider:
                events.Add(("ValueChanged", "值变化事件（命令执行后触发；sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.TreeView:
                events.Add(("SelectedChanged", "选中节点变化事件（sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.TabControl:
                events.Add(("SelectedIndexChanged", "选中页签变化事件（sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.ListView:
                events.Add(("SelectedIndexChanged", "选中行变化事件（sender: Object, e: EventArgs）。"));
                events.Add(("ItemChecked", "勾选状态变化事件（CheckBoxes = true 时；sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.DataGridView:
                events.Add(("SelectionChanged", "选中单元格/行变化事件（sender: Object, e: EventArgs）。"));
                events.Add(("CellValueChanged", "单元格编辑提交且值变化事件（sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.MenuStrip:
            case DesignItemKind.ToolStrip:
            case DesignItemKind.StatusStrip:
                events.Add(("ItemClicked", "点击条目事件（选中变化后触发；sender: Object, e: EventArgs）。"));
                events.Add(("SelectedIndexChanged", "选中条目变化事件（sender: Object, e: EventArgs）。"));
                break;
            case DesignItemKind.ContextMenuStrip:
                events.Add(("ItemClicked", "点击菜单项事件（sender: Object, e: EventArgs）。"));
                events.Add(("SelectedIndexChanged", "选中菜单项变化事件（sender: Object, e: EventArgs）。"));
                break;
        }

        // 所有 Control（除纯展示的 TextBlock/Panel/GroupBox/TabControl/ProgressBar/Separator/FlowLayoutPanel）都有的通用事件。
        if (kind is not (DesignItemKind.TextBlock or DesignItemKind.Panel or DesignItemKind.GroupBox
                or DesignItemKind.TabControl or DesignItemKind.ProgressBar or DesignItemKind.Separator
                or DesignItemKind.FlowLayoutPanel))
        {
            events.Add(("MouseEnter", "鼠标进入控件（sender: Object, e: EventArgs）。"));
            events.Add(("MouseLeave", "鼠标离开控件（sender: Object, e: EventArgs）。"));
            events.Add(("GotFocus", "控件获得焦点（sender: Object, e: EventArgs）。"));
            events.Add(("LostFocus", "控件失去焦点（sender: Object, e: EventArgs）。"));
        }

        return events.ToArray();
    }

    private static readonly (string Name, string Description)[] FormEvents =
    {
        ("Load", "窗体首次加载（生成 `Load += 函数名`，sender/e）。"),
        ("Shown", "窗体首次显示（sender/e）。"),
        ("FormClosing", "窗体关闭前（sender/e）。"),
        ("FormClosed", "窗体关闭后（sender/e）。"),
    };

    private static readonly (string Name, string Description)[] UserControlEvents =
    {
        ("MouseEnter", "鼠标进入 UserControl（sender: Object, e: EventArgs）。"),
        ("MouseLeave", "鼠标离开 UserControl（sender: Object, e: EventArgs）。"),
        ("GotFocus", "UserControl 获得焦点（sender: Object, e: EventArgs）。"),
        ("LostFocus", "UserControl 失去焦点（sender: Object, e: EventArgs）。"),
    };

    private static string DefaultHandlerName(DesignItem item, string eventName)
    {
        var baseName = SanitizeIdentifier(item.Name, "Control");
        return baseName + "_" + eventName;
    }

    private static string DefaultFormHandlerName(string className, string eventName) =>
        SanitizeIdentifier(className, "Form") + "_" + eventName;

    /// <summary>字段名 → WinForms 风格处理器前缀：`_btnBack` → `BtnBack`。</summary>
    private static string SanitizeIdentifier(string? name, string fallback)
    {
        var text = (name ?? "").Trim().TrimStart('_');
        var builder = new StringBuilder(text.Length + 1);
        foreach (var c in text)
            builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');

        if (builder.Length == 0)
            builder.Append(fallback);
        if (!char.IsLetter(builder[0]) && builder[0] != '_')
            builder.Insert(0, '_');

        var result = builder.ToString();
        return char.ToUpperInvariant(result[0]) + result.Substring(1);
    }

    /// <summary>双击控件时默认生成的事件（WinForms 默认事件）。</summary>
    private static string? PrimaryEvent(DesignItemKind kind) => kind switch
    {
        DesignItemKind.Button => "Click",
        DesignItemKind.TextBox => "TextChanged",
        DesignItemKind.CheckBox or DesignItemKind.RadioButton => "CheckedChanged",
        DesignItemKind.ComboBox or DesignItemKind.ListBox => "SelectedIndexChanged",
        DesignItemKind.NumericUpDown or DesignItemKind.Slider => "ValueChanged",
        DesignItemKind.TreeView => "SelectedChanged",
        DesignItemKind.TabControl => "SelectedIndexChanged",
        DesignItemKind.ListView => "SelectedIndexChanged",
        DesignItemKind.DataGridView => "SelectionChanged",
        DesignItemKind.MenuStrip or DesignItemKind.ToolStrip or DesignItemKind.StatusStrip => "ItemClicked",
        DesignItemKind.ContextMenuStrip => "ItemClicked",
        _ => null,
    };

    private static bool IsValidIdentifier(string? name) => DesignEventCode.IsValidIdentifier(name);

    /// <summary>提交事件处理器名，并在代码文件里自动补一个空处理器（不存在时）。</summary>
    private void CommitEvent(string eventName)
    {
        if (_primary < 0 || _primary >= _doc.Count) return;
        if (!_eventBoxes.TryGetValue(eventName, out var box)) return;

        var item = _doc[_primary];
        var handler = box.Text?.Trim() ?? "";
        var previous = item.Events.TryGetValue(eventName, out var value) ? value : "";
        if (string.Equals(handler, previous, StringComparison.Ordinal)) return;
        if (handler.Length > 0 && !IsValidIdentifier(handler))
        {
            _status.Text = "处理器名无效：需为合法标识符（字母/下划线开头，仅含字母数字下划线）";
            return;
        }

        _history.Record(_doc);
        if (handler.Length == 0)
        {
            item.Events.Remove(eventName);
            _status.Text = "已清除事件 " + eventName;
        }
        else
        {
            item.Events[eventName] = handler;
            _status.Text = eventName + " → " + handler;
            EnsureHandler(handler);
        }
        UpdateEventIndicator(eventName, handler);
    }

    private void CommitFormEvent(string eventName)
    {
        if (_primary >= 0) return;
        if (!_eventBoxes.TryGetValue(eventName, out var box)) return;

        var handler = box.Text?.Trim() ?? "";
        var previous = _doc.Events.TryGetValue(eventName, out var value) ? value : "";
        if (string.Equals(handler, previous, StringComparison.Ordinal)) return;
        if (handler.Length > 0 && !IsValidIdentifier(handler))
        {
            _status.Text = "处理器名无效：需为合法标识符（字母或下划线开头，仅含字母数字下划线）";
            return;
        }

        _history.Record(_doc);
        if (handler.Length == 0)
        {
            _doc.Events.Remove(eventName);
            _status.Text = "已清除窗体事件 " + eventName;
        }
        else
        {
            _doc.Events[eventName] = handler;
            _status.Text = eventName + " → " + handler;
            EnsureHandler(handler);
        }
        UpdateEventIndicator(eventName, handler);
    }

    /// <summary>事件绑定向导：选择事件 → 新建处理器或绑定已有函数 → 写入事件表并补空处理器。</summary>
    private async Task OpenEventBindingWizardAsync()
    {
        var item = _primary >= 0 && _primary < _doc.Count ? _doc[_primary] : null;
        IReadOnlyList<(string Name, string Description)> events;
        string targetLabel;
        Func<string, string> defaultFor;
        Func<string, string, string> bindingFor;

        if (item != null)
        {
            events = EventsFor(item.Kind);
            targetLabel = $"{item.Name} ({item.TypeName})";
            defaultFor = evt => DefaultHandlerName(item, evt);
            bindingFor = (evt, handler) => $"{item.Name}.{evt} += {handler}";
            if (events.Count == 0)
            {
                _status.Text = "该控件没有可用事件";
                return;
            }
        }
        else
        {
            events = _doc.IsUserControl ? UserControlEvents : FormEvents;
            var rootType = _doc.IsUserControl ? "UserControl" : "Window";
            targetLabel = $"{_doc.ClassName} ({rootType})";
            defaultFor = evt => DefaultFormHandlerName(_doc.ClassName, evt);
            bindingFor = (evt, handler) => $"{evt} += {handler}";
        }

        var existing = DesignEventCode.ExtractHandlerNames(ReadCodeFileText());
        var owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new EventBindingWizardDialog(targetLabel, events, existing, defaultFor, bindingFor);
        var result = owner != null ? await dialog.ShowDialog<EventBindingWizardResult?>(owner) : null;
        if (result == null) return;

        var created = !existing.Contains(result.Handler, StringComparer.Ordinal);
        _history.Record(_doc);
        if (item != null)
            item.Events[result.EventName] = result.Handler;
        else
            _doc.Events[result.EventName] = result.Handler;

        EnsureHandler(result.Handler);
        UpdatePropertyFields();
        SetPropertyTab(true);
        var targetName = item != null ? item.Name : _doc.ClassName;
        _status.Text = $"事件绑定：{targetName}.{result.EventName} → {result.Handler}" +
            (created ? "（已生成空处理器）" : "（复用已有函数）");
    }

    /// <summary>双击控件：没有绑定就生成默认处理器（`_btnBack` → `BtnBack_Click`），然后跳到代码。</summary>
    private void AutoGenerateEvent(int index, DesignItemKind kind)
    {
        if (index < 0 || index >= _doc.Count) return;

        var eventName = PrimaryEvent(kind);
        if (eventName == null)
        {
            _status.Text = "该控件没有默认事件";
            return;
        }

        var item = _doc[index];
        _selection.Clear();
        _selection.Add(index);
        _primary = index;
        ApplySelectionVisuals();

        if (!item.Events.TryGetValue(eventName, out var handler) || string.IsNullOrWhiteSpace(handler))
        {
            _history.Record(_doc);
            handler = DefaultHandlerName(item, eventName);
            item.Events[eventName] = handler;
            EnsureHandler(handler);
        }

        UpdatePropertyFields();
        SetPropertyTab(true);
        _status.Text = $"{item.Name}.{eventName} → {handler}";
        NavigateToHandler(handler);
    }

    /// <summary>双击窗体（标题栏/空白处）：默认生成 Load 处理器并跳到代码。</summary>
    private void AutoGenerateFormEvent(string eventName)
    {
        if (_doc.IsUserControl)
        {
            // UserControl 没有 Load 等窗体事件；双击根表面直接打开代码，根事件在事件页绑定。
            OpenCodeBehind();
            _status.Text = "UserControl 根事件请在事件页选择 MouseEnter / MouseLeave / GotFocus / LostFocus";
            return;
        }

        if (!_doc.Events.TryGetValue(eventName, out var handler) || string.IsNullOrWhiteSpace(handler))
        {
            _history.Record(_doc);
            handler = DefaultFormHandlerName(_doc.ClassName, eventName);
            _doc.Events[eventName] = handler;
            EnsureHandler(handler);
        }

        ClearSelection();
        UpdatePropertyFields();
        SetPropertyTab(true);
        _status.Text = $"{eventName} → {handler}";
        NavigateToHandler(handler);
    }

    /// <summary>IDE 内打开代码并定位到处理器；独立窗口里用系统编辑器打开。</summary>
    private void NavigateToHandler(string? handlerName)
    {
        if (string.IsNullOrWhiteSpace(handlerName)) return;
        var path = CodeFilePath();
        if (string.IsNullOrEmpty(path)) return;

        if (ExternalCodeEditor)
        {
            _status.Text = "打开 " + handlerName.Trim() + "（" + Path.GetFileName(path) + "）";
            CodeNavigateRequested?.Invoke(path, handlerName.Trim());
            return;
        }

        // 独立设计器：用 IDE 打开代码文件（没有 IDE 时退回 Notepad），避免 .co 没有文件关联。
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Arguments = "\"" + path + "\"",
                });
                _status.Text = "已在 IDE 打开 " + Path.GetFileName(path);
                return;
            }
            catch
            {
                // 继续尝试 Notepad
            }
        }

        try
        {
            Process.Start("notepad.exe", path);
            _status.Text = "已用 Notepad 打开 " + Path.GetFileName(path);
        }
        catch
        {
            _status.Text = "处理器 " + handlerName + "：" + path;
        }
    }

    /// <summary>在窗体类的类体内补一个空处理器：private function X(sender: Object, e: EventArgs): void。</summary>
    private bool EnsureHandler(string functionName)
    {
        var path = CodeFilePath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

        try
        {
            var code = File.ReadAllText(path);
            if (CodeHasHandler(code, functionName))
                return true;
            if (!DesignEventCode.AddHandlerStub(code, _doc.ClassName, functionName, out var updated))
                return false;

            File.WriteAllText(path, updated);
            _status.Text = "已在 " + Path.GetFileName(path) + " 生成 " + functionName;
            return true;
        }
        catch
        {
            // 代码文件不可写时忽略（事件名仍会写入 .Design.co）
            return false;
        }
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = new SolidColorBrush(Color.Parse("#8A8A8A")),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>颜色编辑行：左侧文本框 + 右侧色块（留空/无效 = 透明）。</summary>
    private Control BuildColorEditor(TextBox box)
    {
        var swatch = new Border
        {
            Width = 18,
            Height = 18,
            Margin = new Thickness(4, 0, 0, 0),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse("#5A5A5A")),
            CornerRadius = new CornerRadius(2),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _colorSwatches[box] = swatch;

        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(swatch, Dock.Right);
        panel.Children.Add(swatch);
        panel.Children.Add(box);
        box.TextChanged += (_, _) => UpdateColorSwatch(box);
        return panel;
    }

    private void UpdateColorSwatch(TextBox box)
    {
        if (!_colorSwatches.TryGetValue(box, out var swatch)) return;

        var text = box.Text?.Trim() ?? "";
        if (text.Length > 0 && DesignCodec.TryParseColor(text, out var abgr))
            swatch.Background = new SolidColorBrush(DesignColors.ToColor(abgr));
        else
            swatch.Background = Brushes.Transparent;
    }

    private static bool TryParseFontSize(string? text, out double value)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0)
        {
            value = 0;
            return true;
        }
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0;
    }

    private static bool TryParseNumber(string? text, double fallback, out double value)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0)
        {
            value = fallback;
            return true;
        }

        if ((double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
             double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) &&
            !double.IsNaN(value) && !double.IsInfinity(value))
            return true;

        value = fallback;
        return false;
    }

    private static string FormatNumberValue(DesignItem item, double value) =>
        item.Kind == DesignItemKind.NumericUpDown
            ? ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string FormatPositiveSize(double value) =>
        value > 0 ? value.ToString("0.####", CultureInfo.InvariantCulture) : "";

    private static string FormatMargin(DesignItem item) =>
        string.Join(",", new[]
        {
            item.MarginLeft.ToString("0.####", CultureInfo.InvariantCulture),
            item.MarginTop.ToString("0.####", CultureInfo.InvariantCulture),
            item.MarginRight.ToString("0.####", CultureInfo.InvariantCulture),
            item.MarginBottom.ToString("0.####", CultureInfo.InvariantCulture),
        });

    private static bool TryParseSize(string? text, out double value)
    {
        if (!TryParseNumber(text, 0, out value))
            return false;
        if (value < 0)
        {
            value = 0;
            return false;
        }
        return true;
    }

    private static bool TryParseMargin(string? text, out double left, out double top, out double right, out double bottom)
    {
        left = top = right = bottom = 0;
        var t = (text ?? "").Trim();
        if (t.Length == 0)
            return true;

        var parts = t.Split(',');
        var values = new double[parts.Length];
        if (parts.Length != 1 && parts.Length != 2 && parts.Length != 4)
            return false;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!TryParseNumber(parts[i], 0, out values[i]) || values[i] < 0)
                return false;
        }

        switch (values.Length)
        {
            case 1:
                left = top = right = bottom = values[0];
                break;
            case 2:
                left = right = values[0];
                top = bottom = values[1];
                break;
            default:
                left = values[0];
                top = values[1];
                right = values[2];
                bottom = values[3];
                break;
        }
        return true;
    }

    private Control PropertyRow(string name, Control editor, string description)
    {
        // 编辑器（TextBox 等）在多次重建间复用：先脱离旧父级，避免“已有 visual parent”异常。
        DetachFromParent(editor);

        var border = new Border { Padding = new Thickness(6, 1), CornerRadius = new CornerRadius(2) };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(96, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star),
            },
        };

        var label = new TextBlock
        {
            Text = name,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.Parse("#C8C8C8")),
        };
        editor.SetValue(Grid.ColumnProperty, 1);
        editor.MinHeight = 22;
        grid.Children.Add(label);
        grid.Children.Add(editor);
        border.Child = grid;

        var hover = new SolidColorBrush(Color.Parse("#2A2D2E"));
        border.PointerEntered += (_, _) =>
        {
            border.Background = hover;
            _propDescription.Text = description;
        };
        border.PointerExited += (_, _) => border.Background = Brushes.Transparent;
        border.PointerPressed += (_, _) => _propDescription.Text = description;
        return border;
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

    private void ApplyFormProperties()
    {
        if (_primary >= 0 && _primary < _doc.Count) return; // 仅窗体根节点
        if (_applyingProperties) return;

        if (!DesignCodec.TryParseColor(_formBackgroundBox.Text, out var background))
        {
            _status.Text = "Background 格式无效：用 #RRGGBB / #AARRGGBB，或留空";
            return;
        }
        if (!TryParseSize(_formPaddingBox.Text, out var padding))
        {
            _status.Text = "Padding 需为非负数字（像素），或留空";
            return;
        }

        _applyingProperties = true;
        try
        {
            var before = _doc.Clone();
            if (!_doc.IsUserControl)
            {
                var title = _formTitleBox.Text?.Trim();
                if (!string.IsNullOrEmpty(title))
                    _doc.Title = title;
            }
            _doc.Width = Math.Max(160, ParseInt(_formWBox.Text, _doc.Width));
            _doc.Height = Math.Max(120, ParseInt(_formHBox.Text, _doc.Height));
            _doc.Padding = padding;
            _doc.Background = background;
            _formTitle.Text = _doc.IsUserControl ? _doc.ClassName : _doc.Title;
            if (CommitHistoryIfChanged(before))
                Refresh();
        }
        finally
        {
            _applyingProperties = false;
        }
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, _canvas)) return;

        // Tab 顺序模式：空白处不框选、不弹菜单，只接受点击控件设置顺序。
        if (_tabOrderMode)
        {
            e.Handled = true;
            return;
        }

        var kind = e.GetCurrentPoint(_canvas).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.RightButtonPressed)
        {
            var menu = new ContextMenu();
            var paste = new MenuItem { Header = "粘贴", IsEnabled = _clipboard.Count > 0 };
            paste.Click += (_, _) => PasteSelection();
            menu.Items.Add(paste);
            menu.Open(_canvas);
            e.Handled = true;
            return;
        }

        if (kind != PointerUpdateKind.LeftButtonPressed) return;

        // 空白处双击 = 生成/跳转窗体 Load。
        if (e.ClickCount == 2)
        {
            AutoGenerateFormEvent("Load");
            e.Handled = true;
            return;
        }

        _marqueeActive = true;
        _marqueeAdditive = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        _marqueeStart = e.GetPosition(_canvas);
        _marqueeBase.Clear();
        if (_marqueeAdditive)
        {
            _marqueeBase.AddRange(_selection);
        }
        else
        {
            _selection.Clear();
            _primary = -1;
            ApplySelectionVisuals();
        }

        ShowMarquee(_marqueeStart, _marqueeStart);
        e.Pointer.Capture(_canvas);
        e.Handled = true;
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_marqueeActive) return;
        var p = e.GetPosition(_canvas);
        ShowMarquee(_marqueeStart, p);
        SelectInMarquee(_marqueeStart, p);
        e.Handled = true;
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_marqueeActive) return;
        _marqueeActive = false;
        HideMarquee();
        e.Pointer.Capture(null);
        UpdatePropertyFields();
        e.Handled = true;
    }

    private static Rect NormalizeRect(Point a, Point b) => new(
        Math.Min(a.X, b.X),
        Math.Min(a.Y, b.Y),
        Math.Abs(a.X - b.X),
        Math.Abs(a.Y - b.Y));

    private void ShowMarquee(Point a, Point b)
    {
        var rect = NormalizeRect(a, b);
        if (_marqueeRect == null)
        {
            _marqueeRect = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#334C9AFF")),
                BorderBrush = ItemStrokeSelected,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            _canvas.Children.Add(_marqueeRect);
        }

        Canvas.SetLeft(_marqueeRect, rect.X);
        Canvas.SetTop(_marqueeRect, rect.Y);
        _marqueeRect.Width = Math.Max(1, rect.Width);
        _marqueeRect.Height = Math.Max(1, rect.Height);
        _marqueeRect.IsVisible = true;
    }

    private void HideMarquee()
    {
        if (_marqueeRect == null) return;
        _canvas.Children.Remove(_marqueeRect);
        _marqueeRect = null;
    }

    /// <summary>框选：选中与矩形相交的控件；Ctrl 时在已有选择上追加。</summary>
    private void SelectInMarquee(Point a, Point b)
    {
        var rect = NormalizeRect(a, b);
        _selection.Clear();
        foreach (var index in _marqueeBase)
        {
            if (index >= 0 && index < _doc.Count)
                _selection.Add(index);
        }

        var last = -1;
        for (var i = 0; i < _doc.Count; i++)
        {
            var item = _doc[i];
            var itemRect = new Rect(item.Left, item.Top, item.Width, item.Height);
            if (!rect.Intersects(itemRect)) continue;
            _selection.Add(i);
            last = i;
        }

        _primary = last >= 0 ? last : (_selection.Count > 0 ? _selection.Max() : -1);
        ApplySelectionVisuals();
    }

    private void OnItemPressed(int index, Control border, PointerPressedEventArgs e)
    {
        if (_tabOrderMode)
        {
            if (e.GetCurrentPoint(border).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                AssignTabOrder(index);
            e.Handled = true;
            return;
        }

        if (e.GetCurrentPoint(border).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            if (!_selection.Contains(index))
            {
                _selection.Clear();
                _selection.Add(index);
            }
            _primary = index;
            ApplySelectionVisuals();
            UpdatePropertyFields();
            ShowItemContextMenu(border);
            e.Handled = true;
            return;
        }

        // TabControl 顶部页签条：单击直接切换当前页（画布随之显示该页子控件）。
        if (e.ClickCount == 1 && _doc[index].Kind == DesignItemKind.TabControl &&
            e.GetCurrentPoint(border).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            var pos = e.GetPosition(border);
            var page = DesignItemPreview.HitTestTabPage(_doc[index], pos.X, pos.Y);
            if (page >= 0)
            {
                _selection.Clear();
                _selection.Add(index);
                _primary = index;
                if (_doc[index].SelectedIndex != page)
                {
                    var before = _doc.Clone();
                    _doc[index].SelectedIndex = page;
                    CommitHistoryIfChanged(before);
                    var pages = DesignTabPages.GetPages(_doc[index]);
                    _status.Text = "当前页签：" + (page < pages.Count ? pages[page] : page.ToString(CultureInfo.InvariantCulture));
                }
                Refresh();
                e.Handled = true;
                return;
            }
        }

        if (e.ClickCount == 2)
        {
            // 双击也应确保命中的控件被选中（例如在另一个控件附近快速点击时 ClickCount 可能为 2）。
            if (!_selection.Contains(index) || _primary != index)
            {
                _selection.Clear();
                _selection.Add(index);
                _primary = index;
                ApplySelectionVisuals();
                UpdatePropertyFields();
            }
            AutoGenerateEvent(index, _doc[index].Kind);
            e.Handled = true;
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl)
        {
            if (!_selection.Remove(index)) _selection.Add(index);
            _primary = index;
        }
        else if (!_selection.Contains(index))
        {
            _selection.Clear();
            _selection.Add(index);
            _primary = index;
        }
        else
        {
            _primary = index;
        }

        _dragBefore = _doc.Clone();
        _dragMoved = false;
        _dragStart = e.GetPosition(_canvas);
        _dragOrig.Clear();
        foreach (var i in _selection)
        {
            if (i < 0 || i >= _doc.Count) continue;
            // 锁定控件（或含锁定子项的容器）不参与拖动。
            if (DesignLayoutTools.SubtreeContainsLocked(_doc, _doc[i])) continue;
            // 拖动容器时子控件随容器一起平移。
            var end = _doc.SubtreeEnd(i);
            for (var j = i; j < end; j++)
                _dragOrig[j] = (_doc[j].Left, _doc[j].Top);
        }
        _dragPrimaryOrigX = _doc[index].Left;
        _dragPrimaryOrigY = _doc[index].Top;
        _dragActive = _dragOrig.ContainsKey(_primary);
        if (!_dragActive && _doc[index].IsLocked)
            _status.Text = "控件已锁定（右键或属性面板取消 Locked 后拖动）";
        if (_dragActive)
            e.Pointer.Capture(border);
        e.Handled = true;
        ApplySelectionVisuals();
        UpdatePropertyFields();
    }

    private void UpdateDrag(PointerEventArgs e)
    {
        if (_selection.Count == 0 || !_dragOrig.ContainsKey(_primary)) return;
        var p = e.GetPosition(_canvas);
        var dx = p.X - _dragStart.X;
        var dy = p.Y - _dragStart.Y;
        // 拖动阈值：点击时的轻微抖动不移动控件、不触发吸附/对齐参考线，也不污染撤销栈。
        if (!_dragMoved && Math.Abs(dx) < DragThreshold && Math.Abs(dy) < DragThreshold) return;
        if (_primary >= 0 && _primary < _doc.Count && _doc[_primary].Dock != DesignDockStyle.None)
        {
            _status.Text = "Dock 控件由布局定位（将 Dock 设为 None 后可拖动）";
            return;
        }
        var ddx = (int)Math.Round(dx);
        var ddy = (int)Math.Round(dy);
        if (_snap)
        {
            ddx = Snap(_dragPrimaryOrigX + ddx) - _dragPrimaryOrigX;
            ddy = Snap(_dragPrimaryOrigY + ddy) - _dragPrimaryOrigY;
        }

        // 单选拖动：吸附到其他控件的边/中线或画布中心，并画出参考线。
        if (_dragOrig.Count == 1)
            TryAlign(_doc[_primary], ref ddx, ref ddy);

        foreach (var pair in _dragOrig)
        {
            var i = pair.Key;
            if (i < 0 || i >= _doc.Count || i >= _borders.Count) continue;
            if (_doc[i].IsLocked) continue;
            if (_doc[i].Dock != DesignDockStyle.None) continue;
            var left = Math.Max(0, pair.Value.X + ddx);
            var top = Math.Max(0, pair.Value.Y + ddy);
            if (left != pair.Value.X || top != pair.Value.Y)
                _dragMoved = true;
            _doc[i].Left = left;
            _doc[i].Top = top;
        }

        ComputeDisplayBounds();
        for (var i = 0; i < _doc.Count && i < _borders.Count; i++)
        {
            var rect = DisplayRect(i);
            Canvas.SetLeft(_borders[i], rect.X);
            Canvas.SetTop(_borders[i], rect.Y);
        }

        UpdateHandles();
        UpdatePropertyFields();
    }

    /// <summary>拖动结束：按主选控件中心点所在的容器自动改父级（移到窗体 / 移入容器），保持屏幕位置。</summary>
    private void FinishItemDrag()
    {
        var wasActive = _dragActive;
        var moved = _dragMoved;
        var historyBefore = _dragBefore;
        _dragActive = false;
        _dragMoved = false;
        _dragOrig.Clear();
        _dragBefore = null;
        ClearGuides();

        var reparented = false;
        if (wasActive && moved && _doc.Count > 0)
        {
            ComputeDisplayBounds();
            var roots = SelectedRootItems();
            var primaryItem = _primary >= 0 && _primary < _doc.Count ? _doc[_primary] : null;
            var candidates = EligibleParentContainers(roots);
            var moves = new List<(DesignItem Item, DesignItem? Target)>();

            foreach (var root in roots)
            {
                if (root.Dock != DesignDockStyle.None) continue;
                if (DesignLayoutTools.SubtreeContainsLocked(_doc, root)) continue;
                var index = _doc.IndexOf(root);
                if (index < 0) continue;
                var rect = DisplayRect(index);
                var cx = rect.X + rect.W / 2.0;
                var cy = rect.Y + rect.H / 2.0;

                DesignItem? best = null;
                var bestDepth = -1;
                foreach (var container in candidates)
                {
                    var ci = _doc.IndexOf(container);
                    if (ci < 0) continue;
                    var cr = DisplayRect(ci);
                    int x, y, w, h;
                    if (container.Kind == DesignItemKind.GroupBox)
                    {
                        x = cr.X + 8;
                        y = cr.Y + 24;
                        w = Math.Max(0, cr.W - 16);
                        h = Math.Max(0, cr.H - 32);
                    }
                    else if (container.Kind == DesignItemKind.TabControl)
                    {
                        x = cr.X;
                        y = cr.Y + 28;
                        w = cr.W;
                        h = Math.Max(0, cr.H - 28);
                    }
                    else
                    {
                        x = cr.X;
                        y = cr.Y;
                        w = cr.W;
                        h = cr.H;
                    }

                    if (cx < x || cx > x + w || cy < y || cy > y + h)
                        continue;
                    var depth = _doc.GetDepth(ci);
                    if (depth >= bestDepth)
                    {
                        bestDepth = depth;
                        best = container;
                    }
                }

                if (!ReferenceEquals(root.Parent, best))
                    moves.Add((root, best));
            }

            if (moves.Count > 0)
            {
                foreach (var (item, target) in moves)
                {
                    item.TabPageIndex = target is { Kind: DesignItemKind.TabControl }
                        ? TabPageIndexFor(target, target.SelectedIndex)
                        : 0;
                    _doc.Reparent(item, target);
                }
                _selection.Clear();
                foreach (var root in roots)
                {
                    var idx = _doc.IndexOf(root);
                    if (idx >= 0) _selection.Add(idx);
                }
                _primary = primaryItem != null ? _doc.IndexOf(primaryItem) : -1;
                if (_primary < 0 && _selection.Count > 0)
                    _primary = _selection.Max();
                _status.Text = "父容器已更新";
                reparented = true;
            }
        }

        // 跳过纯点击（没有实际移动）时不污染撤销栈。
        if (historyBefore != null && wasActive && moved)
            CommitHistoryIfChanged(historyBefore);

        if (reparented)
        {
            Refresh();
            return;
        }

        UpdateHandles();
        UpdatePropertyFields();
    }

    /// <summary>拖动时寻找 4px 内的对齐线/等间距（其他控件左/中/右、上/中/下、画布中心）。</summary>
    private void TryAlign(DesignItem item, ref int ddx, ref int ddy)
    {
        ClearGuides();
        if (!_snap) return;

        const int threshold = 4;
        var left = _dragPrimaryOrigX + ddx;
        var top = _dragPrimaryOrigY + ddy;
        var snap = DesignSmartGuides.Compute(_doc.Items, _primary, left, top, item.Width, item.Height,
            _doc.Width, _doc.Height, threshold);
        ddx += snap.DeltaX;
        ddy += snap.DeltaY;
        foreach (var guide in snap.Guides)
            AddGuide(guide.Vertical, guide.Position);
        foreach (var spacing in snap.Spacing)
            AddSpacingGuide(spacing);
    }

    private void AddGuide(bool vertical, int position)
    {
        var line = new Border
        {
            Background = GuideBrush,
            IsHitTestVisible = false,
            Width = vertical ? 1 : Math.Max(1, _doc.Width),
            Height = vertical ? Math.Max(1, _doc.Height) : 1,
        };
        Canvas.SetLeft(line, vertical ? position : 0);
        Canvas.SetTop(line, vertical ? 0 : position);
        _canvas.Children.Add(line);
        _guideLines.Add(line);
    }

    /// <summary>画布上的等间距提示：间距线段 + 两端刻度 + 数值徽标。</summary>
    private void AddSpacingGuide(DesignSpacingGuide guide)
    {
        if (guide.Horizontal)
        {
            var x0 = Math.Min(guide.GapStart, guide.GapEnd);
            var x1 = Math.Max(guide.GapStart, guide.GapEnd);
            var line = new Border
            {
                Background = SpacingGuideBrush,
                IsHitTestVisible = false,
                Width = Math.Max(1, x1 - x0),
                Height = 1,
            };
            Canvas.SetLeft(line, x0);
            Canvas.SetTop(line, guide.CrossPosition);
            _canvas.Children.Add(line);
            _guideLines.Add(line);

            foreach (var x in new[] { x0, x1 })
            {
                var tick = new Border
                {
                    Background = SpacingGuideBrush,
                    IsHitTestVisible = false,
                    Width = 1,
                    Height = 7,
                };
                Canvas.SetLeft(tick, x);
                Canvas.SetTop(tick, guide.CrossPosition - 3);
                _canvas.Children.Add(tick);
                _guideLines.Add(tick);
            }

            var badge = MakeSpacingBadge(guide.Gap);
            Canvas.SetLeft(badge, (x0 + x1) / 2.0 - 10);
            Canvas.SetTop(badge, guide.CrossPosition - 22);
            _canvas.Children.Add(badge);
            _guideLines.Add(badge);
        }
        else
        {
            var y0 = Math.Min(guide.GapStart, guide.GapEnd);
            var y1 = Math.Max(guide.GapStart, guide.GapEnd);
            var line = new Border
            {
                Background = SpacingGuideBrush,
                IsHitTestVisible = false,
                Width = 1,
                Height = Math.Max(1, y1 - y0),
            };
            Canvas.SetLeft(line, guide.CrossPosition);
            Canvas.SetTop(line, y0);
            _canvas.Children.Add(line);
            _guideLines.Add(line);

            foreach (var y in new[] { y0, y1 })
            {
                var tick = new Border
                {
                    Background = SpacingGuideBrush,
                    IsHitTestVisible = false,
                    Width = 7,
                    Height = 1,
                };
                Canvas.SetLeft(tick, guide.CrossPosition - 3);
                Canvas.SetTop(tick, y);
                _canvas.Children.Add(tick);
                _guideLines.Add(tick);
            }

            var badge = MakeSpacingBadge(guide.Gap);
            Canvas.SetLeft(badge, guide.CrossPosition + 5);
            Canvas.SetTop(badge, (y0 + y1) / 2.0 - 8);
            _canvas.Children.Add(badge);
            _guideLines.Add(badge);
        }
    }

    private static Border MakeSpacingBadge(int gap) => new()
    {
        Background = new SolidColorBrush(Color.Parse("#DD252526")),
        BorderBrush = SpacingGuideBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(2),
        Padding = new Thickness(3, 0, 3, 0),
        IsHitTestVisible = false,
        Child = new TextBlock
        {
            Text = "=" + gap.ToString(CultureInfo.InvariantCulture),
            FontSize = 10,
            Foreground = SpacingGuideBrush,
        },
    };

    private void ClearGuides()
    {
        foreach (var line in _guideLines)
            _canvas.Children.Remove(line);
        _guideLines.Clear();
    }

    private void UpdateHandles()
    {
        // Tab 顺序模式下不显示尺寸手柄，避免与编号徽标/点击设置冲突。
        if (_tabOrderMode)
        {
            foreach (var set in _handleSets.Values)
                foreach (var handle in set)
                    _canvas.Children.Remove(handle);
            _handleSets.Clear();
            if (_formSelectionRect != null)
                _formSelectionRect.IsVisible = false;
            foreach (var handle in _formHandles)
                handle.IsVisible = false;
            return;
        }

        // 移除不再选中或已锁定的控件手柄（保留正在拖拽的那一套，避免拖动中断）。
        var stale = _handleSets.Keys
            .Where(index => (!_selection.Contains(index) || index >= _doc.Count || _doc[index].IsLocked) && index != _resizeIndex)
            .ToList();
        foreach (var index in stale)
        {
            foreach (var handle in _handleSets[index])
                _canvas.Children.Remove(handle);
            _handleSets.Remove(index);
        }

        // 选中集合里每个控件都显示 8 个手柄；主选控件用手柄区分。
        foreach (var index in _selection)
        {
            if (index < 0 || index >= _doc.Count) continue;
            if (_doc[index].IsLocked) continue;
            if (!_handleSets.ContainsKey(index))
                _handleSets[index] = CreateHandleSet(index);
            PositionHandleSet(index);
        }

        UpdateFormHandles();
    }

    private void PositionHandleSet(int index)
    {
        if (!_handleSets.TryGetValue(index, out var set)) return;
        var rect = DisplayRect(index);
        var primary = index == _primary;
        for (var i = 0; i < set.Length; i++)
        {
            var (x, y) = HandlePosition(rect.X, rect.Y, rect.W, rect.H, i);
            Canvas.SetLeft(set[i], x - 3.5);
            Canvas.SetTop(set[i], y - 3.5);
            set[i].Background = primary ? Brushes.White : HandleFill;
            set[i].BorderBrush = ItemStrokeSelected;
        }
    }

    private Border[] CreateHandleSet(int index)
    {
        var set = new Border[8];
        for (var i = 0; i < 8; i++)
        {
            var kind = i;
            var handle = new Border
            {
                Width = 7,
                Height = 7,
                Background = HandleFill,
                BorderBrush = ItemStrokeSelected,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(1),
            };
            handle.PointerPressed += (_, e) => BeginResize(index, kind, e, handle);
            handle.PointerMoved += (_, e) => { if (_resizeActive) UpdateResize(e); };
            handle.PointerReleased += (_, e) =>
            {
                _resizeActive = false;
                _resizeIndex = -1;
                ClearGuides();
                e.Pointer.Capture(null);
                var before = _resizeBefore;
                _resizeBefore = null;
                if (before != null && CommitHistoryIfChanged(before))
                    _status.Text = "resized";
                UpdatePropertyFields();
                Refresh();
            };
            _canvas.Children.Add(handle);
            set[i] = handle;
        }
        return set;
    }

    private static (double X, double Y) HandlePosition(int x, int y, int width, int height, int handle)
    {
        var left = (double)x;
        var top = (double)y;
        var right = left + width;
        var bottom = top + height;
        var cx = (left + right) / 2;
        var cy = (top + bottom) / 2;
        return handle switch
        {
            0 => (left, top),
            1 => (cx, top),
            2 => (right, top),
            3 => (right, cy),
            4 => (right, bottom),
            5 => (cx, bottom),
            6 => (left, bottom),
            _ => (left, cy),
        };
    }

    private void BeginResize(int index, int handle, PointerPressedEventArgs e, Border source)
    {
        if (index < 0 || index >= _doc.Count) return;
        var item = _doc[index];
        if (item.IsLocked)
        {
            _status.Text = "控件已锁定，无法缩放";
            e.Handled = true;
            return;
        }
        _resizeBefore = _doc.Clone();
        _resizeActive = true;
        _resizeIndex = index;
        _resizeHandle = handle;
        _resizeOrig = (item.Left, item.Top, item.Width, item.Height);
        _resizeStart = e.GetPosition(_canvas);
        e.Pointer.Capture(source);
        e.Handled = true;
    }

    private void UpdateResize(PointerEventArgs e)
    {
        if (_resizeIndex < 0 || _resizeIndex >= _doc.Count) return;
        if (_doc[_resizeIndex].IsLocked) return;
        var p = e.GetPosition(_canvas);
        var dx = (int)Math.Round(p.X - _resizeStart.X);
        var dy = (int)Math.Round(p.Y - _resizeStart.Y);

        var left = _resizeOrig.Left;
        var top = _resizeOrig.Top;
        var right = _resizeOrig.Left + _resizeOrig.Width;
        var bottom = _resizeOrig.Top + _resizeOrig.Height;

        var west = _resizeHandle is 0 or 6 or 7;
        var east = _resizeHandle is 2 or 3 or 4;
        var north = _resizeHandle is 0 or 1 or 2;
        var south = _resizeHandle is 4 or 5 or 6;

        if (west) left += dx;
        if (east) right += dx;
        if (north) top += dy;
        if (south) bottom += dy;

        if (_snap)
        {
            if (west) left = Snap(left);
            if (east) right = Snap(right);
            if (north) top = Snap(top);
            if (south) bottom = Snap(bottom);
        }

        left = Math.Max(0, left);
        top = Math.Max(0, top);
        if (right - left < 16)
        {
            if (west) left = right - 16;
            else right = left + 16;
        }
        if (bottom - top < 12)
        {
            if (north) top = bottom - 12;
            else bottom = top + 12;
        }

        var item = _doc[_resizeIndex];
        item.Left = left;
        item.Top = top;
        item.Width = right - left;
        item.Height = bottom - top;

        ComputeDisplayBounds();
        if (_resizeIndex < _borders.Count)
        {
            var border = _borders[_resizeIndex];
            var rect = DisplayRect(_resizeIndex);
            border.Width = rect.W;
            border.Height = rect.H;
            Canvas.SetLeft(border, rect.X);
            Canvas.SetTop(border, rect.Y);
        }

        UpdateHandles();
        UpdatePropertyFields();
    }

    private int Snap(int value)
    {
        if (!_snap || _grid <= 0) return value;
        var half = _grid / 2;
        return (value + half) / _grid * _grid;
    }

    private void OnHierarchySelectionChanged()
    {
        if (_syncing) return;
        var index = _hierarchy.SelectedIndex;
        // 0 = 窗体根节点（清空控件选择）；其余为控件 (index - 1)。
        if (index <= 0 || index - 1 >= _doc.Count) { ClearSelection(); return; }
        _selection.Clear();
        _selection.Add(index - 1);
        _primary = index - 1;
        var before = _doc.Clone();
        if (EnsureAncestorTabsShowSelection(_doc[_primary]))
        {
            CommitHistoryIfChanged(before);
            Refresh();
            return;
        }
        ApplySelectionVisuals();
        UpdatePropertyFields();
    }

    private void ClearSelection()
    {
        _selection.Clear();
        _primary = -1;
        ApplySelectionVisuals();
        _syncing = true;
        _hierarchy.SelectedIndex = -1;
        _syncing = false;
        UpdatePropertyFields();
    }

    private void ApplySelectionVisuals()
    {
        for (var i = 0; i < _borders.Count; i++)
        {
            var selected = _selection.Contains(i);
            _borders[i].IsSelected = selected;
            _borders[i].InvalidateVisual();
        }

        // 同步文档大纲高亮（窗体根 = 0，控件 = index + 1）。
        _syncing = true;
        var target = _primary >= 0 && _primary < _doc.Count ? _primary + 1 : 0;
        if (_hierarchy.SelectedIndex != target)
            _hierarchy.SelectedIndex = target;
        _syncing = false;

        UpdateHandles();
    }

    private static (double X, double Y) EightPos(int w, int h, int handle)
    {
        var right = (double)w;
        var bottom = (double)h;
        var cx = right / 2;
        var cy = bottom / 2;
        return handle switch
        {
            0 => (0, 0),
            1 => (cx, 0),
            2 => (right, 0),
            3 => (right, cy),
            4 => (right, bottom),
            5 => (cx, bottom),
            6 => (0, bottom),
            _ => (0, cy),
        };
    }

    private void CreateFormHandles()
    {
        for (var i = 0; i < 8; i++)
        {
            var kind = i;
            var handle = new Border
            {
                Width = 8,
                Height = 8,
                Background = Brushes.White,
                BorderBrush = ItemStrokeSelected,
                BorderThickness = new Thickness(1),
            };
            handle.PointerPressed += (_, e) => BeginFormResize(kind, e, handle);
            handle.PointerMoved += (_, e) => { if (_formResizeActive) UpdateFormResize(e); };
            handle.PointerReleased += (_, e) =>
            {
                _formResizeActive = false;
                e.Pointer.Capture(null);
                var before = _formResizeBefore;
                _formResizeBefore = null;
                if (before != null) CommitHistoryIfChanged(before);
                _status.Text = $"{_doc.Width} × {_doc.Height}";
                Refresh();
            };
            _formHandleLayer?.Children.Add(handle);
            _formHandles.Add(handle);
        }
    }

    /// <summary>窗体根节点选中时，在窗体四周显示 8 个尺寸手柄（像 VS 设计器）。</summary>
    private void UpdateFormHandles()
    {
        if (_formHandleLayer == null || _formSurface == null) return;

        var w = _doc.Width;
        var h = _doc.Height + TitleBarHeight;
        _formHandleLayer.Width = w;
        _formHandleLayer.Height = h;

        var formSelected = _primary < 0;
        // 边框粗细保持不变（1px），选中状态只换颜色 + 显示手柄/选中框，避免布局位移。
        _formSurface.BorderBrush = formSelected
            ? ItemStrokeSelected
            : new SolidColorBrush(Color.Parse("#7A7A7A"));
        _formSurface.BorderThickness = new Thickness(1);

        if (_formSelectionRect != null)
        {
            _formSelectionRect.Width = w;
            _formSelectionRect.Height = h;
            Canvas.SetLeft(_formSelectionRect, 0);
            Canvas.SetTop(_formSelectionRect, 0);
            _formSelectionRect.IsVisible = formSelected;
        }

        for (var i = 0; i < _formHandles.Count; i++)
        {
            var (x, y) = EightPos(w, h, i);
            Canvas.SetLeft(_formHandles[i], x - 4);
            Canvas.SetTop(_formHandles[i], y - 4);
            _formHandles[i].IsVisible = formSelected;
        }
    }

    private void BeginFormResize(int handle, PointerPressedEventArgs e, Border source)
    {
        if (_formSurface == null) return;
        _formResizeBefore = _doc.Clone();
        _formResizeActive = true;
        _formResizeHandle = handle;
        _formResizeOrig = (_doc.Width, _doc.Height);
        _formResizeStart = e.GetPosition(_formSurface);
        e.Pointer.Capture(source);
        e.Handled = true;
    }

    private void UpdateFormResize(PointerEventArgs e)
    {
        if (_formSurface == null) return;
        var p = e.GetPosition(_formSurface);
        var dx = (int)Math.Round(p.X - _formResizeStart.X);
        var dy = (int)Math.Round(p.Y - _formResizeStart.Y);

        var w = _formResizeOrig.Width;
        var h = _formResizeOrig.Height;
        var west = _formResizeHandle is 0 or 6 or 7;
        var east = _formResizeHandle is 2 or 3 or 4;
        var north = _formResizeHandle is 0 or 1 or 2;
        var south = _formResizeHandle is 4 or 5 or 6;

        if (west) w -= dx;
        if (east) w += dx;
        if (north) h -= dy;
        if (south) h += dy;

        if (_snap)
        {
            w = Snap(w);
            h = Snap(h);
        }

        _doc.Width = Math.Max(160, w);
        _doc.Height = Math.Max(120, h);
        _canvas.Width = _doc.Width;
        _canvas.Height = _doc.Height;
        UpdateFormHandles();
        _status.Text = $"{_doc.Width} × {_doc.Height}";
    }

    private static int ParseInt(string? text, int fallback) =>
        int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
}

/// <summary>
/// 设计器独立窗口宿主（菜单“打开窗体设计器”/`--designer` 启动参数用）。
/// IDE 内正常以 <see cref="DesignerView"/> 标签页承载，不再弹窗。
/// </summary>
public sealed class DesignerWindow : Window
{
    public DesignerWindow(string? designFilePath = null)
    {
        Title = "窗体设计器 (.Design.co)";
        Width = 1040;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var view = new DesignerView(designFilePath);
        // 工具栏在画布列顶部、缩放在画布列底部，窗口本身只承载设计器。
        Content = view;
    }
}
