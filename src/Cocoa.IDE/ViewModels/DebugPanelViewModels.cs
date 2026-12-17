using System.Collections.ObjectModel;
using Cocoa.CodeGen.Interpreter;
using Cocoa.IDE.Models;
using Cocoa.IDE.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cocoa.IDE.ViewModels;

public partial class BreakpointItemViewModel : ObservableObject
{
    private readonly Action<BreakpointItemViewModel>? _enabledChanged;

    public string FilePath { get; }
    public int Line { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string Location => $"{FileName}({Line})";

    /// <summary>R9.31：累计命中次数、命中条件与日志断点消息。</summary>
    public int HitCount { get; }
    public string? HitCondition { get; }
    public string? LogMessage { get; }

    [ObservableProperty]
    private string? _condition;

    [ObservableProperty]
    private bool _isEnabled;

    public bool IsConditional => !string.IsNullOrWhiteSpace(Condition);
    public string ConditionDisplay => IsConditional ? Condition! : "（无条件）";
    public bool HasHitCondition => !string.IsNullOrWhiteSpace(HitCondition);
    public bool IsLogPoint => !string.IsNullOrWhiteSpace(LogMessage);
    public string HitCountDisplay => HitCount > 0 ? $"命中 {HitCount} 次" : "";

    /// <summary>R9.31：断点列表详情列：条件 / 命中条件 / 日志消息 / 已命中次数合并显示。</summary>
    public string DetailsDisplay
    {
        get
        {
            var parts = new System.Collections.Generic.List<string>();
            if (IsConditional) parts.Add("条件: " + Condition);
            if (HasHitCondition) parts.Add("命中: " + HitCondition);
            if (IsLogPoint) parts.Add("日志: " + LogMessage);
            if (parts.Count == 0) parts.Add("（无条件）");
            if (HitCount > 0) parts.Add($"已命中 {HitCount} 次");
            return string.Join(" · ", parts);
        }
    }

    public BreakpointItemViewModel(BreakpointInfo info, Action<BreakpointItemViewModel>? enabledChanged = null)
    {
        FilePath = info.FilePath;
        Line = info.Line;
        _condition = info.Condition;
        _isEnabled = info.IsEnabled;
        HitCount = info.HitCount;
        HitCondition = info.HitCondition;
        LogMessage = info.LogMessage;
        _enabledChanged = enabledChanged;
    }

    partial void OnConditionChanged(string? value)
    {
        OnPropertyChanged(nameof(IsConditional));
        OnPropertyChanged(nameof(ConditionDisplay));
        OnPropertyChanged(nameof(DetailsDisplay));
    }

    partial void OnIsEnabledChanged(bool value) => _enabledChanged?.Invoke(this);
}

public partial class WatchItemViewModel : ObservableObject
{
    [ObservableProperty]
    private string _expression = "";

    [ObservableProperty]
    private string _value = "";

    [ObservableProperty]
    private string _error = "";

    public bool HasError => !string.IsNullOrEmpty(Error);
    public string DisplayValue => HasError
        ? "错误：" + Error
        : (string.IsNullOrEmpty(Value) ? "（未求值）" : Value);

    public WatchItemViewModel(string expression) => Expression = expression;

    public void UpdateExpression(string expression)
    {
        Expression = expression;
        SetPending();
    }

    partial void OnValueChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayValue));
    }

    partial void OnErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(DisplayValue));
    }

    public void SetPending()
    {
        Value = "";
        Error = "";
    }

    public void SetResult(object? value)
    {
        Error = "";
        Value = DebugExpressionEvaluator.FormatValue(value);
    }

    public void SetError(string error)
    {
        Value = "";
        Error = error ?? "";
    }
}

public sealed class BookmarkItemViewModel
{
    public string FilePath { get; }
    public int Line { get; }
    public string Preview { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string Location => $"{FileName}({Line})";

    public BookmarkItemViewModel(string filePath, int line, string preview)
    {
        FilePath = filePath;
        Line = line;
        Preview = preview ?? "";
    }
}

public sealed class TodoItemViewModel
{
    public string FilePath { get; }
    public int Line { get; }
    public int Column { get; }
    public string Marker { get; }
    public string Text { get; }
    public string Location => $"{Path.GetFileName(FilePath)}({Line})";
    public string Display => $"{Marker}: {Text}";

    public TodoItemViewModel(TodoItem item)
    {
        FilePath = item.FilePath;
        Line = item.Line;
        Column = item.Column;
        Marker = item.Marker;
        Text = item.Text;
    }
}

public sealed class SearchResultItemViewModel
{
    public string FilePath { get; }
    public int Line { get; }
    public int Column { get; }
    public int Length { get; }
    public string LineText { get; }
    public string MatchedText { get; }
    public int Offset { get; }
    public string Location => $"{Path.GetFileName(FilePath)}({Line},{Column})";

    public SearchResultItemViewModel(SearchMatch match)
    {
        FilePath = match.FilePath;
        Line = match.Line;
        Column = match.Column;
        Length = match.Length;
        LineText = match.LineText;
        MatchedText = match.MatchedText;
        Offset = match.Offset;
    }
}

/// <summary>R9.29：查找结果列表行（文件分组头或匹配项），供分组/折叠/筛选后的列表绑定。</summary>
public sealed class SearchResultRowViewModel
{
    public bool IsGroupHeader { get; }
    public bool IsMatch => !IsGroupHeader;
    public string FilePath { get; }
    public string HeaderText { get; }
    public int Count { get; }
    public bool IsCollapsed { get; }
    public string GroupGlyph => IsCollapsed ? "▸" : "▾";
    public string GroupHeaderDisplay => IsGroupHeader ? $"{GroupGlyph} {HeaderText} ({Count})" : "";
    public SearchResultItemViewModel? Match { get; }
    public string Location => Match?.Location ?? "";
    public string LineText => Match?.LineText ?? "";

    private SearchResultRowViewModel(bool isGroupHeader, string filePath, string headerText, int count,
        bool isCollapsed, SearchResultItemViewModel? match)
    {
        IsGroupHeader = isGroupHeader;
        FilePath = filePath;
        HeaderText = headerText;
        Count = count;
        IsCollapsed = isCollapsed;
        Match = match;
    }

    public static SearchResultRowViewModel Header(string filePath, string headerText, int count, bool collapsed)
        => new(true, filePath, headerText, count, collapsed, null);

    public static SearchResultRowViewModel MatchRow(SearchResultItemViewModel match)
        => new(false, match.FilePath, "", 0, false, match);
}

public partial class GlobalSearchViewModel : ObservableObject
{
    public ObservableCollection<SearchResultItemViewModel> Results { get; } = new();

    /// <summary>R9.29：分组/筛选/折叠后的显示行（文件头 + 匹配项）。</summary>
    public ObservableCollection<SearchResultRowViewModel> Rows { get; } = new();

    public IReadOnlyList<string> Scopes { get; } = new[] { "当前文件", "当前项目", "解决方案" };

    /// <summary>R9.29：最近查找/替换历史（由 MainViewModel 接入 IdeSettings.SearchHistory）。</summary>
    public SearchHistory History { get; set; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _replaceText = "";
    [ObservableProperty] private bool _matchCase;
    [ObservableProperty] private bool _wholeWord;
    [ObservableProperty] private bool _useRegex;
    [ObservableProperty] private string _scopeLabel = "解决方案";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private SearchResultItemViewModel? _selectedResult;
    [ObservableProperty] private string _resultFilter = "";
    [ObservableProperty] private bool _groupByFile = true;

    private readonly HashSet<string> _collapsedGroups = new(StringComparer.OrdinalIgnoreCase);

    public GlobalSearchViewModel()
    {
        Results.CollectionChanged += (_, _) => RefreshRows();
    }

    public SearchScope Scope => ScopeLabel switch
    {
        "当前文件" => SearchScope.CurrentDocument,
        "当前项目" => SearchScope.CurrentProject,
        _ => SearchScope.Solution,
    };

    public SearchOptions Options => new()
    {
        MatchCase = MatchCase,
        WholeWord = WholeWord,
        UseRegex = UseRegex,
    };

    partial void OnResultFilterChanged(string value) => RefreshRows();

    partial void OnGroupByFileChanged(bool value) => RefreshRows();

    public void SetResults(IEnumerable<SearchMatch> matches, string status)
    {
        _collapsedGroups.Clear();
        Results.Clear();
        foreach (var match in matches)
            Results.Add(new SearchResultItemViewModel(match));
        StatusText = status;
        RefreshRows();
    }

    public void ClearResults()
    {
        _collapsedGroups.Clear();
        Results.Clear();
        StatusText = "";
        RefreshRows();
    }

    public void RecordSearch() => History.AddSearch(SearchText);

    public void RecordReplacement() => History.AddReplacement(ReplaceText);

    /// <summary>折叠/展开某个文件分组。</summary>
    public void ToggleGroup(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        if (!_collapsedGroups.Remove(filePath))
            _collapsedGroups.Add(filePath);
        RefreshRows();
    }

    public bool IsGroupCollapsed(string filePath) => _collapsedGroups.Contains(filePath);

    /// <summary>按筛选文本/分组开关/折叠状态重建 Rows（筛选匹配文件路径、位置、行文本或命中文本）。</summary>
    public void RefreshRows()
    {
        var query = (ResultFilter ?? "").Trim();
        var filtered = Results.Where(m => query.Length == 0 ||
            Contains(m.FilePath, query) ||
            Contains(m.Location, query) ||
            Contains(m.LineText, query) ||
            Contains(m.MatchedText, query)).ToList();

        Rows.Clear();
        if (GroupByFile)
        {
            var groups = filtered
                .GroupBy(m => m.FilePath ?? "", StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var ordered = group
                    .OrderBy(m => m.Line)
                    .ThenBy(m => m.Column)
                    .ThenBy(m => m.Offset)
                    .ToList();
                var collapsed = _collapsedGroups.Contains(group.Key);
                var headerText = string.IsNullOrWhiteSpace(group.Key) ? "(无文件)" : group.Key;
                Rows.Add(SearchResultRowViewModel.Header(group.Key, headerText, ordered.Count, collapsed));
                if (collapsed) continue;
                foreach (var match in ordered)
                    Rows.Add(SearchResultRowViewModel.MatchRow(match));
            }
            return;
        }

        foreach (var match in filtered
                     .OrderBy(m => m.FilePath ?? "", StringComparer.OrdinalIgnoreCase)
                     .ThenBy(m => m.Line)
                     .ThenBy(m => m.Column)
                     .ThenBy(m => m.Offset))
        {
            Rows.Add(SearchResultRowViewModel.MatchRow(match));
        }
    }

    private static bool Contains(string? source, string query)
        => !string.IsNullOrEmpty(source) && source.Contains(query, StringComparison.OrdinalIgnoreCase);
}
