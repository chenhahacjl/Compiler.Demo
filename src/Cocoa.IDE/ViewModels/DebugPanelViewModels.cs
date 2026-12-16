using System.Collections.ObjectModel;
using Cocoa.CodeGen.Interpreter;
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

    [ObservableProperty]
    private string? _condition;

    [ObservableProperty]
    private bool _isEnabled;

    public bool IsConditional => !string.IsNullOrWhiteSpace(Condition);
    public string ConditionDisplay => IsConditional ? Condition! : "（无条件）";

    public BreakpointItemViewModel(BreakpointInfo info, Action<BreakpointItemViewModel>? enabledChanged = null)
    {
        FilePath = info.FilePath;
        Line = info.Line;
        _condition = info.Condition;
        _isEnabled = info.IsEnabled;
        _enabledChanged = enabledChanged;
    }

    partial void OnConditionChanged(string? value)
    {
        OnPropertyChanged(nameof(IsConditional));
        OnPropertyChanged(nameof(ConditionDisplay));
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

public partial class GlobalSearchViewModel : ObservableObject
{
    public ObservableCollection<SearchResultItemViewModel> Results { get; } = new();

    public IReadOnlyList<string> Scopes { get; } = new[] { "当前文件", "当前项目", "解决方案" };

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _replaceText = "";
    [ObservableProperty] private bool _matchCase;
    [ObservableProperty] private bool _wholeWord;
    [ObservableProperty] private bool _useRegex;
    [ObservableProperty] private string _scopeLabel = "解决方案";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private SearchResultItemViewModel? _selectedResult;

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

    public void SetResults(IEnumerable<SearchMatch> matches, string status)
    {
        Results.Clear();
        foreach (var match in matches)
            Results.Add(new SearchResultItemViewModel(match));
        StatusText = status;
    }

    public void ClearResults()
    {
        Results.Clear();
        StatusText = "";
    }
}
