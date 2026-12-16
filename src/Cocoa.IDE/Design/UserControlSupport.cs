using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Cocoa.IDE.Design;

/// <summary>项目内 UserControl 的发现与识别（基于 `X.co` + `X.Design.co` 文件对）。</summary>
public static class UserControlSupport
{
    public sealed record UserControlInfo(string Name, string CodePath, string DesignPath);

    private static readonly Regex ExtendsUserControl = new(
        @"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)\b[^{]*?\bextends\s+UserControl\b",
        RegexOptions.Compiled);

    /// <summary>源码文件是否声明了 `class X extends UserControl`。</summary>
    public static bool IsUserControlSource(string? code) =>
        !string.IsNullOrEmpty(code) && ExtendsUserControl.IsMatch(code);

    /// <summary>声明 UserControl 的类名；未匹配返回 null。</summary>
    public static string? ClassNameOf(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        var match = ExtendsUserControl.Match(code);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>在项目目录（沿设计文件向上找 *.coproj，找不到则用同目录）中发现可复用 UserControl。</summary>
    public static List<UserControlInfo> Discover(string? designFilePath)
    {
        var result = new List<UserControlInfo>();
        if (string.IsNullOrWhiteSpace(designFilePath)) return result;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(designFilePath);
        }
        catch
        {
            return result;
        }

        var dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return result;

        var root = FindProjectDirectory(dir) ?? dir;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.co", SearchOption.AllDirectories)
                .Where(f => !IsUnderBuildFolder(root, f));
        }
        catch
        {
            return result;
        }

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            if (fileName.EndsWith(".Design.co", StringComparison.OrdinalIgnoreCase)) continue;

            var code = Path.GetFileNameWithoutExtension(file);
            var designPath = Path.Combine(Path.GetDirectoryName(file)!, code + ".Design.co");
            if (!File.Exists(designPath)) continue;

            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch
            {
                continue;
            }

            var className = ClassNameOf(text);
            if (className == null || !string.Equals(className, code, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!seen.Add(className)) continue;
            result.Add(new UserControlInfo(className, file, designPath));
        }

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static string? FindProjectDirectory(string start)
    {
        var dir = new DirectoryInfo(start);
        for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
        {
            try
            {
                if (dir.EnumerateFiles("*.coproj").Any())
                    return dir.FullName;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static bool IsUnderBuildFolder(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var part in parts)
        {
            if (part.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith(".", StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
