using System.Collections.ObjectModel;
using Cocoa.Build;
using Cocoa.IDE.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cocoa.IDE.ViewModels;

/// <summary>
/// 编辑器标签集合：R9.28 起支持多标签组（Groups）、预览标签（IsPreview）与会话快照（Capture/Restore）。
/// Tabs 仍为所有组内标签的扁平镜像，保持诊断/保存/快速打开等既有调用兼容。
/// </summary>
public partial class EditorTabsViewModel : ObservableObject
{
    private bool _innerChange;
    private int _nextGroupNumber = 2;

    /// <summary>所有已打开标签（跨组扁平视图，与各 Groups[].Tabs 同步）。</summary>
    public ObservableCollection<EditorTabViewModel> Tabs { get; } = new();

    /// <summary>R9.28：标签组集合（始终至少有一个组）。</summary>
    public ObservableCollection<EditorTabGroupViewModel> Groups { get; } = new();

    public bool HasMultipleGroups => Groups.Count > 1;

    [ObservableProperty]
    private EditorTabViewModel? _activeTab;

    [ObservableProperty]
    private EditorTabGroupViewModel? _activeGroup;

    public EditorTabsViewModel()
    {
        EditorTabsRegistry.Register(this);

        var first = new EditorTabGroupViewModel("group-1", "组 1");
        Groups.Add(first);
        ForceActive(first, null);
    }

    /// <summary>项目属性页保存成功（供刷新解决方案树）。</summary>
    public event Action? ProjectPropertiesSaved;

    /// <summary>项目属性页请求添加引用（由视图弹文件/项目选择框）。</summary>
    public event Action<ProjectPropertiesViewModel>? ProjectReferenceAddRequested;

    /// <summary>项目属性页请求移除引用（由 MainViewModel 写回 .coproj）。</summary>
    public event Action<ProjectPropertiesViewModel, string>? ProjectReferenceRemoveRequested;

    /// <summary>查找标签所在组（不在任何组返回 null）。</summary>
    public EditorTabGroupViewModel? FindGroup(EditorTabViewModel? tab)
        => tab == null ? null : Groups.FirstOrDefault(g => g.Tabs.Contains(tab));

    partial void OnActiveTabChanged(EditorTabViewModel? value)
    {
        if (_innerChange) return;

        if (value == null)
        {
            if (ActiveGroup != null) ActiveGroup.ActiveTab = null;
            return;
        }

        var group = FindGroup(value);
        if (group == null)
        {
            group = ActiveGroup ?? Groups.FirstOrDefault() ?? AddGroupInternal();
            group.Tabs.Add(value);
            if (!Tabs.Contains(value)) Tabs.Add(value);
        }

        if (!ReferenceEquals(ActiveGroup, group))
        {
            _innerChange = true;
            try { ActiveGroup = group; }
            finally { _innerChange = false; }
            SyncGroupActiveFlags();
        }

        group.ActiveTab = value;
    }

    partial void OnActiveGroupChanged(EditorTabGroupViewModel? value)
    {
        if (_innerChange) return;
        if (value == null)
        {
            SyncGroupActiveFlags();
            return;
        }

        _innerChange = true;
        try
        {
            var target = value.ActiveTab;
            if (target == null || !value.Tabs.Contains(target))
                target = value.Tabs.FirstOrDefault();
            value.ActiveTab = target;
            ActiveTab = target;
        }
        finally
        {
            _innerChange = false;
        }
        SyncGroupActiveFlags();
    }

    private void SyncGroupActiveFlags()
    {
        foreach (var group in Groups)
            group.IsActive = ReferenceEquals(group, ActiveGroup);
    }

    /// <summary>绕过 partial 钩子直接切换活动组/标签并发出属性通知（内部重建/回退用）。</summary>
    private void ForceActive(EditorTabGroupViewModel? group, EditorTabViewModel? tab)
    {
        _innerChange = true;
        try
        {
            ActiveGroup = group;
            ActiveTab = tab;
        }
        finally
        {
            _innerChange = false;
        }
        if (group != null) group.ActiveTab = tab;
        SyncGroupActiveFlags();
    }

    private void ActivateCore(EditorTabGroupViewModel group, EditorTabViewModel tab)
    {
        group.ActiveTab = tab;
        if (!ReferenceEquals(ActiveGroup, group))
        {
            _innerChange = true;
            try
            {
                ActiveGroup = group;
                ActiveTab = tab;
            }
            finally
            {
                _innerChange = false;
            }
            SyncGroupActiveFlags();
        }
        else if (!ReferenceEquals(ActiveTab, tab))
        {
            ActiveTab = tab;
        }
    }

    private EditorTabGroupViewModel AddGroupInternal()
    {
        var number = _nextGroupNumber++;
        var group = new EditorTabGroupViewModel($"group-{number}", $"组 {number}");
        Groups.Add(group);
        OnPropertyChanged(nameof(HasMultipleGroups));
        return group;
    }

    private void RemoveGroupInternal(EditorTabGroupViewModel group)
    {
        if (!Groups.Remove(group)) return;
        OnPropertyChanged(nameof(HasMultipleGroups));
    }

    // ─── 标签组操作 ───

    /// <summary>新建标签组（可选择立即激活）；返回新组。</summary>
    public EditorTabGroupViewModel CreateGroup(bool activate = false)
    {
        var group = AddGroupInternal();
        if (activate) ActivateGroup(group);
        return group;
    }

    /// <summary>切换到指定标签组（激活其记住的活动标签，否则第一个标签）。</summary>
    public void ActivateGroup(EditorTabGroupViewModel? group)
    {
        if (group == null || !Groups.Contains(group)) return;
        if (ReferenceEquals(ActiveGroup, group))
        {
            SyncGroupActiveFlags();
            return;
        }
        ActiveGroup = group;
    }

    /// <summary>把标签移动到另一个标签组并激活它；源组为空且存在其它组时关闭源组。</summary>
    public bool MoveTabToGroup(EditorTabViewModel tab, EditorTabGroupViewModel targetGroup)
    {
        if (tab == null || targetGroup == null || !Groups.Contains(targetGroup)) return false;
        var source = FindGroup(tab);
        if (source == null || ReferenceEquals(source, targetGroup)) return false;

        var index = source.Tabs.IndexOf(tab);
        source.Tabs.RemoveAt(index);
        if (ReferenceEquals(source.ActiveTab, tab))
        {
            source.ActiveTab = source.Tabs.Count > 0
                ? source.Tabs[Math.Min(index, source.Tabs.Count - 1)]
                : null;
        }
        if (source.Tabs.Count == 0 && Groups.Count > 1)
            RemoveGroupInternal(source);

        targetGroup.Tabs.Add(tab);
        targetGroup.ActiveTab = tab;
        ActivateCore(targetGroup, tab);
        return true;
    }

    /// <summary>
    /// 将指定标签拆分到新的标签组并激活：源组保留（即使变空也保留，方便把其它标签拖回）；
    /// tab 为 null 时新建并激活空组。
    /// </summary>
    public EditorTabGroupViewModel SplitTabToNewGroup(EditorTabViewModel? tab)
    {
        if (tab == null || FindGroup(tab) is not { } source)
        {
            var empty = AddGroupInternal();
            ActivateGroup(empty);
            return empty;
        }

        var group = AddGroupInternal();
        var index = source.Tabs.IndexOf(tab);
        source.Tabs.RemoveAt(index);
        if (ReferenceEquals(source.ActiveTab, tab))
        {
            source.ActiveTab = source.Tabs.Count > 0
                ? source.Tabs[Math.Min(index, source.Tabs.Count - 1)]
                : null;
        }
        group.Tabs.Add(tab);
        group.ActiveTab = tab;
        ActivateCore(group, tab);
        return group;
    }

    /// <summary>将当前活动标签（无标签时为新建空组）拆分到新标签组。</summary>
    public EditorTabGroupViewModel SplitActiveTabToNewGroup() => SplitTabToNewGroup(ActiveTab);

    /// <summary>同步关闭标签组（不弹确认；会话恢复/测试用）。</summary>
    public void CloseGroup(EditorTabGroupViewModel? group)
    {
        if (group == null || !Groups.Contains(group) || Groups.Count <= 1) return;

        foreach (var tab in group.Tabs.ToList())
            Tabs.Remove(tab);
        group.Tabs.Clear();
        group.ActiveTab = null;

        var index = Groups.IndexOf(group);
        var wasActive = ReferenceEquals(ActiveGroup, group);
        RemoveGroupInternal(group);
        if (wasActive)
        {
            var fallback = Groups[Math.Min(index, Groups.Count - 1)];
            var target = fallback.ActiveTab ?? fallback.Tabs.FirstOrDefault();
            ForceActive(fallback, target);
        }
    }

    /// <summary>请求关闭标签组：逐个确认脏标签，取消则保留剩余标签。</summary>
    public async Task RequestCloseGroupAsync(EditorTabGroupViewModel? group)
    {
        if (group == null || !Groups.Contains(group) || Groups.Count <= 1) return;
        foreach (var tab in group.Tabs.ToList())
        {
            if (!Groups.Contains(group) || !group.Tabs.Contains(tab)) break;
            if (tab.IsModified && ConfirmClose != null && !await ConfirmClose(tab)) return;
            CloseTab(tab);
        }
    }

    /// <summary>请求关闭同组内的其它标签（当前标签保留）。</summary>
    public async Task RequestCloseOtherTabsAsync(EditorTabViewModel? tab)
    {
        var group = FindGroup(tab);
        if (tab == null || group == null) return;
        foreach (var other in group.Tabs.Where(t => !ReferenceEquals(t, tab)).ToList())
        {
            if (!Groups.Contains(group) || !group.Tabs.Contains(other)) break;
            if (other.IsModified && ConfirmClose != null && !await ConfirmClose(other)) return;
            CloseTab(other);
        }
    }

    // ─── 标签打开/激活/关闭 ───

    /// <summary>打开/激活「项目属性」文档标签（同工程复用同一标签）。</summary>
    public EditorTabViewModel OpenProjectProperties(CocoaProjectFile project)
    {
        var existing = Tabs.FirstOrDefault(t => t.IsVirtual &&
            string.Equals(t.ProjectProperties!.ProjectFilePath, project.FilePath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.ProjectProperties!.ReloadFrom(project);
            Activate(existing);
            return existing;
        }

        var properties = new ProjectPropertiesViewModel(project);
        properties.Saved += _ => ProjectPropertiesSaved?.Invoke();
        properties.AddReferenceRequested += p => ProjectReferenceAddRequested?.Invoke(p);
        properties.RemoveReferenceRequested += (p, reference) => ProjectReferenceRemoveRequested?.Invoke(p, reference);

        var tab = new EditorTabViewModel(properties);
        AddNewTab(tab);
        return tab;
    }

    public EditorTabViewModel OpenFile(string filePath) => OpenFile(filePath, preview: false);

    /// <summary>
    /// 打开文件标签。preview=true 时作为预览标签打开：若当前组已有预览标签则原位替换，
    /// 否则新增；编辑/保存/双击或非预览方式再次打开会固定该标签。
    /// </summary>
    public EditorTabViewModel OpenFile(string filePath, bool preview)
    {
        var existing = Tabs.FirstOrDefault(t => t.FilePath == filePath && !t.IsDesigner);
        if (existing != null)
        {
            if (!preview && existing.IsPreview) existing.IsPreview = false;
            Activate(existing);
            return existing;
        }

        var group = ActiveGroup ?? Groups.First();
        var insertIndex = -1;
        if (preview)
        {
            var oldPreview = group.Tabs.FirstOrDefault(t => t.IsPreview && !t.IsDesigner && !t.IsVirtual);
            if (oldPreview != null)
            {
                insertIndex = group.Tabs.IndexOf(oldPreview);
                RemoveTabFromGroupCore(group, oldPreview, removeFromFlat: true, closeEmptyGroup: false);
            }
        }

        var tab = new EditorTabViewModel(filePath);
        if (preview) tab.IsPreview = true;

        if (insertIndex >= 0 && insertIndex <= group.Tabs.Count)
            group.Tabs.Insert(insertIndex, tab);
        else
            group.Tabs.Add(tab);
        Tabs.Add(tab);
        ActivateCore(group, tab);
        return tab;
    }

    /// <summary>以标签页打开窗体设计器（同文件复用同一标签；不弹窗）。</summary>
    public EditorTabViewModel OpenDesigner(string designFilePath)
    {
        var existing = Tabs.FirstOrDefault(t =>
            t.IsDesigner && string.Equals(t.FilePath, designFilePath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            Activate(existing);
            return existing;
        }

        var tab = new EditorTabViewModel(designFilePath, isDesigner: true);
        AddNewTab(tab);
        return tab;
    }

    /// <summary>向活动组添加已有标签实例（浮窗拖回/拖出接收用），不清空也不切换活动标签。</summary>
    public void AddExistingTab(EditorTabViewModel tab, EditorTabGroupViewModel? group = null)
    {
        if (tab == null) return;
        if (FindGroup(tab) != null)
        {
            if (!Tabs.Contains(tab)) Tabs.Add(tab);
            return;
        }
        if (group == null || !Groups.Contains(group))
            group = ActiveGroup ?? Groups.First();
        group.Tabs.Add(tab);
        if (!Tabs.Contains(tab)) Tabs.Add(tab);
    }

    private void AddNewTab(EditorTabViewModel tab)
    {
        var group = ActiveGroup ?? Groups.First();
        group.Tabs.Add(tab);
        Tabs.Add(tab);
        ActivateCore(group, tab);
    }

    private void RemoveTabFromGroupCore(EditorTabGroupViewModel group, EditorTabViewModel tab,
        bool removeFromFlat, bool closeEmptyGroup)
    {
        var index = group.Tabs.IndexOf(tab);
        if (index < 0) return;
        group.Tabs.RemoveAt(index);
        if (ReferenceEquals(group.ActiveTab, tab))
        {
            group.ActiveTab = group.Tabs.Count > 0
                ? group.Tabs[Math.Min(index, group.Tabs.Count - 1)]
                : null;
        }
        if (removeFromFlat) Tabs.Remove(tab);

        if (closeEmptyGroup && group.Tabs.Count == 0 && Groups.Count > 1)
        {
            var groupIndex = Groups.IndexOf(group);
            RemoveGroupInternal(group);
            if (ReferenceEquals(ActiveGroup, group))
            {
                var fallback = Groups[Math.Min(groupIndex, Groups.Count - 1)];
                ForceActive(fallback, fallback.ActiveTab ?? fallback.Tabs.FirstOrDefault());
            }
        }
    }

    /// <summary>固定预览标签为普通标签。</summary>
    public void PinPreview(EditorTabViewModel? tab)
    {
        if (tab is { IsPreview: true })
            tab.IsPreview = false;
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
        if (tab == null) return;
        var group = FindGroup(tab);
        if (group == null) return;
        ActivateCore(group, tab);
    }

    public void CloseTab(EditorTabViewModel tab)
    {
        var group = FindGroup(tab);
        if (group == null)
        {
            Tabs.Remove(tab);
            return;
        }

        var wasActiveTab = ReferenceEquals(ActiveTab, tab);
        var wasActiveGroup = ReferenceEquals(ActiveGroup, group);
        var index = group.Tabs.IndexOf(tab);
        group.Tabs.RemoveAt(index);
        if (ReferenceEquals(group.ActiveTab, tab))
        {
            group.ActiveTab = group.Tabs.Count > 0
                ? group.Tabs[Math.Min(index, group.Tabs.Count - 1)]
                : null;
        }
        Tabs.Remove(tab);

        if (group.Tabs.Count == 0 && Groups.Count > 1)
        {
            var groupIndex = Groups.IndexOf(group);
            RemoveGroupInternal(group);
            if (wasActiveGroup)
            {
                var fallback = Groups[Math.Min(groupIndex, Groups.Count - 1)];
                ForceActive(fallback, fallback.ActiveTab ?? fallback.Tabs.FirstOrDefault());
            }
            return;
        }

        if (wasActiveTab && wasActiveGroup)
        {
            var next = group.ActiveTab ?? group.Tabs.FirstOrDefault();
            if (!ReferenceEquals(ActiveTab, next))
                ActiveTab = next;
        }
        SyncGroupActiveFlags();
    }

    public void CloseAll()
    {
        foreach (var tab in Tabs.ToList())
            Tabs.Remove(tab);
        foreach (var group in Groups)
        {
            group.Tabs.Clear();
            group.ActiveTab = null;
            group.IsActive = false;
        }
        while (Groups.Count > 1)
            RemoveGroupInternal(Groups[^1]);
        ForceActive(Groups[0], null);
    }

    // ─── R9.28 会话快照 ───

    /// <summary>捕获当前标签组布局/预览状态/光标位置为会话快照（不含虚拟项目属性标签）。</summary>
    public EditorSessionState CaptureSession(string? solutionPath = null)
    {
        var state = new EditorSessionState
        {
            SolutionPath = solutionPath,
            ActiveGroupId = ActiveGroup?.Id,
        };

        foreach (var group in Groups)
        {
            var groupState = new EditorSessionGroup
            {
                Id = group.Id,
                Title = group.Title,
            };
            var sessionIndexByTab = new Dictionary<EditorTabViewModel, int>();
            foreach (var tab in group.Tabs)
            {
                if (tab.IsVirtual) continue;
                sessionIndexByTab[tab] = groupState.Tabs.Count;
                groupState.Tabs.Add(new EditorSessionTab
                {
                    FilePath = tab.FilePath,
                    IsDesigner = tab.IsDesigner,
                    IsPreview = tab.IsPreview,
                    CursorLine = Math.Max(1, tab.CursorLine),
                    CursorColumn = Math.Max(1, tab.CursorColumn),
                });
            }
            if (group.ActiveTab != null && sessionIndexByTab.TryGetValue(group.ActiveTab, out var activeIndex))
                groupState.ActiveTabIndex = activeIndex;
            if (groupState.Tabs.Count > 0 || Groups.Count == 1)
                state.Groups.Add(groupState);
        }
        return state;
    }

    /// <summary>
    /// 恢复会话快照：清空现有标签并按组重建，跳过不存在的文件与虚拟标签，保留组标题/活动组/活动标签/
    /// 预览状态/光标位置。返回恢复的标签数量；无有效标签时不破坏当前空状态并返回 0。
    /// </summary>
    public int RestoreSession(EditorSessionState? state, Func<string, bool>? fileExists = null)
    {
        if (state?.Groups == null) return 0;
        fileExists ??= File.Exists;

        CloseAll();
        var firstGroup = Groups[0];
        var groupMap = new Dictionary<string, EditorTabGroupViewModel>(StringComparer.OrdinalIgnoreCase);
        var restoredGroups = new List<EditorTabGroupViewModel>();
        var restoredCount = 0;

        foreach (var groupState in state.Groups)
        {
            if (groupState?.Tabs == null) continue;
            var entries = new List<(int OriginalIndex, EditorSessionTab Entry)>();
            for (var i = 0; i < groupState.Tabs.Count; i++)
            {
                var entry = groupState.Tabs[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.FilePath)) continue;
                if (!fileExists(entry.FilePath)) continue;
                entries.Add((i, entry));
            }
            if (entries.Count == 0) continue;

            var group = restoredGroups.Count == 0 ? firstGroup : AddGroupInternal();
            if (!string.IsNullOrWhiteSpace(groupState.Title))
                group.Title = groupState.Title.Trim();
            group.Tabs.Clear();
            group.ActiveTab = null;

            EditorTabViewModel? activeCandidate = null;
            foreach (var (originalIndex, entry) in entries)
            {
                EditorTabViewModel tab = entry.IsDesigner
                    ? new EditorTabViewModel(entry.FilePath, isDesigner: true)
                    : new EditorTabViewModel(entry.FilePath);
                tab.IsPreview = entry.IsPreview;
                tab.CursorLine = Math.Max(1, entry.CursorLine);
                tab.CursorColumn = Math.Max(1, entry.CursorColumn);
                group.Tabs.Add(tab);
                Tabs.Add(tab);
                restoredCount++;

                if (activeCandidate == null && groupState.ActiveTabIndex >= 0 &&
                    originalIndex >= groupState.ActiveTabIndex)
                {
                    activeCandidate = tab;
                }
            }

            if (activeCandidate == null && groupState.ActiveTabIndex >= 0)
                activeCandidate = group.Tabs.LastOrDefault();
            activeCandidate ??= group.Tabs.FirstOrDefault();
            group.ActiveTab = activeCandidate;

            restoredGroups.Add(group);
            if (!string.IsNullOrWhiteSpace(groupState.Id))
                groupMap[groupState.Id.Trim()] = group;
        }

        if (restoredCount == 0)
        {
            ForceActive(firstGroup, null);
            return 0;
        }

        EditorTabGroupViewModel? activeGroup = null;
        if (!string.IsNullOrWhiteSpace(state.ActiveGroupId) &&
            groupMap.TryGetValue(state.ActiveGroupId.Trim(), out var mapped))
        {
            activeGroup = mapped;
        }
        activeGroup ??= restoredGroups[0];
        var activeTab = activeGroup.ActiveTab ?? activeGroup.Tabs.FirstOrDefault();
        activeGroup.ActiveTab = activeTab;
        ForceActive(activeGroup, activeTab);
        return restoredCount;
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
