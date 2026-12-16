using Avalonia.Threading;
using Cocoa.CodeAnalysis;
using Cocoa.CodeGen.Interpreter;

namespace Cocoa.IDE.Services;

/// <summary>断点快照：文件、行号、可选条件与启用状态（供断点窗口与编辑器边距展示）。</summary>
public sealed record BreakpointInfo(string FilePath, int Line, string? Condition, bool IsEnabled);

/// <summary>M7 调试器服务：管理 <see cref="DebuggerSession"/> 生命周期与断点表；
/// 求值线程的暂停/结束事件封送回 UI 线程。</summary>
public sealed class DebuggerService
{
    private sealed class BreakpointEntry
    {
        public string? Condition { get; set; }
        public bool IsEnabled { get; set; } = true;
    }

    private readonly Dictionary<string, SortedDictionary<int, BreakpointEntry>> _breakpoints =
        new(StringComparer.OrdinalIgnoreCase);
    private DebuggerSession? _session;
    private string[]? _pendingArgs;

    /// <summary>某文件断点集变化（UI 线程）。</summary>
    public event Action<string>? BreakpointsChanged;

    /// <summary>在断点/单步处暂停（UI 线程）。</summary>
    public event Action? Paused;

    /// <summary>从暂停恢复运行（UI 线程）。</summary>
    public event Action? Resumed;

    /// <summary>会话结束（UI 线程）。</summary>
    public event Action? Exited;

    /// <summary>E2：调试期间解释器 Console 输出（UI 线程）。</summary>
    public event Action<string>? OutputLine;

    private TextWriter? _savedOut;
    private TextWriter? _savedError;
    private DebugOutputWriter? _consoleWriter;

    public DebugExecutionState State => _session?.State ?? DebugExecutionState.NotStarted;
    public bool IsActive => _session is { State: DebugExecutionState.Running or DebugExecutionState.Paused };
    public object? ReturnValue => _session?.ReturnValue;
    public Exception? Error => _session?.UnhandledException;

    public IReadOnlyList<StackFrame> CallStack => _session?.CallStack ?? Array.Empty<StackFrame>();
    public IReadOnlyList<LocalVariable>? Locals => _session?.CurrentLocals;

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

    /// <summary>新增或更新断点（条件为空白时按无条件断点处理）。</summary>
    public void SetBreakpoint(string filePath, int line, string? condition = null, bool enabled = true)
    {
        if (string.IsNullOrEmpty(filePath) || line <= 0) return;

        if (!_breakpoints.TryGetValue(filePath, out var set))
        {
            set = new SortedDictionary<int, BreakpointEntry>();
            _breakpoints[filePath] = set;
        }

        set[line] = new BreakpointEntry
        {
            Condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim(),
            IsEnabled = enabled,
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

    public bool HasBreakpoint(string filePath, int line)
        => _breakpoints.TryGetValue(filePath, out var set) && set.ContainsKey(line);

    public IReadOnlyCollection<int> GetBreakpoints(string filePath)
        => _breakpoints.TryGetValue(filePath, out var set) ? set.Keys.ToArray() : Array.Empty<int>();

    public IReadOnlyList<BreakpointInfo> GetBreakpointInfos(string filePath)
        => _breakpoints.TryGetValue(filePath, out var set)
            ? set.Select(kv => new BreakpointInfo(filePath, kv.Key, kv.Value.Condition, kv.Value.IsEnabled)).ToList()
            : Array.Empty<BreakpointInfo>();

    public IEnumerable<(string File, int Line)> AllBreakpoints
        => _breakpoints.SelectMany(kv => kv.Value.Keys.Select(line => (kv.Key, line))).ToList();

    /// <summary>全部断点（含条件与启用状态），按文件、行号排序。</summary>
    public IReadOnlyList<BreakpointInfo> AllBreakpointInfos
        => _breakpoints
            .SelectMany(kv => kv.Value.Select(p => new BreakpointInfo(kv.Key, p.Key, p.Value.Condition, p.Value.IsEnabled)))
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
            _session.SetBreakpoint(breakpoint.FilePath, breakpoint.Line, breakpoint.Condition);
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

        return DebugExpressionEvaluator.TryEvaluate(expression, Locals, out value, out error);
    }

    // ─── 会话 ───

    public void Start(Compilation compilation, string[]? args = null)
    {
        Stop();

        var session = DebuggerSession.Create(compilation, args ?? _pendingArgs);
        foreach (var breakpoint in AllBreakpointInfos)
        {
            if (!breakpoint.IsEnabled) continue;
            session.SetBreakpoint(breakpoint.FilePath, breakpoint.Line, breakpoint.Condition);
        }

        session.Paused += _ => Dispatcher.UIThread.Post(() => Paused?.Invoke());
        session.Exited += () =>
        {
            RestoreConsole();
            Dispatcher.UIThread.Post(() => Exited?.Invoke());
        };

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
        RestoreConsole();
    }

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
