using Avalonia.Threading;
using Cocoa.CodeAnalysis;
using Cocoa.CodeGen.Interpreter;

namespace Cocoa.IDE.Services;

/// <summary>断点快照：文件、行号、可选条件、启用状态，以及 R9.31 的命中条件、日志消息与累计命中次数。</summary>
public sealed record BreakpointInfo(
    string FilePath,
    int Line,
    string? Condition,
    bool IsEnabled,
    int HitCount = 0,
    string? HitCondition = null,
    string? LogMessage = null);

/// <summary>M7 调试器服务：管理 <see cref="DebuggerSession"/> 生命周期与断点表；
/// 求值线程的暂停/结束事件封送回 UI 线程。</summary>
public sealed class DebuggerService
{
    private sealed class BreakpointEntry
    {
        public string? Condition { get; set; }
        public bool IsEnabled { get; set; } = true;
        public string? HitCondition { get; set; }
        public string? LogMessage { get; set; }
        public int HitCount { get; set; }
    }

    private readonly Dictionary<string, SortedDictionary<int, BreakpointEntry>> _breakpoints =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly DebuggerExceptionSettings _exceptionSettings = new();
    private DebuggerSession? _session;
    private string[]? _pendingArgs;
    private int _selectedFrameIndex;

    /// <summary>某文件断点集变化（UI 线程）。</summary>
    public event Action<string>? BreakpointsChanged;

    /// <summary>在断点/单步处暂停（UI 线程）。</summary>
    public event Action? Paused;

    /// <summary>从暂停恢复运行（UI 线程）。</summary>
    public event Action? Resumed;

    /// <summary>会话结束（UI 线程）。</summary>
    public event Action? Exited;

    /// <summary>E2：调试期间解释器 Console 输出与 R9.31 日志断点消息（UI 线程）。</summary>
    public event Action<string>? OutputLine;

    private TextWriter? _savedOut;
    private TextWriter? _savedError;
    private DebugOutputWriter? _consoleWriter;

    public DebugExecutionState State => _session?.State ?? DebugExecutionState.NotStarted;
    public bool IsActive => _session is { State: DebugExecutionState.Running or DebugExecutionState.Paused };
    public object? ReturnValue => _session?.ReturnValue;
    public Exception? Error => _session?.UnhandledException;
    public DebugPauseReason PauseReason => _session?.PauseReason ?? DebugPauseReason.Entry;
    public Exception? PausedException => _session?.PausedException;

    public IReadOnlyList<StackFrame> CallStack => _session?.CallStack ?? Array.Empty<StackFrame>();
    public IReadOnlyList<LocalVariable>? Locals => SelectedFrameLocals;

    /// <summary>R9.31 异常设置（全部异常或指定异常类型的首次异常断点）。</summary>
    public DebuggerExceptionSettings ExceptionSettings => _exceptionSettings;

    /// <summary>首次异常断点开关：异常抛出即暂停（即使会被 catch 捕获）；对应“所有异常”开关。</summary>
    public bool BreakOnFirstChanceExceptions
    {
        get => _exceptionSettings.BreakOnAllExceptions;
        set
        {
            _exceptionSettings.BreakOnAllExceptions = value;
            SyncExceptionSettings();
        }
    }

    /// <summary>应用来自异常设置对话框的副本并同步到当前调试会话。</summary>
    public void ApplyExceptionSettings(DebuggerExceptionSettings settings)
    {
        _exceptionSettings.CopyFrom(settings);
        SyncExceptionSettings();
    }

    public void SetExceptionTypeEnabled(string typeName, bool enabled)
    {
        _exceptionSettings.SetTypeEnabled(typeName, enabled);
        SyncExceptionSettings();
    }

    public void ResetExceptionSettings()
    {
        _exceptionSettings.BreakOnAllExceptions = false;
        _exceptionSettings.ClearTypes();
        SyncExceptionSettings();
    }

    private void SyncExceptionSettings()
    {
        _session?.ExceptionSettings.CopyFrom(_exceptionSettings);
    }

    /// <summary>当前选中的调用栈帧序号（0 = 顶帧）。</summary>
    public int SelectedFrameIndex => _selectedFrameIndex;

    /// <summary>当前选中的调用栈帧（越界时回到顶帧）。</summary>
    public StackFrame? SelectedFrame
    {
        get
        {
            var frames = CallStack;
            if (frames.Count == 0) return null;
            return frames[Math.Clamp(_selectedFrameIndex, 0, frames.Count - 1)];
        }
    }

    /// <summary>当前选中帧的局部变量（供局部变量窗口与监视求值使用）。</summary>
    public IReadOnlyList<LocalVariable>? SelectedFrameLocals
    {
        get
        {
            if (_session == null) return null;
            if (_selectedFrameIndex <= 0) return _session.CurrentLocals;
            return _session.GetFrameLocals(_selectedFrameIndex) ?? _session.CurrentLocals;
        }
    }

    /// <summary>切换调用栈帧（越界钳制到有效范围）；切换后监视/立即窗口按该帧局部变量求值。</summary>
    public void SelectFrame(int index)
    {
        var frames = CallStack;
        _selectedFrameIndex = frames.Count == 0 ? 0 : Math.Clamp(index, 0, frames.Count - 1);
    }

    public void SetArguments(string[]? args) => _pendingArgs = args;

    // ─── 断点表 ───

    public void ToggleBreakpoint(string filePath, int line)
    {
        if (string.IsNullOrEmpty(filePath) || line <= 0) return;

        if (_breakpoints.TryGetValue(filePath, out var set) && set.ContainsKey(line))
        {
            set.Remove(line);
            if (set.Count == 0) _breakpoints.Remove(filePath);
        }
        else
        {
            if (!_breakpoints.TryGetValue(filePath, out set))
            {
                set = new SortedDictionary<int, BreakpointEntry>();
                _breakpoints[filePath] = set;
            }
            set[line] = new BreakpointEntry();
        }

        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(filePath);
    }

    /// <summary>新增或更新断点（条件/命中条件/日志消息为空白时按无处理）。</summary>
    public void SetBreakpoint(string filePath, int line, string? condition = null, bool enabled = true,
        string? hitCondition = null, string? logMessage = null)
    {
        if (string.IsNullOrEmpty(filePath) || line <= 0) return;

        if (!_breakpoints.TryGetValue(filePath, out var set))
        {
            set = new SortedDictionary<int, BreakpointEntry>();
            _breakpoints[filePath] = set;
        }

        var hitCount = set.TryGetValue(line, out var existing) ? existing.HitCount : 0;
        set[line] = new BreakpointEntry
        {
            Condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim(),
            IsEnabled = enabled,
            HitCondition = string.IsNullOrWhiteSpace(hitCondition) ? null : hitCondition.Trim(),
            LogMessage = string.IsNullOrWhiteSpace(logMessage) ? null : logMessage.Trim(),
            HitCount = hitCount,
        };
        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(filePath);
    }

    public bool SetBreakpointCondition(string filePath, int line, string? condition)
    {
        if (!_breakpoints.TryGetValue(filePath, out var set) || !set.TryGetValue(line, out var entry))
            return false;

        entry.Condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim();
        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(filePath);
        return true;
    }

    /// <summary>R9.31：设置命中计数条件（如 <c>&gt;= 5</c>；留空清除）。</summary>
    public bool SetBreakpointHitCondition(string filePath, int line, string? hitCondition)
    {
        if (!_breakpoints.TryGetValue(filePath, out var set) || !set.TryGetValue(line, out var entry))
            return false;

        entry.HitCondition = string.IsNullOrWhiteSpace(hitCondition) ? null : hitCondition.Trim();
        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(filePath);
        return true;
    }

    /// <summary>R9.31：设置日志断点消息（留空恢复普通断点）。</summary>
    public bool SetBreakpointLogMessage(string filePath, int line, string? logMessage)
    {
        if (!_breakpoints.TryGetValue(filePath, out var set) || !set.TryGetValue(line, out var entry))
            return false;

        entry.LogMessage = string.IsNullOrWhiteSpace(logMessage) ? null : logMessage.Trim();
        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(filePath);
        return true;
    }

    /// <summary>校验命中条件语法（空白视为清除，合法）。</summary>
    public bool TryValidateHitCondition(string? hitCondition, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(hitCondition)) return true;
        return BreakpointHitCondition.TryParse(hitCondition, out _, out error);
    }

    public bool SetBreakpointEnabled(string filePath, int line, bool enabled)
    {
        if (!_breakpoints.TryGetValue(filePath, out var set) || !set.TryGetValue(line, out var entry))
            return false;

        if (entry.IsEnabled == enabled) return true;
        entry.IsEnabled = enabled;
        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(filePath);
        return true;
    }

    public bool RemoveBreakpoint(string filePath, int line)
    {
        if (!_breakpoints.TryGetValue(filePath, out var set) || !set.Remove(line))
            return false;

        if (set.Count == 0) _breakpoints.Remove(filePath);
        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(filePath);
        return true;
    }

    /// <summary>R9.31：重置单个断点的命中计数。</summary>
    public bool ResetHitCount(string filePath, int line)
    {
        if (!_breakpoints.TryGetValue(filePath, out var set) || !set.TryGetValue(line, out var entry))
            return false;

        entry.HitCount = 0;
        _session?.ResetHitCount(filePath, line);
        BreakpointsChanged?.Invoke(filePath);
        return true;
    }

    /// <summary>R9.31：重置所有断点命中计数。</summary>
    public void ResetAllHitCounts()
    {
        foreach (var pair in _breakpoints)
        {
            foreach (var entry in pair.Value.Values)
                entry.HitCount = 0;
        }
        _session?.ResetHitCounts();
        foreach (var file in _breakpoints.Keys.ToList())
            BreakpointsChanged?.Invoke(file);
    }

    public bool HasBreakpoint(string filePath, int line)
        => _breakpoints.TryGetValue(filePath, out var set) && set.ContainsKey(line);

    public IReadOnlyCollection<int> GetBreakpoints(string filePath)
        => _breakpoints.TryGetValue(filePath, out var set) ? set.Keys.ToArray() : Array.Empty<int>();

    public IReadOnlyList<BreakpointInfo> GetBreakpointInfos(string filePath)
        => _breakpoints.TryGetValue(filePath, out var set)
            ? set.Select(kv => new BreakpointInfo(filePath, kv.Key, kv.Value.Condition, kv.Value.IsEnabled,
                kv.Value.HitCount, kv.Value.HitCondition, kv.Value.LogMessage)).ToList()
            : Array.Empty<BreakpointInfo>();

    public IEnumerable<(string File, int Line)> AllBreakpoints
        => _breakpoints.SelectMany(kv => kv.Value.Keys.Select(line => (kv.Key, line))).ToList();

    /// <summary>全部断点（含条件、启用状态、命中条件/日志消息/命中次数），按文件、行号排序。</summary>
    public IReadOnlyList<BreakpointInfo> AllBreakpointInfos
        => _breakpoints
            .SelectMany(kv => kv.Value.Select(p => new BreakpointInfo(kv.Key, p.Key, p.Value.Condition,
                p.Value.IsEnabled, p.Value.HitCount, p.Value.HitCondition, p.Value.LogMessage)))
            .OrderBy(b => b.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Line)
            .ToList();

    public void ClearBreakpoints()
    {
        var files = _breakpoints.Keys.ToList();
        _breakpoints.Clear();
        _session?.ClearBreakpoints();
        foreach (var file in files)
            BreakpointsChanged?.Invoke(file);
    }

    /// <summary>文件删除时移除其全部断点。</summary>
    public void RemoveBreakpointsForFile(string filePath)
    {
        if (_breakpoints.Remove(filePath))
        {
            SyncSessionBreakpoints();
            BreakpointsChanged?.Invoke(filePath);
        }
    }

    /// <summary>文件重命名时迁移断点。</summary>
    public void RenameFile(string oldPath, string newPath)
    {
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
        if (!_breakpoints.Remove(oldPath, out var set)) return;
        if (!_breakpoints.TryGetValue(newPath, out var target))
        {
            target = new SortedDictionary<int, BreakpointEntry>();
            _breakpoints[newPath] = target;
        }
        foreach (var pair in set) target[pair.Key] = pair.Value;
        SyncSessionBreakpoints();
        BreakpointsChanged?.Invoke(oldPath);
        BreakpointsChanged?.Invoke(newPath);
    }

    private void SyncSessionBreakpoints()
    {
        if (_session == null) return;
        _session.ClearBreakpoints();
        foreach (var breakpoint in AllBreakpointInfos)
        {
            if (!breakpoint.IsEnabled) continue;
            _session.SetBreakpoint(breakpoint.FilePath, breakpoint.Line, breakpoint.Condition,
                breakpoint.HitCondition, breakpoint.LogMessage);
        }
        // 会话内断点被整体重建，命中计数从 0 重新累计；同步清空本地显示计数。
        foreach (var pair in _breakpoints)
        {
            foreach (var entry in pair.Value.Values)
                entry.HitCount = 0;
        }
    }

    // ─── 监视表达式 ───

    /// <summary>用当前暂停帧的局部变量/全局变量对监视表达式或断点条件求值。</summary>
    public bool TryEvaluateWatch(string expression, out object? value, out string? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(expression))
        {
            error = "表达式为空";
            return false;
        }

        if (State != DebugExecutionState.Paused)
        {
            error = "调试器未暂停";
            return false;
        }

        return DebugExpressionEvaluator.TryEvaluate(expression, SelectedFrameLocals, out value, out error);
    }

    /// <summary>立即窗口求值：在当前选中调用栈帧上下文求值表达式。</summary>
    public bool TryEvaluateImmediate(string expression, out object? value, out string? error)
        => TryEvaluateWatch(expression, out value, out error);

    // ─── 会话 ───

    public void Start(Compilation compilation, string[]? args = null)
    {
        Stop();

        var session = DebuggerSession.Create(compilation, args ?? _pendingArgs);
        session.ExceptionSettings.CopyFrom(_exceptionSettings);
        foreach (var pair in _breakpoints)
        {
            foreach (var entry in pair.Value.Values)
                entry.HitCount = 0;
        }
        foreach (var breakpoint in AllBreakpointInfos)
        {
            if (!breakpoint.IsEnabled) continue;
            session.SetBreakpoint(breakpoint.FilePath, breakpoint.Line, breakpoint.Condition,
                breakpoint.HitCondition, breakpoint.LogMessage);
        }

        _selectedFrameIndex = 0;
        session.Paused += _ => Dispatcher.UIThread.Post(() =>
        {
            _selectedFrameIndex = 0;
            Paused?.Invoke();
        });
        session.Exited += () =>
        {
            RestoreConsole();
            Dispatcher.UIThread.Post(() => Exited?.Invoke());
        };
        session.LogMessage += text => Dispatcher.UIThread.Post(() => OutputLine?.Invoke(text));
        session.BreakpointHit += (file, line, count) => Dispatcher.UIThread.Post(() =>
        {
            var normalized = NormalizePath(file);
            foreach (var pair in _breakpoints)
            {
                if (!string.Equals(NormalizePath(pair.Key), normalized, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (pair.Value.TryGetValue(line, out var entry))
                {
                    entry.HitCount = count;
                    BreakpointsChanged?.Invoke(pair.Key);
                }
                break;
            }
        });

        _session = session;
        RedirectConsole();
        session.Start();
    }

    public void Continue()
    {
        _session?.Continue();
        Resumed?.Invoke();
    }

    public void StepOver()
    {
        _session?.StepOver();
        Resumed?.Invoke();
    }

    public void StepInto()
    {
        _session?.StepInto();
        Resumed?.Invoke();
    }

    public void StepOut()
    {
        _session?.StepOut();
        Resumed?.Invoke();
    }

    public void Stop()
    {
        _session?.Stop();
        _session = null;
        _selectedFrameIndex = 0;
        RestoreConsole();
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    // ─── E2：解释器 Console → IDE 输出面板 ───

    private void RedirectConsole()
    {
        try
        {
            _savedOut = Console.Out;
            _savedError = Console.Error;
            _consoleWriter = new DebugOutputWriter(line => Dispatcher.UIThread.Post(() => OutputLine?.Invoke(line)));
            Console.SetOut(_consoleWriter);
            Console.SetError(_consoleWriter);
        }
        catch
        {
            _consoleWriter = null;
        }
    }

    private void RestoreConsole()
    {
        if (_consoleWriter == null) return;
        try
        {
            if (_savedOut != null) Console.SetOut(_savedOut);
            if (_savedError != null) Console.SetError(_savedError);
        }
        catch
        {
            // 忽略恢复失败
        }
        finally
        {
            _consoleWriter = null;
        }
    }
}

/// <summary>调试期间把解释器的 Console 输出按行转发到 IDE（GUI 无控制台）。</summary>
internal sealed class DebugOutputWriter : TextWriter
{
    private readonly Action<string> _onLine;
    private readonly System.Text.StringBuilder _line = new();
    private readonly object _gate = new();

    public DebugOutputWriter(Action<string> onLine) => _onLine = onLine;

    public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_gate)
        {
            if (value == '\n')
            {
                var text = _line.ToString();
                _line.Clear();
                if (text.Length > 0) _onLine(text);
            }
            else if (value != '\r')
            {
                _line.Append(value);
            }
        }
    }

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        foreach (var ch in value) Write(ch);
    }
}
