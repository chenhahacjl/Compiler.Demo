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

    /// <summary>M7 调试面板数据。</summary>
    public ObservableCollection<LocalVariable> DebugLocals { get; } = new();
    public ObservableCollection<StackFrame> DebugCallStack { get; } = new();

    /// <summary>调试暂停在 (文件, 行)，供视图打开并高亮。</summary>
    public event Action<string, int>? DebugPausedAt;

    /// <summary>右键“设为启动项目”记住的启动项目路径（F5/Ctrl+F5 优先用它）。</summary>
    public string? StartupProjectPath { get; private set; }

    private Window? MainWindow => App.Current?.ApplicationLifetime is
        IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;

    public MainViewModel()
    {
        Shared = this;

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

    public void OpenFile(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            SettingsService.Current.AddRecent(SettingsService.Current.Settings.RecentFiles, path);

        // 若该文件已在任意窗口打开为文本标签，直接激活（设计器标签不算）。
        foreach (var set in EditorTabsRegistry.All)
        {
            var existing = set.Tabs.FirstOrDefault(t => t.FilePath == path && !t.IsDesigner);
            if (existing != null)
            {
                set.Activate(existing);
                FileActivated?.Invoke(path);
                return;
            }
        }

        EditorTabs.OpenFile(path);
        var tab = EditorTabs.ActiveTab;
        if (tab != null && tab.FilePath == path)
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

        // 若文件已在某窗口打开则激活；否则在主窗口打开
        var tab = FindOpenTab(item.FilePath);
        if (tab == null)
        {
            OpenFile(item.FilePath);
            tab = EditorTabs.ActiveTab;
        }
        else
        {
            EditorTabsRegistry.RequestNavigate(tab, Math.Max(1, item.Line), Math.Max(1, item.Column));
            return;
        }

        if (tab != null)
            EditorTabsRegistry.RequestNavigate(tab, Math.Max(1, item.Line), Math.Max(1, item.Column));
    }

    private EditorTabViewModel? FindOpenTab(string filePath)
    {
        foreach (var set in EditorTabsRegistry.All)
        {
            var tab = set.Tabs.FirstOrDefault(t => t.FilePath == filePath);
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
        StatusBar.SolutionName = SolutionTree.SolutionName;
        SettingsService.Current.AddRecent(SettingsService.Current.Settings.RecentProjects, path);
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
            await BuildService.BuildSolutionAsync(SolutionTree.CurrentSolution);
        else if (SolutionTree.CurrentProject != null)
            await BuildService.BuildProjectAsync(SolutionTree.CurrentProject);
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
        await BuildService.RunAsync(exeProject);
    }

    [RelayCommand]
    private async Task RebuildAsync()
    {
        Output.Clear();
        ErrorList.Clear();

        if (SolutionTree.CurrentSolution != null)
            await BuildService.BuildSolutionAsync(SolutionTree.CurrentSolution, noIncremental: true);
        else if (SolutionTree.CurrentProject != null)
            await BuildService.BuildProjectAsync(SolutionTree.CurrentProject, noIncremental: true);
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
                var outputDir = project.GetOutputDirectory();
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
            await BuildService.BuildProjectAsync(project);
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
            await BuildService.BuildProjectAsync(project, noIncremental: true);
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
            var dir = project.GetOutputDirectory();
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
        await BuildService.RunAsync(project);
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
        StartupProjectPath = project.FilePath;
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
        Output.AppendLine($"开始调试 '{project.Name}'…");
        StatusBar.StatusText = "调试中";
        DebuggerService.Start(compilation);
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
        StatusBar.StatusText = "已停止调试";
    }

    private void OnDebugPaused()
    {
        DebugLocals.Clear();
        foreach (var local in DebuggerService.Locals ?? Enumerable.Empty<LocalVariable>())
            DebugLocals.Add(local);

        DebugCallStack.Clear();
        var frames = DebuggerService.CallStack;
        foreach (var frame in frames)
            DebugCallStack.Add(frame);

        var top = frames.FirstOrDefault();
        StatusBar.StatusText = top != null && !string.IsNullOrEmpty(top.Function)
            ? $"调试暂停：{top.Function}（{frames.Count} 帧）"
            : $"调试暂停（{frames.Count} 帧）";

        if (top?.FilePath != null && top.Line > 0)
            DebugPausedAt?.Invoke(top.FilePath, top.Line);
    }

    private void OnDebugExited()
    {
        DebugLocals.Clear();
        DebugCallStack.Clear();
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

    /// <summary>为调试构建解释器编译（含活动标签未保存内容 + 工程引用）。</summary>
    private Compilation? BuildDebugCompilation(CocoaProjectFile project)
    {
        var files = Glob.Expand(project.SourcePatterns, project.Directory).Files;
        if (files.Length == 0)
        {
            Output.AppendLine("error: 项目没有源文件");
            return null;
        }

        // 所有已打开文本标签的未保存内容都参与调试编译（不只是当前活动标签）。
        var openTabs = new Dictionary<string, EditorTabViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in EditorTabs.Tabs)
        {
            if (tab.IsVirtual || tab.IsDesigner || string.IsNullOrEmpty(tab.FilePath)) continue;
            openTabs[tab.FilePath] = tab;
        }

        var trees = new List<SyntaxTree>();
        foreach (var file in files)
        {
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

        var references = project.References
            .Select(r => Path.IsPathRooted(r) ? r : Path.GetFullPath(Path.Combine(project.Directory, r)))
            .Where(File.Exists)
            .ToArray();

        return project.Entry == null
            ? Compilation.Create(references, trees.ToArray())
            : Compilation.Create(project.Entry, references, trees.ToArray());
    }

    private CocoaProjectFile? ResolveExecutableProject()
    {
        if (StartupProjectPath != null)
        {
            var startup = SolutionTree.Projects.FirstOrDefault(p =>
                string.Equals(p.FilePath, StartupProjectPath, StringComparison.OrdinalIgnoreCase));
            if (startup is { Output: ProjectOutputFormat.Executable })
                return startup;
        }

        if (SolutionTree.CurrentSolution != null)
        {
            var executables = SolutionTree.Projects
                .Where(p => p.Output == ProjectOutputFormat.Executable)
                .ToList();
            if (executables.Count == 1)
                return executables[0];
            if (executables.Count == 0)
                Output.AppendLine("error: 解决方案中没有可执行项目");
            else
                Output.AppendLine("error: 解决方案有多个可执行项目；请单独打开一个项目运行");
            return null;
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
}
