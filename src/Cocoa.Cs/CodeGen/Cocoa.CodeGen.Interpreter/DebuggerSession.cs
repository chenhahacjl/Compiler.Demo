using System.Collections.Immutable;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.Text;

namespace Cocoa.CodeGen.Interpreter
{
    /// <summary>M7 解释器调试会话：实现 <see cref="IExecutionHook"/> 经语句边界钩子实现断点/单步。
    /// 3.5 解耦：仅经 <see cref="IExecutionHost"/>（求值器只读视图）与 <see cref="ExecutionSnapshot"/> 访问状态，
    /// 不引用 <see cref="Evaluator"/> 任何 internal 成员。</summary>
    public sealed class DebuggerSession : IExecutionHook
    {
        private readonly IExecutionHost _evaluator;
        private readonly string[]? _args;
        private readonly Dictionary<BreakpointKey, BreakpointState> _breakpoints = new();
        private readonly DebuggerExceptionSettings _exceptionSettings = new();

        private readonly ManualResetEventSlim _resume = new(false);
        private readonly ManualResetEventSlim _pausedSignal = new(false);
        private readonly ManualResetEventSlim _exitSignal = new(false);

        private volatile DebugExecutionState _state = DebugExecutionState.NotStarted;
        private volatile DebugPauseReason _pauseReason = DebugPauseReason.Entry;
        private volatile bool _stopRequested;
        private volatile bool _breakAtEntry;
        private volatile Exception? _pausedException;

        private StepMode _stepMode = StepMode.None;
        private int _stepStartDepth;
        private (string File, int Line)? _lastPause;

        private enum StepMode { None, Over, Into, Out }

        private readonly record struct BreakpointKey(string File, int Line);

        /// <summary>断点运行期状态：条件、命中条件、日志消息与累计命中次数。</summary>
        private sealed class BreakpointState
        {
            public string? Condition;
            public string? HitCondition;
            public BreakpointHitCondition? ParsedHitCondition;
            public bool HitConditionInvalid;
            public string? LogMessage;
            public int HitCount;
        }

        private DebuggerSession(BoundProgram program, string[]? args)
        {
            _evaluator = new Evaluator(program, new Dictionary<VariableSymbol, object>());
            _args = args;
            _evaluator.ExecutionHook = this;
        }

        /// <summary>用已绑定的编译创建调试会话（编译错误时抛出）。</summary>
        public static DebuggerSession Create(Compilation compilation, string[]? args = null)
        {
            var program = compilation.GetProgram();
            if (program.Diagnostics.HasErrors())
                throw new InvalidOperationException("编译存在错误，无法启动调试");
            return new DebuggerSession(program, args);
        }

        public DebugExecutionState State => _state;
        public DebugPauseReason PauseReason => _pauseReason;
        public object? ReturnValue { get; private set; }
        public Exception? UnhandledException { get; private set; }

        /// <summary>首次异常断点：异常抛出（即使随后被 catch）时是否在抛出点暂停（等价于异常设置中的“所有异常”）。</summary>
        public bool BreakOnFirstChanceExceptions
        {
            get => _exceptionSettings.BreakOnAllExceptions;
            set => _exceptionSettings.BreakOnAllExceptions = value;
        }

        /// <summary>R9.31：异常设置（全部异常或指定异常类型触发首次异常暂停）。</summary>
        public DebuggerExceptionSettings ExceptionSettings => _exceptionSettings;

        /// <summary>触发当前异常暂停的异常对象（非异常暂停为 null）。</summary>
        public Exception? PausedException => _pausedException;

        /// <summary>断点命中 / 单步完成 / 异常暂停时触发（求值线程）。</summary>
        public event Action<DebugPauseReason>? Paused;

        /// <summary>会话结束（完成/停止/异常）时触发。</summary>
        public event Action? Exited;

        /// <summary>R9.31：日志断点输出消息（求值线程）。</summary>
        public event Action<string>? LogMessage;

        /// <summary>R9.31：断点命中的计数回报（文件、行、累计命中次数；求值线程）。</summary>
        public event Action<string, int, int>? BreakpointHit;

        public void SetBreakpoint(string filePath, int line, string? condition = null,
            string? hitCondition = null, string? logMessage = null)
        {
            var state = new BreakpointState
            {
                Condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim(),
                HitCondition = string.IsNullOrWhiteSpace(hitCondition) ? null : hitCondition.Trim(),
                LogMessage = string.IsNullOrWhiteSpace(logMessage) ? null : logMessage,
            };
            if (state.HitCondition != null)
            {
                if (BreakpointHitCondition.TryParse(state.HitCondition, out var parsed, out _))
                    state.ParsedHitCondition = parsed;
                else
                    state.HitConditionInvalid = true;
            }

            lock (_breakpoints)
            {
                _breakpoints[new BreakpointKey(Normalize(filePath), line)] = state;
            }
        }

        public void RemoveBreakpoint(string filePath, int line)
        {
            lock (_breakpoints) _breakpoints.Remove(new BreakpointKey(Normalize(filePath), line));
        }

        public void ClearBreakpoints()
        {
            lock (_breakpoints) _breakpoints.Clear();
        }

        /// <summary>R9.31：重置全部断点的命中计数（下一次命中从 1 重新计数）。</summary>
        public void ResetHitCounts()
        {
            lock (_breakpoints)
            {
                foreach (var state in _breakpoints.Values)
                    state.HitCount = 0;
            }
        }

        /// <summary>R9.31：重置指定断点的命中计数。</summary>
        public void ResetHitCount(string filePath, int line)
        {
            lock (_breakpoints)
            {
                if (_breakpoints.TryGetValue(new BreakpointKey(Normalize(filePath), line), out var state))
                    state.HitCount = 0;
            }
        }

        /// <summary>R9.31：查询指定断点当前累计命中次数（未设置返回 0）。</summary>
        public int GetHitCount(string filePath, int line)
        {
            lock (_breakpoints)
            {
                return _breakpoints.TryGetValue(new BreakpointKey(Normalize(filePath), line), out var state)
                    ? state.HitCount
                    : 0;
            }
        }

        /// <summary>是否在首个语句处暂停（从起点开始单步时使用）。</summary>
        public bool BreakAtEntry { get; set; }

        /// <summary>在后台线程开始执行。</summary>
        public void Start()
        {
            if (_state is DebugExecutionState.Running or DebugExecutionState.Paused)
                throw new InvalidOperationException("调试会话已在运行");

            _state = DebugExecutionState.Running;
            _stopRequested = false;
            _breakAtEntry = BreakAtEntry;
            System.Threading.Tasks.Task.Run(RunEvaluator);
        }

        public void Continue()
        {
            _stepMode = StepMode.None;
            Resume();
        }

        public void StepOver()
        {
            _stepMode = StepMode.Over;
            _stepStartDepth = _evaluator.BuildSnapshot().FrameCount;
            Resume();
        }

        public void StepInto()
        {
            _stepMode = StepMode.Into;
            Resume();
        }

        public void StepOut()
        {
            _stepMode = StepMode.Out;
            _stepStartDepth = _evaluator.BuildSnapshot().FrameCount;
            Resume();
        }

        /// <summary>请求停止（退出求值）。</summary>
        public void Stop()
        {
            _stopRequested = true;
            _resume.Set();
        }

        /// <summary>当前调用栈（顶帧在前）。</summary>
        public IReadOnlyList<StackFrame> CallStack
        {
            get
            {
                var frames = _evaluator.BuildSnapshot().CallStack;
                var list = new List<StackFrame>(frames.Count);
                for (var i = 0; i < frames.Count; i++)
                {
                    var frame = frames[i];
                    if (i == 0 && _lastPause is { } last)
                    {
                        list.Add(new StackFrame(frame.Function, last.File, last.Line, frame.Locals));
                    }
                    else
                    {
                        list.Add(frame);
                    }
                }

                return list;
            }
        }

        /// <summary>当前（顶）帧的局部变量。</summary>
        public IReadOnlyList<LocalVariable>? CurrentLocals
        {
            get
            {
                var snapshot = _evaluator.BuildSnapshot();
                return snapshot.CallStack.Count > 0 ? snapshot.TopLocals : null;
            }
        }

        /// <summary>指定调用栈帧（0 = 顶帧）的局部变量快照；越界返回 null。</summary>
        public IReadOnlyList<LocalVariable>? GetFrameLocals(int frameIndex)
        {
            var snapshot = _evaluator.BuildSnapshot();
            if (frameIndex < 0 || frameIndex >= snapshot.CallStack.Count) return null;
            return snapshot.CallStack[frameIndex].Locals;
        }

        /// <summary>等待暂停（测试/宿主同步用）。</summary>
        public bool WaitForPause(TimeSpan timeout) => _pausedSignal.Wait(timeout);

        /// <summary>等待会话结束。</summary>
        public bool WaitForExit(TimeSpan timeout) => _exitSignal.Wait(timeout);

        private void Resume()
        {
            if (_state != DebugExecutionState.Paused) return;
            _pausedSignal.Reset();
            _resume.Set();
        }

        private void RunEvaluator()
        {
            try
            {
                ReturnValue = _args == null ? _evaluator.Evaluate(null) : _evaluator.Evaluate(_args);
            }
            catch (DebuggerStopException)
            {
                // 用户停止
            }
            catch (Exception ex)
            {
                UnhandledException = ex;
            }
            finally
            {
                _state = DebugExecutionState.Completed;
                _exitSignal.Set();
                Exited?.Invoke();
            }
        }

        /// <summary>IExecutionHook（3.5）：函数进入（当前实现无额外动作，供未来探查/采样）。</summary>
        public void OnFunctionEnter(FunctionSymbol function)
        {
        }

        /// <summary>IExecutionHook（3.5）：语句边界——断点/单步裁决。</summary>
        public void OnStatementBoundary(BoundStatement statement, TextLocation? location, bool isSequencePoint, int frameCount, Func<ExecutionSnapshot> snapshotFactory)
        {
            if (_stopRequested)
                throw new DebuggerStopException();

            // 仅在序列点（真实语句边界）处暂停，避免逐条合成 IR
            if (!isSequencePoint || location is not { Text: not null } loc) return;

            var file = loc.FileName;
            var line = loc.StartLine + 1;

            var shouldPause = false;
            var reason = DebugPauseReason.Paused;

            if (_breakAtEntry)
            {
                _breakAtEntry = false;
                shouldPause = true;
                reason = DebugPauseReason.Entry;
            }

            if (!shouldPause)
            {
                BreakpointState? state = null;
                lock (_breakpoints)
                {
                    _breakpoints.TryGetValue(new BreakpointKey(Normalize(file), line), out state);
                }

                if (state != null)
                {
                    // 无条件断点直接命中；条件断点用当前帧局部变量求值，仅当条件为 true 时命中。
                    // 条件表达式求值失败时保守视为命中，便于在 IDE 中查看断点错误。
                    var conditionTrue = true;
                    ExecutionSnapshot? snapshot = null;
                    if (!string.IsNullOrWhiteSpace(state.Condition))
                    {
                        snapshot = snapshotFactory();
                        if (DebugExpressionEvaluator.TryEvaluate(state.Condition, snapshot.TopLocals,
                                out var value, out _) && value is bool b)
                            conditionTrue = b;
                    }

                    if (conditionTrue)
                    {
                        int hitCount;
                        lock (_breakpoints)
                        {
                            state.HitCount++;
                            hitCount = state.HitCount;
                        }
                        BreakpointHit?.Invoke(file, line, hitCount);

                        // R9.31：命中条件过滤（无效条件保守放行，便于在断点窗口修正）。
                        var hitConditionMet = state.ParsedHitCondition is not { } hitCondition ||
                                              state.HitConditionInvalid ||
                                              hitCondition.ShouldBreak(hitCount);

                        if (!string.IsNullOrWhiteSpace(state.LogMessage))
                        {
                            // R9.31：日志断点（logpoint）：输出插值消息且不暂停。
                            if (hitConditionMet)
                            {
                                snapshot ??= snapshotFactory();
                                var text = DebugLogFormatter.Format(state.LogMessage, snapshot.TopLocals);
                                LogMessage?.Invoke(text);
                            }
                        }
                        else if (hitConditionMet)
                        {
                            shouldPause = true;
                            reason = DebugPauseReason.Breakpoint;
                        }
                    }
                }
            }

            if (!shouldPause)
            {
                var depth = frameCount;
                switch (_stepMode)
                {
                    case StepMode.Into when !IsSameAsLastPause(file, line):
                        shouldPause = true;
                        reason = DebugPauseReason.Step;
                        break;
                    case StepMode.Over when depth <= _stepStartDepth && !IsSameAsLastPause(file, line):
                        shouldPause = true;
                        reason = DebugPauseReason.Step;
                        break;
                    case StepMode.Out when depth < _stepStartDepth:
                        shouldPause = true;
                        reason = DebugPauseReason.Step;
                        break;
                }
            }

            if (!shouldPause) return;

            Pause(reason, file, line);
        }

        /// <summary>IExecutionHook（3.5）：函数退出（当前实现无额外动作）。</summary>
        public void OnFunctionExit(FunctionSymbol function)
        {
        }

        /// <summary>IExecutionHook（3.5）：首次异常断点——异常抛出且尚未展开调用栈时暂停（按异常设置过滤类型）。</summary>
        public void OnExceptionThrown(Exception exception, TextLocation? location, int frameCount, Func<ExecutionSnapshot> snapshotFactory)
        {
            if (!_exceptionSettings.ShouldBreak(exception)) return;
            if (_stopRequested) throw new DebuggerStopException();
            if (location is not { Text: not null } loc) return;

            var file = loc.FileName;
            var line = loc.StartLine + 1;
            Pause(DebugPauseReason.Exception, file, line, exception);
        }

        private void Pause(DebugPauseReason reason, string file, int line, Exception? exception = null)
        {
            _stepMode = StepMode.None;
            _pauseReason = reason;
            _pausedException = exception;
            _lastPause = (file, line);
            _state = DebugExecutionState.Paused;

            _resume.Reset();
            // 先通知暂停事件再放行 WaitForPause 等待者，避免调用方在事件回调完成前观察到半成品状态。
            Paused?.Invoke(reason);
            _pausedSignal.Set();

            _resume.Wait();

            if (_stopRequested)
                throw new DebuggerStopException();

            _state = DebugExecutionState.Running;
        }

        private bool IsSameAsLastPause(string file, int line)
            => _lastPause is { } last
               && last.Line == line
               && string.Equals(last.File, file, StringComparison.OrdinalIgnoreCase);

        private static string Normalize(string path) => path.Replace('\\', '/');

        private sealed class DebuggerStopException : Exception
        {
        }
    }
}