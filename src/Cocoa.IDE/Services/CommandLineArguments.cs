using System.Text;

namespace Cocoa.IDE.Services;

/// <summary>启动参数解析：按 Windows 命令行习惯拆分（支持双引号包裹含空格参数与反斜杠转义）。</summary>
public static class CommandLineArguments
{
    public static string[] Split(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return Array.Empty<string>();

        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        for (var i = 0; i < commandLine.Length; i++)
        {
            var ch = commandLine[i];
            if (ch == '\\')
            {
                var slashCount = 1;
                while (i + 1 < commandLine.Length && commandLine[i + 1] == '\\')
                {
                    slashCount++;
                    i++;
                }

                if (i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    current.Append('\\', slashCount / 2);
                    if (slashCount % 2 == 1)
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                        i++;
                    }
                    hasToken = true;
                }
                else
                {
                    current.Append('\\', slashCount);
                    hasToken = true;
                }
                continue;
            }

            if (ch == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }

            current.Append(ch);
            hasToken = true;
        }

        if (hasToken)
            result.Add(current.ToString());

        return result.ToArray();
    }

    /// <summary>把参数数组重新拼成可读命令行（用于展示/保存；必要时自动加引号）。</summary>
    public static string Join(IEnumerable<string> arguments)
    {
        var parts = new List<string>();
        foreach (var arg in arguments)
        {
            if (string.IsNullOrEmpty(arg))
                parts.Add("\"\"");
            else if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0)
                parts.Add("\"" + arg.Replace("\"", "\\\"") + "\"");
            else
                parts.Add(arg);
        }
        return string.Join(" ", parts);
    }
}
