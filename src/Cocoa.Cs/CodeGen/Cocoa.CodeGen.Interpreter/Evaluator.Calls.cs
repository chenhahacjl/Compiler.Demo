using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Binding = Cocoa.CodeAnalysis.Binder;
using Symbols = Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Symbols;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Cocoa.CodeGen.Interpreter
{
    // 注意：Evaluator 是活跃后端——REPL 求值、DebuggerSession、测试 Evaluate 均消费；仅当 REPL/调试迁向 IlEmitter 后再评估移除。
    /// <summary>
    /// 求值器
    /// </summary>
    internal sealed partial class Evaluator
    {
        // File 句柄原语（Evaluator 腿）：i64 句柄 ↔ BCL FileStream
        private static readonly Dictionary<long, FileStream> _fileHandles = new Dictionary<long, FileStream>();
        private static long _fileHandleCounter;

        /// <summary>
        /// 嵌入式引擎回调表（M3，Co→C# 回调）：syscall 声明的函数名 → C# Delegate。
        /// 进程级静态（docs/嵌入式引擎API.md §10 已知边界）；经 <see cref="InterpreterBackend"/> 注册/移除。
        /// </summary>
        internal static readonly Dictionary<string, Delegate> _callbacks = new(StringComparer.Ordinal);

        /// <summary>引擎回调分派：按函数名查回调表，命中则反射调用 Delegate（含参数反射编组）。</summary>
        internal static bool TryInvokeCallback(string functionName, object?[] args, out object? result)
        {
            if (_callbacks.TryGetValue(functionName, out var handler))
            {
                result = handler.DynamicInvoke(args);
                return true;
            }

            result = null;
            return false;
        }

        private object? EvaluateCallExpression(BoundCallExpression node)
        {
            if (node.Function.BuiltinKind != null)
            {
                return EvaluateBuiltinCall(node.Function, node.Arguments);
            }

            var callee = CanonicalFunction(node.Function);
            if (callee == null)
            {
                throw new KeyNotFoundException("missing function: " + node.Function.Name);
            }

            var statement = _functions[callee];

            var locals = new Dictionary<VariableSymbol, object>();
            var argumentValues = new object?[node.Arguments.Length];

            // 6e-M23 R5：byref 实参 copy-in/out——标记本调用的回写基纀+ 别名去重作用域，退出时统一回写
            var byRefMarker = _byRefWriteBacks.Count;
            var savedSlots = _byRefSlotScope;
            _byRefSlotScope = new Dictionary<object, ByRefBox>();

            for (var i = 0; i < node.Arguments.Length; i++)
            {
                var parameter = callee.Parameters[i];
                if (node.Arguments[i] is BoundByRefArgument byRefArgument)
                {
                    var box = EvaluateByRefSlot(byRefArgument);
                    locals.Add(parameter, box);
                    argumentValues[i] = box;
                    continue;
                }

                var value = EvaluateExpression(node.Arguments[i]);

                // null 是合法的实参值（C# 语义）；原 Debug.Assert(value != null) 会在
                // bound 树工厂传 null 子节点时误触发（自举编译器编译 typed 树时常见）。
                // 不再断言，允许 null 实参流入函数体（函数体自身处理 null）。

                locals.Add(parameter, value!);
                argumentValues[i] = value;
            }

            // 嵌入式引擎回调（M3）：函数名在引擎回调表 → 调 C# Delegate（显式注册名优先于空 body 的 syscall 声明）。
            // 实参已在上面求值一次（argumentValues，byref 为包装盒），回调探测直接复用，避免带副作用实参
            // （函数调用 / 复合赋值）被重复求值两次。配合下方 RunByRefWriteBacks 治理 copy-out。
            var callbackArgumentValues = new object?[argumentValues.Length];
            for (var i = 0; i < argumentValues.Length; i++)
            {
                callbackArgumentValues[i] = argumentValues[i] is ByRefBox box ? box.Value : argumentValues[i];
            }

            if (TryInvokeCallback(callee.Name, callbackArgumentValues, out var callbackResult))
            {
                _byRefSlotScope = savedSlots;
                RunByRefWriteBacks(byRefMarker);
                return callbackResult;
            }

            // 类静态方法直呼（using static 等）：首次触碰触发 .cctor（M3-c）
            if (callee.ContainingClass != null && callee.IsStatic)
            {
                EnsureStaticInit(callee.ContainingClass);
            }

            _locals.Push(locals);
            _frames.Push(new DebugFrame(callee, locals));
            _executionHook?.OnFunctionEnter(callee);

            // 6e-M22 C5：宿主函数直呼路径同样需要环境对象。
            // 契约（3.1）：捕获集非空 → 需环境对象（ClosureContract.RequiresEnvironment）。
            ClosureEnvironment? pushedEnvironment = null;
            if (Cocoa.CodeAnalysis.Contracts.ClosureContract.RequiresEnvironment(callee))
            {
                pushedEnvironment = CreateEnvironment(callee, argumentValues);
                _closureEnvironments.Push(pushedEnvironment);
            }

            object? result;
            try
            {
                // Check if function contains yield statements
                if (ContainsYieldStatements(statement))
                {
                    var savedYieldedValues = _yieldedValues;
                    _yieldedValues = new List<object?>();
                    try
                    {
                        EvaluateStatement(statement);
                        result = _yieldedValues.ToArray();
                    }
                    catch (YieldBreakException)
                    {
                        result = _yieldedValues.ToArray();
                    }
                    finally
                    {
                        _yieldedValues = savedYieldedValues;
                    }
                }
                else
                {
                    var savedReturned = _returned;
                    result = EvaluateStatement(statement);
                    _returned = savedReturned;
                }
            }
            finally
            {
                // byref 写回须在弹出被调者帧之后执行，否则 Assign 落进将丢弃的帧（6e-M23 R5 隐性缺陷修复）
                _locals.Pop();
                _executionHook?.OnFunctionExit(callee);
                _frames.Pop();

                if (pushedEnvironment != null)
                {
                    _closureEnvironments.Pop();
                }

                _byRefSlotScope = savedSlots;
                RunByRefWriteBacks(byRefMarker);
            }

            return result;
        }

        private bool ContainsYieldStatements(BoundBlockStatement body)
        {
            foreach (var statement in body.Statements)
            {
                if (statement.Kind == BoundNodeKind.YieldReturnStatement ||
                    statement.Kind == BoundNodeKind.YieldBreakStatement)
                    return true;

                if (statement is BoundBlockStatement block && ContainsYieldStatements(block))
                    return true;

                if (statement is BoundTryStatement tryStatement)
                {
                    if (ContainsYieldStatements((BoundBlockStatement)tryStatement.TryBlock))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// byref 实参槽求值（6e-M23 R5）：copy-in 当前值入 Box，登记回写动作；
        /// 同一次调用的相同存储（别名去重键）共享同一 Box，保证三后端别名语义一致。
        /// </summary>
        private ByRefBox EvaluateByRefSlot(BoundByRefArgument node)
        {
            var dedupe = _byRefSlotScope;

            switch (node.Expression)
            {
                case BoundVariableExpression variable:
                {
                    if (dedupe.TryGetValue(variable.Variable, out var sharedVariableBox))
                    {
                        return sharedVariableBox;
                    }

                    // out var 内联声明变量无显式声明语句：copy-in 按默认值初始化（copy-out 由回写动作写入）
                    var locals = _locals.Peek();
                    if (!locals.TryGetValue(variable.Variable, out var current))
                    {
                        current = Cocoa.CodeAnalysis.Contracts.ByRefContract.CopyInDefaultValue(variable.Variable.Type);
                        locals[variable.Variable] = current!;
                    }

                    var box = new ByRefBox(current);
                    dedupe[variable.Variable] = box;
                    _byRefWriteBacks.Add(() => Assign(variable.Variable, box.Value));
                    return box;
                }

                case BoundMemberAccessExpression member when member.Field is { IsStatic: true } staticField:
                {
                    if (dedupe.TryGetValue(staticField, out var sharedStaticBox))
                    {
                        return sharedStaticBox;
                    }

                    EnsureStaticInit(staticField.ContainingClass);
                    var current = _staticFields.TryGetValue(staticField, out var staticValue)
                        ? staticValue
                        : DefaultValueOf(staticField.Type);
                    var staticSlotBox = new ByRefBox(current);
                    dedupe[staticField] = staticSlotBox;
                    _byRefWriteBacks.Add(() =>
                    {
                        EnsureStaticInit(staticField.ContainingClass);
                        _staticFields[staticField] = staticSlotBox.Value!;
                    });
                    return staticSlotBox;
                }

                case BoundMemberAccessExpression member when member.Field != null:
                {
                    var field = member.Field;
                    var target = (EvaluatorObject)EvaluateExpression(member.Target)!;
                    var ordinal = FieldOrdinal(field, target.Class);

                    var slotKey = (target, ordinal);
                    if (dedupe.TryGetValue(slotKey, out var sharedFieldBox))
                    {
                        return sharedFieldBox;
                    }

                    var current = target.Fields[ordinal] ?? DefaultValueOf(field.Type);
                    var fieldBox = new ByRefBox(current);
                    dedupe[slotKey] = fieldBox;
                    _byRefWriteBacks.Add(() => target.Fields[ordinal] = fieldBox.Value);
                    return fieldBox;
                }

                case BoundElementAccessExpression element:
                {
                    var array = (object[])EvaluateExpression(element.Target)!;
                    var index = Convert.ToInt32(EvaluateExpression(element.Index));

                    var slotKey = (array, index);
                    if (dedupe.TryGetValue(slotKey, out var sharedElementBox))
                    {
                        return sharedElementBox;
                    }

                    var current = array[index];
                    var elementBox = new ByRefBox(current);
                    dedupe[slotKey] = elementBox;
                    _byRefWriteBacks.Add(() => array[index] = elementBox.Value!);
                    return elementBox;
                }

                default:
                    // 契约（3.1）：目标分类（ByRefContract.ClassifyTarget）不在合法 lvalue 内 → 后端拒绝
                    throw new Exception(
                        $"Unexpected by-ref argument target {node.Expression.Kind} " +
                        $"[contract={Cocoa.CodeAnalysis.Contracts.ByRefContract.ClassifyTarget(node.Expression)}]");
            }
        }

        /// <summary>回写本调用登记的 byref 实参（LIFO 基线之上），异常路径同样执行。</summary>
        private void RunByRefWriteBacks(int marker)
        {
            for (var i = _byRefWriteBacks.Count - 1; i >= marker; i--)
            {
                _byRefWriteBacks[i]();
            }

            if (_byRefWriteBacks.Count > marker)
            {
                _byRefWriteBacks.RemoveRange(marker, _byRefWriteBacks.Count - marker);
            }
        }

        /// <summary>求值器显示形态：用户类实例 → 类名（对齐 IL 默认 ToString）；类型值 → 全名。</summary>
        private static string DisplayValue(object? value) => value switch
        {
            EvaluatorObject o => o.Class.Name,
            EvaluatorTypeInfo t => t.FullName,
            _ => value?.ToString() ?? "",
        };

        private object? EvaluateBuiltinCall(FunctionSymbol function, ImmutableArray<BoundExpression> arguments)
        {
            switch (function.BuiltinKind)
            {
                case BuiltinKind.ReadLine:
                    return Console.ReadLine();
                case BuiltinKind.WriteLine:
                    var writeLineValue = EvaluateExpression(arguments[0]);
                    EmitOutput(DisplayValue(writeLineValue), newline: true);
                    return null;
                case BuiltinKind.Write:
                    var writeValue = EvaluateExpression(arguments[0]);
                    EmitOutput(DisplayValue(writeValue), newline: false);
                    return null;
                case BuiltinKind.ReadKey:
                    var intercept = (bool)EvaluateExpression(arguments[0])!;
                    return Console.ReadKey(intercept).KeyChar;
                case BuiltinKind.Random:
                    var max = (int)EvaluateExpression(arguments[0])!;
                    return Random.Shared.Next(max);
                case BuiltinKind.Sleep:
                    var ms = (int)EvaluateExpression(arguments[0])!;
                    System.Threading.Thread.Sleep(ms);
                    return null;
                case BuiltinKind.TickCount:
                    return Environment.TickCount;
                case BuiltinKind.UtcNowTicks:
                    return System.DateTime.UtcNow.Ticks;
                case BuiltinKind.LocalNowTicks:
                    return System.DateTime.Now.Ticks;
                case BuiltinKind.Exit:
                    var code = (int)EvaluateExpression(arguments[0])!;
                    Environment.Exit(code);
                    return null;
                case BuiltinKind.Sqrt:
                    return System.Math.Sqrt((double)EvaluateExpression(arguments[0])!);
                case BuiltinKind.Beep:
                    var frequency = (int)EvaluateExpression(arguments[0])!;
                    var duration = (int)EvaluateExpression(arguments[1])!;
                    Console.Beep(frequency, duration);
                    return null;
                case BuiltinKind.DoubleToString:
                    return Convert.ToString((double)EvaluateExpression(arguments[0])!);
                case BuiltinKind.StringFromChars:
                {
                    // 6e-G7 ③a：char[] 在 Evaluator 中为 .NET char[] 或 object[]（装箱元素）
                    var arr = EvaluateExpression(arguments[0]);
                    if (arr is char[] typedChars)
                    {
                        return new string(typedChars);
                    }

                    if (arr is object[] boxedChars)
                    {
                        var chars = new char[boxedChars.Length];
                        for (var ci = 0; ci < boxedChars.Length; ci++)
                        {
                            chars[ci] = (char)boxedChars[ci]!;
                        }

                        return new string(chars);
                    }

                    throw new InvalidOperationException($"StringFromChars: unexpected array type {arr?.GetType().Name}");
                }

                // ---- 文件 IO / 环境（6e-G7 ④）----
                case BuiltinKind.FileReadAllText:
                    return System.IO.File.ReadAllText((string)EvaluateExpression(arguments[0])!);
                case BuiltinKind.FileWriteAllText:
                    System.IO.File.WriteAllText((string)EvaluateExpression(arguments[0])!, (string)EvaluateExpression(arguments[1])!);
                    return null;
                case BuiltinKind.StringFromBytes:
                    return System.Text.Encoding.UTF8.GetString(ToByteArray(EvaluateExpression(arguments[0])));
                case BuiltinKind.StringToBytes:
                {
                    var encoded = System.Text.Encoding.UTF8.GetBytes((string)EvaluateExpression(arguments[0])!);
                    var boxedEncoded = new object[encoded.Length];
                    for (var ei = 0; ei < encoded.Length; ei++)
                    {
                        boxedEncoded[ei] = encoded[ei];
                    }

                    return boxedEncoded;
                }
                case BuiltinKind.FileReadAllBytes:
                {
                    var blob = System.IO.File.ReadAllBytes((string)EvaluateExpression(arguments[0])!);
                    var boxedBlob = new object[blob.Length];
                    for (var bi = 0; bi < blob.Length; bi++)
                    {
                        boxedBlob[bi] = blob[bi];
                    }

                    return boxedBlob;
                }
                case BuiltinKind.FileWriteAllBytes:
                {
                    var data = EvaluateExpression(arguments[1]);
                    var bytes = ToByteArray(data);
                    System.IO.File.WriteAllBytes((string)EvaluateExpression(arguments[0])!, bytes);
                    return null;
                }
                case BuiltinKind.FileOpen:
                {
                    var path = (string)EvaluateExpression(arguments[0])!;
                    var mode = (int)EvaluateExpression(arguments[1])!;
                    var access = (int)EvaluateExpression(arguments[2])!;
                    var share = (int)EvaluateExpression(arguments[3])!;
                    var fs = new FileStream(path, mode switch
                    {
                        1 => FileMode.CreateNew,
                        2 => FileMode.Create,
                        4 => FileMode.OpenOrCreate,
                        5 => FileMode.Truncate,
                        6 => FileMode.Append,
                        _ => FileMode.Open,
                    }, (FileAccess)access, (FileShare)share);
                    var handle = ++_fileHandleCounter;
                    _fileHandles[handle] = fs;
                    return (long)handle;
                }
                case BuiltinKind.FileSize:
                {
                    var fs = _fileHandles[(long)EvaluateExpression(arguments[0])!];
                    return fs.Length;
                }
                case BuiltinKind.FileSeek:
                {
                    var fs = _fileHandles[(long)EvaluateExpression(arguments[0])!];
                    var off = (long)EvaluateExpression(arguments[1])!;
                    var origin = (int)EvaluateExpression(arguments[2])!;
                    fs.Seek(off, origin == 1 ? SeekOrigin.Current : origin == 2 ? SeekOrigin.End : SeekOrigin.Begin);
                    return null;
                }
                case BuiltinKind.FileTell:
                {
                    var fs = _fileHandles[(long)EvaluateExpression(arguments[0])!];
                    return fs.Position;
                }
                case BuiltinKind.FileRead:
                {
                    var fs = _fileHandles[(long)EvaluateExpression(arguments[0])!];
                    var dataArr = (object[])EvaluateExpression(arguments[1])!;
                    var start = (int)EvaluateExpression(arguments[2])!;
                    var total = (int)EvaluateExpression(arguments[3])!;
                    var tmp = new byte[total];
                    var read = fs.Read(tmp, 0, total);
                    for (var bi = 0; bi < read; bi++)
                    {
                        dataArr[start + bi] = tmp[bi];
                    }

                    return read;
                }
                case BuiltinKind.FileWrite:
                {
                    var fs = _fileHandles[(long)EvaluateExpression(arguments[0])!];
                    var bytes = ToByteArray(EvaluateExpression(arguments[1]));
                    var start = (int)EvaluateExpression(arguments[2])!;
                    var total = (int)EvaluateExpression(arguments[3])!;
                    fs.Write(bytes, start, total);
                    return null;
                }
                case BuiltinKind.FileClose:
                {
                    var key = (long)EvaluateExpression(arguments[0])!;
                    if (_fileHandles.TryGetValue(key, out var fs))
                    {
                        fs.Dispose();
                        _fileHandles.Remove(key);
                    }

                    return null;
                }
                case BuiltinKind.FileExists:
                    return System.IO.File.Exists((string)EvaluateExpression(arguments[0])!);
                case BuiltinKind.GetEnvironmentVariable:
                    return Environment.GetEnvironmentVariable((string)EvaluateExpression(arguments[0])!) ?? "";
                case BuiltinKind.GetCurrentDirectory:
                    return Directory.GetCurrentDirectory();
                case BuiltinKind.GetExecutablePath:
                    return AppContext.BaseDirectory;
                case BuiltinKind.FileDelete:
                    System.IO.File.Delete((string)EvaluateExpression(arguments[0])!);
                    return null;
                case BuiltinKind.FileCopy:
                    System.IO.File.Copy(
                        (string)EvaluateExpression(arguments[0])!,
                        (string)EvaluateExpression(arguments[1])!, true);
                    return null;
                case BuiltinKind.DirectoryExists:
                    return Directory.Exists((string)EvaluateExpression(arguments[0])!);
                case BuiltinKind.DeleteDirectory:
                    Directory.Delete((string)EvaluateExpression(arguments[0])!);
                    return null;
                case BuiltinKind.CreateDirectory:
                    Directory.CreateDirectory((string)EvaluateExpression(arguments[0])!);
                    return null;
                case BuiltinKind.SetCurrentDirectory:
                    Directory.SetCurrentDirectory((string)EvaluateExpression(arguments[0])!);
                    return null;
                case BuiltinKind.Sha256Hash:
                {
                    var data = EvaluateExpression(arguments[0]);
                    byte[] raw;
                    if (data is byte[] bytes)
                    {
                        raw = bytes;
                    }
                    else if (data is object[] boxed)
                    {
                        raw = new byte[boxed.Length];
                        for (var bi = 0; bi < boxed.Length; bi++)
                        {
                            raw[bi] = (byte)boxed[bi]!;
                        }
                    }
                    else
                    {
                        throw new InvalidOperationException($"Sha256Hash: unexpected input type {data?.GetType().Name}");
                    }

                    var result = System.Security.Cryptography.SHA256.HashData(raw);
                    var boxedResult = new object[result.Length];
                    for (var ri = 0; ri < result.Length; ri++)
                    {
                        boxedResult[ri] = result[ri];
                    }

                    return boxedResult;
                }
                case BuiltinKind.LaunchProcess:
                {
                    var path = (string)EvaluateExpression(arguments[0])!;
                    var args = (string)EvaluateExpression(arguments[1])!;
                    var workdir = (string)EvaluateExpression(arguments[2])!;
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = path,
                        Arguments = args,
                        UseShellExecute = false,
                        WorkingDirectory = workdir.Length == 0 ? null : workdir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    using var proc = System.Diagnostics.Process.Start(psi);
                    if (proc == null)
                    {
                        throw new InvalidOperationException($"LaunchProcess: failed to start '{path}'");
                    }

                    // drain both pipes (1a/A4): unread redirected output fills the 4KB pipe
                    // buffer and deadlocks parent/child forever
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    proc.WaitForExit();
                    _ = stdoutTask.Result;
                    _ = stderrTask.Result;
                    return proc.ExitCode;
                }

                // 6e-M19 M2-c：System.Object 。静态方法（CLR 直通）
                case BuiltinKind.ObjectStaticEquals:
                    var equalsLeft = EvaluateExpression(arguments[0]);
                    var equalsRight = EvaluateExpression(arguments[1]);
                    return object.Equals(equalsLeft, equalsRight);
                case BuiltinKind.ObjectReferenceEquals:
                    var refLeft = EvaluateExpression(arguments[0]);
                    var refRight = EvaluateExpression(arguments[1]);
                    return object.ReferenceEquals(refLeft, refRight);
                case BuiltinKind.CopyRange:
                {
                    var source = (object[])EvaluateExpression(arguments[0])!;
                    var start = (int)EvaluateExpression(arguments[1])!;
                    var count = (int)EvaluateExpression(arguments[2])!;
                    var result = new object[count];
                    Array.Copy(source, start, result, 0, count);
                    return result;
                }
                case BuiltinKind.SelfIntrospect:
                    // 解释器产物无 .cocoa 载体（仅 native 内嵌）——恒 false
                    return false;
                default:
                    throw new InvalidOperationException($"Evaluator 后端未实现内建原语 {function.BuiltinKind}；覆盖登记见 BuiltinCoverage");
            }
        }

        /// <summary>6e-M19 M5-b：is 运行时判定——用户类沿 Class 继承链，string/CLR 对象走宿主类型。</summary>
        private object EvaluateIsExpression(BoundIsExpression node)
        {
            var value = EvaluateExpression(node.Expression);

            if (value == null)
            {
                return false;
            }

            if (value is EvaluatorObject evalObject)
            {
                var targetClass = (Symbols.NamedTypeSymbol)node.TargetType;
                for (var current = evalObject.Class; current != null; current = current.BaseType)
                {
                    if (current == targetClass)
                    {
                        return true;
                    }
                }

                return false;
            }

            // string / CLR 对象（外部互操作值）：目标 string → 宿主类型判定；类目标对非 Evaluator 对象不可能。
            if (node.TargetType == TypeSymbol.String)
            {
                return value is string;
            }

            // object 多态：值类型目标（obj is int / is double / is bool / is char…）→ 装箱值类型判定。
            if (node.TargetType.IsPrimitiveValueType)
            {
                return MatchesValueType(value, node.TargetType);
            }

            return false;
        }

        private static bool MatchesValueType(object value, TypeSymbol t)
        {
            return t == TypeSymbol.Int32 ? value is int :
                t == TypeSymbol.Int64 ? value is long :
                t == TypeSymbol.Boolean ? value is bool :
                t == TypeSymbol.Double ? value is double :
                t == TypeSymbol.Char ? value is char :
                t == TypeSymbol.UInt8 ? value is byte :
                t == TypeSymbol.Int8 ? value is sbyte :
                t == TypeSymbol.Int16 ? value is short :
                t == TypeSymbol.UInt16 ? value is ushort :
                t == TypeSymbol.UInt32 ? value is uint :
                t == TypeSymbol.UInt64 ? value is ulong :
                t == TypeSymbol.Float ? value is float :
                false;
        }

        /// <summary>
        /// 声明模式：expr is int n → 检查类型并绑定变量
        /// </summary>
        private object EvaluateDeclarationPattern(BoundDeclarationPattern node)
        {
            var value = EvaluateExpression(node.Expression);

            if (value == null)
            {
                // null 不匹配值类型
                if (node.TargetType.IsPrimitiveValueType)
                    return false;
                // null 匹配引用类型
                _locals.Peek()[node.Variable] = null!;
                return true;
            }

            // 类型检查
            var matches = CheckTypeMatch(value, node.TargetType);
            if (matches)
            {
                _locals.Peek()[node.Variable] = value;
            }

            return matches;
        }

        /// <summary>
        /// 关系模式：expr is > 0 / expr is <= 10
        /// </summary>
        private object EvaluateRelationalPattern(BoundRelationalPattern node)
        {
            var value = EvaluateExpression(node.Expression);
            var patternValue = EvaluateExpression(node.Value);

            if (value == null || patternValue == null)
                return false;

            var comparison = CompareValues(value, patternValue);
            return node.OperatorKind switch
            {
                BoundBinaryOperatorKind.Greater => comparison > 0,
                BoundBinaryOperatorKind.GreaterOrEquals => comparison >= 0,
                BoundBinaryOperatorKind.Less => comparison < 0,
                BoundBinaryOperatorKind.LessOrEquals => comparison <= 0,
                _ => false
            };
        }

        /// <summary>
        /// 逻辑模式：and/or/not 组合
        /// </summary>
        private object EvaluateLogicalPattern(BoundLogicalPattern node)
        {
            if (node.IsUnary)
            {
                // not 模式：取反
                var result = EvaluateExpression(node.Operand!);
                return !(result is bool b && b);
            }
            else
            {
                var left = EvaluateExpression(node.Left!);
                var right = EvaluateExpression(node.Right!);

                var leftResult = left is bool lb && lb;
                var rightResult = right is bool rb && rb;

                return node.OperatorKind switch
                {
                    BoundLogicalPatternKind.And => leftResult && rightResult,
                    BoundLogicalPatternKind.Or => leftResult || rightResult,
                    _ => false
                };
            }
        }

        /// <summary>
        /// 属性模式：expr is { Length: > 0 }
        /// 检查对象属性是否匹配指定的子模式
        /// </summary>
        private object EvaluatePropertyPattern(BoundPropertyPattern node)
        {
            var value = EvaluateExpression(node.Expression);
            if (value == null)
                return false;

            var type = value.GetType();
            foreach (var sub in node.Subpatterns)
            {
                var prop = type.GetProperty(sub.PropertyName);
                if (prop == null)
                    return false;

                var propValue = prop.GetValue(value);

                // 子模式可能是关系模式、常量模式等
                // 我们需要将属性值与子模式进行匹配
                if (!MatchSubPattern(propValue, sub.Pattern))
                    return false;
            }

            return true;
        }

        private bool MatchSubPattern(object? propValue, BoundExpression pattern)
        {
            if (pattern is BoundRelationalPattern relational)
            {
                var patternValue = EvaluateExpression(relational.Value);
                if (propValue == null || patternValue == null)
                    return false;

                var comparison = CompareValues(propValue, patternValue);
                return relational.OperatorKind switch
                {
                    BoundBinaryOperatorKind.Greater => comparison > 0,
                    BoundBinaryOperatorKind.GreaterOrEquals => comparison >= 0,
                    BoundBinaryOperatorKind.Less => comparison < 0,
                    BoundBinaryOperatorKind.LessOrEquals => comparison <= 0,
                    _ => false
                };
            }

            if (pattern is BoundBinaryExpression binary && binary.Op.Kind == BoundBinaryOperatorKind.Equals)
            {
                var patternValue = EvaluateExpression(binary.Right);
                return Equals(propValue, patternValue);
            }

            // 直接常量值（属性模式中的常量子模式）
            if (pattern is BoundLiteralExpression literal)
            {
                var patternValue = literal.ConstantValue!.Value;
                return Equals(propValue, patternValue);
            }

            if (pattern is BoundDeclarationPattern declaration)
            {
                if (propValue == null)
                    return !declaration.TargetType.IsPrimitiveValueType;
                if (CheckTypeMatch(propValue, declaration.TargetType))
                {
                    _locals.Peek()[declaration.Variable] = propValue;
                    return true;
                }
                return false;
            }

            if (pattern is BoundLogicalPattern logical)
            {
                if (logical.IsUnary)
                {
                    return !MatchSubPattern(propValue, logical.Operand!);
                }
                else
                {
                    var left = MatchSubPattern(propValue, logical.Left!);
                    var right = MatchSubPattern(propValue, logical.Right!);
                    return logical.OperatorKind switch
                    {
                        BoundLogicalPatternKind.And => left && right,
                        BoundLogicalPatternKind.Or => left || right,
                        _ => false
                    };
                }
            }

            // 常量模式（降级为二元比较）
            if (pattern is BoundBinaryExpression eq && eq.Op.Kind == BoundBinaryOperatorKind.Equals)
            {
                var patternValue = EvaluateExpression(eq.Right);
                return Equals(propValue, patternValue);
            }

            return false;
        }

        /// <summary>
        /// ?. 空条件成员访问
        /// </summary>
        private object? EvaluateConditionalAccessExpression(BoundConditionalAccessExpression node)
        {
            var value = EvaluateExpression(node.Expression);
            if (value == null)
                return null;
            return EvaluateExpression(node.WhenNotNull);
        }

        private bool CheckTypeMatch(object value, TypeSymbol targetType)
        {
            if (targetType == TypeSymbol.String)
                return value is string;
            if (targetType == TypeSymbol.Boolean)
                return value is bool;
            if (targetType == TypeSymbol.Int32)
                return value is int or long or short or byte;
            if (targetType == TypeSymbol.Int64)
                return value is long or int;
            if (targetType == TypeSymbol.Float || targetType == TypeSymbol.Double)
                return value is double or float;
            return false;
        }

        private static int CompareValues(object left, object right)
        {
            if (left is int lInt && right is int rInt)
                return lInt.CompareTo(rInt);
            if (left is long lLong && right is long rLong)
                return lLong.CompareTo(rLong);
            if (left is double lDbl && right is double rDbl)
                return lDbl.CompareTo(rDbl);
            if (left is string lStr && right is string rStr)
                return string.Compare(lStr, rStr, StringComparison.Ordinal);
            return 0;
        }

        /// <summary>6e-M19 M5-b：as 运行时转换——命中返回原引用，失败得 null。</summary>
        /// <summary>
        /// <c>typeof(T)</c>：返回宿主真实 <see cref="System.Type"/>（解释器跑在 CLR 上，可直接取）。
        /// <c>sizeof(T)</c>：基元/枚举已在绑定期折叠为常量，走到这里说明是用户值类型——
        /// 解释器无托管布局信息，明确报不支持而非猜一个尺寸。
        /// </summary>
        private object? EvaluateTypeOperatorExpression(BoundTypeOperatorExpression node)
        {
            if (node.IsTypeOf)
            {
                return ResolveTypeOf(node.TypeArgument);
            }

            throw new Exception(
                $"sizeof({node.TypeArgument.Name})：解释器不支持用户值类型的大小查询（需托管布局信息）。");
        }

        /// <summary>
        /// <c>typeof(T)</c> 的求值器语义（C# 对齐）：宿主可解析（基元 / BCL / SDK facade）→ 真实 <see cref="System.Type"/>；
        /// 用户定义类（无 CLR 宿主类型）→ interned <see cref="EvaluatorTypeInfo"/>，保证
        /// <c>typeof(A) == typeof(B)</c> 与 <c>x.GetType() == typeof(C)</c> 的引用相等成立
        /// （C#：同一类型恒为同一 Type 实例）。
        /// </summary>
        private static object ResolveTypeOf(Symbols.TypeSymbol type)
        {
            if (TryResolveHostType(type) is { } host)
            {
                return host;
            }

            var fullName = type is Symbols.NamedTypeSymbol named ? named.FullName : type.Name;
            return EvaluatorTypeInfo.Get(fullName);
        }

        /// <summary>类型符号 → 宿主 <see cref="System.Type"/>；解析不到返回 null（用户定义类由 ResolveTypeOf 走 EvaluatorTypeInfo）。</summary>
        private static System.Type? TryResolveHostType(Symbols.TypeSymbol type)
        {
            // 基元：Cocoa 用物理名简写（i32/i64/f64...），非 CLR 类型名，按 SpecialType 映射对齐 IL 后端
            // （IL 的 typeof(i32) → System.Int32 via IsInstTypeToken；此处须同一宿主类型）。
            switch (type.SpecialType)
            {
                case Symbols.SpecialType.System_Object: return typeof(object);
                case Symbols.SpecialType.System_String: return typeof(string);
                case Symbols.SpecialType.System_Char: return typeof(char);
                case Symbols.SpecialType.System_Boolean: return typeof(bool);
                case Symbols.SpecialType.System_Int8: return typeof(sbyte);
                case Symbols.SpecialType.System_UInt8: return typeof(byte);
                case Symbols.SpecialType.System_Int16: return typeof(short);
                case Symbols.SpecialType.System_UInt16: return typeof(ushort);
                case Symbols.SpecialType.System_Int32: return typeof(int);
                case Symbols.SpecialType.System_UInt32: return typeof(uint);
                case Symbols.SpecialType.System_Int64: return typeof(long);
                case Symbols.SpecialType.System_UInt64: return typeof(ulong);
                case Symbols.SpecialType.System_Single: return typeof(float);
                case Symbols.SpecialType.System_Double: return typeof(double);
                case Symbols.SpecialType.System_Int128: return typeof(Int128);
                case Symbols.SpecialType.System_UInt128: return typeof(UInt128);
                case Symbols.SpecialType.System_IntPtr: return typeof(IntPtr);
                case Symbols.SpecialType.System_UIntPtr: return typeof(UIntPtr);
                case Symbols.SpecialType.System_Decimal: return typeof(decimal);
                case Symbols.SpecialType.System_Half: return typeof(System.Half);
            }

            if (type is Symbols.NamedTypeSymbol named && named.Namespace.Length > 0)
            {
                var resolved = System.Type.GetType(named.FullName + ", System.Private.CoreLib")
                               ?? System.Type.GetType(named.FullName);
                if (resolved != null)
                {
                    return resolved;
                }
            }

            return System.Type.GetType("System." + type.Name, throwOnError: false);
        }

        private object? EvaluateAsExpression(BoundAsExpression node)        {
            var value = EvaluateExpression(node.Expression);

            if (value == null)
            {
                return null;
            }

            if (value is EvaluatorObject evalObject)
            {
                var targetClass = (Symbols.NamedTypeSymbol)node.TargetType;
                for (var current = evalObject.Class; current != null; current = current.BaseType)
                {
                    if (current == targetClass)
                    {
                        return value;
                    }
                }

                return null;
            }

            if (node.TargetType == TypeSymbol.String)
            {
                return value is string ? value : null;
            }

            // object 多态：值类型目标（obj as int / as double…）→ 命中返回原装箱值，否则 null。
            if (node.TargetType.IsPrimitiveValueType)
            {
                return MatchesValueType(value, node.TargetType) ? value : null;
            }

            return null;
        }

        private object? EvaluateConversionExpression(BoundConversionExpression node)
        {
            var value = EvaluateExpression(node.Expression);

            // 6e-M19 M5-a：null ↀ引用型直通（必须先于 String 分支——Convert.ToString(null) 会折叠成 ""＀
            if (node.Expression.Type == TypeSymbol.Null)
            {
                return value;
            }

            if (node.Type == TypeSymbol.Object)
            {
                return value;
            }

            // object 多态：装箱（值类型/引用 → System.Object）——值在 CLR 中已装箱，直通。
            if (node.Type == Symbols.NamedTypeSymbol.SystemObject)
            {
                return value;
            }
            // decimal 显式转换（C# 语义：截断取整；浮点目标保精度）——须置于数值分支之前
            else if (value is decimal decimalSource && node.Type != TypeSymbol.Decimal)
            {
                if (node.Type == TypeSymbol.Int32) return unchecked((int)decimalSource);
                if (node.Type == TypeSymbol.Int64) return unchecked((long)decimalSource);
                if (node.Type == TypeSymbol.UInt8) return unchecked((byte)(int)decimalSource);
                if (node.Type == TypeSymbol.Int8) return unchecked((sbyte)(int)decimalSource);
                if (node.Type == TypeSymbol.Int16) return unchecked((short)(int)decimalSource);
                if (node.Type == TypeSymbol.UInt16) return unchecked((ushort)(int)decimalSource);
                if (node.Type == TypeSymbol.UInt32) return unchecked((uint)decimalSource);
                if (node.Type == TypeSymbol.UInt64) return unchecked((ulong)decimalSource);
                if (node.Type == TypeSymbol.Char) return (char)(int)decimalSource;
                if (node.Type == TypeSymbol.Float) return (float)decimalSource;
                if (node.Type == TypeSymbol.Double) return (double)decimalSource;
                if (node.Type == TypeSymbol.String) return decimalSource.ToString();
                throw new System.Exception($"Unexpected decimal conversion target {node.Type}");
            }
            else if (node.Type == TypeSymbol.Boolean)
            {
                return Convert.ToBoolean(value);
            }
            else if (node.Type == TypeSymbol.Int32)
            {
                if (value is double || value is float)
                {
                    return (int)Convert.ToDouble(value);
                }

                // 无符号大值按位模式截断（与 C# unchecked 窄化一致）
                return unchecked((int)NumericBox.ToSigned64(value!));
            }
            else if (node.Type == TypeSymbol.Int64)
            {
                if (value is double || value is float)
                {
                    return (long)Convert.ToDouble(value);
                }

                if (value is int longInt)
                {
                    // 符号扩展（与 C# (long)int 一致）
                    return (long)longInt;
                }

                if (value is uint longUint)
                {
                    return (long)longUint;
                }

                if (value is ulong longUlong)
                {
                    return unchecked((long)longUlong);
                }

                return NumericBox.ToSigned64(value!);
            }
            else if (node.Type == TypeSymbol.Char)
            {
                return Convert.ToChar(value);
            }
            else if (node.Type == TypeSymbol.UInt8)
            {
                if (value is double byteDouble)
                {
                    return unchecked((byte)(int)byteDouble);
                }

                // 无符号字节截断，与 (byte)300 == 44 语义一致
                return unchecked((byte)NumericBox.ToUnsigned64(value!));
            }
            else if (node.Type == TypeSymbol.Int8)
            {
                if (value is double sbyteDouble)
                    return unchecked((sbyte)(int)sbyteDouble);
                return unchecked((sbyte)NumericBox.ToSigned64(value!));
            }
            else if (node.Type == TypeSymbol.Int16)
            {
                if (value is double shortDouble)
                    return unchecked((short)(int)shortDouble);
                return unchecked((short)NumericBox.ToSigned64(value!));
            }
            else if (node.Type == TypeSymbol.UInt16)
            {
                if (value is double ushortDouble)
                    return unchecked((ushort)(int)ushortDouble);
                return unchecked((ushort)NumericBox.ToUnsigned64(value!));
            }
            else if (node.Type == TypeSymbol.UInt32)
            {
                if (value is double uintDouble)
                    return unchecked((uint)(long)uintDouble);
                return unchecked((uint)NumericBox.ToUnsigned64(value!));
            }
            else if (node.Type == TypeSymbol.UInt64)
            {
                if (value is double ulongDouble)
                    return unchecked((ulong)(long)ulongDouble);
                return NumericBox.ToUnsigned64(value!);
            }
            else if (node.Type == TypeSymbol.Float)
            {
                return value is Half halfToFloat ? (float)halfToFloat : Convert.ToSingle(value);
            }
            else if (node.Type == TypeSymbol.Double)
            {
                return value is Half halfToDouble ? (double)halfToDouble : Convert.ToDouble(value);
            }
            else if (node.Type == TypeSymbol.Decimal)
            {
                // 整数/char/float/double → decimal：Convert.ToDecimal(object) 保留数值精度（IConvertible 路径）
                if (value is decimal decimalValue)
                {
                    return decimalValue;
                }

                return System.Convert.ToDecimal(value!);
            }
            else if (node.Type == TypeSymbol.Float16)
            {
                if (value is Half halfValue)
                {
                    return halfValue;
                }

                return (Half)System.Convert.ToDouble(value!);
            }
            else if (node.Type == TypeSymbol.String)
            {
                return Convert.ToString(value);
            }
            else if (node.Type is NamedTypeSymbol { TypeKind: TypeKind.Enum })
            {
                // 枚举底层为 int，无操作
                return Convert.ToInt32(value);
            }
            else if (node.Type == TypeSymbol.NativeInt32)
            {
                // 原生整型：宿主 64 位表示
                return NumericBox.ToSigned64(value!);
            }
            else if (node.Type == TypeSymbol.NativeUInt32)
            {
                return NumericBox.ToUnsigned64(value!);
            }
            else if (node.Type is Symbols.NamedTypeSymbol { TypeKind: TypeKind.Delegate })
            {
                // 6e-M22 委托真实类型化：fnty 值 → 具名 delegate（调用列表对象，单元素）
                return value is EvaluatorDelegateValue existing ? existing : new EvaluatorDelegateValue((EvaluatorFunctionValue)value!);
            }
            else if (node.Type is Symbols.NamedTypeSymbol)
            {
                // 6e-M19 M2-c：类间引用转换（派生→基类隐开/ 基类→派生显式）——CLR 对象直退
                return value;
            }
            else
            {
                throw new Exception($"Unexpected type {node.Type}");
            }
        }

        /// <summary>u8[] 实参归一：Evaluator 中可为 .NET byte[] 或装箱 object[]（元素为 byte）。</summary>
        private static byte[] ToByteArray(object? data)
        {
            if (data is byte[] bytes)
            {
                return bytes;
            }

            if (data is object[] boxed)
            {
                var result = new byte[boxed.Length];
                for (var i = 0; i < boxed.Length; i++)
                {
                    result[i] = (byte)boxed[i]!;
                }

                return result;
            }

            throw new InvalidOperationException($"expected byte[] or object[] input, got {data?.GetType().Name}");
        }

    }
}
