using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Cocoa.Build;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Extensions;
using Cocoa.CodeGen.Interpreter;
using Cocoa.IDE.LanguageServices;
using Cocoa.IDE.Models;
using Cocoa.IDE.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Cocoa.Text;
namespace Cocoa.IDE.ViewModels;

public partial class MainViewModel : ObservableObject
{
    /// <summary>全局共享实例（浮窗等需要访问共享服务时使用）。</summary>
    public static MainViewModel? Shared { get; private set; }

    public SolutionTreeViewModel SolutionTree { get; } = new();
    public EditorTabsViewModel EditorTabs { get; } = new();
    public ErrorListViewModel ErrorList { get; } = new();
    public OutputViewModel Output { get; } = new();
    public StatusBarViewModel StatusBar { get; } = new();
    public PropertiesViewModel Properties { get; } = new();
    public DocumentOutlineViewModel Outline { get; } = new();
    public BuildService BuildService { get; } = new();
    public DiagnosticService DiagnosticService { get; } = new();
    public DebuggerService DebuggerService { get; } = new();
    public GlobalSearchViewModel Search { get; } = new();
    public BookmarkService Bookmarks { get; } = new();
    public NavigationHistory NavigationHistory { get; } = new();

    /// <summary>M7 调试面板数据。</summary>
    public ObservableCollection<LocalVariable> DebugLocals { get; } = new();
    public ObservableCollection<StackFrame> DebugCallStack { get; } = new();
    public ObservableCollection<string> ImmediateHistory { get; } = new();

    [ObservableProperty]
    private string _immediateInput = "";

    [ObservableProperty]
    private bool _breakOnFirstChanceExceptions;

    partial void OnBreakOnFirstChanceExceptionsChanged(bool value)
    {
        DebuggerService.BreakOnFirstChanceExceptions = value;
        StatusBar.StatusText = value ? "首次异常时中断：已开启" : "首次异常时中断：已关闭";
    }

    /// <summary>断点窗口 / 监视窗口 / 书签窗口 / 查找结果 / 任务列表数据。</summary>
    public ObservableCollection<BreakpointItemViewModel> BreakpointItems { get; } = new();
    public ObservableCollection<WatchItemViewModel> WatchItems { get; } = new();
    public ObservableCollection<BookmarkItemViewModel> BookmarkItems { get; } = new();
    public ObservableCollection<TodoItemViewModel> TodoItems { get; } = new();

    /// <summary>重新扫描解决方案源码注释中的 TODO/FIXME/HACK/XXX 任务标记。</summary>
    public int RefreshTodoTasks()
    {
        var files = CollectSearchFiles(SearchScope.Solution);
        var items = TodoScanner.ScanFiles(files);
        TodoItems.Clear();
        foreach (var item in items)
            TodoItems.Add(new TodoItemViewModel(item));
        StatusBar.StatusText = $"任务列表：{TodoItems.Count} 项";
        return TodoItems.Count;
    }

    public IReadOnlyList<string> BuildConfigurations { get; } = new[] { "Debug", "Release" };

    [ObservableProperty]
    private string _buildConfiguration = "Debug";

    public ProjectConfiguration CurrentConfiguration =>
        string.Equals(BuildConfiguration, "Release", StringComparison.OrdinalIgnoreCase)
            ? ProjectConfiguration.Release
            : ProjectConfiguration.Debug;

    partial void OnBuildConfigurationChanged(string value)
    {
        var normalized = string.Equals(value, "Release", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
        SettingsService.Current.Settings.BuildConfiguration = normalized;
        SettingsService.Current.Save();
        StatusBar.Configuration = normalized;
        StatusBar.StatusText = $"生成配置：{normalized}";
    }

    /// <summary>调试暂停在 (文件, 行)，供视图打开并高亮。</summary>
    public event Action<string, int>? DebugPausedAt;

    /// <summary>项目属性页请求添加引用（由主窗口弹文件选择器）。</summary>
    public event Action<ProjectPropertiesViewModel>? PropertiesAddReferenceRequested;

    /// <summary>右键“设为启动项目”记住的启动项目路径（F5/Ctrl+F5 优先用它）。</summary>
    public string? StartupProjectPath { get; private set; }

    private Window? MainWindow => App.Current?.ApplicationLifetime is
        IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;

    public MainViewModel()
    {
        Shared = this;
        Search.History = SettingsService.Current.Settings.SearchHistory ??= new SearchHistory();
        _buildConfiguration = string.Equals(SettingsService.Current.Settings.BuildConfiguration, "Release", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";
        StatusBar.Configuration = _buildConfiguration;

        SolutionTree.FileActivated += path => OpenFile(path);
        EditorTabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorTabs.ActiveTab))
                OnActiveTabChanged();
        };
        EditorTabs.ProjectPropertiesSaved += () =>
        {
            SolutionTree.Refresh();
            EditorTabs.ReloadAllProjectProperties();
            StatusBar.StatusText = "项目属性已保存";
        };
        EditorTabs.ProjectReferenceAddRequested += props => PropertiesAddReferenceRequested?.Invoke(props);
        EditorTabs.ProjectReferenceRemoveRequested += (props, reference) =>
        {
            if (ProjectFileService.RemoveReference(props.ProjectFilePath, reference, out var error))
            {
                SolutionTree.Refresh();
                props.NotifyReferencesChanged();
                StatusBar.StatusText = "已移除引用";
            }
            else
            {
                Output.AppendLine("error: 移除引用失败：" + error);
            }
        };
        Outline.NavigateRequested += line =>
        {
            var tab = EditorTabs.ActiveTab;
            if (tab != null) EditorTabsRegistry.RequestNavigate(tab, line, 1);
        };
        ErrorList.ItemActivated += item => NavigateToError(item);
        BuildService.OutputLine += line => Output.AppendLine(line);
        BuildService.ErrorReported += (file, line, col, msg, isError) =>
            ErrorList.Add(file, line, col, msg, isError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning);
        BuildService.BuildFinished += (success, errors, warnings) =>
            StatusBar.SetBuildResult(success, errors, warnings);
        BuildService.RunFinished += code =>
            StatusBar.StatusText = code == 0 ? "运行结束（退出代码 0）" : $"运行结束（退出代码 {code}）";

        DebuggerService.Paused += OnDebugPaused;
        DebuggerService.Exited += OnDebugExited;
        DebuggerService.OutputLine += line => Output.AppendLine(line);
        DebuggerService.BreakpointsChanged += _ => RefreshBreakpointItems();
        Bookmarks.Changed += _ => RefreshBookmarkItems();

        RefreshBreakpointItems();
        RefreshBookmarkItems();

        EditorTabs.Tabs.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null)
            {
                foreach (EditorTabViewModel tab in e.OldItems)
                    DiagnosticService.CloseFile(tab.FilePath);
            }
        };

        // 实时诊断：派发到所有已注册的标签集合（主窗口 + 浮窗）
        DiagnosticService.DiagnosticsReady += (filePath, tree, diagnostics) =>
        {
            foreach (var set in EditorTabsRegistry.All)
            {
                foreach (var tab in set.Tabs.Where(t => t.FilePath == filePath))
                {
                    tab.SyntaxTree = tree;
                    tab.Diagnostics = diagnostics;
                }
            }

            // 若该文件正显示在主窗口，同步进错误列表
            if (ErrorList != null)
            {
                var active = EditorTabs.ActiveTab;
                if (active != null && active.FilePath == filePath)
                    ErrorList.ReplaceFile(filePath, diagnostics);
            }

            EditorTabsRegistry.PublishDiagnostics(filePath, diagnostics);
        };
    }

    /// <summary>实时诊断通过 <see cref="EditorTabsRegistry.PublishDiagnostics"/> 广播给各窗口。</summary>

    public void InitializeServices()
    {
        // 打开当前活动文件触发一次初始诊断
        if (EditorTabs.ActiveTab != null)
            Reanalyze(EditorTabs.ActiveTab);
    }

    public void OpenFile(string path, bool preview = false)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            SettingsService.Current.AddRecent(SettingsService.Current.Settings.RecentFiles, path);

        // 若该文件已在任意窗口打开为文本标签，直接激活（设计器标签不算）。
        foreach (var set in EditorTabsRegistry.All)
        {
            var existing = set.Tabs.FirstOrDefault(t => t.FilePath == path && !t.IsDesigner);
            if (existing != null)
            {
                if (!preview && existing.IsPreview) existing.IsPreview = false;
                set.Activate(existing);
                FileActivated?.Invoke(path);
                return;
            }
        }

        EditorTabs.OpenFile(path, preview);
        var tab = EditorTabs.ActiveTab;
        if (tab != null && tab.FilePath == path && !tab.IsDesigner)
            Reanalyze(tab);
    }

    /// <summary>R9.28：以预览标签打开文件（快速打开等；再次预览打开会替换当前组的预览标签）。</summary>
    public void OpenPreviewFile(string path) => OpenFile(path, preview: true);

    /// <summary>会话恢复后为所有已加载文本标签建立语法树/诊断（并刷新当前大纲）。</summary>
    public void ReanalyzeRestoredTabs()
    {
        foreach (var tab in EditorTabs.Tabs.Where(t => !t.IsVirtual && !t.IsDesigner).ToList())
            Reanalyze(tab);
    }

    /// <summary>通知主窗口激活某标签（供浮窗拖回/错误导航使用）。</summary>
    public event Action<string>? FileActivated;

    /// <summary>请求主窗口打开窗体设计器（传入 `.Design.co` 路径）。</summary>
    public event Action<string>? DesignerRequested;

    /// <summary>
    /// F7：代码 ⇄ 设计器（VS 同款）。
    /// 当前文档是 `X.co` 且存在 `X.Design.co` → 打开设计器；
    /// 当前文档是 `X.Design.co` → 打开 `X.co` 代码。
    /// </summary>
    [RelayCommand]
    private void ToggleDesigner()
    {
        var path = EditorTabs.ActiveTab?.FilePath
                   ?? (SolutionTree.SelectedNode is { FullPath: not null } node ? node.FullPath : null);
        if (string.IsNullOrEmpty(path))
            return;

        if (path.EndsWith(".Design.co", StringComparison.OrdinalIgnoreCase))
        {
            OpenFile(path[..^".Design.co".Length] + ".co");
            return;
        }

        var design = path[..^".co".Length] + ".Design.co";
        if (File.Exists(design))
            DesignerRequested?.Invoke(design);
    }

    private void Reanalyze(EditorTabViewModel tab)
    {
        var context = SolutionTree.GetContext(tab.FilePath);
            DiagnosticService.TextChanged(tab.FilePath, tab.Content, context);
        Outline.Refresh(tab.Content, tab.FilePath);
    }

    private void OnActiveTabChanged()
    {
        var tab = EditorTabs.ActiveTab;
        if (tab == null)
        {
            StatusBar.ResetActiveDocument();
            Properties.Clear();
            return;
        }

        if (tab.IsVirtual)
        {
            StatusBar.Language = "项目属性";
            StatusBar.CursorPosition = "";
            Properties.Clear();
            Outline.Refresh("", null);
            return;
        }

        StatusBar.Language = tab.Dialect;
        StatusBar.CursorPosition = $"Ln {tab.CursorLine}, Col {tab.CursorColumn}";
        Properties.ShowDocument(tab);
        Outline.Refresh(tab.Content, tab.FilePath);

        if (SolutionTree.AutoSync)
            SolutionTree.SyncToFile(tab.FilePath);
    }

    /// <summary>树节点选中 → 属性窗口自动填充。</summary>
    public void ShowNodeProperties(TreeNodeViewModel node)
    {
        if (node != null)
            Properties.ShowNode(node);
    }

    /// <summary>项目节点 → 打开项目属性页（VS 风格文档标签）。</summary>
    public void OpenProjectProperties(TreeNodeViewModel node)
    {
        var project = SolutionTree.ResolveProject(node);
        if (project == null) return;
        EditorTabs.OpenProjectProperties(project);
        StatusBar.StatusText = $"项目属性：{project.Name}";
    }

    private void NavigateToError(ErrorItemViewModel item)
    {
        if (string.IsNullOrEmpty(item.FilePath)) return;
        NavigateToLocation(item.FilePath, item.Line, item.Column);
    }

    private EditorTabViewModel? FindOpenTab(string filePath)
    {
        foreach (var set in EditorTabsRegistry.All)
        {
            var tab = set.Tabs.FirstOrDefault(t => t.FilePath == filePath && !t.IsVirtual && !t.IsDesigner)
                      ?? set.Tabs.FirstOrDefault(t => t.FilePath == filePath);
            if (tab != null) return tab;
        }
        return null;
    }

    private EditorTabViewModel? FindOpenTextTab(string filePath)
    {
        foreach (var set in EditorTabsRegistry.All)
        {
            var tab = set.Tabs.FirstOrDefault(t => t.FilePath == filePath && !t.IsVirtual && !t.IsDesigner);
            if (tab != null) return tab;
        }
        return null;
    }

    /// <summary>公开版：查找任意窗口已打开的文件标签（F12/错误跳转用）。</summary>
    public EditorTabViewModel? FindOpenTabViewModel(string filePath) => FindOpenTab(filePath);

    /// <summary>编辑器内容变化时触发实时诊断（视图在 TextChanged 时调用）。</summary>
    public void EditorTextChanged(EditorTabViewModel tab)
    {
        Reanalyze(tab);
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        if (MainWindow == null) return;

        var files = await MainWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开文件",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Cocoa 文件") { Patterns = new[] { "*.co" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            }
        });

        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (path != null)
                OpenFile(path);
        }
    }

    /// <summary>打开解决方案/项目路径（最近列表、启动参数、菜单共用）。</summary>
    public void OpenSolution(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        SolutionTree.LoadPath(path);
        RestoreStartupProject(path);
        StatusBar.SolutionName = SolutionTree.SolutionName;
        SettingsService.Current.AddRecent(SettingsService.Current.Settings.RecentProjects, path);
    }

    private void RestoreStartupProject(string loadedPath)
    {
        StartupProjectPath = null;
        var key = SolutionTree.CurrentSolution?.FilePath ?? SolutionTree.CurrentProject?.FilePath ?? loadedPath;
        if (string.IsNullOrEmpty(key)) return;
        var settings = SettingsService.Current.Settings.StartupProjects;
        var match = settings.FirstOrDefault(kv =>
            string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(match.Value)) return;
        if (SolutionTree.Projects.Any(p => string.Equals(p.FilePath, match.Value, StringComparison.OrdinalIgnoreCase)))
            StartupProjectPath = match.Value;
    }

    /// <summary>按扩展名路由打开路径（.cosln/.coproj → 解决方案，其余 → 文件）。</summary>
    public void OpenRecentPath(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".cosln" or ".coproj") OpenSolution(path);
        else OpenFile(path);
    }

    /// <summary>M6：显示「最近/固定项目」启动窗口并执行用户选择。</summary>
    public async Task ShowStartupDialogAsync()
    {
        if (MainWindow is not { } owner) return;

        var dialog = new StartupDialog();
        await dialog.ShowDialog<StartupAction>(owner);
        switch (dialog.Action)
        {
            case StartupAction.OpenRecent when dialog.SelectedPath != null:
                OpenRecentPath(dialog.SelectedPath);
                break;
            case StartupAction.NewProject:
                await NewProjectAsync();
                break;
            case StartupAction.OpenSolution:
                await OpenSolutionPickerAsync();
                break;
            case StartupAction.OpenFile:
                await OpenFileAsync();
                break;
        }
    }

    [RelayCommand]
    private async Task OpenRecentProjectsAsync() => await ShowStartupDialogAsync();

    [RelayCommand]
    private async Task OpenSolutionPickerAsync()
    {
        if (MainWindow == null) return;

        var files = await MainWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开解决方案",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Cocoa 解决方案") { Patterns = new[] { "*.cosln", "*.coproj" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            }
        });

        if (files.Count > 0)
        {
            var path = files[0].TryGetLocalPath();
            if (path != null)
                OpenSolution(path);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (EditorTabs.ActiveTab == null) return;
        await SaveTabAsync(EditorTabs.ActiveTab);
    }

    [RelayCommand]
    private async Task SaveAllAsync()
    {
        foreach (var tab in EditorTabs.Tabs.Where(t => t.IsModified))
            await SaveTabAsync(tab);
    }

    /// <summary>保存指定路径集合中已修改的标签（重命名/删除前同步磁盘）。</summary>
    public async Task SaveTabsForPathsAsync(IEnumerable<string> paths)
    {
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        foreach (var tab in EditorTabs.Tabs
                     .Where(t => t.IsModified && !t.IsVirtual && set.Contains(t.FilePath))
                     .ToList())
        {
            await SaveTabAsync(tab);
        }
    }

    private async Task SaveTabAsync(EditorTabViewModel tab)
    {
        // 设计器标签的 Content 是空的（内容由 DesignerView 承载），必须交给设计器写盘，
        // 否则 Ctrl+S 会把 .Design.co 截断成 0 字节。
        if (tab.IsDesigner)
        {
            DesignerSaveRequested?.Invoke(tab);
            return;
        }

        try
        {
            await File.WriteAllTextAsync(tab.FilePath, tab.Content);
            tab.MarkSaved();
        }
        catch (Exception ex)
        {
            Output.AppendLine($"error: 保存失败 '{tab.FilePath}': {ex.Message}");
        }
    }

    /// <summary>设计器标签保存请求（由宿主窗口转给内嵌设计器）。</summary>
    public event Action<EditorTabViewModel>? DesignerSaveRequested;

    [RelayCommand]
    private async Task CloseTabAsync()
    {
        if (EditorTabs.ActiveTab != null)
            await EditorTabs.RequestCloseAsync(EditorTabs.ActiveTab);
    }

    /// <summary>编辑动作请求（撤销/重做/剪切/复制/粘贴/全选），由视图转发到编辑器。</summary>
    public event Action<string>? EditActionRequested;

    [RelayCommand]
    private void Undo() => EditActionRequested?.Invoke("Undo");
    [RelayCommand]
    private void Redo() => EditActionRequested?.Invoke("Redo");
    [RelayCommand]
    private void Cut() => EditActionRequested?.Invoke("Cut");
    [RelayCommand]
    private void Copy() => EditActionRequested?.Invoke("Copy");
    [RelayCommand]
    private void Paste() => EditActionRequested?.Invoke("Paste");
    [RelayCommand]
    private void SelectAll() => EditActionRequested?.Invoke("SelectAll");
    [RelayCommand]
    private void Find() => EditActionRequested?.Invoke("Find");
    [RelayCommand]
    private void FindInFiles() => EditActionRequested?.Invoke("FindInFiles");
    [RelayCommand]
    private void ReplaceInFiles() => EditActionRequested?.Invoke("ReplaceInFiles");
    [RelayCommand]
    private void QuickOpen() => EditActionRequested?.Invoke("QuickOpen");
    [RelayCommand]
    private void GoToLine() => EditActionRequested?.Invoke("GoToLine");
    [RelayCommand]
    private void NavigateBack() => GoBack();
    [RelayCommand]
    private void NavigateForward() => GoForward();
    [RelayCommand]
    private void ToggleBookmark() => EditActionRequested?.Invoke("ToggleBookmark");
    [RelayCommand]
    private void NextBookmark() => EditActionRequested?.Invoke("NextBookmark");
    [RelayCommand]
    private void PreviousBookmark() => EditActionRequested?.Invoke("PreviousBookmark");
    [RelayCommand]
    private void ToggleBreakpoint() => EditActionRequested?.Invoke("ToggleBreakpoint");
    [RelayCommand]
    private void ClearAllBreakpoints() => ClearBreakpoints();

    /// <summary>M6：切换主题（Dark/Light）并持久化；刷新树以重算图标配色。</summary>
    [RelayCommand]
    private void SetTheme(string? variant)
    {
        var value = string.Equals(variant, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        SettingsService.Current.Settings.ThemeVariant = value;
        SettingsService.Current.Save();
        App.ApplyTheme(value);
        NotifyThemeApplied();
    }

    /// <summary>主题/外观变更后刷新树图标与状态栏（选项对话框保存后调用）。</summary>
    public void NotifyThemeApplied()
    {
        SolutionTree.Refresh();
        StatusBar.StatusText = SettingsService.Current.Settings.ThemeVariant == "Light"
            ? "已切换到浅色主题"
            : "已切换到深色主题";
    }

    /// <summary>新建项目向导：弹对话框 → 生成工程 → 加载返回的解决方案。</summary>
    public async Task<NewProjectService.NewProjectResult?> ShowNewProjectDialog(Window owner)
    {
        var dialog = new NewProjectDialog();
        return await dialog.ShowDialog<NewProjectService.NewProjectResult?>(owner);
    }

    [RelayCommand]
    private async Task NewProjectAsync()
    {
        if (MainWindow == null) return;

        var result = await ShowNewProjectDialog(MainWindow);
        if (result == null) return;

        SolutionTree.LoadPath(result.SolutionPath);
        RestoreStartupProject(result.SolutionPath);
        StatusBar.SolutionName = SolutionTree.SolutionName;

        Output.Clear();
        Output.AppendLine($"已创建：{string.Join(" / ", result.CreatedFiles.Select(Path.GetFileName))}");
        StatusBar.StatusText = "新建项目完成";
    }

    [RelayCommand]
    private async Task BuildAsync()
    {
        Output.Clear();
        ErrorList.Clear();

        if (SolutionTree.CurrentSolution != null)
            await BuildService.BuildSolutionAsync(SolutionTree.CurrentSolution, configuration: CurrentConfiguration);
        else if (SolutionTree.CurrentProject != null)
            await BuildService.BuildProjectAsync(SolutionTree.CurrentProject, configuration: CurrentConfiguration);
        else
            Output.AppendLine("error: 请先打开解决方案或项目");
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        var exeProject = ResolveExecutableProject();
        if (exeProject == null) return;

        Output.Clear();
        ErrorList.Clear();
        var args = ProjectFileService.GetStartArguments(exeProject.FilePath);
        if (args.Length > 0)
            Output.AppendLine($"启动参数：{args}");
        await BuildService.RunAsync(exeProject, CurrentConfiguration, args);
    }

    [RelayCommand]
    private async Task RebuildAsync()
    {
        Output.Clear();
        ErrorList.Clear();

        if (SolutionTree.CurrentSolution != null)
            await BuildService.BuildSolutionAsync(SolutionTree.CurrentSolution, noIncremental: true, configuration: CurrentConfiguration);
        else if (SolutionTree.CurrentProject != null)
            await BuildService.BuildProjectAsync(SolutionTree.CurrentProject, noIncremental: true, configuration: CurrentConfiguration);
        else
            Output.AppendLine("error: 请先打开解决方案或项目");
    }

    [RelayCommand]
    private void Clean()
    {
        Output.Clear();

        var projects = SolutionTree.CurrentSolution != null
            ? SolutionTree.Projects.ToList()
            : SolutionTree.CurrentProject != null
                ? new List<CocoaProjectFile> { SolutionTree.CurrentProject }
                : new List<CocoaProjectFile>();

        if (projects.Count == 0)
        {
            Output.AppendLine("error: 请先打开解决方案或项目");
            return;
        }

        foreach (var project in projects)
        {
            try
            {
                var outputDir = ProjectLaunchHelper.GetOutputDirectory(project, CurrentConfiguration);
                if (Directory.Exists(outputDir))
                {
                    Directory.Delete(outputDir, true);
                    Output.AppendLine($"已清理：{outputDir}");
                }
            }
            catch (Exception ex)
            {
                Output.AppendLine($"error: 清理失败 '{project.Name}': {ex.Message}");
            }
        }

        StatusBar.StatusText = "清理完成";
    }

    // ─── 解决方案资源管理器右键：按节点操作 ───

    /// <summary>生成节点（项目 → 该项目；解决方案 → 整个解决方案）。</summary>
    public async Task BuildNodeAsync(TreeNodeViewModel node)
    {
        var project = node.IsProject ? SolutionTree.ResolveProject(node) : null;
        if (project != null)
        {
            Output.Clear();
            ErrorList.Clear();
            await BuildService.BuildProjectAsync(project, configuration: CurrentConfiguration);
        }
        else
        {
            await BuildAsync();
        }
    }

    public async Task RebuildNodeAsync(TreeNodeViewModel node)
    {
        var project = node.IsProject ? SolutionTree.ResolveProject(node) : null;
        if (project != null)
        {
            Output.Clear();
            ErrorList.Clear();
            await BuildService.BuildProjectAsync(project, noIncremental: true, configuration: CurrentConfiguration);
        }
        else
        {
            await RebuildAsync();
        }
    }

    public void CleanNode(TreeNodeViewModel node)
    {
        var project = node.IsProject ? SolutionTree.ResolveProject(node) : null;
        if (project == null)
        {
            Clean();
            return;
        }

        Output.Clear();
        try
        {
            var dir = ProjectLaunchHelper.GetOutputDirectory(project, CurrentConfiguration);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
                Output.AppendLine($"已清理：{dir}");
            }
        }
        catch (Exception ex)
        {
            Output.AppendLine($"error: 清理失败 '{project.Name}': {ex.Message}");
        }
    }

    public async Task RunNodeAsync(TreeNodeViewModel node)
    {
        var project = SolutionTree.ResolveProject(node);
        if (project == null || project.Output != ProjectOutputFormat.Executable)
        {
            Output.AppendLine("error: 该项目不是可执行项目");
            return;
        }

        Output.Clear();
        ErrorList.Clear();
        var args = ProjectFileService.GetStartArguments(project.FilePath);
        if (args.Length > 0)
            Output.AppendLine($"启动参数：{args}");
        await BuildService.RunAsync(project, CurrentConfiguration, args);
    }

    public void DebugNode(TreeNodeViewModel node)
    {
        var project = node.IsProject ? SolutionTree.ResolveProject(node) : null;
        if (project == null)
        {
            DebugStart();
            return;
        }
        StartDebugFor(project);
    }

    public void SetStartupProject(TreeNodeViewModel node)
    {
        var project = SolutionTree.ResolveProject(node);
        if (project == null) return;
        if (project.Output != ProjectOutputFormat.Executable)
        {
            Output.AppendLine("error: 只有可执行项目可以设为启动项目");
            return;
        }
        StartupProjectPath = project.FilePath;
        var key = SolutionTree.CurrentSolution?.FilePath ?? SolutionTree.CurrentProject?.FilePath ?? project.FilePath;
        SettingsService.Current.Settings.StartupProjects[key] = project.FilePath;
        SettingsService.Current.Save();
        Output.AppendLine($"启动项目已设为：{project.Name}");
        StatusBar.StatusText = $"启动项目：{project.Name}";
    }

    [RelayCommand]
    private void Stop()
    {
        BuildService.Stop();
        if (DebuggerService.IsActive)
            DebugStop();
    }

    // ─── M7 调试 ───

    [RelayCommand]
    private void DebugStart()
    {
        // F5 语义：已暂停 → 继续；运行中 → 忽略；否则启动
        if (DebuggerService.State == DebugExecutionState.Paused)
        {
            DebuggerService.Continue();
            return;
        }
        if (DebuggerService.State == DebugExecutionState.Running) return;

        var project = ResolveExecutableProject();
        if (project == null) return;
        StartDebugFor(project);
    }

    private void StartDebugFor(CocoaProjectFile project)
    {
        if (project.Output != ProjectOutputFormat.Executable)
        {
            Output.AppendLine($"error: '{project.Name}' 不是可执行项目");
            return;
        }

        var compilation = BuildDebugCompilation(project);
        if (compilation == null) return;

        if (compilation.GetDiagnostics().HasErrors())
        {
            Output.Clear();
            Output.AppendLine("error: 存在编译错误，无法启动调试");
            return;
        }

        Output.Clear();
        ImmediateHistory.Clear();
        var argumentsText = ProjectFileService.GetStartArguments(project.FilePath);
        var arguments = CommandLineArguments.Split(argumentsText);
        Output.AppendLine($"开始调试 '{project.Name}'（{BuildConfiguration}）…");
        if (arguments.Length > 0)
            Output.AppendLine("启动参数：" + argumentsText);
        StatusBar.StatusText = "调试中";
        DebuggerService.Start(compilation, arguments);
    }

    [RelayCommand]
    private void DebugContinue() => DebuggerService.Continue();

    [RelayCommand]
    private void DebugStepOver() => DebuggerService.StepOver();

    [RelayCommand]
    private void DebugStepInto() => DebuggerService.StepInto();

    [RelayCommand]
    private void DebugStepOut() => DebuggerService.StepOut();

    [RelayCommand]
    private void DebugStop()
    {
        DebuggerService.Stop();
        DebugLocals.Clear();
        DebugCallStack.Clear();
        RefreshWatches();
        DebuggerService.SelectFrame(0);
        StatusBar.StatusText = "已停止调试";
    }

    private void OnDebugPaused()
    {
        RefreshDebugFrameLocals();

        DebugCallStack.Clear();
        var frames = DebuggerService.CallStack;
        foreach (var frame in frames)
            DebugCallStack.Add(frame);

        RefreshWatches();

        var top = frames.FirstOrDefault();
        var exception = DebuggerService.PausedException;
        if (exception != null)
        {
            Output.AppendLine("首次异常：" + exception.GetType().Name + "：" + exception.Message);
            StatusBar.StatusText = $"调试暂停（首次异常：{exception.Message}，{frames.Count} 帧）";
        }
        else
        {
            StatusBar.StatusText = top != null && !string.IsNullOrEmpty(top.Function)
                ? $"调试暂停：{top.Function}（{frames.Count} 帧）"
                : $"调试暂停（{frames.Count} 帧）";
        }

        if (top?.FilePath != null && top.Line > 0)
            DebugPausedAt?.Invoke(top.FilePath, top.Line);
    }

    private void RefreshDebugFrameLocals()
    {
        DebugLocals.Clear();
        foreach (var local in DebuggerService.SelectedFrameLocals ?? Enumerable.Empty<LocalVariable>())
            DebugLocals.Add(local);
    }

    /// <summary>切换调用栈选中帧：刷新局部变量并基于该帧重算监视表达式；返回选中帧供宿主导航。</summary>
    public StackFrame? SelectDebugFrame(int index)
    {
        if (DebuggerService.State != DebugExecutionState.Paused) return null;
        DebuggerService.SelectFrame(index);
        RefreshDebugFrameLocals();
        RefreshWatches();
        var frame = DebuggerService.SelectedFrame;
        if (frame != null)
        {
            var indexText = DebuggerService.SelectedFrameIndex + 1;
            var frameCount = DebuggerService.CallStack.Count;
            StatusBar.StatusText = $"调试帧：{frame.Function}（{indexText}/{frameCount}）";
        }
        return frame;
    }

    /// <summary>立即窗口：在所选调用栈帧上下文求值，并把输入/结果/错误追加到历史。</summary>
    public bool EvaluateImmediate(string? expression)
    {
        var text = expression?.Trim() ?? "";
        if (text.Length == 0) return false;
        ImmediateHistory.Add("> " + text);

        if (DebuggerService.State != DebugExecutionState.Paused)
        {
            ImmediateHistory.Add("错误：调试器未暂停");
            return false;
        }

        if (DebuggerService.TryEvaluateImmediate(text, out var value, out var error))
        {
            ImmediateHistory.Add(DebugExpressionEvaluator.FormatValue(value));
            return true;
        }

        ImmediateHistory.Add("错误：" + (error ?? "求值失败"));
        return false;
    }

    public void ClearImmediate() => ImmediateHistory.Clear();

    private void OnDebugExited()
    {
        DebugLocals.Clear();
        DebugCallStack.Clear();
        RefreshWatches();
        if (DebuggerService.Error != null)
        {
            var message = "error: 调试异常：" + DebuggerService.Error.Message;
            Output.AppendLine(message);
            StatusBar.StatusText = $"调试异常：{DebuggerService.Error.Message}";
        }
        else
        {
            Output.AppendLine("调试结束");
            StatusBar.StatusText = DebuggerService.ReturnValue != null
                ? $"调试结束（返回值：{DebuggerService.ReturnValue}）"
                : "调试结束";
        }
    }

    /// <summary>为调试构建解释器编译（含活动标签未保存内容；项目引用递归并入被引用项目源码，支持多项目调试）。</summary>
    private Compilation? BuildDebugCompilation(CocoaProjectFile project)
    {
        var files = new List<string>();
        var references = new List<string>();
        var visitedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectDebugProjectSources(project, visitedProjects, files, references);

        if (files.Count == 0)
        {
            Output.AppendLine("error: 项目没有源文件");
            return null;
        }

        // 所有已打开文本标签的未保存内容都参与调试编译（不只是当前活动标签）。
        var openTabs = new Dictionary<string, EditorTabViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in EditorTabsRegistry.All)
        {
            foreach (var tab in set.Tabs)
            {
                if (tab.IsVirtual || tab.IsDesigner || string.IsNullOrEmpty(tab.FilePath)) continue;
                openTabs[tab.FilePath] = tab;
            }
        }

        var trees = new List<SyntaxTree>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!added.Add(file)) continue;
            if (openTabs.TryGetValue(file, out var openTab))
            {
                trees.Add(SyntaxTree.Parse(SourceText.From(openTab.Content, file)));
            }
            else
            {
                try { trees.Add(SyntaxTree.Load(file)); }
                catch { /* 忽略损坏文件 */ }
            }
        }

        return project.Entry == null
            ? Compilation.Create(references.ToArray(), trees.ToArray())
            : Compilation.Create(project.Entry, references.ToArray(), trees.ToArray());
    }

    private static void CollectDebugProjectSources(
        CocoaProjectFile project,
        HashSet<string> visitedProjects,
        List<string> files,
        List<string> references)
    {
        var fullProjectPath = Path.GetFullPath(project.FilePath);
        if (!visitedProjects.Add(fullProjectPath)) return;

        foreach (var file in Glob.Expand(project.SourcePatterns, project.Directory).Files)
            files.Add(file);

        foreach (var reference in project.References)
        {
            var path = Path.IsPathRooted(reference)
                ? reference
                : Path.GetFullPath(Path.Combine(project.Directory, reference));

            if (path.EndsWith(".coproj", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(path)) continue;
                try
                {
                    var referencedProject = CocoaProjectFile.Load(path);
                    CollectDebugProjectSources(referencedProject, visitedProjects, files, references);
                }
                catch
                {
                    // 损坏的项目引用跳过
                }
                continue;
            }

            if (File.Exists(path) && !references.Contains(path, StringComparer.OrdinalIgnoreCase))
                references.Add(path);
        }
    }

    private CocoaProjectFile? ResolveExecutableProject()
    {
        if (SolutionTree.CurrentSolution != null)
        {
            var selected = StartupProjectSelector.Select(
                SolutionTree.Projects,
                StartupProjectPath,
                EditorTabs.ActiveTab?.FilePath,
                out var info,
                out var error);
            if (!string.IsNullOrEmpty(info))
            {
                Output.AppendLine(info);
                StatusBar.StatusText = info;
            }
            if (selected == null)
            {
                if (!string.IsNullOrEmpty(error)) Output.AppendLine("error: " + error);
                return null;
            }
            return selected;
        }

        if (SolutionTree.CurrentProject != null)
        {
            if (SolutionTree.CurrentProject.Output != ProjectOutputFormat.Executable)
            {
                Output.AppendLine("error: 当前项目不是可执行项目");
                return null;
            }
            return SolutionTree.CurrentProject;
        }

        Output.AppendLine("error: 请先打开解决方案或项目");
        return null;
    }

    /// <summary>供“启动参数…”对话框使用：解析当前启动/活动可执行项目，不输出报错。</summary>
    public CocoaProjectFile? TryResolveStartupProjectForEdit()
    {
        if (SolutionTree.CurrentSolution != null)
        {
            var selected = StartupProjectSelector.Select(
                SolutionTree.Projects,
                StartupProjectPath,
                EditorTabs.ActiveTab?.FilePath,
                out _,
                out _);
            if (selected != null) return selected;
            return SolutionTree.Projects.FirstOrDefault(p => p.Output == ProjectOutputFormat.Executable);
        }
        return SolutionTree.CurrentProject ?? SolutionTree.Projects.FirstOrDefault();
    }

    // ─── 断点 / 监视窗口 ───

    private void RefreshBreakpointItems()
    {
        var infos = DebuggerService.AllBreakpointInfos;
        if (BreakpointItems.Count == infos.Count)
        {
            var same = true;
            for (var i = 0; i < infos.Count; i++)
            {
                var item = BreakpointItems[i];
                var info = infos[i];
                if (!string.Equals(item.FilePath, info.FilePath, StringComparison.OrdinalIgnoreCase) ||
                    item.Line != info.Line ||
                    !string.Equals(item.Condition, info.Condition, StringComparison.Ordinal) ||
                    item.IsEnabled != info.IsEnabled ||
                    item.HitCount != info.HitCount ||
                    !string.Equals(item.HitCondition, info.HitCondition, StringComparison.Ordinal) ||
                    !string.Equals(item.LogMessage, info.LogMessage, StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
            if (same) return;
        }

        BreakpointItems.Clear();
        foreach (var info in infos)
            BreakpointItems.Add(new BreakpointItemViewModel(info, OnBreakpointItemEnabledChanged));
    }

    private void OnBreakpointItemEnabledChanged(BreakpointItemViewModel item)
    {
        DebuggerService.SetBreakpointEnabled(item.FilePath, item.Line, item.IsEnabled);
    }

    public void RemoveBreakpoint(BreakpointItemViewModel? item)
    {
        if (item != null) DebuggerService.RemoveBreakpoint(item.FilePath, item.Line);
    }

    public void ClearBreakpoints() => DebuggerService.ClearBreakpoints();

    public bool SetBreakpointCondition(BreakpointItemViewModel? item, string? condition)
    {
        if (item == null) return false;
        return DebuggerService.SetBreakpointCondition(item.FilePath, item.Line, condition);
    }

    /// <summary>R9.31：设置断点命中条件（如 >= 5；留空清除）。</summary>
    public bool SetBreakpointHitCondition(BreakpointItemViewModel? item, string? hitCondition)
    {
        if (item == null) return false;
        return DebuggerService.SetBreakpointHitCondition(item.FilePath, item.Line, hitCondition);
    }

    /// <summary>R9.31：设置断点日志消息（留空恢复普通断点）。</summary>
    public bool SetBreakpointLogMessage(BreakpointItemViewModel? item, string? logMessage)
    {
        if (item == null) return false;
        return DebuggerService.SetBreakpointLogMessage(item.FilePath, item.Line, logMessage);
    }

    public bool ValidateHitCondition(string? hitCondition, out string? error)
        => DebuggerService.TryValidateHitCondition(hitCondition, out error);

    public void ResetHitCount(BreakpointItemViewModel? item)
    {
        if (item != null) DebuggerService.ResetHitCount(item.FilePath, item.Line);
    }

    public void ResetAllHitCounts() => DebuggerService.ResetAllHitCounts();

    /// <summary>R9.31：应用异常设置对话框结果（同步“异常时中断”复选框状态）。</summary>
    public void ApplyExceptionSettings(DebuggerExceptionSettings settings)
    {
        DebuggerService.ApplyExceptionSettings(settings);
        if (BreakOnFirstChanceExceptions != settings.BreakOnAllExceptions)
            BreakOnFirstChanceExceptions = settings.BreakOnAllExceptions;
        StatusBar.StatusText = settings.BreakOnAllExceptions
            ? "异常设置：所有异常首次抛出时中断"
            : settings.BreakOnTypes.Count > 0
                ? $"异常设置：{settings.BreakOnTypes.Count} 种异常类型首次抛出时中断"
                : "异常设置：首次异常不中断";
    }

    public BreakpointInfo? FindBreakpoint(string filePath, int line)
        => DebuggerService.GetBreakpointInfos(filePath).FirstOrDefault(b => b.Line == line);

    public void SetConditionalBreakpoint(string filePath, int line, string? condition)
        => DebuggerService.SetBreakpoint(filePath, line, condition, enabled: true);

    public void AddWatch(string? expression)
    {
        var text = expression?.Trim() ?? "";
        if (text.Length == 0) return;
        if (WatchItems.Any(w => string.Equals(w.Expression, text, StringComparison.Ordinal)))
            return;
        var item = new WatchItemViewModel(text);
        WatchItems.Add(item);
        RefreshWatch(item);
    }

    public void RemoveWatch(WatchItemViewModel? item)
    {
        if (item != null) WatchItems.Remove(item);
    }

    /// <summary>编辑监视表达式并立即按当前暂停状态刷新；空白表达式返回 false。</summary>
    public bool UpdateWatchExpression(WatchItemViewModel? item, string? expression)
    {
        if (item == null) return false;
        var text = expression?.Trim() ?? "";
        if (text.Length == 0) return false;
        if (!string.Equals(item.Expression, text, StringComparison.Ordinal))
            item.UpdateExpression(text);
        RefreshWatch(item);
        return true;
    }

    public void ClearWatches() => WatchItems.Clear();

    public void RefreshWatches()
    {
        foreach (var item in WatchItems)
            RefreshWatch(item);
    }

    private void RefreshWatch(WatchItemViewModel item)
    {
        if (DebuggerService.State != DebugExecutionState.Paused)
        {
            item.SetPending();
            return;
        }

        if (DebuggerService.TryEvaluateWatch(item.Expression, out var value, out var error))
            item.SetResult(value);
        else
            item.SetError(error ?? "求值失败");
    }

    // ─── 书签 ───

    public void ToggleBookmark(string filePath, int line)
    {
        if (string.IsNullOrEmpty(filePath) || line <= 0) return;
        Bookmarks.Toggle(filePath, line);
        StatusBar.StatusText = Bookmarks.HasBookmark(filePath, line)
            ? $"已添加书签：{Path.GetFileName(filePath)}({line})"
            : "已移除书签";
    }

    public void RemoveBookmark(BookmarkItemViewModel? item)
    {
        if (item != null) Bookmarks.Remove(item.FilePath, item.Line);
    }

    public void ClearBookmarks() => Bookmarks.ClearAll();

    public BookmarkEntry? FindAdjacentBookmark(string? currentFile, int currentLine, int direction)
        => Bookmarks.FindAdjacent(currentFile, currentLine, direction);

    private void RefreshBookmarkItems()
    {
        BookmarkItems.Clear();
        foreach (var entry in Bookmarks.All)
            BookmarkItems.Add(new BookmarkItemViewModel(entry.FilePath, entry.Line, GetLinePreview(entry.FilePath, entry.Line)));
    }

    private string GetLinePreview(string filePath, int line)
    {
        var tab = FindOpenTextTab(filePath);
        string? content = tab?.Content;
        if (content == null && File.Exists(filePath))
        {
            try { content = File.ReadAllText(filePath); }
            catch { content = null; }
        }
        return GlobalSearchService.GetLineText(content ?? "", line).Trim();
    }

    // ─── 全局搜索 / 替换 / 快速打开 ───

    public IReadOnlyList<string> GetQuickOpenFiles()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (!string.IsNullOrEmpty(path) && (File.Exists(path) || FindOpenTextTab(path) != null))
                set.Add(path);
        }

        if (SolutionTree.CurrentSolution != null)
        {
            Add(SolutionTree.CurrentSolution.FilePath);
            foreach (var project in SolutionTree.Projects)
            {
                Add(project.FilePath);
                foreach (var file in Glob.Expand(project.SourcePatterns, project.Directory).Files)
                    Add(file);
            }
        }
        else if (SolutionTree.CurrentProject != null)
        {
            var project = SolutionTree.CurrentProject;
            Add(project.FilePath);
            foreach (var file in Glob.Expand(project.SourcePatterns, project.Directory).Files)
                Add(file);
        }
        else
        {
            foreach (var root in SolutionTree.RootNodes)
                CollectSourcePaths(root, set);
        }

        foreach (var setTabs in EditorTabsRegistry.All)
            foreach (var tab in setTabs.Tabs)
                if (!tab.IsVirtual && !tab.IsDesigner) Add(tab.FilePath);

        foreach (var recent in SettingsService.Current.Settings.RecentFiles)
            Add(recent.Path);
        foreach (var recent in SettingsService.Current.Settings.RecentProjects)
            Add(recent.Path);

        return set.ToList();
    }

    /// <summary>最近打开的文件/解决方案/项目路径（按最近顺序，供快速打开优先排序）。</summary>
    public IReadOnlyList<string> GetQuickOpenRecentPaths()
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!File.Exists(path) && FindOpenTextTab(path) == null) return;
            if (seen.Add(path)) result.Add(path);
        }

        foreach (var recent in SettingsService.Current.Settings.RecentFiles)
            Add(recent.Path);
        foreach (var recent in SettingsService.Current.Settings.RecentProjects)
            Add(recent.Path);
        foreach (var set in EditorTabsRegistry.All)
            foreach (var tab in set.Tabs)
                if (!tab.IsVirtual && !tab.IsDesigner) Add(tab.FilePath);
        return result;
    }

    private static void CollectSourcePaths(TreeNodeViewModel node, HashSet<string> set)
    {
        if (node.Kind == NodeKind.Source && node.FullPath != null)
        {
            var ext = Path.GetExtension(node.FullPath).ToLowerInvariant();
            if (ext is ".co" or ".coproj" or ".cosln" or ".txt")
                set.Add(node.FullPath);
        }
        foreach (var child in node.Children)
            CollectSourcePaths(child, set);
    }

    public string? QuickOpenBaseDirectory =>
        SolutionTree.CurrentSolution?.Directory ?? SolutionTree.CurrentProject?.Directory;

    public IReadOnlyList<(string FilePath, string Content)> CollectSearchFiles(SearchScope? scopeOverride = null)
    {
        var scope = scopeOverride ?? Search.Scope;
        var activeTab = EditorTabs.ActiveTab;
        var activePath = activeTab is { IsVirtual: false, IsDesigner: false } ? activeTab.FilePath : null;
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!File.Exists(path) && FindOpenTextTab(path) == null) return;
            if (seen.Add(path)) paths.Add(path);
        }

        void AddProject(CocoaProjectFile project)
        {
            AddPath(project.FilePath);
            foreach (var file in Glob.Expand(project.SourcePatterns, project.Directory).Files)
                AddPath(file);
        }

        if (scope == SearchScope.CurrentDocument)
        {
            AddPath(activePath);
        }
        else if (scope == SearchScope.CurrentProject)
        {
            var project = activePath != null ? SolutionTree.ResolveProjectForFile(activePath) : null;
            project ??= SolutionTree.CurrentProject;
            if (project != null) AddProject(project);
            else AddPath(activePath);
        }
        else
        {
            if (SolutionTree.CurrentSolution != null)
            {
                AddPath(SolutionTree.CurrentSolution.FilePath);
                foreach (var project in SolutionTree.Projects)
                    AddProject(project);
            }
            else if (SolutionTree.CurrentProject != null)
            {
                AddProject(SolutionTree.CurrentProject);
            }
            else
            {
                foreach (var root in SolutionTree.RootNodes)
                    CollectSourcePathsForSearch(root, AddPath);
            }

            if (paths.Count == 0)
                AddPath(activePath);
        }

        var results = new List<(string, string)>();
        foreach (var path in paths)
        {
            var tab = FindOpenTextTab(path);
            string? content = tab?.Content;
            if (content == null)
            {
                try { content = File.ReadAllText(path); }
                catch (Exception ex)
                {
                    Output.AppendLine($"error: 无法读取文件 '{path}': {ex.Message}");
                    continue;
                }
            }
            results.Add((path, content));
        }
        return results;
    }

    private static void CollectSourcePathsForSearch(TreeNodeViewModel node, Action<string> add)
    {
        if (node.Kind == NodeKind.Source && node.FullPath != null)
        {
            var ext = Path.GetExtension(node.FullPath).ToLowerInvariant();
            if (ext is ".co" or ".txt" or ".coproj" or ".cosln")
                add(node.FullPath);
        }
        foreach (var child in node.Children)
            CollectSourcePathsForSearch(child, add);
    }

    public void RunGlobalSearch()
    {
        if (string.IsNullOrEmpty(Search.SearchText))
        {
            Search.ClearResults();
            Search.StatusText = "请输入查找内容";
            return;
        }

        var files = CollectSearchFiles();
        var matches = GlobalSearchService.SearchFiles(files, Search.SearchText, Search.Options, out var error);
        if (error != null)
        {
            Search.ClearResults();
            Search.StatusText = error;
            return;
        }

        var fileCount = matches.Select(m => m.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Search.SetResults(matches, $"共 {matches.Count} 个匹配，{fileCount} 个文件");
        Search.RecordSearch();
        SaveSearchHistory();
        StatusBar.StatusText = Search.StatusText;
    }

    /// <summary>保存全局查找/替换历史到 settings.json。</summary>
    public void SaveSearchHistory()
    {
        SettingsService.Current.Settings.SearchHistory = Search.History ?? new SearchHistory();
        SettingsService.Current.Save();
    }

    /// <summary>把「查找所有引用」结果展示到查找结果面板（同时同步查询词以便替换/再次查找）。</summary>
    public void ShowReferenceResults(string symbolName, IReadOnlyList<SearchMatch> matches, string status)
    {
        Search.SearchText = symbolName;
        Search.MatchCase = true;
        Search.WholeWord = true;
        Search.UseRegex = false;
        Search.SetResults(matches, status);
        StatusBar.StatusText = status;
    }

    /// <summary>应用符号重命名计划：打开文档更新内存内容（保留未保存标记），未打开文件写盘。</summary>
    public (int Files, int Occurrences, string? Error) ApplyRenamedFiles(RenamePlan plan)
    {
        if (plan.Error != null) return (0, 0, plan.Error);
        var changed = 0;
        foreach (var file in plan.Files)
        {
            if (file.Occurrences == 0) continue;
            var error = ApplyContentToPath(file.FilePath, file.NewText);
            if (error != null) return (changed, plan.TotalOccurrences, error);
            changed++;
        }
        return (changed, plan.TotalOccurrences, null);
    }

    /// <summary>替换当前范围内全部匹配；打开中的文档更新内存内容（保留撤销/未保存标记），未打开文件直接写盘。</summary>
    public (int Replaced, int Files, string? Error) ReplaceAllGlobalSearch()
    {
        if (string.IsNullOrEmpty(Search.SearchText))
            return (0, 0, "请输入查找内容");

        Search.RecordSearch();
        Search.RecordReplacement();
        SaveSearchHistory();
        var files = CollectSearchFiles();
        var total = 0;
        var changedFiles = 0;
        foreach (var (path, content) in files)
        {
            var result = GlobalSearchService.ReplaceInText(content, Search.SearchText, Search.ReplaceText, Search.Options);
            if (result.Error != null)
                return (total, changedFiles, result.Error);
            if (result.Count == 0) continue;

            var writeError = ApplyContentToPath(path, result.Text);
            if (writeError != null)
                return (total, changedFiles, writeError);

            total += result.Count;
            changedFiles++;
        }

        RunGlobalSearch();
        return (total, changedFiles, null);
    }

    /// <summary>只替换查找结果列表中的当前选中匹配（不确认，单项操作）；完成后刷新结果。</summary>
    public (bool Replaced, string? Error) ReplaceSelectedGlobalSearchResult(SearchResultItemViewModel? item)
    {
        if (item == null) return (false, "请先在查找结果中选择一条匹配");
        if (string.IsNullOrEmpty(Search.SearchText)) return (false, "请输入查找内容");

        var tab = FindOpenTextTab(item.FilePath);
        string? content = tab?.Content;
        if (content == null)
        {
            try { content = File.ReadAllText(item.FilePath); }
            catch (Exception ex) { return (false, $"读取文件失败：{ex.Message}"); }
        }

        var result = GlobalSearchService.ReplaceMatchInText(
            content, Search.SearchText, Search.ReplaceText, Search.Options, item.Offset);
        if (result.Error != null) return (false, result.Error);
        if (result.Count == 0) return (false, "未替换任何内容");

        var writeError = ApplyContentToPath(item.FilePath, result.Text);
        if (writeError != null) return (false, writeError);

        Search.RecordReplacement();
        SaveSearchHistory();
        RunGlobalSearch();
        return (true, null);
    }

    private string? ApplyContentToPath(string path, string newText)
    {
        var tabs = EditorTabsRegistry.All
            .SelectMany(set => set.Tabs)
            .Where(t => !t.IsVirtual && !t.IsDesigner &&
                        string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();

        if (tabs.Count > 0)
        {
            foreach (var tab in tabs)
            {
                tab.Content = newText;
                EditorTabsRegistry.RequestReload(tab);
                if (EditorTabs.Tabs.Contains(tab) && ReferenceEquals(tab, EditorTabs.ActiveTab))
                    Reanalyze(tab);
                else
                    DiagnosticService.TextChanged(tab.FilePath, tab.Content, SolutionTree.GetContext(tab.FilePath));
            }
            return null;
        }

        try
        {
            File.WriteAllText(path, newText);
            return null;
        }
        catch (Exception ex)
        {
            return $"写入失败 '{path}': {ex.Message}";
        }
    }

    /// <summary>记录当前活动文本位置为导航历史起点（F12/转到定义等外部跳转前调用）。</summary>
    public void RecordActiveNavigationPoint()
    {
        if (GetCurrentNavigationLocation() is { } location)
            NavigationHistory.Record(location);
    }

    private NavigationLocation? GetCurrentNavigationLocation()
    {
        var tab = EditorTabs.ActiveTab;
        if (tab is not { IsVirtual: false, IsDesigner: false }) return null;
        return new NavigationLocation(tab.FilePath, Math.Max(1, tab.CursorLine), Math.Max(1, tab.CursorColumn));
    }

    /// <summary>导航历史后退（Alt+Left）。</summary>
    public bool GoBack()
    {
        var current = GetCurrentNavigationLocation();
        if (current == null) return false;
        var target = NavigationHistory.GoBack(current);
        if (target == null)
        {
            StatusBar.StatusText = "没有可后退的导航记录";
            return false;
        }
        NavigateToLocation(target.FilePath, target.Line, target.Column, recordHistory: false);
        StatusBar.StatusText = $"后退：{Path.GetFileName(target.FilePath)}({target.Line})";
        return true;
    }

    /// <summary>导航历史前进（Alt+Right）。</summary>
    public bool GoForward()
    {
        var current = GetCurrentNavigationLocation();
        if (current == null) return false;
        var target = NavigationHistory.GoForward(current);
        if (target == null)
        {
            StatusBar.StatusText = "没有可前进的导航记录";
            return false;
        }
        NavigateToLocation(target.FilePath, target.Line, target.Column, recordHistory: false);
        StatusBar.StatusText = $"前进：{Path.GetFileName(target.FilePath)}({target.Line})";
        return true;
    }

    /// <summary>打开文件并定位到 1-based 行列（错误列表、断点、书签、查找结果共用）。</summary>
    public void NavigateToLocation(string filePath, int line, int column = 1, bool recordHistory = true)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        var targetLine = Math.Max(1, line);
        var targetColumn = Math.Max(1, column);

        if (recordHistory && GetCurrentNavigationLocation() is { } current)
        {
            if (!string.Equals(current.FilePath, filePath, StringComparison.OrdinalIgnoreCase) ||
                current.Line != targetLine ||
                current.Column != targetColumn)
            {
                NavigationHistory.Record(current);
            }
        }

        var tab = FindOpenTab(filePath);
        if (tab == null)
        {
            if (!File.Exists(filePath)) return;
            OpenFile(filePath);
            tab = FindOpenTab(filePath);
        }
        if (tab != null)
            EditorTabsRegistry.RequestNavigate(tab, targetLine, targetColumn);
    }
}
