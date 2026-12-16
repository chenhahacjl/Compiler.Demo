using System.Collections.ObjectModel;
using Cocoa.Build;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cocoa.IDE.ViewModels;

public partial class EditorTabsViewModel : ObservableObject
{
    public ObservableCollection<EditorTabViewModel> Tabs { get; } = new();

    [ObservableProperty]
    private EditorTabViewModel? _activeTab;

    public EditorTabsViewModel()
    {
        EditorTabsRegistry.Register(this);
    }

    /// <summary>项目属性页保存成功（供刷新解决方案树）。</summary>
    public event Action? ProjectPropertiesSaved;

    /// <summary>项目属性页请求添加引用（由视图弹文件/项目选择框）。</summary>
    public event Action<ProjectPropertiesViewModel>? ProjectReferenceAddRequested;

    /// <summary>项目属性页请求移除引用（由 MainViewModel 写回 .coproj）。</summary>
    public event Action<ProjectPropertiesViewModel, string>? ProjectReferenceRemoveRequested;

    /// <summary>打开/激活「项目属性」文档标签（同工程复用同一标签）。</summary>
    public EditorTabViewModel OpenProjectProperties(CocoaProjectFile project)
    {
        var existing = Tabs.FirstOrDefault(t => t.IsVirtual &&
            string.Equals(t.ProjectProperties!.ProjectFilePath, project.FilePath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.ProjectProperties!.ReloadFrom(project);
            ActiveTab = existing;
            return existing;
        }

        var properties = new ProjectPropertiesViewModel(project);
        properties.Saved += _ => ProjectPropertiesSaved?.Invoke();
        properties.AddReferenceRequested += p => ProjectReferenceAddRequested?.Invoke(p);
        properties.RemoveReferenceRequested += (p, reference) => ProjectReferenceRemoveRequested?.Invoke(p, reference);

        var tab = new EditorTabViewModel(properties);
        Tabs.Add(tab);
        ActiveTab = tab;
        return tab;
    }

    public void OpenFile(string filePath)
    {
        var existing = Tabs.FirstOrDefault(t => t.FilePath == filePath && !t.IsDesigner);
        if (existing != null)
        {
            ActiveTab = existing;
            return;
        }

        var tab = new EditorTabViewModel(filePath);
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    /// <summary>以标签页打开窗体设计器（同文件复用同一标签；不弹窗）。</summary>
    public EditorTabViewModel OpenDesigner(string designFilePath)
    {
        var existing = Tabs.FirstOrDefault(t =>
            t.IsDesigner && string.Equals(t.FilePath, designFilePath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            ActiveTab = existing;
            return existing;
        }

        var tab = new EditorTabViewModel(designFilePath, isDesigner: true);
        Tabs.Add(tab);
        ActiveTab = tab;
        return tab;
    }

    /// <summary>从磁盘重读已打开的「项目属性」文档标签（项目选项在外部被修改后同步）。</summary>
    public void ReloadProjectProperties(string projectPath)
    {
        foreach (var tab in Tabs)
        {
            if (tab.ProjectProperties is not { } props) continue;
            if (!string.Equals(props.ProjectFilePath, projectPath, StringComparison.OrdinalIgnoreCase)) continue;
            ReloadPropertiesFromDisk(props);
        }
    }

    /// <summary>同步所有已打开的「项目属性」标签（文件名改写 / 项目选项保存后调用）。</summary>
    public void ReloadAllProjectProperties()
    {
        foreach (var tab in Tabs)
        {
            if (tab.ProjectProperties is { } props)
                ReloadPropertiesFromDisk(props);
        }
    }

    private static void ReloadPropertiesFromDisk(ProjectPropertiesViewModel props)
    {
        try
        {
            if (File.Exists(props.ProjectFilePath))
                props.ReloadFrom(CocoaProjectFile.Load(props.ProjectFilePath));
        }
        catch
        {
            // 项目文件损坏/被删除时保留当前属性页内容
        }
    }

    public void Activate(EditorTabViewModel tab)
    {
        if (Tabs.Contains(tab))
            ActiveTab = tab;
    }

    public void CloseTab(EditorTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);

        if (ActiveTab == tab)
        {
            // 优先选择原本相邻的右侧标签，否则左侧；无剩余则置空
            var next = index < Tabs.Count ? Tabs[index] : Tabs.LastOrDefault();
            ActiveTab = next;
        }
    }

    public void CloseAll()
    {
        Tabs.Clear();
        ActiveTab = null;
    }

    /// <summary>窗口关闭时调用，从全局注册表移除本集合。</summary>
    public void DisposeSet()
    {
        EditorTabsRegistry.Unregister(this);
    }

    /// <summary>关闭前的确认回调（返回 true 表示继续关闭）；由持有窗口的 EditorPane 设置。</summary>
    public Func<EditorTabViewModel, Task<bool>>? ConfirmClose { get; set; }

    /// <summary>请求关闭标签：脏标签先经 <see cref="ConfirmClose"/> 确认，再移除。</summary>
    public async Task RequestCloseAsync(EditorTabViewModel? tab)
    {
        if (tab == null || !Tabs.Contains(tab)) return;
        if (tab.IsModified && ConfirmClose != null && !await ConfirmClose(tab)) return;
        CloseTab(tab);
    }

    [RelayCommand]
    private async Task CloseAsync(EditorTabViewModel? tab) => await RequestCloseAsync(tab);
}