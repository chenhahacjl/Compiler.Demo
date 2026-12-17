using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cocoa.IDE.ViewModels;

public enum OutputLineSeverity
{
    Normal,
    Error,
    Warning,
}

/// <summary>
/// R9.29：输出面板模型——保留完整 Lines，新增错误/警告/正文过滤、文本筛选与可见行镜像 FilteredLines，
/// 同时统计错误/警告/可见行数；复制命令复制当前可见行。
/// </summary>
public partial class OutputViewModel : ObservableObject
{
    private const int MaxLines = 5000;

    public ObservableCollection<string> Lines { get; } = new();

    /// <summary>按当前筛选条件过滤后的可见行（输出列表绑定此集合）。</summary>
    public ObservableCollection<string> FilteredLines { get; } = new();

    [ObservableProperty]
    private bool _isAutoScroll = true;

    [ObservableProperty]
    private string _filterText = "";

    [ObservableProperty]
    private bool _showErrors = true;

    [ObservableProperty]
    private bool _showWarnings = true;

    [ObservableProperty]
    private bool _showNormal = true;

    [ObservableProperty]
    private int _errorCount;

    [ObservableProperty]
    private int _warningCount;

    [ObservableProperty]
    private int _visibleCount;

    public string CountsText =>
        $"共 {Lines.Count} 行，显示 {VisibleCount} 行（错误 {ErrorCount}，警告 {WarningCount}）";

    /// <summary>请求复制时触发，由视图层把文本放到剪贴板。</summary>
    public event Action<string>? CopyRequested;

    partial void OnFilterTextChanged(string value) => RebuildFilteredLines();

    partial void OnShowErrorsChanged(bool value) => RebuildFilteredLines();

    partial void OnShowWarningsChanged(bool value) => RebuildFilteredLines();

    partial void OnShowNormalChanged(bool value) => RebuildFilteredLines();

    /// <summary>按行首/诊断格式分类：error: / ": error:" 为错误，warning: / ": warning:" 为警告。</summary>
    public static OutputLineSeverity ClassifyLine(string? line)
    {
        if (string.IsNullOrEmpty(line)) return OutputLineSeverity.Normal;
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("error:", StringComparison.OrdinalIgnoreCase) ||
            line.Contains(": error:", StringComparison.OrdinalIgnoreCase))
            return OutputLineSeverity.Error;
        if (trimmed.StartsWith("warning:", StringComparison.OrdinalIgnoreCase) ||
            line.Contains(": warning:", StringComparison.OrdinalIgnoreCase))
            return OutputLineSeverity.Warning;
        return OutputLineSeverity.Normal;
    }

    private bool MatchesFilter(string line)
    {
        var severity = ClassifyLine(line);
        if (severity == OutputLineSeverity.Error && !ShowErrors) return false;
        if (severity == OutputLineSeverity.Warning && !ShowWarnings) return false;
        if (severity == OutputLineSeverity.Normal && !ShowNormal) return false;

        var query = (FilterText ?? "").Trim();
        return query.Length == 0 || line.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildFilteredLines()
    {
        FilteredLines.Clear();
        var errors = 0;
        var warnings = 0;
        foreach (var line in Lines)
        {
            var severity = ClassifyLine(line);
            if (severity == OutputLineSeverity.Error) errors++;
            else if (severity == OutputLineSeverity.Warning) warnings++;
            if (MatchesFilter(line))
                FilteredLines.Add(line);
        }
        ErrorCount = errors;
        WarningCount = warnings;
        VisibleCount = FilteredLines.Count;
        OnPropertyChanged(nameof(CountsText));
    }

    private void AdjustCounts(string line, int delta)
    {
        var severity = ClassifyLine(line);
        if (severity == OutputLineSeverity.Error) ErrorCount = Math.Max(0, ErrorCount + delta);
        else if (severity == OutputLineSeverity.Warning) WarningCount = Math.Max(0, WarningCount + delta);
        OnPropertyChanged(nameof(CountsText));
    }

    public void AppendLine(string text)
    {
        var line = text ?? "";
        Lines.Add(line);
        AdjustCounts(line, +1);

        if (Lines.Count > MaxLines)
        {
            var removed = Lines[0];
            Lines.RemoveAt(0);
            AdjustCounts(removed, -1);
            if (MatchesFilter(removed) && FilteredLines.Count > 0 && FilteredLines[0] == removed)
                FilteredLines.RemoveAt(0);
        }

        if (MatchesFilter(line))
            FilteredLines.Add(line);
        VisibleCount = FilteredLines.Count;
        OnPropertyChanged(nameof(CountsText));
    }

    public void AppendLines(IEnumerable<string> texts)
    {
        foreach (var t in texts)
            AppendLine(t);
    }

    public void Clear()
    {
        Lines.Clear();
        FilteredLines.Clear();
        ErrorCount = 0;
        WarningCount = 0;
        VisibleCount = 0;
        OnPropertyChanged(nameof(CountsText));
    }

    public string GetAllText() => string.Join(Environment.NewLine, Lines);

    /// <summary>当前筛选条件下可见行拼接文本。</summary>
    public string GetVisibleText() => string.Join(Environment.NewLine, FilteredLines);

    [RelayCommand]
    private void Copy()
    {
        var text = GetVisibleText();
        if (text.Length > 0)
            CopyRequested?.Invoke(text);
    }

    [RelayCommand]
    private void ClearOutput()
    {
        Clear();
    }
}
