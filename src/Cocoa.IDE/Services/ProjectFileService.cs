using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Cocoa.IDE.Services;

/// <summary>文本级改写 `.coproj`：增删 <c>&lt;ItemGroup&gt;</c> 内的 <c>&lt;Reference Include="…"/&gt;</c>。
/// 逻辑对齐 CLI <c>ReferenceCommand</c>：去重、绝对路径转相对、UTF-8 无 BOM。</summary>
public static class ProjectFileService
{
    public static bool AddReference(string projectPath, string reference, out string? error)
    {
        error = null;
        try
        {
            var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".";
            var relative = Normalize(ToRelative(projectDir, reference));

            var document = XDocument.Load(projectPath);
            var root = document.Root
                ?? throw new InvalidOperationException("empty document; expected <Project> root element");

            if (root.Descendants().Any(e =>
                    e.Name.LocalName == "Reference" &&
                    Normalize(e.Attribute("Include")?.Value ?? "") == relative))
                return true; // 已存在，幂等

            var itemGroups = root.Elements().Where(e => e.Name.LocalName == "ItemGroup").ToList();
            var element = new XElement("Reference", new XAttribute("Include", relative));
            if (itemGroups.Count > 0)
            {
                itemGroups[0].Add(element);
            }
            else
            {
                var group = new XElement("ItemGroup", element);
                var lastPropertyGroup = root.Elements().LastOrDefault(e => e.Name.LocalName == "PropertyGroup");
                if (lastPropertyGroup != null) lastPropertyGroup.AddAfterSelf(group);
                else root.Add(group);
            }

            Save(document, projectPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool RemoveReference(string projectPath, string reference, out string? error)
    {
        error = null;
        try
        {
            var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".";
            var relative = Normalize(ToRelative(projectDir, reference));

            var document = XDocument.Load(projectPath);
            var root = document.Root
                ?? throw new InvalidOperationException("empty document; expected <Project> root element");

            var targets = root.Descendants()
                .Where(e => e.Name.LocalName == "Reference" &&
                            Normalize(e.Attribute("Include")?.Value ?? "") == relative)
                .ToList();
            if (targets.Count == 0)
            {
                error = $"reference '{relative}' was not found";
                return false;
            }

            foreach (var target in targets) target.Remove();
            Save(document, projectPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool AddSource(string projectPath, string sourceFile, out string? error)
    {
        error = null;
        try
        {
            var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".";
            var relative = Normalize(ToRelative(projectDir, sourceFile));

            var document = XDocument.Load(projectPath);
            var root = document.Root
                ?? throw new InvalidOperationException("empty document; expected <Project> root element");

            if (root.Descendants().Any(e =>
                    e.Name.LocalName == "Source" &&
                    Normalize(e.Attribute("Include")?.Value ?? "") == relative))
                return true; // 已存在，幂等

            var itemGroups = root.Elements().Where(e => e.Name.LocalName == "ItemGroup").ToList();
            var element = new XElement("Source", new XAttribute("Include", relative));
            if (itemGroups.Count > 0)
            {
                itemGroups[0].Add(element);
            }
            else
            {
                var group = new XElement("ItemGroup", element);
                var lastPropertyGroup = root.Elements().LastOrDefault(e => e.Name.LocalName == "PropertyGroup");
                if (lastPropertyGroup != null) lastPropertyGroup.AddAfterSelf(group);
                else root.Add(group);
            }

            Save(document, projectPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>重命名源文件时同步改写 .coproj 中对应的显式 <c>&lt;Source Include&gt;</c>；
    /// 若文件由通配符包含（无显式条目）则无需改写，返回成功。</summary>
    public static bool ReplaceSource(string projectPath, string oldSourceFile, string newSourceFile, out string? error)
    {
        error = null;
        try
        {
            var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".";
            var oldRelative = Normalize(ToRelative(projectDir, oldSourceFile));
            var newRelative = Normalize(ToRelative(projectDir, newSourceFile));
            if (string.Equals(oldRelative, newRelative, StringComparison.OrdinalIgnoreCase))
                return true;

            var document = XDocument.Load(projectPath);
            var root = document.Root
                ?? throw new InvalidOperationException("empty document; expected <Project> root element");

            var targets = root.Descendants()
                .Where(e => e.Name.LocalName == "Source" &&
                            Normalize(e.Attribute("Include")?.Value ?? "") == oldRelative)
                .ToList();
            if (targets.Count == 0)
                return true; // 通配符包含，无需显式同步

            foreach (var target in targets)
                target.SetAttributeValue("Include", newRelative);
            Save(document, projectPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>移除对某文件的显式 <c>&lt;Source Include&gt;</c>（通配符包含的文件无法按此移除）。</summary>
    public static bool RemoveSource(string projectPath, string sourceFile, out string? error)
    {
        error = null;
        try
        {
            var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".";
            var relative = Normalize(ToRelative(projectDir, sourceFile));

            var document = XDocument.Load(projectPath);
            var root = document.Root
                ?? throw new InvalidOperationException("empty document; expected <Project> root element");

            var targets = root.Descendants()
                .Where(e => e.Name.LocalName == "Source" &&
                            Normalize(e.Attribute("Include")?.Value ?? "") == relative)
                .ToList();
            if (targets.Count == 0)
            {
                error = "该文件由通配符包含，无法单独移除（可在 .coproj 中改源文件模式）";
                return false;
            }

            foreach (var target in targets) target.Remove();
            Save(document, projectPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>按属性名写入/移除 <c>.coproj</c> 属性（值 null/空表示移除）。
    /// 已存在元素原位改写；缺失元素按类别补到带 Label 的 PropertyGroup。</summary>
    public static bool UpdateProperties(string projectPath, IReadOnlyDictionary<string, string?> values, out string? error)
    {
        error = null;
        try
        {
            var document = XDocument.Load(projectPath);
            var root = document.Root
                ?? throw new InvalidOperationException("empty document; expected <Project> root element");

            foreach (var (key, value) in values)
            {
                var element = root.Descendants().FirstOrDefault(e => e.Name.LocalName == key);
                if (string.IsNullOrEmpty(value))
                {
                    element?.Remove();
                    continue;
                }

                if (element != null)
                {
                    element.Value = value;
                    continue;
                }

                var group = FindPropertyGroup(root, key);
                group.Add(new XElement(key, value));
            }

            Save(document, projectPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>读取项目启动参数（存放在 `.coproj.user` 的 `&lt;StartArguments&gt;`，不污染共享的 `.coproj`）。</summary>
    public static string GetStartArguments(string projectPath)
    {
        try
        {
            var userPath = projectPath + ".user";
            if (!File.Exists(userPath)) return "";
            var document = XDocument.Load(userPath);
            return document.Root?.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "StartArguments")?.Value.Trim() ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>写入/清除启动参数到 `.coproj.user`；空白参数会移除元素。</summary>
    public static bool SetStartArguments(string projectPath, string? arguments, out string? error)
    {
        error = null;
        try
        {
            var userPath = projectPath + ".user";
            var value = string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim();
            if (!File.Exists(userPath) && value == null)
                return true;

            XDocument document;
            if (File.Exists(userPath))
            {
                document = XDocument.Load(userPath);
                if (document.Root == null || document.Root.Name.LocalName != "Project")
                    throw new InvalidOperationException("user file has invalid root element; expected <Project>");
            }
            else
            {
                document = new XDocument(new XElement("Project"));
            }

            var root = document.Root!;
            var element = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "StartArguments");
            if (value == null)
            {
                element?.Remove();
                if (Directory.Exists(Path.GetDirectoryName(userPath)))
                    Save(document, userPath);
                else
                    Save(document, userPath);
                return true;
            }

            if (element != null)
            {
                element.Value = value;
            }
            else
            {
                var group = root.Elements().FirstOrDefault(e => e.Name.LocalName == "PropertyGroup");
                if (group == null)
                {
                    group = new XElement("PropertyGroup");
                    root.Add(group);
                }
                group.Add(new XElement("StartArguments", value));
            }

            Save(document, userPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static XElement FindPropertyGroup(XElement root, string key)
    {
        var label = key switch
        {
            "Language" => "Language",
            "AssemblyName" => "Assembly",
            "Platform" or "TargetFramework" or "TargetOS" => "Target",
            "OutputType" => "Output",
            _ => "Build",
        };

        var group = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "PropertyGroup" &&
                                 string.Equals(e.Attribute("Label")?.Value, label, StringComparison.OrdinalIgnoreCase));
        if (group != null) return group;

        group = root.Elements().FirstOrDefault(e => e.Name.LocalName == "PropertyGroup");
        if (group != null) return group;

        group = new XElement("PropertyGroup", new XAttribute("Label", label));
        root.AddFirst(group);
        return group;
    }

    private static void Save(XDocument document, string projectPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(projectPath));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var settings = new XmlWriterSettings
        {
            Indent = true,
            OmitXmlDeclaration = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        using var writer = XmlWriter.Create(projectPath, settings);
        document.Save(writer);
    }

    private static string ToRelative(string projectDirectory, string reference)
    {
        var full = Path.IsPathRooted(reference)
            ? Path.GetFullPath(reference)
            : Path.GetFullPath(Path.Combine(projectDirectory, reference));
        return Path.GetRelativePath(projectDirectory, full);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim().TrimEnd('/');
}
