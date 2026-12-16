using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Cocoa.CodeGen.Interpreter
{
    /// <summary>
    /// 调试器条件断点/监视窗口使用的轻量表达式求值器：
    /// 支持局部变量、字面量（数字/字符串/字符/布尔/null）、
    /// 算术 + - * / %、比较 == != &lt; &lt;= &gt; &gt;=、逻辑 ! &amp;&amp; ||、括号与 .Length/.Count。
    /// 不依赖编译器绑定，直接用暂停时的 <see cref="LocalVariable"/> 快照求值。
    /// </summary>
    public static class DebugExpressionEvaluator
    {
        public static bool TryEvaluate(string? expression, IEnumerable<LocalVariable>? variables,
            out object? result, out string? error)
        {
            result = null;
            error = null;
            if (string.IsNullOrWhiteSpace(expression))
            {
                error = "表达式为空";
                return false;
            }

            try
            {
                var locals = new Dictionary<string, object?>(StringComparer.Ordinal);
                if (variables != null)
                {
                    foreach (var variable in variables)
                    {
                        if (string.IsNullOrEmpty(variable.Name)) continue;
                        locals[variable.Name] = variable.Value;
                        // 去掉常见前缀（如 this.x）不做展开；只保留精确变量名。
                    }
                }

                var parser = new Parser(expression!, locals);
                result = parser.Parse();
                return true;
            }
            catch (EvalException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static string FormatValue(object? value)
        {
            return value switch
            {
                null => "null",
                bool b => b ? "true" : "false",
                string s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
                char c => "'" + (c == '\n' ? "\\n" : c == '\r' ? "\\r" : c == '\t' ? "\\t" : c.ToString()) + "'",
                double d => d.ToString("0.######", CultureInfo.InvariantCulture),
                float f => f.ToString("0.######", CultureInfo.InvariantCulture),
                Array array => "[" + string.Join(", ", array.Cast<object?>().Select(FormatValue)) + "]",
                _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
            };
        }

        private sealed class EvalException : Exception
        {
            public EvalException(string message) : base(message) { }
        }

        private sealed class Parser
        {
            private readonly string _text;
            private readonly Dictionary<string, object?> _locals;
            private int _pos;

            public Parser(string text, Dictionary<string, object?> locals)
            {
                _text = text;
                _locals = locals;
            }

            public object? Parse()
            {
                var value = ParseOr();
                SkipWhitespace();
                if (_pos < _text.Length)
                    throw new EvalException($"无法识别的内容：'{_text.Substring(_pos)}'");
                return value;
            }

            private void SkipWhitespace()
            {
                while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
            }

            private bool Match(string token)
            {
                SkipWhitespace();
                if (_pos + token.Length > _text.Length) return false;
                if (_text.Substring(_pos, token.Length) != token) return false;
                // 避免 '<' 匹配到 '<=' 之类由调用顺序保证；这里对标识符运算符做简单边界检查。
                _pos += token.Length;
                return true;
            }

            private bool Peek(string token)
            {
                SkipWhitespace();
                return _pos + token.Length <= _text.Length &&
                       _text.Substring(_pos, token.Length) == token;
            }

            private bool MatchKeyword(string keyword)
            {
                SkipWhitespace();
                if (_pos + keyword.Length > _text.Length) return false;
                if (_text.Substring(_pos, keyword.Length) != keyword) return false;
                var end = _pos + keyword.Length;
                if (end < _text.Length && (char.IsLetterOrDigit(_text[end]) || _text[end] == '_')) return false;
                _pos = end;
                return true;
            }

            private object? ParseOr()
            {
                var left = ParseAnd();
                while (Match("||"))
                {
                    var right = ParseAnd();
                    left = ToBool(left) || ToBool(right);
                    // 注意：这里右操作数已求值（调试表达式无副作用，足够）。
                }
                return left;
            }

            private object? ParseAnd()
            {
                var left = ParseEquality();
                while (Match("&&"))
                {
                    var right = ParseEquality();
                    left = ToBool(left) && ToBool(right);
                }
                return left;
            }

            private object? ParseEquality()
            {
                var left = ParseComparison();
                while (true)
                {
                    SkipWhitespace();
                    if (Match("=="))
                    {
                        var right = ParseComparison();
                        left = AreEqual(left, right);
                    }
                    else if (Match("!="))
                    {
                        var right = ParseComparison();
                        left = !AreEqual(left, right);
                    }
                    else break;
                }
                return left;
            }

            private object? ParseComparison()
            {
                var left = ParseAdditive();
                while (true)
                {
                    SkipWhitespace();
                    if (Match("<=")) left = Compare(left, ParseAdditive()) <= 0;
                    else if (Match(">=")) left = Compare(left, ParseAdditive()) >= 0;
                    else if (Peek("<") && !Peek("<<")) { _pos++; left = Compare(left, ParseAdditive()) < 0; }
                    else if (Peek(">") && !Peek(">>")) { _pos++; left = Compare(left, ParseAdditive()) > 0; }
                    else break;
                }
                return left;
            }

            private object? ParseAdditive()
            {
                var left = ParseMultiplicative();
                while (true)
                {
                    SkipWhitespace();
                    if (Match("+")) left = Add(left, ParseMultiplicative());
                    else if (Match("-")) left = Numeric(left, ParseMultiplicative(), "-", (a, b) => a - b);
                    else break;
                }
                return left;
            }

            private object? ParseMultiplicative()
            {
                var left = ParseUnary();
                while (true)
                {
                    SkipWhitespace();
                    if (Match("*")) left = Numeric(left, ParseUnary(), "*", (a, b) => a * b);
                    else if (Match("/"))
                    {
                        var right = ParseUnary();
                        var b = ToDouble(right);
                        if (b == 0) throw new EvalException("除数不能为 0");
                        left = Numeric(left, right, "/", (a, c) => a / c);
                    }
                    else if (Match("%"))
                    {
                        var right = ParseUnary();
                        if (IsInteger(left) && IsInteger(right))
                        {
                            var bi = ToInt64(right);
                            if (bi == 0) throw new EvalException("除数不能为 0");
                            left = ToInt64(left) % bi;
                        }
                        else
                        {
                            var b = ToDouble(right);
                            if (b == 0) throw new EvalException("除数不能为 0");
                            left = ToDouble(left) % b;
                        }
                    }
                    else break;
                }
                return left;
            }

            private object? ParseUnary()
            {
                SkipWhitespace();
                if (Match("!")) return !ToBool(ParseUnary());
                if (Match("-")) return Numeric(0L, ParseUnary(), "-", (_, b) => -b);
                if (Match("+")) return ParseUnary();
                return ParsePostfix();
            }

            private object? ParsePostfix()
            {
                var value = ParsePrimary();
                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != '.') break;
                    _pos++;
                    var member = ReadIdentifier();
                    if (member == "Length" || member == "Count")
                    {
                        value = value switch
                        {
                            string s => s.Length,
                            Array a => a.Length,
                            null => throw new EvalException("null 没有 " + member),
                            _ => throw new EvalException($"值类型不支持 .{member}"),
                        };
                    }
                    else
                    {
                        throw new EvalException($"不支持的成员：.{member}");
                    }
                }
                return value;
            }

            private object? ParsePrimary()
            {
                SkipWhitespace();
                if (_pos >= _text.Length) throw new EvalException("表达式不完整");

                var c = _text[_pos];
                if (c == '(')
                {
                    _pos++;
                    var value = ParseOr();
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != ')')
                        throw new EvalException("缺少右括号");
                    _pos++;
                    return value;
                }

                if (c == '"') return ReadString();
                if (c == '\'') return ReadChar();
                if (char.IsDigit(c) || (c == '.' && _pos + 1 < _text.Length && char.IsDigit(_text[_pos + 1])))
                    return ReadNumber();

                if (char.IsLetter(c) || c == '_')
                {
                    var identifier = ReadIdentifier();
                    if (identifier == "true") return true;
                    if (identifier == "false") return false;
                    if (identifier == "null") return null;
                    if (_locals.TryGetValue(identifier, out var value)) return value;
                    throw new EvalException($"未找到变量：{identifier}");
                }

                throw new EvalException($"无法识别的字符：'{c}'");
            }

            private string ReadIdentifier()
            {
                SkipWhitespace();
                var start = _pos;
                while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
                    _pos++;
                if (_pos == start) throw new EvalException("需要标识符");
                return _text.Substring(start, _pos - start);
            }

            private object ReadNumber()
            {
                var start = _pos;
                var hasDot = false;
                while (_pos < _text.Length)
                {
                    var ch = _text[_pos];
                    if (char.IsDigit(ch)) { _pos++; continue; }
                    if (ch == '.' && !hasDot)
                    {
                        hasDot = true;
                        _pos++;
                        continue;
                    }
                    break;
                }
                var token = _text.Substring(start, _pos - start);
                if (!hasDot && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
                    return integer;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    return number;
                throw new EvalException($"无效数字：{token}");
            }

            private object ReadString()
            {
                _pos++; // "
                var sb = new StringBuilder();
                while (_pos < _text.Length)
                {
                    var ch = _text[_pos++];
                    if (ch == '"') return sb.ToString();
                    if (ch == '\\')
                    {
                        if (_pos >= _text.Length) break;
                        sb.Append(Unescape(_text[_pos++]));
                    }
                    else sb.Append(ch);
                }
                throw new EvalException("字符串未闭合");
            }

            private object ReadChar()
            {
                _pos++; // '
                if (_pos >= _text.Length) throw new EvalException("字符字面量未闭合");
                char value;
                if (_text[_pos] == '\\')
                {
                    _pos++;
                    if (_pos >= _text.Length) throw new EvalException("字符字面量未闭合");
                    value = Unescape(_text[_pos++]);
                }
                else
                {
                    value = _text[_pos++];
                }
                if (_pos >= _text.Length || _text[_pos] != '\'')
                    throw new EvalException("字符字面量未闭合");
                _pos++;
                return value;
            }

            private static char Unescape(char ch) => ch switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '0' => '\0',
                '\\' => '\\',
                '"' => '"',
                '\'' => '\'',
                _ => ch,
            };

            private static bool ToBool(object? value) =>
                value is bool b ? b : throw new EvalException("需要布尔值");

            private static bool IsInteger(object? value) =>
                value is int or long or short or byte or sbyte or uint or ushort or ulong;

            private static long ToInt64(object? value)
            {
                return value switch
                {
                    int i => i,
                    long l => l,
                    short s => s,
                    byte b => b,
                    sbyte sb => sb,
                    uint ui => ui,
                    ushort us => us,
                    ulong ul => checked((long)ul),
                    _ => throw new EvalException("需要整数"),
                };
            }

            private static double ToDouble(object? value)
            {
                return value switch
                {
                    double d => d,
                    float f => f,
                    decimal m => (double)m,
                    null => throw new EvalException("null 不能参与数值运算"),
                    _ when IsInteger(value) => ToInt64(value),
                    _ => throw new EvalException("需要数字"),
                };
            }

            private static bool AreEqual(object? left, object? right)
            {
                if (left == null && right == null) return true;
                if (left == null || right == null) return false;
                if (left is string ls && right is string rs) return string.Equals(ls, rs, StringComparison.Ordinal);
                if (left is bool lb && right is bool rb) return lb == rb;
                if (left is char lc && right is char rc) return lc == rc;
                if (IsNumeric(left) && IsNumeric(right)) return ToDouble(left) == ToDouble(right);
                return Equals(left, right);
            }

            private static int Compare(object? left, object? right)
            {
                if (left is string ls && right is string rs)
                    return string.CompareOrdinal(ls, rs);
                if (left is char lc && right is char rc)
                    return lc.CompareTo(rc);
                return ToDouble(left).CompareTo(ToDouble(right));
            }

            private static bool IsNumeric(object? value) =>
                value is int or long or short or byte or sbyte or uint or ushort or ulong or double or float or decimal;

            private static object? Add(object? left, object? right)
            {
                if (left is string ls)
                    return ls + (right is string rs ? rs : FormatValue(right));
                if (right is string rightString)
                    return FormatValue(left) + rightString;
                if (IsInteger(left) && IsInteger(right))
                    return checked(ToInt64(left) + ToInt64(right));
                return ToDouble(left) + ToDouble(right);
            }

            private static object? Numeric(object? left, object? right, string op, Func<double, double, double> doubleOp)
            {
                if (IsInteger(left) && IsInteger(right))
                {
                    var a = ToInt64(left);
                    var b = ToInt64(right);
                    return op switch
                    {
                        "-" => checked(a - b),
                        "*" => checked(a * b),
                        "/" => b == 0 ? throw new EvalException("除数不能为 0") : a / b,
                        _ => doubleOp(a, b),
                    };
                }
                return doubleOp(ToDouble(left), ToDouble(right));
            }
        }
    }
}
