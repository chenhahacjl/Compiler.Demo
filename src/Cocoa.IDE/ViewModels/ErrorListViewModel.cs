using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Cocoa.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cocoa.IDE.ViewModels;

public enum DiagnosticSeverity { Error, Warning, Info, Hidden }

public enum ErrorSortMode
{
    SeverityFile,
    FileLine,
    Message,
}

public partial class ErrorItemViewModel : ObservableObject
{
    [ObservableProperty]
    private string _message = "";

    public string FilePath { get; set; } = "";
    public int Line { get; set; }
    public int Column { get; set; }
    public DiagnosticSeverity Severity { get; set; }

    public string SeverityIcon => Severity switch
    {
        DiagnosticSeverity.Error => "✗",
        DiagnosticSeverity.Warning => "⚠",
        DiagnosticSeverity.Info => "ℹ",
        _ => ""
    };

    public string Location => string.IsNullOrEmpty(FilePath) ? ""
        : $"{System.IO.Path.GetFileName(FilePath)}({Line},{Column})";
}

/// <summary>R9.29：错误列表显示行（按文件分组头或诊断项）。</summary>
public sealed class ErrorListRowViewModel
{
    public bool IsGroupHeader { get; }
    public bool IsMatch => !IsGroupHeader;
    public string FilePath { get; }
    public string HeaderText { get; }
    public int Count { get; }
    public bool IsCollapsed { get; }
    public string GroupGlyph => IsCollapsed ? "▸" : "▾";
    public string GroupHeaderDisplay => IsGroupHeader ? $"{GroupGlyph} {HeaderText} ({Count})" : "";
    public ErrorItemViewModel? Item { get; }
    public string Message => Item?.Message ?? "";
    public string Location => Item?.Location ?? "";
    public string SeverityIcon => Item?.SeverityIcon ?? "";

    private ErrorListRowViewModel(bool isGroupHeader, string filePath, string headerText, int count,
        bool isCollapsed, ErrorItemViewModel? item)
    {
        IsGroupHeader = isGroupHeader;
        FilePath = filePath;
        HeaderText = headerText;
        Count = count;
        IsCollapsed = isCollapsed;
        Item = item;
    }

    public static ErrorListRowViewModel Header(string filePath, string headerText, int count, bool collapsed)
        => new(true, filePath, headerText, count, collapsed, null);

    public static ErrorListRowViewModel MatchRow(ErrorItemViewModel item)
        => new(false, item.FilePath, "", 0, false, item);
}

public partial class ErrorListViewModel : ObservableObject
{
    public ObservableCollection<ErrorItemViewModel> Items { get; } = new();

    public IReadOnlyList<string> SortModes { get; } = new[] { "严重性 → 文件", "文件 → 位置", "消息" };

    [ObservableProperty]
    private int _errorCount;

    [ObservableProperty]
    private int _warningCount;

    [ObservableProperty]
    private bool _showErrors = true;

    [ObservableProperty]
    private bool _showWarnings = true;

    [ObservableProperty]
    private ErrorItemViewModel? _selectedItem;

    /// <summary>错误/警告文本筛选（匹配消息、文件名或完整路径）。</summary>
    [ObservableProperty]
    private string _filterText = "";

    /// <summary>R9.29：排序方式标签（与 SortModes 对应）。</summary>
    [ObservableProperty]
    private string _sortModeLabel = "严重性 → 文件";

    /// <summary>R9.29：是否按文件分组显示（FilteredRows 生成文件头行）。</summary>
    [ObservableProperty]
    private bool _groupByFile = true;

    private readonly HashSet<string> _collapsedGroups = new(StringComparer.OrdinalIgnoreCase);

    public event Action<ErrorItemViewModel>? ItemActivated;

    partial void OnShowErrorsChanged(bool value) => OnFilterChanged();
    partial void OnShowWarningsChanged(bool value) => OnFilterChanged();
    partial void OnFilterTextChanged(string value) => OnFilterChanged();
    partial void OnSortModeLabelChanged(string value) => OnFilterChanged();
    partial void OnGroupByFileChanged(bool value) => OnFilterChanged();

    public ErrorSortMode SortMode => SortModeLabel switch
    {
        "文件 → 位置" => ErrorSortMode.FileLine,
        "消息" => ErrorSortMode.Message,
        _ => ErrorSortMode.SeverityFile,
    };

    /// <summary>筛选/排序后的诊断项（不含分组头）。</summary>
    public IEnumerable<ErrorItemViewModel> FilteredItems
    {
        get
        {
            var query = (FilterText ?? "").Trim();
            var items = Items
                .Where(e => (e.Severity == DiagnosticSeverity.Error && ShowErrors) ||
                            (e.Severity == DiagnosticSeverity.Warning && ShowWarnings))
                .Where(e => query.Length == 0 ||
                            e.Message.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            e.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            e.Location.Contains(query, StringComparison.OrdinalIgnoreCase));

            return SortMode switch
            {
                ErrorSortMode.FileLine => items
                    .OrderBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.Line)
                    .ThenBy(e => e.Column),
                ErrorSortMode.Message => items
                    .OrderBy(e => e.Message, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.Line)
                    .ThenBy(e => e.Column),
                _ => items
                    .OrderBy(e => SeverityRank(e.Severity))
                    .ThenBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.Line)
                    .ThenBy(e => e.Column),
            };
        }
    }

    /// <summary>R9.29：按分组开关生成显示行（文件头 + 诊断项，折叠组隐藏其项）。</summary>
    public IEnumerable<ErrorListRowViewModel> FilteredRows
    {
        get
        {
            var filtered = FilteredItems.ToList();
            if (!GroupByFile)
            {
                foreach (var item in filtered)
                    yield return ErrorListRowViewModel.MatchRow(item);
                yield break;
            }

            foreach (var group in filtered
                         .GroupBy(e => e.FilePath ?? "", StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var items = group.ToList();
                var collapsed = _collapsedGroups.Contains(group.Key);
                var headerText = string.IsNullOrWhiteSpace(group.Key) ? "(无文件)" : group.Key;
                yield return ErrorListRowViewModel.Header(group.Key, headerText, items.Count, collapsed);
                if (collapsed) continue;
                foreach (var item in items)
                    yield return ErrorListRowViewModel.MatchRow(item);
            }
        }
    }

    public string SummaryText
    {
        get
        {
            var filtered = FilteredItems.ToList();
            var errors = filtered.Count(e => e.Severity == DiagnosticSeverity.Error);
            var warnings = filtered.Count(e => e.Severity == DiagnosticSeverity.Warning);
            return $"显示 {filtered.Count} 条（错误 {errors}，警告 {warnings}）";
        }
    }

    public void Clear()
    {
        Items.Clear();
        _collapsedGroups.Clear();
        RecomputeCounts();
        OnFilterChanged();
    }

    public void Add(string file, int line, int col, string message, DiagnosticSeverity severity)
    {
        AddUnique(file, line, col, NormalizeMessage(message), severity);
        RecomputeCounts();
        OnFilterChanged();
    }

    private void AddUnique(string file, int line, int col, string message, DiagnosticSeverity severity)
    {
        foreach (var existing in Items)
        {
            if (existing.Severity == severity && existing.Line == line && existing.Column == col &&
                string.Equals(existing.FilePath, file, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.Message, message, StringComparison.Ordinal))
                return;
        }

        Items.Add(new ErrorItemViewModel
        {
            Message = message,
            FilePath = file,
            Line = line,
            Column = col,
            Severity = severity,
        });
    }

    private static string NormalizeMessage(string? message)
    {
        if (string.IsNullOrEmpty(message)) return "";
        return message.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
    }

    /// <summary>用实时诊断替换某文件的全部条目（M3）；同一位置/消息的诊断自动去重。</summary>
    public void ReplaceFile(string filePath, ImmutableArray<Diagnostic> diagnostics)
    {
        RemoveFileCore(filePath);

        foreach (var d in diagnostics)
        {
            if (d.Location.Text == null) continue;

            AddUnique(
                d.Location.FileName,
                d.Location.StartLine + 1,
                d.Location.StartCharacter + 1,
                NormalizeMessage(d.Message),
                d.IsError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning);
        }

        RecomputeCounts();
        OnFilterChanged();
    }

    /// <summary>移除某文件的全部诊断条目（文件重命名/删除时调用）。</summary>
    public void RemoveFile(string filePath)
    {
        if (RemoveFileCore(filePath))
        {
            RecomputeCounts();
            OnFilterChanged();
        }
    }

    private bool RemoveFileCore(string filePath)
    {
        var removed = false;
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (string.Equals(Items[i].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                Items.RemoveAt(i);
                removed = true;
            }
        }
        return removed;
    }

    /// <summary>切换标签时恢复该文件的诊断条目（等价于 ReplaceFile，语义更明确）。</summary>
    public void ShowFile(string filePath, ImmutableArray<Diagnostic> diagnostics)
        => ReplaceFile(filePath, diagnostics);

    /// <summary>折叠/展开某文件分组。</summary>
    public void ToggleGroup(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        if (!_collapsedGroups.Remove(filePath))
            _collapsedGroups.Add(filePath);
        OnFilterChanged();
    }

    public bool IsGroupCollapsed(string filePath) => _collapsedGroups.Contains(filePath);

    private static int SeverityRank(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => 0,
        DiagnosticSeverity.Warning => 1,
        DiagnosticSeverity.Info => 2,
        _ => 3,
    };

    private void OnFilterChanged()
    {
        OnPropertyChanged(nameof(FilteredItems));
        OnPropertyChanged(nameof(FilteredRows));
        OnPropertyChanged(nameof(SummaryText));
    }

    private void RecomputeCounts()
    {
        ErrorCount = Items.Count(i => i.Severity == DiagnosticSeverity.Error);
        WarningCount = Items.Count(i => i.Severity == DiagnosticSeverity.Warning);
    }

    [RelayCommand]
    private void Activate(ErrorItemViewModel item) => ItemActivated?.Invoke(item);
}
