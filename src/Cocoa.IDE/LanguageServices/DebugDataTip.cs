using Cocoa.CodeGen.Interpreter;

namespace Cocoa.IDE.LanguageServices;

/// <summary>
/// R9.31 调试数据提示（DataTip）纯逻辑：从源码悬停偏移提取标识符/成员链（如 <c>user.Name.Length</c>），
/// 在当前暂停帧局部变量环境中求值并格式化为 <c>表达式 = 值</c>。
/// </summary>
public static class DebugDataTip
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "true", "false", "null", "var", "let", "if", "else", "while", "for", "do", "return",
        "function", "fn", "class", "struct", "interface", "enum", "namespace", "using",
        "public", "private", "protected", "internal", "static", "const", "new", "break",
        "continue", "throw", "try", "catch", "finally", "switch", "case", "default",
        "is", "as", "in", "out", "ref", "params", "void", "bool", "int", "long",
        "float", "double", "string", "char", "byte", "object", "any",
    };

    /// <summary>提取悬停偏移处的表达式；非标识符/数字/关键字返回 null。</summary>
    public static string? FindExpression(string? text, int offset)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (offset < 0 || offset >= text!.Length) return null;
        if (!IsIdentifierChar(text[offset])) return null;

        var start = offset;
        while (start > 0 && IsIdentifierChar(text[start - 1])) start--;
        var end = offset;
        while (end < text.Length && IsIdentifierChar(text[end])) end++;

        if (start >= end || !IsIdentifierStart(text[start])) return null;

        // 向左扩展 `.member` 链
        while (start >= 2 && text[start - 1] == '.')
        {
            var memberEnd = start - 1;
            var memberStart = memberEnd;
            while (memberStart > 0 && IsIdentifierChar(text[memberStart - 1])) memberStart--;
            if (memberStart == memberEnd || !IsIdentifierStart(text[memberStart])) break;
            start = memberStart;
        }

        // 向右扩展 `.member` 链
        while (end + 1 < text.Length && text[end] == '.')
        {
            var memberStart = end + 1;
            if (!IsIdentifierStart(text[memberStart])) break;
            var memberEnd = memberStart + 1;
            while (memberEnd < text.Length && IsIdentifierChar(text[memberEnd])) memberEnd++;
            end = memberEnd;
        }

        var expression = text.Substring(start, end - start);
        var dot = expression.IndexOf('.');
        var firstSegment = dot < 0 ? expression : expression[..dot];
        if (Keywords.Contains(firstSegment)) return null;
        return expression;
    }

    /// <summary>解析表达式并在给定局部变量快照下求值；成功返回格式化 DataTip。</summary>
    public static bool TryBuild(string? sourceText, int offset, IEnumerable<LocalVariable>? locals, out string tip)
    {
        tip = "";
        var expression = FindExpression(sourceText, offset);
        if (expression == null) return false;
        if (!DebugExpressionEvaluator.TryEvaluate(expression, locals, out var value, out _)) return false;
        tip = Format(expression, value);
        return true;
    }

    public static string Format(string expression, object? value)
        => $"{expression} = {DebugExpressionEvaluator.FormatValue(value)}";

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
