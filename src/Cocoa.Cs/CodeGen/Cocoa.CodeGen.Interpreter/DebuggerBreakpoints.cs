using System.Globalization;
using System.Text;

namespace Cocoa.CodeGen.Interpreter
{
    /// <summary>
    /// R9.31 异常设置：首次异常断点开关（全部异常）与按异常类型启用集合。
    /// 类型匹配忽略大小写，同时匹配简单名/全名并沿基类链向上查找（如启用 Exception 会命中全部派生异常）。
    /// </summary>
    public sealed class DebuggerExceptionSettings
    {
        private readonly SortedSet<string> _breakOnTypes = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>所有首次异常均中断（即使异常会被 catch 捕获）。</summary>
        public bool BreakOnAllExceptions { get; set; }

        /// <summary>启用首次异常中断的异常类型（简单名或全名，忽略大小写）。</summary>
        public IReadOnlyList<string> BreakOnTypes => _breakOnTypes.ToList();

        /// <summary>异常设置对话框中预置的常见异常类型。</summary>
        public static IReadOnlyList<string> KnownExceptionTypes { get; } = new[]
        {
            "Exception",
            "ArithmeticException",
            "DivideByZeroException",
            "OverflowException",
            "NullReferenceException",
            "IndexOutOfRangeException",
            "InvalidCastException",
            "ArgumentException",
            "ArgumentNullException",
            "InvalidOperationException",
            "FormatException",
            "NotSupportedException",
        };

        /// <summary>判断抛出的异常是否应触发首次异常暂停。</summary>
        public bool ShouldBreak(Exception exception)
        {
            if (BreakOnAllExceptions) return true;
            if (exception == null || _breakOnTypes.Count == 0) return false;

            for (var type = exception.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                if (_breakOnTypes.Contains(type.Name)) return true;
                var fullName = type.FullName;
                if (!string.IsNullOrEmpty(fullName) && _breakOnTypes.Contains(fullName)) return true;
            }
            return false;
        }

        /// <summary>启用/禁用某个异常类型；返回集合是否发生变化。</summary>
        public bool SetTypeEnabled(string? typeName, bool enabled)
        {
            var name = NormalizeTypeName(typeName);
            if (name.Length == 0) return false;
            return enabled ? _breakOnTypes.Add(name) : _breakOnTypes.Remove(name);
        }

        public bool Enable(string? typeName) => SetTypeEnabled(typeName, true);

        public bool Disable(string? typeName) => SetTypeEnabled(typeName, false);

        public bool IsEnabled(string? typeName)
        {
            var name = NormalizeTypeName(typeName);
            return name.Length > 0 && _breakOnTypes.Contains(name);
        }

        public void ClearTypes() => _breakOnTypes.Clear();

        /// <summary>用另一份设置覆盖当前设置（用于对话框结果应用与同步到调试会话）。</summary>
        public void CopyFrom(DebuggerExceptionSettings? other)
        {
            if (other == null) return;
            BreakOnAllExceptions = other.BreakOnAllExceptions;
            _breakOnTypes.Clear();
            foreach (var name in other._breakOnTypes)
                _breakOnTypes.Add(name);
        }

        public DebuggerExceptionSettings Clone()
        {
            var clone = new DebuggerExceptionSettings();
            clone.CopyFrom(this);
            return clone;
        }

        private static string NormalizeTypeName(string? typeName) => (typeName ?? "").Trim();
    }

    /// <summary>R9.31 断点命中计数条件比较方式。</summary>
    public enum BreakpointHitConditionKind
    {
        /// <summary>命中次数等于 N（== N / = N）。</summary>
        Equal,
        /// <summary>命中次数大于等于 N（&gt;= N；纯数字 N 视为简写）。</summary>
        GreaterOrEqual,
        /// <summary>命中次数为 N 的倍数（% N）。</summary>
        Multiple,
    }

    /// <summary>
    /// R9.31 断点命中条件：仅在命中断点达到指定次数时暂停。
    /// 支持 <c>&gt;= 5</c>、<c>== 3</c>、<c>= 3</c>、<c>% 2</c>，以及纯数字 <c>5</c>（等价 <c>&gt;= 5</c>）。
    /// </summary>
    public readonly record struct BreakpointHitCondition(BreakpointHitConditionKind Kind, int Count)
    {
        public bool ShouldBreak(int hitCount)
        {
            if (Count <= 0) return false;
            return Kind switch
            {
                BreakpointHitConditionKind.Equal => hitCount == Count,
                BreakpointHitConditionKind.GreaterOrEqual => hitCount >= Count,
                BreakpointHitConditionKind.Multiple => hitCount % Count == 0,
                _ => false,
            };
        }

        public static bool TryParse(string? text, out BreakpointHitCondition condition, out string? error)
        {
            condition = default;
            error = null;
            var raw = (text ?? "").Trim();
            if (raw.Length == 0)
            {
                error = "命中条件不能为空";
                return false;
            }

            var kind = BreakpointHitConditionKind.GreaterOrEqual;
            var numberText = raw;
            if (raw.StartsWith(">=", StringComparison.Ordinal))
            {
                kind = BreakpointHitConditionKind.GreaterOrEqual;
                numberText = raw[2..].Trim();
            }
            else if (raw.StartsWith("==", StringComparison.Ordinal))
            {
                kind = BreakpointHitConditionKind.Equal;
                numberText = raw[2..].Trim();
            }
            else if (raw.StartsWith("=", StringComparison.Ordinal))
            {
                kind = BreakpointHitConditionKind.Equal;
                numberText = raw[1..].Trim();
            }
            else if (raw.StartsWith("%", StringComparison.Ordinal))
            {
                kind = BreakpointHitConditionKind.Multiple;
                numberText = raw[1..].Trim();
            }

            if (!int.TryParse(numberText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count <= 0)
            {
                error = "命中条件格式无效：请输入正整数，或 >= N、== N、% N";
                return false;
            }

            condition = new BreakpointHitCondition(kind, count);
            return true;
        }

        public static string Format(BreakpointHitCondition condition) => condition.Kind switch
        {
            BreakpointHitConditionKind.Equal => $"== {condition.Count}",
            BreakpointHitConditionKind.GreaterOrEqual => $">= {condition.Count}",
            BreakpointHitConditionKind.Multiple => $"% {condition.Count}",
            _ => condition.Count.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// R9.31 日志断点（logpoint）消息格式化：<c>{expr}</c> 用当前帧局部变量求值并替换，
    /// <c>{{</c>/<c>}}</c> 表示字面花括号；求值失败时保留可见的错误占位文本。
    /// </summary>
    public static class DebugLogFormatter
    {
        public static string Format(string? template, IEnumerable<LocalVariable>? locals)
        {
            if (string.IsNullOrEmpty(template)) return "";
            var localList = locals as IList<LocalVariable> ?? locals?.ToList() ?? new List<LocalVariable>();
            var builder = new StringBuilder(template.Length + 16);

            for (var i = 0; i < template.Length; i++)
            {
                var ch = template[i];
                if (ch == '{')
                {
                    if (i + 1 < template.Length && template[i + 1] == '{')
                    {
                        builder.Append('{');
                        i++;
                        continue;
                    }

                    var close = FindClosingBrace(template, i + 1);
                    if (close > i + 1)
                    {
                        var expression = template.Substring(i + 1, close - i - 1).Trim();
                        if (expression.Length > 0)
                        {
                            if (DebugExpressionEvaluator.TryEvaluate(expression, localList, out var value, out var error))
                                builder.Append(DebugExpressionEvaluator.FormatValue(value));
                            else
                                builder.Append("<错误：").Append(error ?? "求值失败").Append('>');
                            i = close;
                            continue;
                        }
                    }

                    builder.Append('{');
                }
                else if (ch == '}' && i + 1 < template.Length && template[i + 1] == '}')
                {
                    builder.Append('}');
                    i++;
                }
                else
                {
                    builder.Append(ch);
                }
            }

            return builder.ToString();
        }

        private static int FindClosingBrace(string template, int start)
        {
            var depth = 0;
            for (var i = start; i < template.Length; i++)
            {
                if (template[i] == '{') depth++;
                else if (template[i] == '}')
                {
                    if (depth == 0) return i;
                    depth--;
                }
            }
            return -1;
        }
    }
}
