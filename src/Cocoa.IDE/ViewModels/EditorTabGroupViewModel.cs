using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cocoa.IDE.ViewModels;

/// <summary>R9.28：编辑器标签组（每个组有独立标签列表与活动标签）。</summary>
public partial class EditorTabGroupViewModel : ObservableObject
{
    public string Id { get; }

    [ObservableProperty]
    private string _title;

    public ObservableCollection<EditorTabViewModel> Tabs { get; } = new();

    [ObservableProperty]
    private EditorTabViewModel? _activeTab;

    /// <summary>是否为当前活动标签组（由 EditorTabsViewModel 同步）。</summary>
    [ObservableProperty]
    private bool _isActive;

    public EditorTabGroupViewModel(string id, string title)
    {
        Id = id;
        _title = title;
    }
}
