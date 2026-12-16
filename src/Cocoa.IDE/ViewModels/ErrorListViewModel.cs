using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Cocoa.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cocoa.IDE.ViewModels;

public enum DiagnosticSeverity { Error, Warning, Info, Hidden }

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

public partial class ErrorListViewModel : ObservableObject
{
    public ObservableCollection<ErrorItemViewModel> Items { get; } = new();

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

    public event Action<ErrorItemViewModel>? ItemActivated;

    partial void OnShowErrorsChanged(bool value) => OnFilterChanged();
    partial void OnShowWarningsChanged(bool value) => OnFilterChanged();
    partial void OnFilterTextChanged(string value) => OnFilterChanged();

    private void OnFilterChanged()
    {
        OnPropertyChanged(nameof(FilteredItems));
    }

    public IEnumerable<ErrorItemViewModel> FilteredItems
    {
        get
        {
            var query = (FilterText ?? "").Trim();
            return Items
                .Where(e => (e.Severity == DiagnosticSeverity.Error && ShowErrors) ||
                            (e.Severity == DiagnosticSeverity.Warning && ShowWarnings))
                .Where(e => query.Length == 0 ||
                            e.Message.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            e.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            e.Location.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Severity == DiagnosticSeverity.Error ? 0 : 1)
                .ThenBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Line)
                .ThenBy(e => e.Column);
        }
    }

    public void Clear()
    {
        Items.Clear();
        RecomputeCounts();
        OnPropertyChanged(nameof(FilteredItems));
    }

    public void Add(string file, int line, int col, string message, DiagnosticSeverity severity)
    {
        AddUnique(file, line, col, NormalizeMessage(message), severity);
        RecomputeCounts();
        OnPropertyChanged(nameof(FilteredItems));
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
        OnPropertyChanged(nameof(FilteredItems));
    }

    /// <summary>移除某文件的全部诊断条目（文件重命名/删除时调用）。</summary>
    public void RemoveFile(string filePath)
    {
        if (RemoveFileCore(filePath))
        {
            RecomputeCounts();
            OnPropertyChanged(nameof(FilteredItems));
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

    private void RecomputeCounts()
    {
        ErrorCount = Items.Count(i => i.Severity == DiagnosticSeverity.Error);
        WarningCount = Items.Count(i => i.Severity == DiagnosticSeverity.Warning);
    }

    [RelayCommand]
    private void Activate(ErrorItemViewModel item) => ItemActivated?.Invoke(item);
}