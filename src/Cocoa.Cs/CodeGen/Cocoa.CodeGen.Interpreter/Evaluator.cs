using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Binding = Cocoa.CodeAnalysis.Binder;
using Symbols = Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.Text;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;

namespace Cocoa.CodeGen.Interpreter
{
    // 注意：Evaluator 是活跃后端——REPL 求值、DebuggerSession、测试 Evaluate 均消费；仅当 REPL/调试迁向 IlEmitter 后再评估移除。
    /// <summary>
    /// 求值器
    /// </summary>
    internal sealed partial class Evaluator : IExecutionHost
    {
        private readonly BoundProgram _program;
        private readonly Dictionary<VariableSymbol, object> _globals;
        private readonly Dictionary<FunctionSymbol, BoundBlockStatement> _functions = new Dictionary<FunctionSymbol, BoundBlockStatement>();

        // 同一签名在不同 .coa 库加载代次下可能对应多个 FunctionSymbol 实例（重置/重载后符号表复制）。
        // 绑定树里的调用节点可能引用旧实例，而程序函数表按键的是新实例——求值前按签名归一到
        // 实际携带 body 的规范符号，避免 _functions 实例键查不到（KeyNotFoundException）。
        private readonly Dictionary<string, FunctionSymbol> _functionBySignature = new Dictionary<string, FunctionSymbol>();
        private readonly Stack<Dictionary<VariableSymbol, object>> _locals = new Stack<Dictionary<VariableSymbol, object>>();

        // 6e-M19 M3-c：OOP 运行时状态——实例字段布局缓存 / 静态字段槽 / .cctor 已初始化集 / this 接收者栈
        private readonly Dictionary<NamedTypeSymbol, ImmutableArray<FieldSymbol>> _instanceFields = new Dictionary<NamedTypeSymbol, ImmutableArray<FieldSymbol>>();
        private readonly Dictionary<FieldSymbol, object> _staticFields = new Dictionary<FieldSymbol, object>();
        private readonly HashSet<NamedTypeSymbol> _staticsInitialized = new HashSet<NamedTypeSymbol>();
        private readonly Stack<object> _thisStack = new Stack<object>();

        private object? _lastValue;
        private bool _returned;

        // 6e-M23 R5：byref 实参回写队列（LIFO——调用退出时回写到基线标记）
        private readonly List<Action> _byRefWriteBacks = new List<Action>();

        // 6e-M23 R5：当前调用实参物化的别名去重作用域（同一存储共享 Box，三后端别名语义一致）
        private Dictionary<object, ByRefBox> _byRefSlotScope = new Dictionary<object, ByRefBox>();

        // yield 迭代器收集器
        private List<object?>? _yieldedValues;

        // M7 调试器：调用帧栈（顶在最前）+ 执行钩子（调试会话注入；生产路径为 null）——3.5 解耦：经 IExecutionHook 接口注入
        internal readonly Stack<DebugFrame> _frames = new Stack<DebugFrame>();
        private IExecutionHook? _executionHook;

        /// <summary>IExecutionHost（3.5）：DebuggerSession 经接口注入钩子，不再直接赋值 internal Action。</summary>
        public IExecutionHook? ExecutionHook
        {
            get => _executionHook;
            set => _executionHook = value;
        }

        public ExecutionSnapshot BuildSnapshot()
        {
            var frames = _frames.ToArray();
            var callStack = new List<StackFrame>(frames.Length);
            for (var i = 0; i < frames.Length; i++)
            {
                var frame = frames[i];
                string? file = frame.Function.Declaration?.Location.FileName;
                var line = frame.Function.Declaration is { } d ? d.Location.StartLine + 1 : 0;
                // 全局变量在所有帧都可见，便于选中任意调用栈帧时监视/立即窗口求值一致。
                callStack.Add(new StackFrame(frame.Function.Name, file, line, SnapshotLocals(frame, includeGlobals: true)));
            }

            var topLocals = callStack.Count > 0 ? callStack[0].Locals : AnnotatedLocals(_globals);
            return new ExecutionSnapshot(callStack, topLocals);
        }

        /// <summary>帧局部快照：全局变量（可选）+ 帧局部（跳过编译器生成名 `&lt;...`）。</summary>
        private IReadOnlyList<LocalVariable> SnapshotLocals(DebugFrame frame, bool includeGlobals)
        {
            var list = new List<LocalVariable>();
            if (includeGlobals)
            {
                list.AddRange(AnnotatedLocals(_globals));
            }

            list.AddRange(AnnotatedLocals(frame.Locals));
            return list;
        }

        private static IReadOnlyList<LocalVariable> AnnotatedLocals(IReadOnlyDictionary<VariableSymbol, object> locals)
        {
            var list = new List<LocalVariable>(locals.Count);
            foreach (var kv in locals)
            {
                if (kv.Key.Name.StartsWith('<')) continue;
                list.Add(new LocalVariable(kv.Key.Name, kv.Value?.GetType().Name, kv.Value));
            }

            return list;
        }

        /// <summary>
        /// 进程级输出拦截器（CocoaEngine Output 事件底座，嵌入式引擎场景）：WriteLine/Write 先调用此委托
        /// （再落到 Console）。进程级静态状态是引擎文档记录的已知边界（docs/嵌入式引擎API.md §10）。
        /// </summary>
        internal static Action<string>? OutputInterceptor;

        /// <summary>封装 WriteLine/Write 输出：经进程级拦截器（若有），再落到 Console。</summary>
        internal static void EmitOutput(string text, bool newline)
        {
            if (OutputInterceptor != null)
            {
                OutputInterceptor(text + (newline ? Environment.NewLine : ""));
            }
            else
            {
                if (newline)
                {
                    Console.WriteLine(text);
                }
                else
                {
                    Console.Write(text);
                }
            }
        }

        public Evaluator(BoundProgram program, Dictionary<VariableSymbol, object> variables)
        {
            _program = program;

            _globals = variables;
            _locals.Push(new Dictionary<VariableSymbol, object>());

            var current = program;

            while (current != null)
            {
                foreach (var kv in current.Functions)
                {
                    var function = kv.Key;
                    var body = kv.Value;

                    // indexer overwrite instead of Add (1a/A5): same symbol reused across
                    // two levels of the submission chain takes the latest submission
                    _functions[function] = body;
                }

                current = current.Previous;
            }

            foreach (var function in _functions.Keys)
            {
                var key = SignatureKey(function);
                if (!_functionBySignature.ContainsKey(key))
                {
                    _functionBySignature[key] = function;
                }
            }
        }

        /// <summary>函数签名键（属主类全名 + 名 + 参数个数 + 参数类型名）：跨符号实例归一键。</summary>
        private static string SignatureKey(FunctionSymbol function)
        {
            var builder = new System.Text.StringBuilder();
            builder.Append(function.ContainingClass?.FullName ?? "");
            builder.Append('|').Append(function.Name).Append('|').Append(function.Parameters.Length.ToString());
            for (var i = 0; i < function.Parameters.Length; i++)
            {
                builder.Append('|').Append(function.Parameters[i].Type.ToString());
            }

            return builder.ToString();
        }

        /// <summary>
        /// 把调用节点上的函数符号归一到当前程序函数表中的规范符号（带 body）。
        /// 精确实例命中优先；未命中时按签名匹配。返回 null 表示程序中没有对应实现。
        /// </summary>
        private FunctionSymbol? CanonicalFunction(FunctionSymbol function)
        {
            if (_functions.ContainsKey(function))
            {
                return function;
            }

            if (_functionBySignature.TryGetValue(SignatureKey(function), out var canonical) &&
                _functions.ContainsKey(canonical))
            {
                return canonical;
            }

            return null;
        }

        public object? Evaluate()
        {
            return Evaluate(null);
        }

        /// <summary>最近一次已通知钩子的异常实例（同一异常逐层展开时不重复触发首次异常暂停）。</summary>
        private Exception? _notifiedException;

        private void NotifyExceptionThrown(Exception exception, TextLocation? location)
        {
            if (ReferenceEquals(_notifiedException, exception)) return;
            _notifiedException = exception;
            _executionHook?.OnExceptionThrown(exception, location, _frames.Count, BuildSnapshot);
        }

        internal static bool IsControlFlowException(Exception exception)
            => exception is YieldBreakException || exception.GetType().Name == "DebuggerStopException";

        public object? Evaluate(string[]? args)
        {
            _notifiedException = null;
            var function = _program.MainFunction ?? _program.ScriptFunction;

            if (function == null)
            {
                return null;
            }

            var canonicalEntry = CanonicalFunction(function);
            if (canonicalEntry != null)
            {
                function = canonicalEntry;
            }

            if (function.Parameters.Length > 0)
            {
                _locals.Peek()[function.Parameters[0]] = (args ?? Array.Empty<string>()).Cast<object>().ToArray();
            }

            // 6e-M22 C5：入口函数自身带捕获变量时（顶层 lambda 捕获入口局部——当前限定非顶层，占位防御）
            // 契约（3.1）：捕获集非空 → 需环境对象（ClosureContract.RequiresEnvironment）。
            var pushedEnvironment = false;
            if (Cocoa.CodeAnalysis.Contracts.ClosureContract.RequiresEnvironment(function))
            {
                _closureEnvironments.Push(CreateEnvironment(function, null));
                pushedEnvironment = true;
            }

            try
            {
                var body = _functions[function];
                _frames.Push(new DebugFrame(function, _locals.Peek()));
                _executionHook?.OnFunctionEnter(function);
                try
                {
                    return EvaluateStatement(body);
                }
                finally
                {
                    _executionHook?.OnFunctionExit(function);
                    _frames.Pop();
                }
            }
            finally
            {
                if (pushedEnvironment)
                {
                    _closureEnvironments.Pop();
                }
            }
        }

        /// <summary>
        /// 嵌入式引擎 Call/CallInstance 入口：按名求值指定函数（带实参与可选接收者）。复用 InvokeFunction 的
        /// 入 locals / 求值 / 出栈骨架；<paramref name="thisReceiver"/> 非 null 时绑定方法体 <c>this</c>
        /// （实例方法调用），顶层/静态为 null。
        /// </summary>
        public object? EvaluateFunction(FunctionSymbol function, object? thisReceiver, object?[] rawArgs)
        {
            _notifiedException = null;
            var canonicalFunction = CanonicalFunction(function);
            if (canonicalFunction != null)
            {
                function = canonicalFunction;
            }

            if (!_functions.TryGetValue(function, out var body))
            {
                throw new InvalidOperationException($"函数 '{function.Name}' 未在可调用集（submission 链）中");
            }

            // 实参数量校验 + 按签名映射（值编组：object?[] → 各参数类型）
            if (rawArgs.Length != function.Parameters.Length)
            {
                throw new ArgumentException($"函数 '{function.Name}' 需要 {function.Parameters.Length} 个实参，收到 {rawArgs.Length}");
            }

            var argumentValues = new object?[rawArgs.Length];
            for (var i = 0; i < rawArgs.Length; i++)
            {
                argumentValues[i] = CoerceArgument(rawArgs[i], function.Parameters[i].Type, function.Name, i);
            }

            var locals = new Dictionary<VariableSymbol, object>();
            for (var i = 0; i < function.Parameters.Length; i++)
            {
                locals[function.Parameters[i]] = argumentValues[i]!;
            }

            _locals.Push(locals);

            // 契约（3.1）：捕获集非空 → 需环境对象（ClosureContract.RequiresEnvironment）。
            var usesEnvironment = Cocoa.CodeAnalysis.Contracts.ClosureContract.RequiresEnvironment(function);
            if (usesEnvironment)
            {
                _closureEnvironments.Push(CreateEnvironment(function, argumentValues));
            }

            if (thisReceiver != null)
            {
                _thisStack.Push(thisReceiver);
            }

            try
            {
                _frames.Push(new DebugFrame(function, locals));
                _executionHook?.OnFunctionEnter(function);
                try
                {
                    return EvaluateStatement(body);
                }
                finally
                {
                    _executionHook?.OnFunctionExit(function);
                    _frames.Pop();
                }
            }
            finally
            {
                if (thisReceiver != null)
                {
                    _thisStack.Pop();
                }

                if (usesEnvironment)
                {
                    _closureEnvironments.Pop();
                }

                _locals.Pop();
            }
        }

        private static object? CoerceArgument(object? value, TypeSymbol targetType, string functionName, int index)
        {
            if (value == null)
            {
                return null;
            }

            var actual = value.GetType();
            switch (targetType.Name)
            {
                case "i32" when actual == typeof(int):
                case "f64" when actual == typeof(double):
                case "bool" when actual == typeof(bool):
                case "char" when actual == typeof(char):
                case "u8" when actual == typeof(byte):
                case "string" when actual == typeof(string):
                    return value;
                case "i32": return Convert.ToInt32(value);
                case "f64": return Convert.ToDouble(value);
                case "bool": return Convert.ToBoolean(value);
                case "char": return Convert.ToChar(value);
                case "u8": return Convert.ToByte(value);
                default:
                    throw new ArgumentException($"函数 '{functionName}' 实参 {index}：无法将 .NET 类型 '{actual}' 编组为 Cocoa 类型 '{targetType.Name}'");
            }
        }

    }

    internal sealed class YieldBreakException : Exception
    {
    }
}
