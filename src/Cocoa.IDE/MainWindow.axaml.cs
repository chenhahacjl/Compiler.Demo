using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Cocoa.Build;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.IDE.Controls;
using Cocoa.IDE.Docking;
using Cocoa.IDE.Services;
using Cocoa.IDE.ViewModels;
using System.ComponentModel;
using System.Text.RegularExpressions;

namespace Cocoa.IDE;

public partial class MainWindow : Window
{
    private MainViewModel ViewModel => (MainViewModel)DataContext!;

    /// <summary>M6：启动参数（命令行传入的解决方案/文件路径），由 App 创建窗口前赋值。</summary>
    public static string[] StartupPaths { get; set; } = Array.Empty<string>();

    /// <summary>R9.25：全部工具窗口定义（中央文档区固定不可停靠）。</summary>
    private static readonly DockItemDefinition[] DockDefinitions =
    {
        new("explorer", "解决方案资源管理器", DockSide.Left, 0, true, true),
        new("toolbox", "工具箱", DockSide.Left, 1),
        new("properties", "属性", DockSide.Right, 0, true, true),
        new("outline", "大纲", DockSide.Right, 1),
        new("output", "输出", DockSide.Bottom, 0, true, true),
        new("errors", "错误列表", DockSide.Bottom, 1),
        new("locals", "局部变量", DockSide.Bottom, 2),
        new("callstack", "调用栈", DockSide.Bottom, 3),
        new("breakpoints", "断点", DockSide.Bottom, 4),
        new("watch", "监视", DockSide.Bottom, 5),
        new("bookmarks", "书签", DockSide.Bottom, 6),
        new("search", "查找结果", DockSide.Bottom, 7),
        new("immediate", "立即窗口", DockSide.Bottom, 8),
        new("todo", "任务列表", DockSide.Bottom, 9),
    };

    /// <summary>旧底部页签索引 → 停靠工具窗口 id（ShowBottomTab 兼容映射）。</summary>
    private static readonly string[] BottomDockIds =
    {
        "output", "errors", "locals", "callstack", "breakpoints",
        "watch", "bookmarks", "search", "immediate", "todo",
    };

    private bool _closingConfirmed;
    private readonly DockLayout _dockModel;
    private readonly DockHost _dock;
    private readonly ContentControl _toolboxHost = new()
    {
        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
    };
    private Control? _toolboxPlaceholder;
    private bool _syncingDockMenu;

    /// <summary>当前活动标签对应的设计器（非设计器标签为 null）。</summary>
    private Design.DesignerView? _activeDesigner;

    /// <summary>上次挂载 Tab 顺序事件的设计器（切换标签时解绑旧设计器）。</summary>
    private Design.DesignerView? _tabOrderDesigner;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();

        // R9.25：创建自研停靠外壳并恢复上次布局（工具窗口位置/显隐/活动页签/四侧尺寸）。
        _dockModel = new DockLayout(DockDefinitions, SettingsService.Current.Settings.DockLayout);
        _dock = new DockHost(_dockModel);
        SetupDockShell();

        // R9.26：可扩展主工具栏（恢复显隐/排序/外部工具，订阅变化自动保存）。
        SetupToolbar();

        // R9.27：可自定义键位（恢复覆盖并动态构建 Window.KeyBindings）。
        SetupKeybindings();

        // 双击在隧道阶段拦截 PointerPressed(ClickCount=2)：窗体/设计器/源码行直接打开，
        // 不再传给 TreeViewItem 的默认双击展开。容器行继续用默认展开/折叠。
        SolutionTree.AddHandler(InputElement.PointerPressedEvent, OnTreePointerDoubleClick,
            RoutingStrategies.Tunnel, handledEventsToo: true);

        // 主窗口绑定共享 ViewModel 的标签集合
        Pane.AttachTabs(ViewModel.EditorTabs);
        IdeOutline.OutlineNavigateRequested += node => ViewModel.Outline.NavigateTo(node);

        // 编辑器内容变化 → 实时诊断
        Pane.TextEdited += tab => ViewModel.EditorTextChanged(tab);

        // 光标位置 → 状态栏
        Pane.CaretMoved += tab => ViewModel.StatusBar.CursorPosition = $"Ln {tab.CursorLine}, Col {tab.CursorColumn}";

        // 标签拖出 → 独立浮动窗口
        Pane.TabDetached += OnTabDetached;
        Pane.BookmarkNavigateRequested += NavigateBookmark;
        Pane.SearchResultsUpdated += () =>
        {
            ShowBottomTab(7);
            var firstMatch = ViewModel.Search.Rows.FirstOrDefault(r => r.IsMatch);
            if (firstMatch != null)
                SearchResultsListBox.SelectedItem = firstMatch;
            else if (ViewModel.Search.Rows.Count > 0)
                SearchResultsListBox.SelectedIndex = 0;
        };

        // 编辑命令 → 转发到编辑器
        ViewModel.EditActionRequested += action =>
        {
            switch (action)
            {
                case "Undo": Pane.EditUndo(); break;
                case "Redo": Pane.EditRedo(); break;
                case "Cut": Pane.EditCut(); break;
                case "Copy": Pane.EditCopy(); break;
                case "Paste": Pane.EditPaste(); break;
                case "SelectAll": Pane.EditSelectAll(); break;
                case "Find": Pane.ShowFind(); break;
                case "FindInFiles":
                    ShowBottomTab(7);
                    GlobalSearchBox.Focus();
                    GlobalSearchBox.SelectAll();
                    break;
                case "ReplaceInFiles":
                    ShowBottomTab(7);
                    GlobalReplaceBox.Focus();
                    GlobalReplaceBox.SelectAll();
                    break;
                case "QuickOpen":
                    _ = ShowQuickOpenAsync();
                    break;
                case "GoToLine":
                    _ = ShowGoToLineAsync();
                    break;
                case "ToggleBookmark":
                    ToggleBookmarkAtCaret();
                    break;
                case "NextBookmark":
                    NavigateBookmark(1);
                    break;
                case "PreviousBookmark":
                    NavigateBookmark(-1);
                    break;
                case "ToggleBreakpoint":
                    Pane.ToggleBreakpointAtCaret();
                    break;
            }
        };

        // F12 跳转定义
        Pane.NavigationRequested += target =>
        {
            if (target == null) return;
            ViewModel.RecordActiveNavigationPoint();

            // 若目标文件已在某窗口打开则激活并在该窗口定位，否则在主窗口打开
            var existing = ViewModel.FindOpenTabViewModel(target.FilePath);
            if (existing != null)
            {
                EditorTabsRegistry.RequestNavigate(existing, target.Line, target.Column);
            }
            else
            {
                ViewModel.OpenFile(target.FilePath);
                var tab = ViewModel.EditorTabs.ActiveTab;
                if (tab != null)
                    Pane.NavigateTo(tab, target.Line, target.Column);
            }
        };

        ViewModel.Output.CopyRequested += async text =>
        {
            var clipboard = Clipboard;
            if (clipboard != null)
                await clipboard.SetTextAsync(text);
        };

        ViewModel.FileActivated += path =>
        {
            OnActiveTabChanged();
            RefreshActiveBreakpoints();
            RefreshActiveBookmarks();
        };

        // M7：断点边距 → 服务；服务断点变化 → 编辑器边距；调试暂停 → 打开并高亮
        Pane.BreakpointToggled += line =>
        {
            var tab = ViewModel.EditorTabs.ActiveTab;
            if (tab is { IsVirtual: false, IsDesigner: false })
                ViewModel.DebuggerService.ToggleBreakpoint(tab.FilePath, line);
        };
        ViewModel.DebuggerService.BreakpointsChanged += _ => RefreshActiveBreakpoints();
        ViewModel.Bookmarks.Changed += _ => RefreshActiveBookmarks();
        ViewModel.DebuggerService.Resumed += () => Pane.SetCurrentDebugLine(null);
        ViewModel.DebuggerService.Exited += () => Pane.SetCurrentDebugLine(null);
        ViewModel.DebugPausedAt += NavigateDebug;
        ViewModel.PropertiesAddReferenceRequested += props => _ = AddReferenceToPropertiesAsync(props);
        ViewModel.EditorTabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorTabsViewModel.ActiveTab))
            {
                RefreshActiveBreakpoints();
                RefreshActiveBookmarks();
            }
        };

        // 错误列表等请求定位：若标签在本窗口则定位
        EditorTabsRegistry.NavigateRequested += (tab, line, col) =>
        {
            if (ViewModel.EditorTabs.Tabs.Contains(tab))
                Pane.NavigateTo(tab, line, col);
        };

        // 树右键：新建文件 / 移除
        ViewModel.SolutionTree.NewFileRequested += node => NewFileIn(node);
        ViewModel.SolutionTree.RemoveRequested += node => RemoveNode(node);

        // 树双击/右键 → 窗体设计器
        ViewModel.SolutionTree.DesignerRequested += OpenDesignerFile;
        ViewModel.DesignerRequested += OpenDesignerFile;

        // 设计器内 F7 → 打开对应窗体代码
        Pane.DesignerCodeRequested += codePath => ViewModel.OpenFile(codePath);

        // 设计器标签保存：Ctrl+S / 菜单保存必须交给设计器写 .Design.co（不能写空的 tab.Content）。
        ViewModel.DesignerSaveRequested += tab =>
        {
            if (ViewModel.EditorTabs.Tabs.Contains(tab))
                Pane.SaveDesignerTab(tab);
        };

        // 设计器双击控件/事件 → 打开代码并定位到处理器
        Pane.DesignerCodeNavigateRequested += OnDesignerCodeNavigate;

        // 右侧栏改为共享宿主：普通标签显示 IDE 属性/大纲，设计器标签切换为设计器检查器，
        // 外层列宽、分隔条和主题外壳只有一份（不再隐藏列宽归零）。R9.25 起由右侧停靠工具窗口承载。
        Pane.ActiveDesignerChanged += designer =>
        {
            var hadDesigner = _activeDesigner != null;
            _activeDesigner = designer;
            ShowInspectorContent(designer);
            UpdateToolboxHost(designer);
            if (designer != null && !hadDesigner && _dockModel.IsVisible("toolbox") &&
                _dockModel.ActiveItem(DockSide.Left)?.Id == "explorer")
            {
                _dockModel.Activate("toolbox");
            }
            else if (designer == null && hadDesigner && _dockModel.IsVisible("explorer") &&
                     _dockModel.ActiveItem(DockSide.Left)?.Id == "toolbox")
            {
                _dockModel.Activate("explorer");
            }
            ViewTabOrderItem.IsEnabled = designer != null;
            ViewTabOrderItem.IsChecked = designer?.IsTabOrderMode == true;
            if (_tabOrderDesigner != null && !ReferenceEquals(_tabOrderDesigner, designer))
                _tabOrderDesigner.TabOrderModeChanged -= OnDesignerTabOrderModeChanged;
            _tabOrderDesigner = designer;
            if (designer != null)
            {
                designer.RefreshToolbox();
                // 点完自动退出时同步菜单勾选状态。
                designer.TabOrderModeChanged -= OnDesignerTabOrderModeChanged;
                designer.TabOrderModeChanged += OnDesignerTabOrderModeChanged;
            }
        };

        // 输出自动滚动到底部（按过滤后的可见行）
        ViewModel.Output.FilteredLines.CollectionChanged += (_, _) =>
        {
            if (ViewModel.Output.IsAutoScroll && OutputList.ItemCount > 0)
                OutputList.ScrollIntoView(OutputList.ItemCount - 1);
        };

        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
    }

    /// <summary>M6：窗口首次显示后按启动参数打开，或弹出「最近/固定项目」窗口。</summary>
    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        Opened -= OnWindowOpened;

        if (StartupPaths.Length > 0)
        {
            foreach (var path in StartupPaths)
            {
                if (File.Exists(path))
                    ViewModel.OpenRecentPath(path);
            }
            return;
        }

        // R9.28：优先恢复上次会话（解决方案 + 标签组/标签），有恢复内容时不再弹启动窗口。
        if (TryRestoreEditorSession())
            return;

        if (SettingsService.Current.Settings.ShowStartDialog && !ViewModel.SolutionTree.HasSolution)
            await ViewModel.ShowStartupDialogAsync();
    }

    // ─── 菜单/工具栏：退出、视图显隐、项目、帮助 ───

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();

    private void OnOpenFormDesigner(object? sender, RoutedEventArgs e)
    {
        // 选中窗体/设计器文件时直接打开对应设计器；否则开空白设计器。
        var designPath = SolutionTree.SelectedItem is TreeNodeViewModel node
            ? (SolutionTreeViewModel.IsDesignerFile(node)
                ? node.FullPath
                : SolutionTreeViewModel.FindDesignerFile(node))
            : null;
        OpenDesignerFile(designPath);
    }

    /// <summary>打开窗体设计器标签页；path 为 `.Design.co`（null 时开空白文档）。</summary>
    private void OpenDesignerFile(string? path)
    {
        ViewModel.EditorTabs.OpenDesigner(path ?? "Form1.Design.co");
    }

    /// <summary>视图 &gt; Tab 顺序：等价于设计器工具栏上的开关（VS WinForms 行为）。</summary>
    private void OnToggleTabOrder(object? sender, RoutedEventArgs e)
    {
        if (_activeDesigner == null)
        {
            ViewTabOrderItem.IsChecked = false;
            return;
        }

        _activeDesigner.ToggleTabOrderMode();
        ViewTabOrderItem.IsChecked = _activeDesigner.IsTabOrderMode;
    }

    private void OnDesignerTabOrderModeChanged()
    {
        ViewTabOrderItem.IsChecked = _activeDesigner?.IsTabOrderMode == true;
    }

    /// <summary>设计器双击：打开 `X.co` 并定位到指定处理器函数。</summary>
    private void OnDesignerCodeNavigate(string path, string memberName)
    {
        ViewModel.OpenFile(path);
        var tab = ViewModel.EditorTabs.ActiveTab;
        if (tab == null || !string.Equals(tab.FilePath, path, StringComparison.OrdinalIgnoreCase))
            return;

        var marker = "function " + memberName + "(";
        var index = tab.Content.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
            return;

        var line = 1;
        for (var i = 0; i < index; i++)
        {
            if (tab.Content[i] == '\n')
                line++;
        }

        Pane.NavigateTo(tab, line, 1);
    }

    private async void OnOptionsClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new OptionsDialog();
        await dialog.ShowDialog<bool?>(this);
    }

    private void OnToggleExplorer(object? sender, RoutedEventArgs e)
        => SetDockItemVisible("explorer", ViewExplorerItem.IsChecked == true);

    private void OnToggleToolbox(object? sender, RoutedEventArgs e)
        => SetDockItemVisible("toolbox", ViewToolboxItem.IsChecked == true);

    private void OnResetDockLayout(object? sender, RoutedEventArgs e) => _dockModel.Reset();

    private void SetDockItemVisible(string id, bool visible)
    {
        if (_syncingDockMenu) return;
        if (visible) _dockModel.Show(id);
        else _dockModel.Hide(id);
    }

    /// <summary>R9.25：从 DockStash 移出 XAML 面板并注册为停靠工具窗口；中央 Pane 固定为文档区。</summary>
    private void SetupDockShell()
    {
        DockStash.Children.Clear();

        _toolboxPlaceholder = CreateToolboxPlaceholder();
        _toolboxHost.Content = _toolboxPlaceholder;

        _dock.Register("explorer", ExplorerPanel);
        _dock.Register("toolbox", _toolboxHost);
        _dock.Register("properties", PropertiesPanel);
        _dock.Register("outline", OutlinePanel);
        _dock.Register("output", OutputPanel);
        _dock.Register("errors", ErrorsPanel);
        _dock.Register("locals", LocalsPanel);
        _dock.Register("callstack", CallStackListBox);
        _dock.Register("breakpoints", BreakpointsPanel);
        _dock.Register("watch", WatchPanel);
        _dock.Register("bookmarks", BookmarksPanel);
        _dock.Register("search", SearchPanel);
        _dock.Register("immediate", ImmediatePanel);
        _dock.Register("todo", TodoPanel);
        _dock.Center = Pane;
        ShellHost.Children.Add(_dock);

        _dockModel.Changed += OnDockLayoutChanged;
        SyncDockMenuChecks();
    }

    private static Control CreateToolboxPlaceholder()
    {
        var text = new TextBlock
        {
            Text = "打开窗体设计器后，这里显示可添加的控件工具箱。\n也可以拖动“工具箱”页签停靠到其他侧，或关闭后从“视图”菜单重新打开。",
            FontSize = IdeMetrics.BodyFontSize,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(12, 10),
        };
        ThemeBrushes.Bind(text, TextBlock.ForegroundProperty, "SubtleTextBrush");
        return text;
    }

    private void UpdateToolboxHost(Design.DesignerView? designer)
    {
        if (designer != null)
        {
            if (!ReferenceEquals(_toolboxHost.Content, designer.Toolbox))
                _toolboxHost.Content = designer.Toolbox;
        }
        else if (_toolboxPlaceholder != null && !ReferenceEquals(_toolboxHost.Content, _toolboxPlaceholder))
        {
            _toolboxHost.Content = _toolboxPlaceholder;
        }
    }

    private void OnDockLayoutChanged()
    {
        SyncDockMenuChecks();
        SaveDockLayout();
    }

    private void SyncDockMenuChecks()
    {
        _syncingDockMenu = true;
        try
        {
            ViewExplorerItem.IsChecked = _dockModel.IsVisible("explorer");
            ViewToolboxItem.IsChecked = _dockModel.IsVisible("toolbox");
            ViewPropertiesItem.IsChecked = _dockModel.IsVisible("properties");
            ViewOutlineItem.IsChecked = _dockModel.IsVisible("outline");
            ViewOutputItem.IsChecked = _dockModel.IsVisible("output");
            ViewErrorItem.IsChecked = _dockModel.IsVisible("errors");
        }
        finally
        {
            _syncingDockMenu = false;
        }
    }

    private void SaveDockLayout()
    {
        SettingsService.Current.Settings.DockLayout = _dockModel.ToState();
        SettingsService.Current.Save();
    }

    /// <summary>按活动标签切换右侧属性/大纲两个工具窗口内容，保留外层面板列宽与显隐开关。</summary>
    private void ShowInspectorContent(Design.DesignerView? designer)
    {
        if (designer != null)
        {
            if (!ReferenceEquals(DesignerPropertiesHost.Content, designer.PropertiesInspector))
                DesignerPropertiesHost.Content = designer.PropertiesInspector;
            if (!ReferenceEquals(DesignerOutlineHost.Content, designer.OutlineInspector))
                DesignerOutlineHost.Content = designer.OutlineInspector;
            DesignerPropertiesHost.IsVisible = true;
            DesignerOutlineHost.IsVisible = true;
            IdeProperties.IsVisible = false;
            IdeOutline.IsVisible = false;
        }
        else
        {
            DesignerPropertiesHost.IsVisible = false;
            DesignerPropertiesHost.Content = null;
            DesignerOutlineHost.IsVisible = false;
            DesignerOutlineHost.Content = null;
            IdeProperties.IsVisible = true;
            IdeOutline.IsVisible = true;
        }
    }

    private void OnToggleProperties(object? sender, RoutedEventArgs e)
        => SetDockItemVisible("properties", ViewPropertiesItem.IsChecked == true);

    private void OnToggleOutline(object? sender, RoutedEventArgs e)
        => SetDockItemVisible("outline", ViewOutlineItem.IsChecked == true);

    private void OnToggleErrors(object? sender, RoutedEventArgs e)
        => SetDockItemVisible("errors", ViewErrorItem.IsChecked == true);

    private void OnToggleOutput(object? sender, RoutedEventArgs e)
        => SetDockItemVisible("output", ViewOutputItem.IsChecked == true);

    private async void OnProjectAddExistingFile(object? sender, RoutedEventArgs e)
    {
        var node = SolutionTree.SelectedItem as TreeNodeViewModel;
        await AddExistingItemsToProjectAsync(node);
    }

    private void OnProjectRemoveFile(object? sender, RoutedEventArgs e)
    {
        if (SolutionTree.SelectedItem is TreeNodeViewModel { IsSource: true } node)
            RemoveNode(node);
    }

    private void OnAboutClick(object? sender, RoutedEventArgs e)
    {
        var about = new Window
        {
            Title = "关于 Cocoa IDE",
            Width = 640,
            Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrushes.Brush("PanelBrush"),
            Content = new TextBlock
            {
                Margin = new Avalonia.Thickness(IdeMetrics.DialogPadding),
                FontSize = IdeMetrics.BodyFontSize,
                Foreground = ThemeBrushes.Brush("TextBrush"),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = CocoaBranding.Logo + "\n" + "Cocoa IDE\n\n基于 Avalonia 11 + Cocoa 编译器内核的类 Visual Studio 桌面 IDE。\n"
                       + "支持解决方案/项目管理、语法着色、实时诊断、补全/Hover/F12、构建运行。",
            },
        };
        _ = about.ShowDialog(this);
    }

    private void OnErrorSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ErrorListBox.SelectedItem is ErrorListRowViewModel { Item: { } item })
            ViewModel.Properties.ShowError(item);
    }

    // ─── M7 调试 UI ───

    private void RefreshActiveBreakpoints()
    {
        var tab = ViewModel.EditorTabs.ActiveTab;
        if (tab is not { IsVirtual: false, IsDesigner: false })
        {
            Pane.SetBreakpoints(Array.Empty<int>(), Array.Empty<int>());
            return;
        }

        var infos = ViewModel.DebuggerService.GetBreakpointInfos(tab.FilePath);
        Pane.SetBreakpoints(
            infos.Where(b => b.IsEnabled).Select(b => b.Line),
            infos.Where(b => !b.IsEnabled).Select(b => b.Line));
    }

    private void RefreshActiveBookmarks()
    {
        var tab = ViewModel.EditorTabs.ActiveTab;
        Pane.SetBookmarks(tab is { IsVirtual: false, IsDesigner: false }
            ? ViewModel.Bookmarks.GetLines(tab.FilePath)
            : Array.Empty<int>());
    }

    private void NavigateDebug(string file, int line)
    {
        ViewModel.OpenFile(file);
        var tab = ViewModel.EditorTabs.ActiveTab;
        if (tab != null && string.Equals(tab.FilePath, file, StringComparison.OrdinalIgnoreCase))
        {
            Pane.NavigateTo(tab, line, 1);
            Pane.SetCurrentDebugLine(line);
        }
        // 调试暂停时切到底部「局部变量」页，便于立刻查看当前帧变量。
        ShowBottomTab(2);
        if (CallStackListBox.SelectedIndex != 0)
            CallStackListBox.SelectedIndex = 0;
        else
            ViewModel.SelectDebugFrame(0);
    }

    private void OnCallStackSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CallStackListBox.SelectedIndex < 0) return;
        if (ViewModel.DebuggerService.State != Cocoa.CodeGen.Interpreter.DebugExecutionState.Paused) return;
        var frame = ViewModel.SelectDebugFrame(CallStackListBox.SelectedIndex);
        if (frame?.FilePath == null || frame.Line <= 0) return;

        var tab = ViewModel.EditorTabs.ActiveTab;
        if (tab == null || !string.Equals(tab.FilePath, frame.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            ViewModel.OpenFile(frame.FilePath);
            tab = ViewModel.EditorTabs.ActiveTab;
        }
        if (tab != null && string.Equals(tab.FilePath, frame.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            Pane.NavigateTo(tab, frame.Line, 1);
            Pane.SetCurrentDebugLine(frame.Line);
        }
    }

    // ─── R9.16：底部面板 / 断点 / 监视 / 书签 / 全局查找替换 ───

    private void ShowBottomTab(int index)
    {
        if (index < 0 || index >= BottomDockIds.Length) return;
        _dockModel.Show(BottomDockIds[index]);
    }

    private void OnShowBreakpointsPanel(object? sender, RoutedEventArgs e) => ShowBottomTab(4);
    private void OnShowWatchPanel(object? sender, RoutedEventArgs e) => ShowBottomTab(5);
    private void OnShowBookmarksPanel(object? sender, RoutedEventArgs e) => ShowBottomTab(6);
    private void OnShowSearchPanel(object? sender, RoutedEventArgs e) => ShowBottomTab(7);
    private void OnShowImmediatePanel(object? sender, RoutedEventArgs e) => ShowBottomTab(8);

    private void OnShowTodoPanel(object? sender, RoutedEventArgs e)
    {
        ViewModel.RefreshTodoTasks();
        ShowBottomTab(9);
        if (ViewModel.TodoItems.Count > 0)
            TodoListBox.SelectedIndex = 0;
    }

    private void OnTodoRefreshClick(object? sender, RoutedEventArgs e) => ViewModel.RefreshTodoTasks();

    private void OnTodoDoubleTapped(object? sender, RoutedEventArgs e) => NavigateSelectedTodo();

    private void OnTodoGotoClick(object? sender, RoutedEventArgs e) => NavigateSelectedTodo();

    private void NavigateSelectedTodo()
    {
        if (TodoListBox.SelectedItem is TodoItemViewModel item)
            ViewModel.NavigateToLocation(item.FilePath, item.Line, item.Column);
    }

    /// <summary>底部列表右键：先把右键命中的条目设为选中项，让 ContextMenu 操作作用于该项。</summary>
    private void OnPanelListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (!e.GetCurrentPoint(list).Properties.IsRightButtonPressed) return;

        var current = e.Source as Visual;
        while (current != null && current is not ListBoxItem)
            current = current.GetVisualParent();
        if (current is ListBoxItem { DataContext: { } dataContext })
            list.SelectedItem = dataContext;
    }

    private BreakpointItemViewModel? SelectedBreakpoint => BreakpointsListBox.SelectedItem as BreakpointItemViewModel;

    private void OnBreakpointGotoClick(object? sender, RoutedEventArgs e) => NavigateSelectedBreakpoint();

    private void OnBreakpointDoubleTapped(object? sender, RoutedEventArgs e) => NavigateSelectedBreakpoint();

    private void NavigateSelectedBreakpoint()
    {
        if (SelectedBreakpoint is not { } bp) return;
        ViewModel.NavigateToLocation(bp.FilePath, bp.Line);
    }

    private async void OnBreakpointConditionClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedBreakpoint is not { } bp) return;
        var input = await ShowTextInputAsync("断点条件",
            $"{bp.Location}\n条件表达式（留空表示无条件，例如 i > 3 或 name == \"abc\"）：",
            bp.Condition ?? "");
        if (input == null) return;
        ViewModel.SetBreakpointCondition(bp, input);
        ViewModel.StatusBar.StatusText = string.IsNullOrWhiteSpace(input)
            ? $"已清除条件：{bp.Location}"
            : $"已设置条件：{bp.Location}（{input}）";
    }

    private void OnBreakpointRemoveClick(object? sender, RoutedEventArgs e)
        => ViewModel.RemoveBreakpoint(SelectedBreakpoint);

    private void OnBreakpointClearClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.ClearBreakpoints();
        ViewModel.StatusBar.StatusText = "已清除所有断点";
    }

    // ─── R9.31：断点命中条件 / 日志断点 / 异常设置 ───

    private async void OnBreakpointHitConditionClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedBreakpoint is not { } bp) return;
        var input = await ShowTextInputAsync("断点命中条件",
            $"{bp.Location}\n仅在命中达到指定次数时暂停（如 >= 5、== 3、% 2；纯数字等价于 >= N；留空清除）：",
            bp.HitCondition ?? "");
        if (input == null) return;
        if (!ViewModel.ValidateHitCondition(input, out var error))
        {
            await ShowMessageAsync("断点命中条件", error ?? "命中条件无效");
            return;
        }
        ViewModel.SetBreakpointHitCondition(bp, input);
        ViewModel.StatusBar.StatusText = string.IsNullOrWhiteSpace(input)
            ? $"已清除命中条件：{bp.Location}"
            : $"已设置命中条件：{bp.Location}（{input}）";
    }

    private async void OnBreakpointLogMessageClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedBreakpoint is not { } bp) return;
        var input = await ShowTextInputAsync("日志断点消息",
            $"{bp.Location}\n日志断点消息（用 {{表达式}} 插值，如 i={{i}}；输出到输出面板且不暂停；留空恢复普通断点）：",
            bp.LogMessage ?? "");
        if (input == null) return;
        ViewModel.SetBreakpointLogMessage(bp, input);
        ViewModel.StatusBar.StatusText = string.IsNullOrWhiteSpace(input)
            ? $"已清除日志消息：{bp.Location}"
            : $"已设置日志断点：{bp.Location}（{input}）";
    }

    private void OnBreakpointResetHitCountClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedBreakpoint is not { } bp) return;
        ViewModel.ResetHitCount(bp);
        ViewModel.StatusBar.StatusText = $"已重置命中计数：{bp.Location}";
    }

    private async void OnDebugExceptionSettings(object? sender, RoutedEventArgs e)
    {
        var dialog = new ExceptionSettingsDialog(ViewModel.DebuggerService.ExceptionSettings);
        var ok = await dialog.ShowDialog<bool?>(this);
        if (ok == true && dialog.Result != null)
            ViewModel.ApplyExceptionSettings(dialog.Result);
    }

    private async void OnDebugHitCondition(object? sender, RoutedEventArgs e)
    {
        if (!TryGetActiveTextLocation(out var file, out var line))
        {
            await ShowMessageAsync("断点命中条件", "请先打开源文件并把光标定位到要设置断点的行");
            return;
        }
        EnsureBreakpointAt(file, line);
        var existing = ViewModel.FindBreakpoint(file, line);
        var input = await ShowTextInputAsync("断点命中条件",
            $"{Path.GetFileName(file)}({line})\n命中条件（如 >= 5、== 3、% 2；纯数字等价于 >= N；留空清除）：",
            existing?.HitCondition ?? "");
        if (input == null) return;
        if (!ViewModel.ValidateHitCondition(input, out var error))
        {
            await ShowMessageAsync("断点命中条件", error ?? "命中条件无效");
            return;
        }
        ViewModel.DebuggerService.SetBreakpointHitCondition(file, line, input);
        ViewModel.StatusBar.StatusText = string.IsNullOrWhiteSpace(input)
            ? $"已清除命中条件：{Path.GetFileName(file)}({line})"
            : $"已设置命中条件：{Path.GetFileName(file)}({line})（{input}）";
    }

    private async void OnDebugLogPoint(object? sender, RoutedEventArgs e)
    {
        if (!TryGetActiveTextLocation(out var file, out var line))
        {
            await ShowMessageAsync("日志断点", "请先打开源文件并把光标定位到要设置断点的行");
            return;
        }
        EnsureBreakpointAt(file, line);
        var existing = ViewModel.FindBreakpoint(file, line);
        var input = await ShowTextInputAsync("日志断点消息",
            $"{Path.GetFileName(file)}({line})\n日志断点消息（用 {{表达式}} 插值，如 i={{i}}；输出到输出面板且不暂停；留空恢复普通断点）：",
            existing?.LogMessage ?? "");
        if (input == null) return;
        ViewModel.DebuggerService.SetBreakpointLogMessage(file, line, input);
        ViewModel.StatusBar.StatusText = string.IsNullOrWhiteSpace(input)
            ? $"已清除日志消息：{Path.GetFileName(file)}({line})"
            : $"已设置日志断点：{Path.GetFileName(file)}({line})（{input}）";
    }

    private void EnsureBreakpointAt(string file, int line)
    {
        if (ViewModel.FindBreakpoint(file, line) == null)
            ViewModel.SetConditionalBreakpoint(file, line, null);
    }

    private void OnDebugResetHitCounts(object? sender, RoutedEventArgs e)
    {
        ViewModel.ResetAllHitCounts();
        ViewModel.StatusBar.StatusText = "已重置所有断点命中计数";
    }

    private void OnFindReferencesClick(object? sender, RoutedEventArgs e) => Pane.FindReferencesAtCaret();

    private void OnPeekDefinitionClick(object? sender, RoutedEventArgs e) => Pane.ShowPeekDefinition();

    private async void OnRenameSymbolClick(object? sender, RoutedEventArgs e) => await Pane.RenameSymbolAtCaretAsync();

    private void OnCommentSelectionClick(object? sender, RoutedEventArgs e) => Pane.CommentSelection();

    private void OnUncommentSelectionClick(object? sender, RoutedEventArgs e) => Pane.UncommentSelection();

    private void OnFormatDocumentClick(object? sender, RoutedEventArgs e) => Pane.FormatDocument();

    private void OnToggleBreakOnFirstChance(object? sender, RoutedEventArgs e)
        => ViewModel.BreakOnFirstChanceExceptions = !ViewModel.BreakOnFirstChanceExceptions;

    private void OnImmediateKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        EvaluateImmediateFromBox();
        e.Handled = true;
    }

    private void OnImmediateEvaluateClick(object? sender, RoutedEventArgs e) => EvaluateImmediateFromBox();

    private void OnImmediateClearClick(object? sender, RoutedEventArgs e) => ViewModel.ClearImmediate();

    private void EvaluateImmediateFromBox()
    {
        var expression = ImmediateInputBox.Text;
        if (string.IsNullOrWhiteSpace(expression)) return;
        ViewModel.EvaluateImmediate(expression);
        ImmediateInputBox.Text = "";
        var last = ViewModel.ImmediateHistory.LastOrDefault();
        if (last != null) ImmediateHistoryListBox.ScrollIntoView(last);
    }

    private async void OnDebugConditionalBreakpoint(object? sender, RoutedEventArgs e)
    {
        if (!TryGetActiveTextLocation(out var file, out var line))
        {
            await ShowMessageAsync("条件断点", "请先打开源文件并把光标定位到要设置断点的行");
            return;
        }

        var existing = ViewModel.FindBreakpoint(file, line);
        var input = await ShowTextInputAsync("条件断点",
            $"{Path.GetFileName(file)}({line})\n条件表达式（留空表示无条件）：",
            existing?.Condition ?? "");
        if (input == null) return;
        ViewModel.SetConditionalBreakpoint(file, line, input);
        ViewModel.StatusBar.StatusText = string.IsNullOrWhiteSpace(input)
            ? $"已设置断点：{Path.GetFileName(file)}({line})"
            : $"已设置条件断点：{Path.GetFileName(file)}({line})（{input}）";
    }

    private bool TryGetActiveTextLocation(out string file, out int line)
    {
        var tab = ViewModel.EditorTabs.ActiveTab;
        if (tab is { IsVirtual: false, IsDesigner: false })
        {
            file = tab.FilePath;
            line = Math.Max(1, Pane.CaretLine);
            return true;
        }
        file = "";
        line = 0;
        return false;
    }

    // ─── 监视窗口 ───

    private void OnWatchAddClick(object? sender, RoutedEventArgs e) => AddWatchFromBox();

    private void OnWatchExpressionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddWatchFromBox();
        e.Handled = true;
    }

    private void AddWatchFromBox()
    {
        var expression = WatchExpressionBox.Text?.Trim();
        if (string.IsNullOrEmpty(expression)) return;
        ViewModel.AddWatch(expression);
        WatchExpressionBox.Text = "";
    }

    private void OnWatchRemoveClick(object? sender, RoutedEventArgs e)
        => ViewModel.RemoveWatch(WatchListBox.SelectedItem as WatchItemViewModel);

    private void OnWatchClearClick(object? sender, RoutedEventArgs e) => ViewModel.ClearWatches();

    private async void OnWatchDoubleTapped(object? sender, RoutedEventArgs e)
        => await EditSelectedWatchAsync();

    private async void OnWatchEditClick(object? sender, RoutedEventArgs e)
        => await EditSelectedWatchAsync();

    private async Task EditSelectedWatchAsync()
    {
        if (WatchListBox.SelectedItem is not WatchItemViewModel item) return;
        var input = await ShowTextInputAsync("编辑监视表达式",
            "表达式（局部变量、字面量、比较/逻辑运算、.Length/.Count）：",
            item.Expression);
        if (input == null) return;
        if (!ViewModel.UpdateWatchExpression(item, input))
            await ShowMessageAsync("编辑监视表达式", "表达式不能为空");
        else
            ViewModel.StatusBar.StatusText = $"已更新监视表达式：{item.Expression}";
    }

    // ─── 书签窗口 ───

    private void OnBookmarkToggleClick(object? sender, RoutedEventArgs e) => ToggleBookmarkAtCaret();

    private void ToggleBookmarkAtCaret()
    {
        if (!TryGetActiveTextLocation(out var file, out var line)) return;
        ViewModel.ToggleBookmark(file, line);
    }

    private void NavigateBookmark(int direction)
    {
        TryGetActiveTextLocation(out var file, out var line);
        var entry = ViewModel.FindAdjacentBookmark(string.IsNullOrEmpty(file) ? null : file, line, direction);
        if (entry == null)
        {
            ViewModel.StatusBar.StatusText = "没有书签";
            return;
        }
        ViewModel.NavigateToLocation(entry.FilePath, entry.Line);
    }

    private void OnBookmarkGotoClick(object? sender, RoutedEventArgs e) => NavigateSelectedBookmark();

    private void OnBookmarkDoubleTapped(object? sender, RoutedEventArgs e) => NavigateSelectedBookmark();

    private void NavigateSelectedBookmark()
    {
        if (BookmarksListBox.SelectedItem is BookmarkItemViewModel item)
            ViewModel.NavigateToLocation(item.FilePath, item.Line);
    }

    private void OnBookmarkRemoveClick(object? sender, RoutedEventArgs e)
        => ViewModel.RemoveBookmark(BookmarksListBox.SelectedItem as BookmarkItemViewModel);

    private void OnBookmarkClearClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.ClearBookmarks();
        ViewModel.StatusBar.StatusText = "已清除所有书签";
    }

    // ─── 全局查找替换 / 快速打开 ───

    private void OnGlobalSearchClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.RunGlobalSearch();
    }

    private void OnGlobalSearchClearClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.Search.ClearResults();
    }

    private async void OnGlobalReplaceAllClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.Search.SearchText))
        {
            ViewModel.RunGlobalSearch();
            return;
        }

        ViewModel.RunGlobalSearch();
        if (ViewModel.Search.Results.Count == 0)
        {
            await ShowMessageAsync("替换全部", ViewModel.Search.StatusText.Length > 0
                ? ViewModel.Search.StatusText
                : "未找到匹配项");
            return;
        }

        var matchCount = ViewModel.Search.Results.Count;
        var fileCount = ViewModel.Search.Results.Select(r => r.FilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var confirm = await ShowConfirmAsync("替换全部",
            $"将在当前范围替换 {matchCount} 处匹配（{fileCount} 个文件）。\n\n" +
            "已打开的文件会立即更新内容并保留未保存标记；未打开的文件将直接写入磁盘。是否继续？",
            "替换全部", "取消");
        if (!confirm) return;

        var (replaced, files, error) = ViewModel.ReplaceAllGlobalSearch();
        if (error != null)
        {
            ViewModel.Output.AppendLine("error: 替换失败：" + error);
            ViewModel.StatusBar.StatusText = "替换失败：" + error;
            await ShowMessageAsync("替换全部", "替换失败：" + error);
            return;
        }

        var message = $"已替换 {replaced} 处，共 {files} 个文件";
        ViewModel.StatusBar.StatusText = message;
        ViewModel.Output.AppendLine(message);
    }

    private void OnSearchResultDoubleTapped(object? sender, RoutedEventArgs e)
        => NavigateSelectedSearchResult();

    private void OnSearchResultGotoClick(object? sender, RoutedEventArgs e)
        => NavigateSelectedSearchResult();

    private void NavigateSelectedSearchResult()
    {
        if (SearchResultsListBox.SelectedItem is not SearchResultRowViewModel row) return;
        if (row.IsGroupHeader)
        {
            ViewModel.Search.ToggleGroup(row.FilePath);
            return;
        }
        if (row.Match is { } item)
            ViewModel.NavigateToLocation(item.FilePath, item.Line, item.Column);
    }

    private async void OnSearchResultReplaceClick(object? sender, RoutedEventArgs e)
        => await ReplaceSelectedSearchResultAsync();

    private async Task ReplaceSelectedSearchResultAsync()
    {
        if (SearchResultsListBox.SelectedItem is not SearchResultRowViewModel { Match: { } item })
        {
            await ShowMessageAsync("替换选中", "请先在查找结果列表中选择一条匹配");
            return;
        }

        var (replaced, error) = ViewModel.ReplaceSelectedGlobalSearchResult(item);
        if (error != null)
        {
            await ShowMessageAsync("替换选中", "替换失败：" + error);
            return;
        }
        if (replaced)
        {
            var message = $"已替换：{item.Location}";
            ViewModel.StatusBar.StatusText = message;
            ViewModel.Output.AppendLine(message);
        }
    }

    private async Task ShowGoToLineAsync()
    {
        if (!TryGetActiveTextLocation(out var file, out var currentLine))
        {
            await ShowMessageAsync("转到行", "请先打开源文件");
            return;
        }

        var input = await ShowTextInputAsync("转到行", "行号（从 1 开始；超出范围会定位到文件末尾）：", currentLine.ToString());
        if (input == null) return;
        if (!int.TryParse(input.Trim(), out var line) || line < 1)
        {
            await ShowMessageAsync("转到行", "请输入有效的行号（≥1）");
            return;
        }

        ViewModel.NavigateToLocation(file, line, 1);
    }

    private async Task ShowQuickOpenAsync()
    {
        var files = ViewModel.GetQuickOpenFiles();
        if (files.Count == 0)
        {
            await ShowMessageAsync("快速打开", "当前没有可打开的文件");
            return;
        }

        var dialog = new QuickOpenDialog(files, ViewModel.QuickOpenBaseDirectory,
            ViewModel.GetQuickOpenRecentPaths());
        var path = await dialog.ShowDialog<string?>(this);
        if (string.IsNullOrEmpty(path)) return;

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".cosln" or ".coproj")
            ViewModel.OpenRecentPath(path);
        else
            ViewModel.OpenPreviewFile(path); // R9.28：快速打开使用预览标签，编辑/保存/再次打开后固定
    }

    // ─── 项目引用 / 启动参数 / 项目属性菜单 ───

    private async Task AddReferenceToPropertiesAsync(ProjectPropertiesViewModel props)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "添加引用",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("引用（程序集/项目）") { Patterns = new[] { "*.coa", "*.dll", "*.coproj" } },
                new FilePickerFileType("Cocoa 程序集") { Patterns = new[] { "*.coa" } },
                new FilePickerFileType("程序集") { Patterns = new[] { "*.dll" } },
                new FilePickerFileType("Cocoa 项目") { Patterns = new[] { "*.coproj" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } },
            },
        });

        var changed = false;
        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is not { } path) continue;
            if (path.EndsWith(".coproj", StringComparison.OrdinalIgnoreCase))
            {
                if (ViewModel.SolutionTree.AddProjectReferenceByPath(props.ProjectFilePath, path, out var error))
                {
                    changed = true;
                    ViewModel.Output.AppendLine($"已添加项目引用：{Path.GetFileNameWithoutExtension(path)}");
                }
                else
                {
                    ViewModel.Output.AppendLine("error: 添加项目引用失败：" + error);
                }
            }
            else
            {
                if (ProjectFileService.AddReference(props.ProjectFilePath, path, out var error))
                {
                    changed = true;
                    ViewModel.Output.AppendLine($"已添加引用：{Path.GetFileName(path)}");
                }
                else
                {
                    ViewModel.Output.AppendLine("error: 添加引用失败：" + error);
                }
            }
        }

        if (changed)
        {
            ViewModel.SolutionTree.Refresh();
            props.NotifyReferencesChanged();
        }
    }

    private CocoaProjectFile? ResolveProjectForMenu()
    {
        if (SolutionTree.SelectedItem is TreeNodeViewModel node)
        {
            var byNode = ViewModel.SolutionTree.ResolveProject(node);
            if (byNode != null && node.Kind != NodeKind.Solution) return byNode;
        }
        var tab = ViewModel.EditorTabs.ActiveTab;
        if (tab is { IsVirtual: false, IsDesigner: false })
        {
            var byFile = ViewModel.SolutionTree.ResolveProjectForFile(tab.FilePath);
            if (byFile != null) return byFile;
        }
        return ViewModel.SolutionTree.CurrentProject ?? ViewModel.SolutionTree.Projects.FirstOrDefault();
    }

    private async void OnProjectAddProjectReference(object? sender, RoutedEventArgs e)
    {
        var project = ResolveProjectForMenu();
        if (project == null)
        {
            await ShowMessageAsync("添加项目引用", "请先打开项目或解决方案并选中目标项目");
            return;
        }
        await AddProjectReferenceInteractiveAsync(project);
    }

    private async void OnCtxAddProjectReference(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is not { } node) return;
        var project = ViewModel.SolutionTree.ResolveProject(node);
        if (project == null) return;
        await AddProjectReferenceInteractiveAsync(project);
    }

    private async Task AddProjectReferenceInteractiveAsync(CocoaProjectFile project)
    {
        var candidates = ViewModel.SolutionTree.Projects
            .Where(p => !string.Equals(p.FilePath, project.FilePath, StringComparison.OrdinalIgnoreCase))
            .Where(p => p.Output != ProjectOutputFormat.Executable)
            .Select(p => (Label: $"{p.Name}（{p.Output}）", Path: p.FilePath))
            .ToList();
        if (candidates.Count == 0)
        {
            await ShowMessageAsync("添加项目引用",
                "当前解决方案中没有可引用的类库/程序集项目。\n可在解决方案资源管理器右键项目 → 添加 → 引用…，选择 .coproj 或 .coa/.dll 文件。");
            return;
        }

        var dialog = new ProjectPickerDialog(candidates);
        var selected = await dialog.ShowDialog<string?>(this);
        if (string.IsNullOrEmpty(selected)) return;

        if (ViewModel.SolutionTree.AddProjectReferenceByPath(project.FilePath, selected, out var error))
        {
            ViewModel.Output.AppendLine($"已添加项目引用：{Path.GetFileNameWithoutExtension(selected)}");
            ViewModel.StatusBar.StatusText = $"已添加项目引用：{Path.GetFileNameWithoutExtension(selected)}";
            ViewModel.EditorTabs.ReloadProjectProperties(project.FilePath);
        }
        else
        {
            ViewModel.Output.AppendLine("error: 添加项目引用失败：" + error);
            await ShowMessageAsync("添加项目引用", "添加失败：" + error);
        }
    }

    private async void OnProjectStartArguments(object? sender, RoutedEventArgs e)
    {
        var project = ViewModel.TryResolveStartupProjectForEdit();
        if (project == null)
        {
            await ShowMessageAsync("启动参数", "当前没有可用的项目");
            return;
        }

        var initial = ProjectFileService.GetStartArguments(project.FilePath);
        var input = await ShowTextInputAsync("启动参数",
            $"项目：{project.Name}\n命令行参数（留空清除；保存在 {Path.GetFileName(project.FilePath)}.user）：",
            initial);
        if (input == null) return;
        if (ProjectFileService.SetStartArguments(project.FilePath, input, out var error))
        {
            ViewModel.StatusBar.StatusText = string.IsNullOrWhiteSpace(input)
                ? $"已清除启动参数：{project.Name}"
                : $"已保存启动参数：{project.Name}";
            ViewModel.EditorTabs.ReloadProjectProperties(project.FilePath);
        }
        else
        {
            await ShowMessageAsync("启动参数", "保存失败：" + error);
        }
    }

    private void OnProjectPropertiesMenu(object? sender, RoutedEventArgs e)
    {
        var project = ResolveProjectForMenu();
        if (project == null) return;
        ViewModel.EditorTabs.OpenProjectProperties(project);
        ViewModel.StatusBar.StatusText = $"项目属性：{project.Name}";
    }

    /// <summary>右键菜单：优先取菜单项 Tag，其次 DataContext，最后回退当前选中节点。</summary>
    private TreeNodeViewModel? CtxNode(object? sender) =>
        (sender as Avalonia.Controls.MenuItem)?.Tag as TreeNodeViewModel
        ?? (sender as Avalonia.Controls.MenuItem)?.DataContext as TreeNodeViewModel
        ?? _ctxNode
        ?? SolutionTree.SelectedItem as TreeNodeViewModel;

    private TreeNodeViewModel? _ctxNode;

    /// <summary>右键命中树节点：记录该节点（整行任意位置均可）；空白处清空。</summary>
    private void OnSolutionTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        _ctxNode = FindTreeViewItem(e.Source)?.DataContext as TreeNodeViewModel;
        if (_ctxNode != null)
            SolutionTree.SelectedItem = _ctxNode;
    }

    private static TreeViewItem? FindTreeViewItem(object? source)
    {
        var current = source as Visual;
        while (current != null)
        {
            if (current is TreeViewItem item) return item;
            current = current.GetVisualParent();
        }
        return null;
    }

    /// <summary>打开右键菜单时按节点类型动态构建条目；分隔符只插入在可见分组之间。</summary>
    private void OnNodeContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu) return;

        var node = _ctxNode;
        if (node == null)
        {
            e.Cancel = true; // 空白处不弹菜单
            return;
        }

        menu.Items.Clear();
        var groups = new List<List<Control>>();

        if (node.IsBuildable)
            groups.Add(new() { Item("生成", OnCtxBuild), Item("重新生成", OnCtxRebuild), Item("清理", OnCtxClean) });

        if (node.IsProject)
        {
            var setStartup = Item("设为启动项目", OnCtxSetStartup);
            setStartup.IsEnabled = ViewModel.SolutionTree.ResolveProject(node)?.Output == ProjectOutputFormat.Executable;
            groups.Add(new() { setStartup, Item("运行", OnCtxRun), Item("调试", OnCtxDebug) });
        }

        if (node.CanAdd)
        {
            var add = new MenuItem { Header = "添加(_A)" };
            if (node.CanCreateFile)
            {
                add.Items.Add(Item("新建窗体…", OnCtxNewForm));
                add.Items.Add(Item("新建用户控件…", OnCtxNewUserControl));
                add.Items.Add(Item("新建项…", OnCtxNewFile));
                add.Items.Add(Item("现有项…", OnCtxAddExistingItem));
            }
            if (node.IsProjectOrDependencies)
            {
                if (add.Items.Count > 0) add.Items.Add(new Separator());
                add.Items.Add(Item("引用…", OnCtxAddReference));
                add.Items.Add(Item("项目引用…", OnCtxAddProjectReference));
            }
            if (node.IsSolution)
            {
                if (add.Items.Count > 0) add.Items.Add(new Separator());
                add.Items.Add(Item("新建项目…", OnCtxAddNewProject));
                add.Items.Add(Item("现有项目…", OnCtxAddExistingProject));
            }
            if (add.Items.Count > 0) groups.Add(new() { add });
        }

        var fileGroup = new List<Control>();
        if (node.IsSource)
        {
            fileGroup.Add(Item("打开", OnCtxOpen));
            if (SolutionTreeViewModel.IsDesignerFile(node) || SolutionTreeViewModel.FindDesignerFile(node) != null)
                fileGroup.Add(Item("查看设计器", OnCtxOpenDesigner));
            var canEditFile = node.FullPath != null && File.Exists(node.FullPath) &&
                              node.Name.EndsWith(".co", StringComparison.OrdinalIgnoreCase);
            var renameItem = Item("重命名…", OnCtxRename);
            renameItem.IsEnabled = canEditFile;
            fileGroup.Add(renameItem);
            var deleteItem = Item("删除", OnCtxDelete);
            deleteItem.IsEnabled = canEditFile;
            fileGroup.Add(deleteItem);
            fileGroup.Add(Item("从项目中移除", OnCtxRemove));
        }
        if (node.IsProject) fileGroup.Add(Item("从解决方案中移除", OnCtxRemoveProject));
        if (node.IsReferenceNode) fileGroup.Add(Item("移除引用", OnCtxRemoveReference));
        if (fileGroup.Count > 0) groups.Add(fileGroup);

        if (node.HasPath)
            groups.Add(new() { Item("在资源管理器中显示", OnCtxShowInExplorer), Item("复制完整路径", OnCtxCopyPath) });

        groups.Add(new() { Item("属性", OnCtxProperties) });

        for (var i = 0; i < groups.Count; i++)
        {
            if (i > 0) menu.Items.Add(new Separator());
            foreach (var item in groups[i]) menu.Items.Add(item);
        }
    }

    private MenuItem Item(string header, EventHandler<RoutedEventArgs> handler)
    {
        var item = new MenuItem { Header = header, Tag = _ctxNode };
        item.Click += handler;
        return item;
    }

    private void OnCtxOpen(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { IsSource: true, FullPath: not null } node)
            ViewModel.OpenFile(node.FullPath);
    }

    private void OnCtxOpenDesigner(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is not { } node) return;
        var path = SolutionTreeViewModel.IsDesignerFile(node)
            ? node.FullPath
            : SolutionTreeViewModel.FindDesignerFile(node);
        if (path != null)
            OpenDesignerFile(path);
    }

    private void OnCtxShowInExplorer(object? sender, RoutedEventArgs e)
    {
        CtxNode(sender)?.ShowInExplorer();
    }

    private void OnCtxCopyPath(object? sender, RoutedEventArgs e)
    {
        CtxNode(sender)?.CopyFullPath();
    }

    private void OnCtxProperties(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node)
            ShowProperties(node);
    }

    /// <summary>项目节点 → 打开项目属性页；其它节点 → 右侧属性面板。</summary>
    private void ShowProperties(TreeNodeViewModel node)
    {
        if (node.IsProject)
            ViewModel.OpenProjectProperties(node);
        else
            ViewModel.ShowNodeProperties(node);
    }

    private void OnCtxNewFile(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node)
            ViewModel.SolutionTree.RequestNewFile(node);
    }

    private static bool IsValidIdentifier(string name) =>
        name.Length > 0 &&
        (char.IsLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static string NormalizeClassName(string? input)
    {
        var name = input?.Trim() ?? "";
        if (name.EndsWith(".Design.co", StringComparison.OrdinalIgnoreCase))
            name = name[..^".Design.co".Length].Trim();
        else if (name.EndsWith(".co", StringComparison.OrdinalIgnoreCase))
            name = name[..^".co".Length].Trim();
        return name;
    }

    private static string BuildFormCode(string name) =>
        CocoaBranding.SourceHeader +
        "using System\n" +
        "using System.UI\n" +
        "using System.UI.Controls\n" +
        "\n" +
        $"public partial class {name} extends Window\n" +
        "{\n" +
        "    public constructor()\n" +
        "    {\n" +
        "        InitializeComponent()\n" +
        "    }\n" +
        "}\n";

    private static string BuildUserControlCode(string name) =>
        CocoaBranding.SourceHeader +
        "using System\n" +
        "using System.UI\n" +
        "using System.UI.Controls\n" +
        "\n" +
        $"public partial class {name} extends UserControl\n" +
        "{\n" +
        "    public constructor()\n" +
        "    {\n" +
        "        InitializeComponent()\n" +
        "    }\n" +
        "}\n";

    /// <summary>新建窗体：生成 `Name.co`（extends Window）+ `Name.Design.co` 并直接打开设计器。</summary>
    private async void OnCtxNewForm(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is not { } node) return;
        var dir = ViewModel.SolutionTree.DirectoryFor(node);
        if (dir == null) return;

        var input = await ShowTextInputAsync("新建窗体", "类名（例如 MainForm）");
        var name = NormalizeClassName(input);
        if (name.Length == 0) return;

        if (!IsValidIdentifier(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            await ShowMessageAsync("新建窗体", "类名必须是合法的 Co 标识符（字母/下划线开头，仅含字母数字下划线）");
            return;
        }

        var codePath = Path.Combine(dir, name + ".co");
        var designPath = Path.Combine(dir, name + ".Design.co");
        if (File.Exists(codePath) || File.Exists(designPath))
        {
            await ShowMessageAsync("新建窗体", "同名文件已存在");
            return;
        }

        var doc = new Design.DesignDocument
        {
            ClassName = name,
            Title = name,
            Width = 800,
            Height = 600,
        };

        try
        {
            File.WriteAllText(codePath, BuildFormCode(name));
            File.WriteAllText(designPath, Design.DesignCodec.Write(doc));
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("新建窗体", "创建失败：" + ex.Message);
            return;
        }

        ViewModel.SolutionTree.AddSourceToProject(node, codePath);
        ViewModel.SolutionTree.AddSourceToProject(node, designPath);
        OpenDesignerFile(designPath);
        ViewModel.StatusBar.StatusText = $"已新建窗体：{name}";
    }

    /// <summary>新建 UserControl：生成 `Name.co`（extends UserControl）+ `Name.Design.co` 并打开设计器。</summary>
    private async void OnCtxNewUserControl(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is not { } node) return;
        var dir = ViewModel.SolutionTree.DirectoryFor(node);
        if (dir == null) return;

        var input = await ShowTextInputAsync("新建用户控件", "类名（例如 MyWidget）");
        var name = NormalizeClassName(input);
        if (name.Length == 0) return;

        if (!IsValidIdentifier(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            await ShowMessageAsync("新建用户控件", "类名必须是合法的 Co 标识符（字母/下划线开头，仅含字母数字下划线）");
            return;
        }

        var codePath = Path.Combine(dir, name + ".co");
        var designPath = Path.Combine(dir, name + ".Design.co");
        if (File.Exists(codePath) || File.Exists(designPath))
        {
            await ShowMessageAsync("新建用户控件", "同名文件已存在");
            return;
        }

        var doc = new Design.DesignDocument
        {
            ClassName = name,
            Title = name,
            IsUserControl = true,
            Width = 240,
            Height = 160,
        };

        try
        {
            File.WriteAllText(codePath, BuildUserControlCode(name));
            File.WriteAllText(designPath, Design.DesignCodec.Write(doc));
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("新建用户控件", "创建失败：" + ex.Message);
            return;
        }

        ViewModel.SolutionTree.AddSourceToProject(node, codePath);
        ViewModel.SolutionTree.AddSourceToProject(node, designPath);
        OpenDesignerFile(designPath);
        ViewModel.StatusBar.StatusText = $"已新建用户控件：{name}";
    }

    private async void OnCtxRename(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node)
            await RenameNodeAsync(node);
    }

    private async void OnCtxDelete(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node)
            await DeleteNodeAsync(node);
    }

    private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (SolutionTree.SelectedItem is not TreeNodeViewModel node)
            return;
        if (node.Kind != NodeKind.Source) return;
        if (e.Key == Key.F2)
        {
            e.Handled = true;
            await RenameNodeAsync(node);
        }
        else if (e.Key == Key.Delete)
        {
            e.Handled = true;
            await DeleteNodeAsync(node);
        }
    }

    /// <summary>把 partial class / 设计文件 Title 中与旧文件名对应的类名同步改成新名字。</summary>
    private static string ReplacePartialClassName(string text, string oldName, string newName)
    {
        if (string.IsNullOrEmpty(text) || string.Equals(oldName, newName, StringComparison.Ordinal))
            return text;
        if (!IsValidIdentifier(oldName) || !IsValidIdentifier(newName))
            return text;

        var classPattern = @"\bpartial\s+class\s+" + Regex.Escape(oldName) + @"\b";
        var replaced = Regex.Replace(text, classPattern, "partial class " + newName);
        var titlePattern = @"(?m)^(\s*Title\s*=\s*)" + Regex.Escape("\"" + oldName + "\"");
        replaced = Regex.Replace(replaced, titlePattern, m => m.Groups[1].Value + "\"" + newName + "\"");
        // 同步设计器文件头注释中的文件名（X.Design.co / X.co），避免重命名后仍提示旧文件名。
        var escaped = Regex.Escape(oldName);
        replaced = Regex.Replace(replaced, @"(?m)^\s*//.*$", line =>
        {
            var value = line.Value.Replace(oldName + ".Design.co", newName + ".Design.co", StringComparison.Ordinal);
            return Regex.Replace(value, @"\b" + escaped + @"\.co\b", newName + ".co");
        });
        return replaced;
    }

    /// <summary>重命名源文件（窗体节点会连同 .Design.co 成对重命名并同步类名与 .coproj 显式包含项）。</summary>
    private async Task RenameNodeAsync(TreeNodeViewModel node)
    {
        if (node.Kind != NodeKind.Source || string.IsNullOrEmpty(node.FullPath) || !File.Exists(node.FullPath))
            return;

        var oldPath = Path.GetFullPath(node.FullPath);
        var dir = Path.GetDirectoryName(oldPath);
        if (dir == null) return;
        var isDesign = SolutionTreeViewModel.IsDesignerFile(node);
        if (!isDesign && !node.Name.EndsWith(".co", StringComparison.OrdinalIgnoreCase))
        {
            await ShowMessageAsync("重命名", "仅支持重命名 .co 源文件");
            return;
        }

        var oldBase = isDesign ? node.Name[..^".Design.co".Length] : node.Name[..^".co".Length];
        var oldCodePath = Path.Combine(dir, oldBase + ".co");
        var oldDesignPath = Path.Combine(dir, oldBase + ".Design.co");
        var hasOwnerForm = isDesign &&
                           node.Parent is { Kind: NodeKind.Source } parentForm &&
                           string.Equals(parentForm.Name, oldBase + ".co", StringComparison.OrdinalIgnoreCase) &&
                           parentForm.FullPath != null && File.Exists(parentForm.FullPath);
        var isFormPair = isDesign ? hasOwnerForm : File.Exists(oldDesignPath);
        var title = isFormPair ? "重命名窗体" : "重命名文件";
        var prompt = isFormPair
            ? "新窗体名（不含扩展名；将同时重命名 .co 与 .Design.co 并同步类名）"
            : isDesign
                ? "新设计器文件名（不含 .Design.co）"
                : "新源文件名（不含 .co）";

        var input = await ShowTextInputAsync(title, prompt, oldBase);
        var newBase = NormalizeClassName(input);
        if (newBase.Length == 0 || string.Equals(newBase, oldBase, StringComparison.Ordinal))
            return;
        if (newBase.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            newBase.Contains('/') || newBase.Contains('\\') ||
            newBase is "." or ".." || newBase.EndsWith('.'))
        {
            await ShowMessageAsync(title, "文件名包含非法字符");
            return;
        }
        if (isFormPair && !IsValidIdentifier(newBase))
        {
            await ShowMessageAsync(title, "窗体名必须是合法的 Co 标识符（字母/下划线开头，仅含字母数字下划线）");
            return;
        }

        var newCodePath = Path.Combine(dir, newBase + ".co");
        var newDesignPath = Path.Combine(dir, newBase + ".Design.co");
        var moves = new List<(string OldPath, string NewPath)>();
        if (isFormPair)
        {
            if (File.Exists(oldCodePath)) moves.Add((oldCodePath, newCodePath));
            if (File.Exists(oldDesignPath)) moves.Add((oldDesignPath, newDesignPath));
        }
        else if (isDesign)
        {
            moves.Add((oldPath, newDesignPath));
        }
        else
        {
            moves.Add((oldPath, newCodePath));
        }
        if (moves.Count == 0) return;
        if (moves.Any(m => File.Exists(m.NewPath) &&
                           !string.Equals(m.NewPath, m.OldPath, StringComparison.OrdinalIgnoreCase)))
        {
            await ShowMessageAsync(title, "目标文件已存在");
            return;
        }

        var affectedPaths = moves.Select(m => m.OldPath).ToList();
        var hasUnsaved = ViewModel.EditorTabs.Tabs.Any(t =>
            !t.IsVirtual && t.IsModified && affectedPaths.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase));
        if (hasUnsaved)
        {
            var save = await ShowConfirmAsync(title,
                "以下文件有未保存的更改，重命名前是否先保存？\n\n" + string.Join("\n", affectedPaths),
                "保存并重命名", "取消");
            if (!save) return;
            await ViewModel.SaveTabsForPathsAsync(affectedPaths);
        }

        // 记录打开状态并关闭旧标签（设计器视图也随集合移除而释放）。
        var oldTextOpen = new HashSet<string>(
            ViewModel.EditorTabs.Tabs
                .Where(t => !t.IsVirtual && !t.IsDesigner && affectedPaths.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase))
                .Select(t => t.FilePath),
            StringComparer.OrdinalIgnoreCase);
        var oldDesignOpen = new HashSet<string>(
            ViewModel.EditorTabs.Tabs
                .Where(t => t.IsDesigner && affectedPaths.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase))
                .Select(t => t.FilePath),
            StringComparer.OrdinalIgnoreCase);
        var activePath = ViewModel.EditorTabs.ActiveTab?.FilePath;
        var activeIsDesigner = ViewModel.EditorTabs.ActiveTab?.IsDesigner == true;
        foreach (var tab in ViewModel.EditorTabs.Tabs
                     .Where(t => !t.IsVirtual && affectedPaths.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase))
                     .ToList())
            ViewModel.EditorTabs.CloseTab(tab);

        var projectPath = ViewModel.SolutionTree.ResolveProject(node)?.FilePath;
        var moved = new List<(string OldPath, string NewPath)>();
        try
        {
            foreach (var move in moves)
            {
                if (!File.Exists(move.OldPath)) continue;
                File.Move(move.OldPath, move.NewPath);
                moved.Add(move);
                var original = File.ReadAllText(move.NewPath);
                var updated = ReplacePartialClassName(original, oldBase, newBase);
                if (!string.Equals(updated, original, StringComparison.Ordinal))
                    File.WriteAllText(move.NewPath, updated);
            }
        }
        catch (Exception ex)
        {
            foreach (var move in moved.AsEnumerable().Reverse())
            {
                try { if (File.Exists(move.NewPath)) File.Move(move.NewPath, move.OldPath, overwrite: true); }
                catch { /* 尽力回滚 */ }
            }
            await ShowMessageAsync(title, "重命名失败：" + ex.Message);
            ViewModel.SolutionTree.Refresh();
            return;
        }

        if (!string.IsNullOrEmpty(projectPath))
        {
            foreach (var move in moves)
            {
                if (!File.Exists(move.NewPath)) continue;
                if (!ProjectFileService.ReplaceSource(projectPath, move.OldPath, move.NewPath, out var error))
                    ViewModel.Output.AppendLine("error: 同步项目文件失败：" + error);
            }
            ViewModel.EditorTabs.ReloadProjectProperties(projectPath);
        }

        foreach (var move in moves)
        {
            ViewModel.Bookmarks.RenameFile(move.OldPath, move.NewPath);
            ViewModel.DebuggerService.RenameFile(move.OldPath, move.NewPath);
        }

        foreach (var move in moves)
            ViewModel.ErrorList.RemoveFile(move.OldPath);
        ViewModel.SolutionTree.Refresh();

        string? activeReopen = null;
        foreach (var move in moved)
        {
            if (!File.Exists(move.NewPath)) continue;
            var isDesignerFile = move.NewPath.EndsWith(".Design.co", StringComparison.OrdinalIgnoreCase);
            if (isDesignerFile)
            {
                if (oldDesignOpen.Contains(move.OldPath))
                {
                    OpenDesignerFile(move.NewPath);
                    if (string.Equals(activePath, move.OldPath, StringComparison.OrdinalIgnoreCase) && activeIsDesigner)
                        activeReopen = move.NewPath;
                }
            }
            else if (oldTextOpen.Contains(move.OldPath))
            {
                ViewModel.OpenFile(move.NewPath);
                if (string.Equals(activePath, move.OldPath, StringComparison.OrdinalIgnoreCase))
                    activeReopen = move.NewPath;
            }
        }
        if (activeReopen != null)
        {
            var activeTab = ViewModel.EditorTabs.Tabs.FirstOrDefault(t =>
                !t.IsVirtual &&
                string.Equals(t.FilePath, activeReopen, StringComparison.OrdinalIgnoreCase) &&
                (activeReopen.EndsWith(".Design.co", StringComparison.OrdinalIgnoreCase) == t.IsDesigner));
            if (activeTab != null)
                ViewModel.EditorTabs.Activate(activeTab);
        }

        var firstNew = moved.FirstOrDefault().NewPath;
        if (!string.IsNullOrEmpty(firstNew))
            ViewModel.SolutionTree.SyncToFile(firstNew);
        ViewModel.StatusBar.StatusText = $"已重命名：{node.Name} → {Path.GetFileName(firstNew ?? newBase)}";
        ViewModel.Output.AppendLine($"已重命名：{string.Join(", ", moves.Select(m => Path.GetFileName(m.OldPath) + " → " + Path.GetFileName(m.NewPath)))}");
    }

    /// <summary>确认后从磁盘删除源文件（窗体节点连同 .Design.co），并同步项目文件与打开的标签。</summary>
    private async Task DeleteNodeAsync(TreeNodeViewModel node)
    {
        if (node.Kind != NodeKind.Source || string.IsNullOrEmpty(node.FullPath)) return;
        var path = Path.GetFullPath(node.FullPath);
        var files = new List<string>();
        if (File.Exists(path)) files.Add(path);
        if (!SolutionTreeViewModel.IsDesignerFile(node) &&
            SolutionTreeViewModel.FindDesignerFile(node) is { } designPath && File.Exists(designPath))
            files.Add(Path.GetFullPath(designPath));
        if (files.Count == 0)
        {
            await ShowMessageAsync("删除", "文件不存在");
            ViewModel.SolutionTree.Refresh();
            return;
        }

        var message = "确定要从磁盘永久删除以下文件吗？\n\n" +
                      string.Join("\n", files) + "\n\n此操作不可撤销。";
        if (!await ShowConfirmAsync("删除文件", message, "删除", "取消"))
            return;

        var hasUnsaved = ViewModel.EditorTabs.Tabs.Any(t =>
            !t.IsVirtual && t.IsModified && files.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase));
        if (hasUnsaved)
        {
            var ok = await ShowConfirmAsync("删除文件",
                "列表中包含未保存的更改，继续删除将丢失这些更改。确定删除吗？", "删除", "取消");
            if (!ok) return;
        }

        var projectPath = ViewModel.SolutionTree.ResolveProject(node)?.FilePath;
        foreach (var file in files)
        {
            foreach (var tab in ViewModel.EditorTabs.Tabs
                         .Where(t => !t.IsVirtual && string.Equals(t.FilePath, file, StringComparison.OrdinalIgnoreCase))
                         .ToList())
                ViewModel.EditorTabs.CloseTab(tab);
        }

        if (!string.IsNullOrEmpty(projectPath))
        {
            foreach (var file in files)
                ProjectFileService.RemoveSource(projectPath, file, out _);
        }

        foreach (var file in files)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("删除", "删除失败：" + ex.Message);
            }
            ViewModel.ErrorList.RemoveFile(file);
            ViewModel.Bookmarks.RemoveFile(file);
            ViewModel.DebuggerService.RemoveBreakpointsForFile(file);
        }

        if (!string.IsNullOrEmpty(projectPath))
            ViewModel.EditorTabs.ReloadProjectProperties(projectPath);
        ViewModel.SolutionTree.Refresh();
        ViewModel.StatusBar.StatusText = "已删除文件";
        ViewModel.Output.AppendLine("已从磁盘删除：" + string.Join(", ", files.Select(Path.GetFileName)));
    }

    private void OnCtxRemove(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node)
            ViewModel.SolutionTree.RequestRemove(node);
    }

    // ─── 右键：生成/运行/添加 ───

    private async void OnCtxBuild(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node) await ViewModel.BuildNodeAsync(node);
    }

    private async void OnCtxRebuild(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node) await ViewModel.RebuildNodeAsync(node);
    }

    private void OnCtxClean(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node) ViewModel.CleanNode(node);
    }

    private void OnCtxSetStartup(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node) ViewModel.SetStartupProject(node);
    }

    private async void OnCtxRun(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node) await ViewModel.RunNodeAsync(node);
    }

    private void OnCtxDebug(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node) ViewModel.DebugNode(node);
    }

    private async void OnCtxAddExistingItem(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node)
            await AddExistingItemsToProjectAsync(node);
    }

    /// <summary>文件选择器 → 多个现有源文件显式加入指定节点的所属项目。</summary>
    private async Task AddExistingItemsToProjectAsync(TreeNodeViewModel? node)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "添加现有项",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Cocoa 源文件") { Patterns = new[] { "*.co" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } },
            },
        });

        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is { } path)
                ViewModel.SolutionTree.AddSourceToProject(node, path);
        }
    }

    /// <summary>向当前解决方案添加新建项目（模板 + 名称）。</summary>
    private async void OnCtxAddNewProject(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is not { IsSolution: true }) return;

        var solutionDir = ViewModel.SolutionTree.CurrentSolution?.Directory;
        if (solutionDir == null)
        {
            ViewModel.Output.AppendLine("error: 当前没有打开解决方案");
            return;
        }

        var dialog = new AddProjectDialog();
        var result = await dialog.ShowDialog<NewProjectIntoResult?>(this);
        if (result == null) return;

        try
        {
            var projectPath = NewProjectService.CreateProjectInto(result.Template, result.Name, solutionDir, null, result.Backend);
            if (ViewModel.SolutionTree.AddProjectToSolution(projectPath, out var error))
                ViewModel.Output.AppendLine($"已新建项目：{result.Name}");
            else
                ViewModel.Output.AppendLine($"error: {error}");
        }
        catch (Exception ex)
        {
            ViewModel.Output.AppendLine("error: " + ex.Message);
        }
    }

    private async void OnCtxAddExistingProject(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is not { IsSolution: true }) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "添加现有项目",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Cocoa 项目") { Patterns = new[] { "*.coproj" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } },
            },
        });

        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is not { } path) continue;

            if (ViewModel.SolutionTree.AddProjectToSolution(path, out var error))
                ViewModel.Output.AppendLine($"已添加项目：{Path.GetFileName(path)}");
            else
                ViewModel.Output.AppendLine($"error: 添加项目失败：{error}");
        }
    }

    private void OnCtxRemoveProject(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node &&
            !ViewModel.SolutionTree.RemoveProjectFromSolution(node, out var error))
            ViewModel.Output.AppendLine($"error: {error}");
    }

    /// <summary>在节点目录下新建源文件（简单对话框输入文件名），并显式加入所属项目。</summary>
    private async void NewFileIn(TreeNodeViewModel node)
    {
        var dir = ViewModel.SolutionTree.DirectoryFor(node);
        if (dir == null) return;

        var name = await ShowTextInputAsync("新建文件", "文件名（.co）");
        if (string.IsNullOrWhiteSpace(name)) return;

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            await ShowMessageAsync("新建文件", "名称包含非法字符");
            return;
        }

        var path = Path.Combine(dir, name.EndsWith(".co", StringComparison.OrdinalIgnoreCase)
            ? name : name + ".co");
        if (File.Exists(path))
        {
            await ShowMessageAsync("新建文件", "文件已存在");
            return;
        }

        File.WriteAllText(path, "");
        ViewModel.SolutionTree.AddSourceToProject(node, path);
        ViewModel.OpenFile(path);
    }

    /// <summary>从项目移除源文件（文本级改写 .coproj，不删除磁盘文件）。</summary>
    private void RemoveNode(TreeNodeViewModel node)
    {
        if (node.FullPath == null) return;
        if (!ViewModel.SolutionTree.RemoveSourceFromProject(node))
            ViewModel.Output.AppendLine("error: 该文件由通配符包含，无法单独移除（可修改 .coproj 的源文件模式）");
    }

    /// <summary>轻量文本输入对话框。</summary>
    private Task<string?> ShowTextInputAsync(string title, string prompt, string? initialText = null)
    {
        var dialog = new TextInputDialog(title, prompt, initialText);
        return dialog.ShowDialog<string?>(this);
    }

    /// <summary>确认对话框（用于删除/未保存提示）。</summary>
    private async Task<bool> ShowConfirmAsync(string title, string message,
        string confirmText = "确定", string cancelText = "取消")
    {
        var dialog = new ConfirmDialog(title, message, confirmText, cancelText);
        return await dialog.ShowDialog<bool>(this);
    }

    /// <summary>单按钮提示框。</summary>
    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ConfirmDialog(title, message, "确定", "", showCancel: false);
        await dialog.ShowDialog<bool>(this);
    }

    /// <summary>标签被拖出：从主窗口移除，放入新浮动窗口。</summary>
    private void OnTabDetached(EditorTabViewModel tab)
    {
        if (tab == null) return;

        // 从主窗口标签集合移除
        if (ViewModel.EditorTabs.Tabs.Contains(tab))
            ViewModel.EditorTabs.CloseTab(tab);

        var floatWin = new FloatingEditorWindow();
        floatWin.AddTab(tab);
        floatWin.Show();
    }

    private void OnActiveTabChanged()
    {
        // 标签集合变化后主窗口状态栏联动
        var tab = ViewModel.EditorTabs.ActiveTab;
        if (tab == null)
        {
            ViewModel.StatusBar.ResetActiveDocument();
            return;
        }
        ViewModel.StatusBar.Language = tab.Dialect;
        ViewModel.StatusBar.CursorPosition = $"Ln {tab.CursorLine}, Col {tab.CursorColumn}";
    }

    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SolutionTree.SelectedItem is TreeNodeViewModel node)
            ViewModel.ShowNodeProperties(node);
    }

    private void OnTreePointerDoubleClick(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 ||
            e.GetCurrentPoint(SolutionTree).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;

        var node = FindTreeViewItem(e.Source)?.DataContext as TreeNodeViewModel;
        if (node is not { Kind: NodeKind.Source, FullPath: not null })
            return;

        // VS 同款：双击 `.Design.co` 打开生成代码文本；双击窗体节点进设计器。
        if (SolutionTreeViewModel.IsDesignerFile(node))
            ViewModel.OpenFile(node.FullPath);
        else if (SolutionTreeViewModel.FindDesignerFile(node) is { } design)
            OpenDesignerFile(design);
        else
            ViewModel.OpenFile(node.FullPath);
        e.Handled = true;
    }

    // ─── 资源管理器工具栏 ───

    private void OnTreeRefresh(object? sender, RoutedEventArgs e) => ViewModel.SolutionTree.Refresh();

    private void OnTreeCollapseAll(object? sender, RoutedEventArgs e) => ViewModel.SolutionTree.CollapseAll();

    private void OnTreeProperties(object? sender, RoutedEventArgs e)
    {
        if (SolutionTree.SelectedItem is TreeNodeViewModel node)
            ShowProperties(node);
    }

    // ─── 引用增删 ───

    private async void OnCtxAddReference(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is not { } node) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "添加引用",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("引用（程序集/项目）") { Patterns = new[] { "*.coa", "*.dll", "*.coproj" } },
                new FilePickerFileType("Cocoa 程序集") { Patterns = new[] { "*.coa" } },
                new FilePickerFileType("程序集") { Patterns = new[] { "*.dll" } },
                new FilePickerFileType("Cocoa 项目") { Patterns = new[] { "*.coproj" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } },
            },
        });

        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is not { } path) continue;

            if (path.EndsWith(".coproj", StringComparison.OrdinalIgnoreCase))
            {
                if (ViewModel.SolutionTree.AddProjectReference(node, path, out var error))
                    ViewModel.Output.AppendLine($"已添加项目引用：{Path.GetFileNameWithoutExtension(path)}");
                else
                    ViewModel.Output.AppendLine($"error: 添加项目引用失败：{error}");
            }
            else
            {
                ViewModel.SolutionTree.AddReferenceToProject(node, path);
            }
        }
    }

    private void OnCtxRemoveReference(object? sender, RoutedEventArgs e)
    {
        if (CtxNode(sender) is { } node)
            ViewModel.SolutionTree.RemoveReferenceFromProject(node);
    }

    private void OnErrorDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (sender is ListBox listBox && listBox.SelectedItem is ErrorListRowViewModel row)
        {
            if (row.IsGroupHeader)
            {
                ViewModel.ErrorList.ToggleGroup(row.FilePath);
                e.Handled = true;
                return;
            }
            if (row.Item != null)
            {
                ViewModel.ErrorList.ActivateCommand.Execute(row.Item);
                e.Handled = true;
            }
        }
    }

    /// <summary>R9.29：全局查找历史菜单（最近查找/最近替换/清除历史）。</summary>
    private void OnGlobalSearchHistoryClick(object? sender, RoutedEventArgs e)
    {
        var history = ViewModel.Search.History;
        var menu = new ContextMenu();

        if (history.Searches.Count > 0)
        {
            menu.Items.Add(new MenuItem { Header = "最近查找", IsEnabled = false });
            foreach (var term in history.Searches)
            {
                var captured = term;
                var item = new MenuItem { Header = captured };
                item.Click += (_, _) =>
                {
                    ViewModel.Search.SearchText = captured;
                    ViewModel.RunGlobalSearch();
                    ShowBottomTab(7);
                    SelectFirstGlobalSearchMatch();
                };
                menu.Items.Add(item);
            }
        }
        else
        {
            menu.Items.Add(new MenuItem { Header = "暂无查找历史", IsEnabled = false });
        }

        if (history.Replacements.Count > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "最近替换", IsEnabled = false });
            foreach (var term in history.Replacements)
            {
                var captured = term;
                var item = new MenuItem { Header = captured };
                item.Click += (_, _) => ViewModel.Search.ReplaceText = captured;
                menu.Items.Add(item);
            }
        }

        if (history.Searches.Count > 0 || history.Replacements.Count > 0)
        {
            menu.Items.Add(new Separator());
            var clear = new MenuItem { Header = "清除历史" };
            clear.Click += (_, _) =>
            {
                history.Clear();
                ViewModel.SaveSearchHistory();
            };
            menu.Items.Add(clear);
        }

        menu.Open(GlobalSearchHistoryButton);
    }

    private void SelectFirstGlobalSearchMatch()
    {
        var firstMatch = ViewModel.Search.Rows.FirstOrDefault(r => r.IsMatch);
        if (firstMatch != null)
            SearchResultsListBox.SelectedItem = firstMatch;
        else if (ViewModel.Search.Rows.Count > 0)
            SearchResultsListBox.SelectedIndex = 0;
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        SaveDockLayout();
        SaveToolbar();
        SaveKeybindings();
        SaveEditorSession();
        if (_closingConfirmed) return;

        // 覆盖所有窗口（主窗口 + 浮窗）的未保存标签：应用退出时浮窗 Closing 未必触发
        var dirty = EditorTabsRegistry.All
            .SelectMany(set => set.Tabs)
            .Where(t => t.IsModified)
            .Distinct()
            .ToList();
        if (dirty.Count == 0) return;

        // 先取消默认关闭，弹确认框后再关闭
        e.Cancel = true;

        var names = string.Join(", ", dirty.Select(t => t.FileName));
        var choice = await ShowCloseConfirmAsync(names);
        if (choice == null) return; // 取消 → 保持不关闭

        _closingConfirmed = true;
        if (choice == true)
        {
            foreach (var tab in dirty)
            {
                try { File.WriteAllText(tab.FilePath, tab.Content); tab.MarkSaved(); }
                catch { /* 忽略个别保存失败 */ }
            }
        }

        Close();
    }

    /// <summary>三态确认。ShowDialog 是异步的，不能用同步方式取 Result。</summary>
    private Task<bool?> ShowCloseConfirmAsync(string names)
    {
        var dialog = new SavePromptWindow(names);
        var result = dialog.ShowDialog<bool?>(this);
        return result;
    }
}

public sealed class TextInputDialog : Window
{
    private readonly TextBox _input;

    public TextInputDialog(string title, string prompt, string? initialText = null)
    {
        Title = title;
        Width = 400;
        MinHeight = 150;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");
        var root = new StackPanel
        {
            Margin = new Avalonia.Thickness(IdeMetrics.DialogPadding),
            Spacing = IdeMetrics.RowSpacing,
        };

        root.Children.Add(new TextBlock
        {
            Text = prompt,
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("TextBrush"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });

        _input = new TextBox { Text = initialText ?? "" };
        root.Children.Add(_input);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
        };
        var okBtn = new Button { Content = "确定", MinWidth = IdeMetrics.DialogButtonMinWidth, IsDefault = true };
        okBtn.Click += (_, _) => Close(_input.Text?.Trim());
        var cancelBtn = new Button { Content = "取消", MinWidth = IdeMetrics.DialogButtonMinWidth, IsCancel = true };
        cancelBtn.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);

        root.Children.Add(buttons);
        Content = root;

        _input.Loaded += (_, _) =>
        {
            _input.Focus();
            _input.SelectAll();
        };
    }
}

/// <summary>通用确认/提示对话框。</summary>
public sealed class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirmText = "确定",
        string cancelText = "取消", bool showCancel = true)
    {
        Title = title;
        Width = 440;
        MinHeight = 160;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");
        var root = new StackPanel
        {
            Margin = new Avalonia.Thickness(IdeMetrics.DialogPadding),
            Spacing = IdeMetrics.RowSpacing,
        };

        root.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("TextBrush"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 400,
        });

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Margin = new Avalonia.Thickness(0, 4, 0, 0),
        };
        if (showCancel)
        {
            var cancelBtn = new Button
            {
                Content = string.IsNullOrEmpty(cancelText) ? "取消" : cancelText,
                MinWidth = IdeMetrics.DialogButtonMinWidth,
                IsCancel = true,
            };
            cancelBtn.Click += (_, _) => Close(false);
            buttons.Children.Add(cancelBtn);
        }
        var confirmBtn = new Button
        {
            Content = string.IsNullOrEmpty(confirmText) ? "确定" : confirmText,
            MinWidth = IdeMetrics.DialogButtonMinWidth,
            IsDefault = true,
        };
        confirmBtn.Click += (_, _) => Close(true);
        buttons.Children.Add(confirmBtn);
        root.Children.Add(buttons);
        Content = root;
    }
}

public sealed class SavePromptWindow : Window
{
    public SavePromptWindow(string fileNames)
    {
        Title = "保存更改";
        Width = 420;
        MinHeight = 160;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");
        var root = new StackPanel
        {
            Margin = new Avalonia.Thickness(IdeMetrics.DialogPadding),
            Spacing = IdeMetrics.RowSpacing,
        };

        root.Children.Add(new TextBlock
        {
            Text = $"是否保存对以下文件的更改：\n{fileNames}",
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("TextBrush"),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 380
        });

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Margin = new Avalonia.Thickness(0, 4, 0, 0),
        };

        // Close(bool?) 会作为 ShowDialog<bool?>(owner) 的返回值
        var saveBtn = new Button { Content = "保存", MinWidth = IdeMetrics.DialogButtonMinWidth, IsDefault = true };
        saveBtn.Click += (_, _) => Close(true);
        var dontSaveBtn = new Button { Content = "不保存", MinWidth = IdeMetrics.DialogButtonMinWidth };
        dontSaveBtn.Click += (_, _) => Close(false);
        var cancelBtn = new Button { Content = "取消", MinWidth = IdeMetrics.DialogButtonMinWidth, IsCancel = true };
        cancelBtn.Click += (_, _) => Close();

        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(dontSaveBtn);
        buttons.Children.Add(saveBtn);

        root.Children.Add(buttons);
        Content = root;
    }
}