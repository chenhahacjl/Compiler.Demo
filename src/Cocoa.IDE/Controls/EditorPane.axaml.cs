using System.Collections.Immutable;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using AvaloniaEdit.CodeCompletion;
using Cocoa.CodeAnalysis;
using Cocoa.CodeGen.Interpreter;
using Cocoa.IDE.Keybindings;
using Cocoa.IDE.LanguageServices;
using Cocoa.IDE.Services;
using Cocoa.IDE.ViewModels;

namespace Cocoa.IDE.Controls;

public partial class EditorPane : UserControl
{
    private bool _syncingEditor;

    /// <summary>绑定到 EditorTabsViewModel（外部赋值，通常是 MainViewModel.EditorTabs 或浮窗新建的）。</summary>
    public EditorTabsViewModel? EditorTabs { get; set; }

    /// <summary>编辑器内容变化（已同步回 tab.Content），供外部触发实时诊断。</summary>
    public event Action<EditorTabViewModel>? TextEdited;

    /// <summary>光标位置变化，供外部更新状态栏。</summary>
    public event Action<EditorTabViewModel>? CaretMoved;

    /// <summary>标签被拖出（detach），参数是被拖出的标签。</summary>
    public event Action<EditorTabViewModel>? TabDetached;

    /// <summary>请求跳转到某文件的行列（F12 / 错误），供宿主窗口处理（可能在其它窗口打开）。</summary>
    public event Action<GoToTarget>? NavigationRequested;

    /// <summary>用户点击断点边距切换某行断点。</summary>
    public event Action<int>? BreakpointToggled;

    /// <summary>编辑器中 F2 / Shift+F2 请求跳转到下一个/上一个书签（方向 +1/-1）。</summary>
    public event Action<int>? BookmarkNavigateRequested;

    /// <summary>设计器内按 F7：请求打开对应窗体代码。</summary>
    public event Action<string>? DesignerCodeRequested;

    /// <summary>设计器双击控件/事件：打开代码并定位到处理器（path, 函数名）。</summary>
    public event Action<string, string>? DesignerCodeNavigateRequested;

    /// <summary>当前活动标签对应的设计器（非设计器标签为 null），供主窗口挂载设计器工具栏。</summary>
    public event Action<Design.DesignerView?>? ActiveDesignerChanged;

    /// <summary>查找引用结果已更新，请宿主切换到查找结果面板。</summary>
    public event Action? SearchResultsUpdated;

    /// <summary>当前生效键位模型（null 时回退全局 KeybindingRuntime.Current）；支持自定义编辑器快捷键与和弦键。</summary>
    public KeybindingModel? Keybindings { get; set; }

    private Popup? _peekPopup;
    private string? _pendingChordPrefix;
    private IReadOnlyList<NavigationTypeItem> _navTypes = Array.Empty<NavigationTypeItem>();
    private bool _syncingNav;

    private readonly Dictionary<string, Design.DesignerView> _designerViews = new(StringComparer.OrdinalIgnoreCase);

    private CompletionWindow? _completionWindow;

    private readonly Action<string, ImmutableArray<Diagnostic>> _diagnosticsHandler;
    private readonly Action<EditorTabViewModel> _reloadHandler;
    private readonly SemanticModelHost _semanticHost = new();
    private string? _hostFile;
    private string? _hostText;

    public EditorPane()
    {
        InitializeComponent();
        EditorHost.TextChanged += (_, _) => OnEditorTextChanged();
        EditorHost.CaretChanged += (_, _) => OnEditorCaretChanged();

        // 跨窗口诊断广播：若命中的文件是本窗活动标签，重绘波浪线
        _diagnosticsHandler = (filePath, diagnostics) =>
        {
            var active = EditorTabs?.ActiveTab;
            if (active != null && active.FilePath == filePath)
            {
                UpdateSquiggles(active);
                EditorHost.SetSyntaxTree(active.SyntaxTree);
            }
        };
        EditorTabsRegistry.DiagnosticsApplied += _diagnosticsHandler;

        // 全局替换等外部修改标签内容后同步编辑器文本
        _reloadHandler = tab =>
        {
            if (EditorTabs?.ActiveTab == tab && EditorTabs.Tabs.Contains(tab))
                ReloadContent(tab);
        };
        EditorTabsRegistry.ReloadRequested += _reloadHandler;

        // Ctrl+Space 补全
        EditorHost.Editor.TextArea.KeyDown += OnEditorKeyDown;
        // Tab 代码片段展开：隧道阶段先于补全窗口处理 Tab
        EditorHost.Editor.TextArea.AddHandler(InputElement.KeyDownEvent, OnEditorPreviewKeyDown, RoutingStrategies.Tunnel);

        // 输入 '.' 自动触发成员补全
        EditorHost.Editor.TextArea.TextEntered += OnEditorTextEntered;

        // 悬停签名提示
        EditorHost.Editor.TextArea.TextView.PointerHover += OnEditorPointerHover;
        EditorHost.Editor.TextArea.TextView.PointerHoverStopped += OnEditorPointerHoverStopped;

        // 断点边距点击转发
        EditorHost.BreakpointToggled += line => BreakpointToggled?.Invoke(line);

        InitializeEditorContextMenu();
    }

    /// <summary>编辑器右键菜单：编辑命令 + 查找/转到定义/断点/书签（打开时按撤销/剪贴板状态启用）。</summary>
    private void InitializeEditorContextMenu()
    {
        var menu = new ContextMenu();
        var undo = new MenuItem { Header = "撤销 (Ctrl+Z)" };
        var redo = new MenuItem { Header = "重做 (Ctrl+Y)" };
        var cut = new MenuItem { Header = "剪切 (Ctrl+X)" };
        var copy = new MenuItem { Header = "复制 (Ctrl+C)" };
        var paste = new MenuItem { Header = "粘贴 (Ctrl+V)" };
        var selectAll = new MenuItem { Header = "全选 (Ctrl+A)" };
        var find = new MenuItem { Header = "查找… (Ctrl+F)" };
        var goToDef = new MenuItem { Header = "转到定义 (F12)" };
        var peekDef = new MenuItem { Header = "查看定义 (Alt+F12)" };
        var findRefs = new MenuItem { Header = "查找所有引用 (Shift+F12)" };
        var renameSymbol = new MenuItem { Header = "重命名符号… (Ctrl+R)" };
        var commentSelection = new MenuItem { Header = "注释选中行 (Ctrl+K, C)" };
        var uncommentSelection = new MenuItem { Header = "取消注释选中行 (Ctrl+K, U)" };
        var formatDocument = new MenuItem { Header = "格式化文档 (Ctrl+K, D)" };
        var foldAll = new MenuItem { Header = "全部折叠" };
        var unfoldAll = new MenuItem { Header = "展开全部折叠" };
        var toggleBreakpoint = new MenuItem { Header = "切换断点 (F9)" };
        var toggleBookmark = new MenuItem { Header = "切换书签 (Ctrl+F2)" };

        undo.Click += (_, _) => EditorHost.Undo();
        redo.Click += (_, _) => EditorHost.Redo();
        cut.Click += (_, _) => EditorHost.Cut();
        copy.Click += (_, _) => EditorHost.Copy();
        paste.Click += (_, _) => EditorHost.Paste();
        selectAll.Click += (_, _) => EditorHost.SelectAll();
        find.Click += (_, _) => EditorHost.ShowFind();
        goToDef.Click += (_, _) => GoToDefinition();
        peekDef.Click += (_, _) => ShowPeekDefinition();
        findRefs.Click += (_, _) => FindReferencesAtCaret();
        renameSymbol.Click += async (_, _) => await RenameSymbolAtCaretAsync();
        commentSelection.Click += (_, _) => EditorHost.CommentSelection();
        uncommentSelection.Click += (_, _) => EditorHost.UncommentSelection();
        formatDocument.Click += (_, _) => FormatDocument();
        foldAll.Click += (_, _) => EditorHost.CollapseAllFoldings();
        unfoldAll.Click += (_, _) => EditorHost.ExpandAllFoldings();
        toggleBreakpoint.Click += (_, _) => EditorHost.ToggleBreakpointAtCaret();
        toggleBookmark.Click += (_, _) =>
        {
            var tab = EditorTabs?.ActiveTab;
            if (tab is { IsVirtual: false, IsDesigner: false })
                MainViewModel.Shared?.ToggleBookmark(tab.FilePath, EditorHost.GetCaretLine());
        };

        menu.Items.Add(undo);
        menu.Items.Add(redo);
        menu.Items.Add(new Separator());
        menu.Items.Add(cut);
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        menu.Items.Add(new Separator());
        menu.Items.Add(selectAll);
        menu.Items.Add(find);
        menu.Items.Add(goToDef);
        menu.Items.Add(peekDef);
        menu.Items.Add(findRefs);
        menu.Items.Add(renameSymbol);
        menu.Items.Add(new Separator());
        menu.Items.Add(commentSelection);
        menu.Items.Add(uncommentSelection);
        menu.Items.Add(formatDocument);
        menu.Items.Add(foldAll);
        menu.Items.Add(unfoldAll);
        menu.Items.Add(new Separator());
        menu.Items.Add(toggleBreakpoint);
        menu.Items.Add(toggleBookmark);

        menu.Opening += (_, _) =>
        {
            undo.IsEnabled = EditorHost.CanUndo;
            redo.IsEnabled = EditorHost.CanRedo;
            cut.IsEnabled = EditorHost.CanCut;
            copy.IsEnabled = EditorHost.CanCopy;
            paste.IsEnabled = EditorHost.CanPaste;
            var hasTextTab = EditorTabs?.ActiveTab is { IsVirtual: false, IsDesigner: false };
            goToDef.IsEnabled = hasTextTab;
            peekDef.IsEnabled = hasTextTab;
            findRefs.IsEnabled = hasTextTab;
            renameSymbol.IsEnabled = hasTextTab;
            commentSelection.IsEnabled = hasTextTab;
            uncommentSelection.IsEnabled = hasTextTab;
            formatDocument.IsEnabled = hasTextTab;
            foldAll.IsEnabled = hasTextTab;
            unfoldAll.IsEnabled = hasTextTab;
            toggleBreakpoint.IsEnabled = hasTextTab;
            toggleBookmark.IsEnabled = hasTextTab;
        };

        EditorHost.Editor.ContextMenu = menu;
    }

    /// <summary>窗口关闭时调用：退订静态事件，避免已关闭窗口被静态注册表长期引用。</summary>
    public void Detach()
    {
        EditorTabsRegistry.DiagnosticsApplied -= _diagnosticsHandler;
        EditorTabsRegistry.ReloadRequested -= _reloadHandler;
        EditorTabs = null;
    }

    /// <summary>标签 Content 被外部修改后重新载入当前编辑器文本（保留光标近似位置）。</summary>
    public void ReloadContent(EditorTabViewModel tab)
    {
        if (EditorTabs?.ActiveTab != tab) return;
        var line = EditorHost.GetCaretLine();
        var col = EditorHost.GetCaretColumn();
        _syncingEditor = true;
        EditorHost.LoadText(tab.Content, tab.FilePath, tab.Dialect);
        _syncingEditor = false;
        EditorHost.SetDiagnostics(tab.Diagnostics);
        EditorHost.SetSyntaxTree(tab.SyntaxTree);
        EditorHost.SetCaret(line, col);
        RefreshNavigationBar();
    }

    /// <summary>关闭脏标签的三态确认（保存/不保存/取消）。返回 true 表示可继续关闭。</summary>
    private async Task<bool> ConfirmCloseAsync(EditorTabViewModel tab)
    {
        if (!tab.IsModified) return true;

        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner == null) return true;

        var dialog = new SavePromptWindow(tab.FileName);
        var choice = await dialog.ShowDialog<bool?>(owner);
        if (choice == null) return false; // 取消
        if (choice == true)
        {
            try
            {
                await File.WriteAllTextAsync(tab.FilePath, tab.Content);
                tab.MarkSaved();
            }
            catch
            {
                return false; // 保存失败则不关闭
            }
        }

        return true;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _peekPopup?.IsOpen == true)
        {
            _peekPopup.Close();
            e.Handled = true;
            return;
        }

        // R9.27：编辑器快捷键走可自定义键位模型（F12/Alt+F12/Shift+F12/Ctrl+R/Ctrl+K 和弦/Ctrl+Space/F9/F2 等）。
        var keybindings = Keybindings ?? KeybindingRuntime.Current;
        if (keybindings != null)
        {
            var pressed = KeybindingModel.FormatGesture(e.Key, e.KeyModifiers);
            if (pressed.Length > 0)
            {
                if (!string.IsNullOrEmpty(_pendingChordPrefix))
                {
                    var prefix = _pendingChordPrefix;
                    _pendingChordPrefix = null;
                    var chordCommand = FindEditorChordCommand(keybindings, prefix, pressed);
                    if (chordCommand != null)
                    {
                        ExecuteEditorKeybinding(chordCommand);
                        e.Handled = true;
                        return;
                    }
                }

                var directCommand = FindEditorKeyCommand(keybindings, pressed);
                if (directCommand != null)
                {
                    ExecuteEditorKeybinding(directCommand);
                    e.Handled = true;
                    return;
                }

                if (HasEditorChordPrefix(keybindings, pressed))
                {
                    _pendingChordPrefix = pressed;
                    e.Handled = true;
                    return;
                }
            }
        }
    }

    private static readonly HashSet<string> EditorKeyCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "edit.complete",
        "edit.gotodefinition",
        "edit.peekdefinition",
        "edit.findreferences",
        "edit.renamesymbol",
        "edit.commentselection",
        "edit.uncommentselection",
        "edit.formatdocument",
        "edit.togglebookmark",
        "edit.nextbookmark",
        "edit.previousbookmark",
        "debug.togglebreakpoint",
    };

    private static string? FindEditorKeyCommand(KeybindingModel model, string pressed)
    {
        foreach (var entry in model.Entries)
        {
            if (!EditorKeyCommands.Contains(entry.Definition.CommandId)) continue;
            if (string.IsNullOrEmpty(entry.Gesture) || entry.Gesture.Contains(',')) continue;
            if (KeybindingModel.GestureEquals(entry.Gesture, pressed))
                return entry.Definition.CommandId;
        }
        return null;
    }

    private static string? FindEditorChordCommand(KeybindingModel model, string prefix, string second)
    {
        foreach (var entry in model.Entries)
        {
            if (!EditorKeyCommands.Contains(entry.Definition.CommandId)) continue;
            if (string.IsNullOrEmpty(entry.Gesture)) continue;
            var parts = entry.Gesture.Split(',');
            if (parts.Length != 2) continue;
            if (KeybindingModel.GestureEquals(parts[0], prefix) &&
                ChordSecondStepMatches(prefix, parts[1], second))
                return entry.Definition.CommandId;
        }
        return null;
    }

    /// <summary>和弦第二段匹配：兼容 VS 风格 Ctrl+K,C（第二段未写修饰键时继承前缀修饰键，实际事件为 Ctrl+C）。</summary>
    private static bool ChordSecondStepMatches(string prefix, string step, string pressed)
    {
        if (KeybindingModel.GestureEquals(step, pressed)) return true;
        if (step.Contains('+')) return false;
        var plus = prefix.LastIndexOf('+');
        if (plus <= 0) return false;
        return KeybindingModel.GestureEquals(prefix[..(plus + 1)] + step, pressed);
    }

    private static bool HasEditorChordPrefix(KeybindingModel model, string pressed)
    {
        foreach (var entry in model.Entries)
        {
            if (!EditorKeyCommands.Contains(entry.Definition.CommandId)) continue;
            if (string.IsNullOrEmpty(entry.Gesture)) continue;
            var comma = entry.Gesture.IndexOf(',');
            if (comma <= 0) continue;
            if (KeybindingModel.GestureEquals(entry.Gesture[..comma], pressed))
                return true;
        }
        return false;
    }

    private void ExecuteEditorKeybinding(string commandId)
    {
        switch (commandId)
        {
            case "edit.complete":
                ShowCompletion();
                break;
            case "edit.gotodefinition":
                GoToDefinition();
                break;
            case "edit.peekdefinition":
                ShowPeekDefinition();
                break;
            case "edit.findreferences":
                FindReferencesAtCaret();
                break;
            case "edit.renamesymbol":
                _ = RenameSymbolAtCaretAsync();
                break;
            case "edit.commentselection":
                EditorHost.CommentSelection();
                break;
            case "edit.uncommentselection":
                EditorHost.UncommentSelection();
                break;
            case "edit.formatdocument":
                FormatDocument();
                break;
            case "edit.togglebookmark":
            {
                var tab = EditorTabs?.ActiveTab;
                if (tab is { IsVirtual: false, IsDesigner: false })
                    MainViewModel.Shared?.ToggleBookmark(tab.FilePath, EditorHost.GetCaretLine());
                break;
            }
            case "edit.nextbookmark":
                BookmarkNavigateRequested?.Invoke(1);
                break;
            case "edit.previousbookmark":
                BookmarkNavigateRequested?.Invoke(-1);
                break;
            case "debug.togglebreakpoint":
                EditorHost.ToggleBreakpointAtCaret();
                break;
        }
    }

    private void OnEditorPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && TryExpandSnippetAtCaret())
        {
            e.Handled = true;
            return;
        }

        // R9.31：自动缩进（回车继承缩进/花括号后增级/`{|}` 自动拆行；行首空白处输入 `}` 自动退级）。
        if (EditorHost.Editor.IsReadOnly || _completionWindow != null) return;
        if (EditorTabs?.ActiveTab is not { IsVirtual: false, IsDesigner: false }) return;

        var indentSize = EditorHost.Editor.Options.IndentationSize;
        if (indentSize < 1) indentSize = CodeIndentation.DefaultIndentSize;

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            var edit = CodeIndentation.OnEnter(
                EditorHost.GetText(),
                EditorHost.Editor.SelectionStart,
                EditorHost.Editor.SelectionLength,
                indentSize);
            if (edit is { } enterEdit)
            {
                EditorHost.ReplaceRange(enterEdit.Start, enterEdit.Length, enterEdit.Replacement, enterEdit.CaretOffset);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.OemCloseBrackets &&
            (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Shift) &&
            EditorHost.Editor.SelectionLength == 0)
        {
            var edit = CodeIndentation.OnClosingBrace(
                EditorHost.GetText(),
                EditorHost.Editor.TextArea.Caret.Offset,
                indentSize);
            if (edit is { } braceEdit)
            {
                EditorHost.ReplaceRange(braceEdit.Start, braceEdit.Length, braceEdit.Replacement, braceEdit.CaretOffset);
                e.Handled = true;
            }
        }
    }

    /// <summary>Tab 代码片段展开：光标前为片段缩写时用模板替换并定位 $0。</summary>
    private bool TryExpandSnippetAtCaret()
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab is not { IsVirtual: false, IsDesigner: false }) return false;

        var text = EditorHost.GetText();
        var caret = EditorHost.Editor.TextArea.Caret.Offset;
        if (!SnippetService.TryExpand(text, caret, out var expansion) || expansion == null)
            return false;

        _completionWindow?.Close();
        EditorHost.ReplaceRange(expansion.StartOffset, expansion.Length, expansion.Replacement, expansion.CaretOffset);
        MainViewModel.Shared?.StatusBar.StatusText = $"已展开代码片段：{expansion.Title}";
        return true;
    }

    /// <summary>格式化当前文档（Ctrl+K, D / 菜单）。</summary>
    public void FormatDocument()
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab is not { IsVirtual: false, IsDesigner: false }) return;

        var original = EditorHost.GetText();
        var formatted = CodeFormatter.Format(original);
        if (string.Equals(original, formatted, StringComparison.Ordinal))
        {
            MainViewModel.Shared?.StatusBar.StatusText = "格式化：文档已符合格式";
            return;
        }

        EditorHost.ReplaceDocumentText(formatted);
        MainViewModel.Shared?.StatusBar.StatusText = "已格式化文档";
    }

    // ─── 导航栏（类型 / 成员下拉）───

    private void RefreshNavigationBar()
    {
        if (NavigationBar == null || NavTypeBox == null || NavMemberBox == null) return;
        var tab = EditorTabs?.ActiveTab;
        var isText = tab is { IsVirtual: false, IsDesigner: false };
        NavigationBar.IsVisible = isText;
        if (!isText)
        {
            _navTypes = Array.Empty<NavigationTypeItem>();
            _syncingNav = true;
            try
            {
                NavTypeBox.ItemsSource = _navTypes;
                NavTypeBox.SelectedIndex = -1;
                NavMemberBox.ItemsSource = Array.Empty<NavigationMemberItem>();
                NavMemberBox.SelectedIndex = -1;
            }
            finally
            {
                _syncingNav = false;
            }
            return;
        }

        _navTypes = NavigationBarService.Build(tab!.Content, tab.FilePath);
        _syncingNav = true;
        try
        {
            NavTypeBox.ItemsSource = _navTypes;
            if (_navTypes.Count == 0)
            {
                NavTypeBox.SelectedIndex = -1;
                NavMemberBox.ItemsSource = Array.Empty<NavigationMemberItem>();
                NavMemberBox.SelectedIndex = -1;
                return;
            }

            var line = EditorHost.GetCaretLine();
            var activeType = NavigationBarService.FindActiveType(_navTypes, line);
            NavTypeBox.SelectedItem = activeType;
            NavMemberBox.ItemsSource = activeType?.Members ?? Array.Empty<NavigationMemberItem>();
            NavMemberBox.SelectedItem = NavigationBarService.FindActiveMember(activeType, line);
        }
        finally
        {
            _syncingNav = false;
        }
    }

    private void UpdateNavigationSelection()
    {
        if (_syncingNav || _navTypes.Count == 0 || NavTypeBox == null || NavMemberBox == null) return;
        _syncingNav = true;
        try
        {
            var line = EditorHost.GetCaretLine();
            var activeType = NavigationBarService.FindActiveType(_navTypes, line);
            if (!ReferenceEquals(NavTypeBox.SelectedItem, activeType))
            {
                NavTypeBox.SelectedItem = activeType;
                NavMemberBox.ItemsSource = activeType?.Members ?? Array.Empty<NavigationMemberItem>();
            }
            NavMemberBox.SelectedItem = NavigationBarService.FindActiveMember(activeType, line);
        }
        finally
        {
            _syncingNav = false;
        }
    }

    private void OnNavTypeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingNav) return;
        if (NavTypeBox?.SelectedItem is not NavigationTypeItem type) return;

        _syncingNav = true;
        try
        {
            NavMemberBox.ItemsSource = type.Members;
            NavMemberBox.SelectedItem = NavigationBarService.FindActiveMember(type, EditorHost.GetCaretLine());
        }
        finally
        {
            _syncingNav = false;
        }
        NavigateNavigationTarget(type.Line, type.Column);
    }

    private void OnNavMemberSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingNav) return;
        if (NavMemberBox?.SelectedItem is NavigationMemberItem member)
            NavigateNavigationTarget(member.Line, member.Column);
    }

    private void NavigateNavigationTarget(int line, int column)
    {
        if (EditorTabs?.ActiveTab is not { IsVirtual: false, IsDesigner: false }) return;
        if (line <= 0) return;
        EditorHost.SetCaret(line, column);
        EditorHost.Focus();
    }

    private void OnEditorTextEntered(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;

        if (e.Text == ".")
        {
            ShowCompletion();
            return;
        }

        // M5c：输入标识符字符自动弹补全；已开窗则重算候选（保证局部变量等新候选能出现）
        if (IsIdentifierStart(e.Text[0]))
        {
            // 输入恰好是代码片段缩写时关闭补全弹窗，保证随后 Tab 展开片段而不是接受补全项。
            var prefix = ExtractPrefix(EditorHost.GetText(), EditorHost.Editor.TextArea.Caret.Offset);
            if (SnippetService.IsShortcut(prefix))
            {
                _completionWindow?.Close();
                return;
            }
            if (_completionWindow == null)
                ShowCompletion();
            else
                RefreshCompletion();
        }
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    /// <summary>已开窗时按最新文本重算候选并保留前缀过滤。</summary>
    private void RefreshCompletion()
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab == null || _completionWindow == null) return;

        var host = EnsureSemanticHostReusable();
        if (host == null) return;

        var caretOffset = EditorHost.Editor.TextArea.Caret.Offset;
        var text = EditorHost.Editor.Text ?? "";
        var dialect = tab.Dialect;

        var list = _completionWindow.CompletionList;
        list.CompletionData.Clear();
        foreach (var item in CocoaCompletionProvider.GetCompletions(host, caretOffset, text, dialect))
            list.CompletionData.Add(item);

        if (list.CompletionData.Count == 0)
        {
            _completionWindow.Close();
            return;
        }

        list.SelectItem(ExtractPrefix(text, caretOffset));
    }

    private static string ExtractPrefix(string text, int offset)
    {
        var i = offset;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_')) i--;
        return i < offset ? text.Substring(i, offset - i) : "";
    }

    /// <summary>按需（文件或内容变化时）重建语义宿主；Hover 等高频调用复用缓存，避免重复解析全目录。</summary>
    private SemanticModelHost? EnsureSemanticHost()
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab == null) return null;

        if (_hostFile == tab.FilePath && _hostText == tab.Content)
            return _semanticHost;

        var context = MainViewModel.Shared?.SolutionTree.GetContext(tab.FilePath);
        _semanticHost.Update(tab.Content, tab.FilePath, context);
        _hostFile = tab.FilePath;
        _hostText = tab.Content;
        return _semanticHost;
    }

    /// <summary>M5c：自动补全用宿主——同文件复用已缓存语义（树可略旧），避免逐键重解析/重绑整个工程。</summary>
    private SemanticModelHost? EnsureSemanticHostReusable()
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab == null) return null;
        return _hostFile == tab.FilePath ? _semanticHost : EnsureSemanticHost();
    }

    private void ShowCompletion(bool reuseStale = false)
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab == null) return;

        _completionWindow?.Close();
        var window = new CompletionWindow(EditorHost.Editor.TextArea)
        {
            CloseAutomatically = true,
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_completionWindow, window)) _completionWindow = null;
        };
        _completionWindow = window;

        var caretOffset = EditorHost.Editor.TextArea.Caret.Offset;
        var text = EditorHost.Editor.Text ?? "";

        // 替换段起点 = 前缀起点，否则已输入的字符会被保留导致重复（如 r + result → rresult）
        window.StartOffset = caretOffset - ExtractPrefix(text, caretOffset).Length;

        var host = reuseStale ? EnsureSemanticHostReusable() : EnsureSemanticHost();
        if (host != null)
        {
            var dialect = tab.Dialect;
            foreach (var item in CocoaCompletionProvider.GetCompletions(host, caretOffset, text, dialect))
                window.CompletionList.CompletionData.Add(item);
        }

        // 无候选不弹出空框
        if (window.CompletionList.CompletionData.Count == 0)
        {
            window.Close();
            return;
        }

        window.Show();
    }

    private void GoToDefinition()
    {
        var host = EnsureSemanticHost();
        if (host == null) return;

        var caretOffset = EditorHost.Editor.TextArea.Caret.Offset;
        var target = GoToDefinitionProvider.FindTarget(host, caretOffset);
        if (target == null)
            return;

        _peekPopup?.Close();
        NavigationRequested?.Invoke(target);
    }

    private static IReadOnlyList<(string FilePath, string Content)> CollectAnalysisFiles(
        EditorTabViewModel tab, MainViewModel vm)
    {
        var files = vm.CollectSearchFiles(SearchScope.Solution).ToList();
        if (!files.Any(f => string.Equals(f.FilePath, tab.FilePath, StringComparison.OrdinalIgnoreCase)))
            files.Insert(0, (tab.FilePath, tab.Content));
        return files;
    }

    /// <summary>Shift+F12：查找光标处符号在项目/解决方案内的所有引用，展示到查找结果面板。</summary>
    public bool FindReferencesAtCaret()
    {
        var tab = EditorTabs?.ActiveTab;
        var vm = MainViewModel.Shared;
        if (tab is not { IsVirtual: false, IsDesigner: false } || vm == null) return false;

        var offset = EditorHost.Editor.TextArea.Caret.Offset;
        var files = CollectAnalysisFiles(tab, vm);
        var result = ReferenceSearchService.FindReferences(
            tab.FilePath, tab.Content, offset, files, vm.SolutionTree.GetContext(tab.FilePath));
        if (result.Error != null)
        {
            vm.StatusBar.StatusText = "查找引用：" + result.Error;
            return false;
        }

        var matches = result.Locations
            .Select(loc => new SearchMatch(
                loc.FilePath, loc.Line, loc.Column, loc.Length, loc.LineText, result.SymbolName, loc.Offset))
            .ToList();
        var fileCount = result.Locations
            .Select(loc => loc.FilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        vm.ShowReferenceResults(result.SymbolName, matches,
            $"符号 \"{result.SymbolName}\" 共 {matches.Count} 处引用，{fileCount} 个文件");
        SearchResultsUpdated?.Invoke();
        return true;
    }

    /// <summary>Alt+F12：在编辑器内嵌浮窗查看光标处符号的定义片段。</summary>
    public void ShowPeekDefinition()
    {
        var tab = EditorTabs?.ActiveTab;
        var vm = MainViewModel.Shared;
        if (tab is not { IsVirtual: false, IsDesigner: false } || vm == null) return;

        var host = EnsureSemanticHost();
        if (host == null) return;
        var offset = EditorHost.Editor.TextArea.Caret.Offset;
        var target = GoToDefinitionProvider.FindTarget(host, offset);
        if (target == null)
        {
            vm.StatusBar.StatusText = "查看定义：光标处没有可定位的定义";
            return;
        }

        string? text = null;
        var open = vm.FindOpenTabViewModel(target.FilePath);
        if (open is { IsVirtual: false, IsDesigner: false })
            text = open.Content;
        else if (File.Exists(target.FilePath))
        {
            try { text = File.ReadAllText(target.FilePath); }
            catch { /* 忽略读取失败 */ }
        }
        var snippet = PeekDefinitionProvider.Build(target.FilePath, text, target.Line, target.Column);
        if (snippet == null)
        {
            vm.StatusBar.StatusText = "查看定义：无法读取定义文件";
            return;
        }

        _peekPopup?.Close();
        var codeBlock = new SelectableTextBlock
        {
            Text = snippet.Text,
            FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New"),
            FontSize = IdeMetrics.BodyFontSize,
            TextWrapping = TextWrapping.NoWrap,
        };
        ThemeBrushes.Bind(codeBlock, TextBlock.ForegroundProperty, "TextBrush");
        var title = new TextBlock
        {
            Text = $"查看定义  {snippet.Title}    F12 转到定义 · Esc 关闭",
            FontSize = IdeMetrics.CaptionFontSize,
        };
        ThemeBrushes.Bind(title, TextBlock.ForegroundProperty, "IdentifierBrush");
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(title);
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 240,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = codeBlock,
        });
        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 8),
            MaxWidth = 720,
            Child = panel,
        };
        ThemeBrushes.Bind(border, Border.BackgroundProperty, "PanelBrush");
        ThemeBrushes.Bind(border, Border.BorderBrushProperty, "AccentBrush");
        var popup = new Popup
        {
            PlacementTarget = EditorHost.Editor.TextArea,
            Placement = PlacementMode.Pointer,
            IsLightDismissEnabled = true,
            Child = border,
        };
        _peekPopup = popup;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_peekPopup, popup)) _peekPopup = null;
        };
        popup.Open();
        vm.StatusBar.StatusText = "查看定义：" + snippet.Title;
    }

    /// <summary>Ctrl+R / 右键菜单：语义重命名光标处符号（跨打开标签与项目文件）。</summary>
    public async Task RenameSymbolAtCaretAsync()
    {
        var tab = EditorTabs?.ActiveTab;
        var vm = MainViewModel.Shared;
        if (tab is not { IsVirtual: false, IsDesigner: false } || vm == null) return;

        var offset = EditorHost.Editor.TextArea.Caret.Offset;
        var files = CollectAnalysisFiles(tab, vm);
        var references = ReferenceSearchService.FindReferences(
            tab.FilePath, tab.Content, offset, files, vm.SolutionTree.GetContext(tab.FilePath));
        if (references.Error != null)
        {
            vm.StatusBar.StatusText = "重命名：" + references.Error;
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner == null) return;
        var symbolName = references.SymbolName;
        var dialog = new TextInputDialog("重命名符号",
            $"将 \"{symbolName}\"（{references.Locations.Count} 处引用）重命名为：", symbolName);
        var input = await dialog.ShowDialog<string?>(owner);
        if (input == null) return;

        var plan = RenameService.BuildPlan(files, references.Locations, symbolName, input);
        if (plan.Error != null)
        {
            var errorDialog = new ConfirmDialog("重命名符号", plan.Error, "确定", "", showCancel: false);
            await errorDialog.ShowDialog<bool>(owner);
            return;
        }

        var (changedFiles, occurrences, error) = vm.ApplyRenamedFiles(plan);
        if (error != null)
        {
            var errorDialog = new ConfirmDialog("重命名符号", "重命名失败：" + error, "确定", "", showCancel: false);
            await errorDialog.ShowDialog<bool>(owner);
            return;
        }

        var message = $"已重命名 {symbolName} → {input.Trim()}：{occurrences} 处，{changedFiles} 个文件";
        vm.StatusBar.StatusText = message;
        vm.Output.AppendLine(message);
    }

    // ─── 编辑命令（菜单/工具栏转发到编辑器）───

    /// <summary>当前活动的设计器（非设计器标签为 null）。</summary>
    private Design.DesignerView? ActiveDesignerView =>
        EditorTabs?.ActiveTab is { IsDesigner: true } tab &&
        _designerViews.TryGetValue(tab.FilePath, out var view)
            ? view
            : null;

    public void EditUndo()
    {
        if (ActiveDesignerView is { } designer) { designer.Undo(); return; }
        EditorHost.Undo();
    }

    public void EditRedo()
    {
        if (ActiveDesignerView is { } designer) { designer.Redo(); return; }
        EditorHost.Redo();
    }

    public void EditCut() => EditorHost.Cut();
    public void EditCopy() => EditorHost.Copy();
    public void EditPaste() => EditorHost.Paste();
    public void EditSelectAll() => EditorHost.SelectAll();

    /// <summary>打开文件内查找面板（Ctrl+F）。</summary>
    public void ShowFind() => EditorHost.ShowFind();

    /// <summary>注释/取消注释选中行（菜单转发）。</summary>
    public void CommentSelection() => EditorHost.CommentSelection();
    public void UncommentSelection() => EditorHost.UncommentSelection();

    /// <summary>设置当前文件断点行（可选禁用断点行，空心圆展示）。</summary>
    public void SetBreakpoints(IEnumerable<int> lines, IEnumerable<int>? disabledLines = null)
        => EditorHost.SetBreakpoints(lines, disabledLines);

    /// <summary>设置当前文件的书签行（边距蓝色标记）。</summary>
    public void SetBookmarks(IEnumerable<int> lines) => EditorHost.SetBookmarks(lines);

    /// <summary>设置调试暂停行（黄色高亮）。</summary>
    public void SetCurrentDebugLine(int? line) => EditorHost.SetCurrentDebugLine(line);

    /// <summary>当前编辑器光标行号（1-based，供条件断点/书签命令使用）。</summary>
    public int CaretLine => EditorHost.GetCaretLine();

    /// <summary>F9 / 调试菜单：在光标行切换断点。</summary>
    public void ToggleBreakpointAtCaret() => EditorHost.ToggleBreakpointAtCaret();

    /// <summary>保存：内容已在 TextEdited 中连续同步到 tab.Content，这里直接写盘。</summary>
    public void SaveActiveTab()
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab == null || string.IsNullOrEmpty(tab.FilePath)) return;
        if (tab.IsDesigner)
        {
            // 设计器标签由设计器自己的 Save 写盘（Ctrl+S 也会到这里）。
            if (_designerViews.TryGetValue(tab.FilePath, out var designer))
                designer.SaveFile();
            return;
        }
        try
        {
            File.WriteAllText(tab.FilePath, tab.Content);
            tab.MarkSaved();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"save failed: {ex.Message}");
        }
    }

    /// <summary>保存指定设计器标签（由主窗口的 Save 命令转发，写 `.Design.co`）。</summary>
    public void SaveDesignerTab(EditorTabViewModel tab)
    {
        if (tab.IsDesigner && _designerViews.TryGetValue(tab.FilePath, out var designer))
            designer.SaveFile();
    }

    private void OnEditorPointerHover(object? sender, PointerEventArgs e)
    {
        var pos = e.GetPosition(EditorHost.Editor.TextArea.TextView);
        var viewPos = EditorHost.Editor.TextArea.TextView.GetPositionFloor(pos);
        if (viewPos == null) return;

        var offset = EditorHost.Editor.Document.GetOffset(viewPos.Value.Location);

        // R9.31：调试暂停时优先显示数据提示（DataTip：表达式 = 当前暂停帧求值结果）。
        var debugger = MainViewModel.Shared?.DebuggerService;
        if (debugger is { State: DebugExecutionState.Paused } &&
            EditorTabs?.ActiveTab is { IsVirtual: false, IsDesigner: false } &&
            DebugDataTip.TryBuild(EditorHost.GetText(), offset, debugger.SelectedFrameLocals, out var dataTip))
        {
            ToolTip.SetTip(EditorHost.Editor.TextArea, dataTip);
            ToolTip.SetPlacement(EditorHost.Editor.TextArea, PlacementMode.Pointer);
            ToolTip.SetIsOpen(EditorHost.Editor.TextArea, true);
            return;
        }

        var host = EnsureSemanticHost();
        if (host == null) return;

        var hover = HoverProvider.GetHover(host, offset);
        if (hover == null) return;

        ToolTip.SetTip(EditorHost.Editor.TextArea, hover.Display);
        ToolTip.SetPlacement(EditorHost.Editor.TextArea, PlacementMode.Pointer);
        ToolTip.SetIsOpen(EditorHost.Editor.TextArea, true);
    }

    private void OnEditorPointerHoverStopped(object? sender, PointerEventArgs e)
    {
        ToolTip.SetIsOpen(EditorHost.Editor.TextArea, false);
    }

    private bool _syncingTabSelection;
    private readonly HashSet<EditorTabGroupViewModel> _watchedTabGroups = new();

    public void AttachTabs(EditorTabsViewModel tabs)
    {
        EditorTabs = tabs;
        DataContext = tabs;
        tabs.ConfirmClose = ConfirmCloseAsync;

        if (TabList != null)
        {
            TabList.ItemsSource = tabs.ActiveGroup?.Tabs;
            _syncingTabSelection = true;
            try { TabList.SelectedItem = tabs.ActiveTab; }
            finally { _syncingTabSelection = false; }
        }

        tabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorTabsViewModel.ActiveTab))
            {
                RefreshTabSelection();
                OnActiveTabChanged();
            }
            else if (e.PropertyName == nameof(EditorTabsViewModel.ActiveGroup))
            {
                RefreshTabSelection();
                RefreshGroupBar();
            }
        };

        tabs.Groups.CollectionChanged += OnTabGroupsCollectionChanged;
        WatchTabGroups(tabs);

        tabs.Tabs.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null)
            {
                foreach (var item in e.OldItems)
                {
                    if (item is EditorTabViewModel { IsDesigner: true } removed &&
                        _designerViews.Remove(removed.FilePath, out var view) &&
                        ReferenceEquals(DesignerPanel.Content, view))
                    {
                        DesignerPanel.Content = null;
                    }
                }
            }
            RefreshGroupBar();
        };

        RefreshTabSelection();
        RefreshGroupBar();
        OnActiveTabChanged();
    }

    private void WatchTabGroups(EditorTabsViewModel tabs)
    {
        foreach (var group in tabs.Groups)
        {
            if (_watchedTabGroups.Add(group))
                group.Tabs.CollectionChanged += OnGroupTabsChanged;
        }
    }

    private void OnTabGroupsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (EditorTabs != null) WatchTabGroups(EditorTabs);
        RefreshTabSelection();
        RefreshGroupBar();
    }

    private void OnGroupTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshGroupBar();

    /// <summary>同步标签栏显示当前活动组的标签与活动标签（避免 ListBox 双向绑定在切换组时回写 null）。</summary>
    private void RefreshTabSelection()
    {
        if (TabList == null || EditorTabs == null) return;
        _syncingTabSelection = true;
        try
        {
            var groupTabs = EditorTabs.ActiveGroup?.Tabs;
            if (!ReferenceEquals(TabList.ItemsSource, groupTabs))
                TabList.ItemsSource = groupTabs;
            if (!ReferenceEquals(TabList.SelectedItem, EditorTabs.ActiveTab))
                TabList.SelectedItem = EditorTabs.ActiveTab;
        }
        finally
        {
            _syncingTabSelection = false;
        }
    }

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabSelection || EditorTabs == null) return;
        if (TabList.SelectedItem is EditorTabViewModel tab)
            EditorTabs.Activate(tab);
    }

    /// <summary>重建标签组切换条（仅在存在多个组时显示）：每组显示名称/标签数/关闭按钮。</summary>
    private void RefreshGroupBar()
    {
        if (GroupChips == null || GroupBar == null) return;
        GroupChips.Children.Clear();
        var tabs = EditorTabs;
        if (tabs == null)
        {
            GroupBar.IsVisible = false;
            return;
        }

        GroupBar.IsVisible = tabs.Groups.Count > 1;
        if (!GroupBar.IsVisible) return;

        foreach (var group in tabs.Groups)
        {
            var captured = group;
            var pair = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 1,
            };

            var toggle = new ToggleButton
            {
                Content = $"{group.Title} ({group.Tabs.Count})",
                IsChecked = group.IsActive,
                Focusable = false,
            };
            toggle.Classes.Add("groupChip");
            ToolTip.SetTip(toggle, "切换标签组");
            toggle.Click += (_, _) => EditorTabs?.ActivateGroup(captured);
            pair.Children.Add(toggle);

            var close = new Button
            {
                Content = "✕",
                Focusable = false,
            };
            close.Classes.Add("groupChipClose");
            ToolTip.SetTip(close, "关闭标签组");
            close.Click += async (_, _) =>
            {
                if (EditorTabs != null)
                    await EditorTabs.RequestCloseGroupAsync(captured);
            };
            pair.Children.Add(close);

            GroupChips.Children.Add(pair);
        }
    }

    private void OnSplitGroupClick(object? sender, RoutedEventArgs e)
    {
        EditorTabs?.SplitActiveTabToNewGroup();
    }

    /// <summary>外部请求定位（错误列表双击等）。</summary>
    public void NavigateTo(EditorTabViewModel tab, int line, int col)
    {
        EditorTabs?.Activate(tab);
        OnActiveTabChanged();
        EditorHost.SetCaret(line, col);
        EditorHost.Focus();
    }

    /// <summary>更新当前活动标签的波浪线（由外部诊断结果触发）。</summary>
    public void UpdateSquiggles(EditorTabViewModel tab)
    {
        if (EditorTabs?.ActiveTab != tab) return;
        EditorHost.SetDiagnostics(tab.Diagnostics);
    }

    private Design.DesignerView GetOrCreateDesignerView(string path)
    {
        if (_designerViews.TryGetValue(path, out var existing))
            return existing;

        var view = new Design.DesignerView(path);
        view.ExternalCodeEditor = true;
        view.CodeRequested += code => DesignerCodeRequested?.Invoke(code);
        view.CodeNavigateRequested += (code, member) => DesignerCodeNavigateRequested?.Invoke(code, member);
        _designerViews[path] = view;
        return view;
    }

    private void OnActiveTabChanged()
    {
        var tab = EditorTabs?.ActiveTab;

        // 主工具栏上的设计器上下文工具栏（进入/离开设计器标签时切换）。
        ActiveDesignerChanged?.Invoke(tab is { IsDesigner: true } ? GetOrCreateDesignerView(tab.FilePath) : null);

        // 设计器标签：显示内嵌设计器（覆盖编辑器），与代码标签共用标签栏。
        if (tab is { IsDesigner: true })
        {
            _syncingEditor = false;
            PropertiesDocPanel.IsVisible = false;
            EmptyStatePanel.IsVisible = false;
            DesignerPanel.Content = GetOrCreateDesignerView(tab.FilePath);
            DesignerPanel.IsVisible = true;
            RefreshNavigationBar();
            return;
        }

        DesignerPanel.IsVisible = false;

        // 项目属性虚拟标签：显示属性页（覆盖编辑器）
        if (tab is { IsVirtual: true })
        {
            _syncingEditor = true;
            PropertiesDocPanel.DataContext = tab.ProjectProperties;
            PropertiesDocPanel.IsVisible = true;
            EmptyStatePanel.IsVisible = false;
            _syncingEditor = false;
            RefreshNavigationBar();
            return;
        }

        PropertiesDocPanel.IsVisible = false;

        if (tab == null)
        {
            _syncingEditor = false;
            EditorHost.LoadText("", null, null);
            EditorHost.SetSyntaxTree(null);
            RefreshNavigationBar();
            UpdateEmptyState();
            return;
        }

        _syncingEditor = true;
        EditorHost.LoadText(tab.Content, tab.FilePath, tab.Dialect);
        _syncingEditor = false;

        // 恢复该文件的诊断波浪线 + 语义着色
        EditorHost.SetDiagnostics(tab.Diagnostics);
        EditorHost.SetSyntaxTree(tab.SyntaxTree);
        RefreshNavigationBar();
        UpdateEmptyState();
    }

    private void OnEditorTextChanged()
    {
        if (_syncingEditor) return;
        var tab = EditorTabs?.ActiveTab;
        if (tab == null) return;

        tab.Content = EditorHost.GetText();
        RefreshNavigationBar();
        TextEdited?.Invoke(tab);
    }

    private void OnEditorCaretChanged()
    {
        var tab = EditorTabs?.ActiveTab;
        if (tab == null) return;

        tab.CursorLine = EditorHost.GetCaretLine();
        tab.CursorColumn = EditorHost.GetCaretColumn();
        UpdateNavigationSelection();
        CaretMoved?.Invoke(tab);
    }

    private void UpdateEmptyState()
    {
        // 编辑器控件常驻可见，避免 AvaloniaEdit 子控件在 IsVisible=false→true 后不再参与布局。
        // 无标签时用不透明空态面板覆盖编辑器。
        EmptyStatePanel.IsVisible = EditorTabs?.ActiveTab == null;
    }

    // ─────────── 标签拖拽 → 独立窗口 ───────────

    private EditorTabViewModel? _dragTab;
    private Point _dragStart;

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { DataContext: EditorTabViewModel tab } border) return;
        var point = e.GetCurrentPoint(this);

        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            _dragTab = null;
            ShowTabContextMenu(border, tab);
            e.Handled = true;
            return;
        }

        if (!point.Properties.IsLeftButtonPressed) return;

        // 双击预览标签固定为普通标签。
        if (e.ClickCount == 2)
        {
            EditorTabs?.PinPreview(tab);
            _dragTab = null;
            return;
        }

        _dragTab = tab;
        _dragStart = e.GetPosition(this);
    }

    /// <summary>标签右键菜单：固定预览/关闭/关闭其它/拆分到新组/移动到其它组/关闭组。</summary>
    private void ShowTabContextMenu(Control anchor, EditorTabViewModel tab)
    {
        var tabs = EditorTabs;
        if (tabs == null) return;
        var group = tabs.FindGroup(tab);
        var menu = new ContextMenu();

        if (tab.IsPreview)
        {
            var pin = new MenuItem { Header = "固定标签页" };
            pin.Click += (_, _) => tabs.PinPreview(tab);
            menu.Items.Add(pin);
            menu.Items.Add(new Separator());
        }

        var close = new MenuItem { Header = "关闭" };
        close.Click += async (_, _) => await tabs.RequestCloseAsync(tab);
        menu.Items.Add(close);

        var closeOthers = new MenuItem { Header = "关闭其他标签页" };
        closeOthers.Click += async (_, _) => await tabs.RequestCloseOtherTabsAsync(tab);
        menu.Items.Add(closeOthers);

        menu.Items.Add(new Separator());
        var split = new MenuItem { Header = "拆分到新标签组" };
        split.Click += (_, _) => tabs.SplitTabToNewGroup(tab);
        menu.Items.Add(split);

        foreach (var target in tabs.Groups.Where(g => !ReferenceEquals(g, group)).ToList())
        {
            var captured = target;
            var move = new MenuItem { Header = $"移动到 {target.Title}" };
            move.Click += (_, _) => tabs.MoveTabToGroup(tab, captured);
            menu.Items.Add(move);
        }

        if (group != null && tabs.Groups.Count > 1)
        {
            menu.Items.Add(new Separator());
            var closeGroup = new MenuItem { Header = $"关闭标签组（{group.Title}）" };
            closeGroup.Click += async (_, _) => await tabs.RequestCloseGroupAsync(group);
            menu.Items.Add(closeGroup);
        }

        menu.Open(anchor);
    }

    private void OnTabPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTab == null) return;

        var pos = e.GetPosition(this);
        var dx = pos.X - _dragStart.X;
        var dy = pos.Y - _dragStart.Y;
        if (Math.Abs(dx) > 12 || Math.Abs(dy) > 12)
        {
            var tab = _dragTab;
            _dragTab = null;
            TabDetached?.Invoke(tab);
        }
    }

    private void OnTabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragTab = null;
    }
}
