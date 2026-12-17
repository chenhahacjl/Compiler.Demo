using System.Text;
using System.Text.RegularExpressions;
using Cocoa.CodeAnalysis;
using System.Xml.Linq;

namespace Cocoa.IDE.Services;

/// <summary>新建项目向导的服务端：模板规则由 <c>Templates/&lt;key&gt;/template.xml</c> 定义
/// （VS .vstemplate 风格，每个模板一个 XML，可编辑新增），C# 从各子目录加载；缺失时回退到内嵌默认。
/// 文件内容占位符：{{Name}}（项目驼峰名）、{{Tfm}}（TargetFramework，默认 net48）；
/// 目标文件名支持 {Name}/{Tfm} 单花括号写法。</summary>
public static class NewProjectService
{
    public sealed record TemplateOption(string Key, string Label, string Description, string Category, string Language, bool IsSolution);
    public sealed record FileMapping(string Source, string Target);
    public sealed record TemplateSpec(string Key, string Label, string Description, string? Special, IReadOnlyList<FileMapping> Files, int Order = 0, string Category = "Other", string Language = "Cocoa");

    /// <summary>生成结果：解决方案路径、项目路径（空白解决方案为 null）、全部生成文件。</summary>
    public sealed record NewProjectResult(string SolutionPath, string? ProjectPath, IReadOnlyList<string> CreatedFiles);

    private static readonly object _sync = new();
    private static IReadOnlyList<TemplateSpec>? _specs;

    /// <summary>模板根目录：优先 IDE 输出目录下的 Templates/（随构建复制，可编辑）。</summary>
    public static string TemplatesRoot => Path.Combine(AppContext.BaseDirectory, "Templates");

    /// <summary>从 XML 加载模板规格（懒加载缓存）；XML 缺失/损坏时用内嵌默认。</summary>
    public static IReadOnlyList<TemplateSpec> LoadSpecs()
    {
        if (_specs != null) return _specs;

        lock (_sync)
        {
            if (_specs != null) return _specs;
            var specs = LoadFromXml() ?? FallbackSpecs();
            _specs = specs
                .OrderBy(s => s.Order)
                .ThenBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return _specs;
        }
    }

    public static IReadOnlyList<TemplateOption> TemplateOptions =>
        LoadSpecs()
            .Select(s => new TemplateOption(s.Key, s.Label, s.Description, s.Category, s.Language, s.Special == "Solution"))
            .ToList();

    public static IReadOnlyList<string> Templates => LoadSpecs().Select(t => t.Key).ToList();

    public static string DisplayName(string template) =>
        LoadSpecs().FirstOrDefault(t => t.Key == template)?.Label ?? template;

    public static string KeyByLabel(string label) =>
        LoadSpecs().FirstOrDefault(t => t.Label == label)?.Key ??
        (LoadSpecs().FirstOrDefault(t => t.Key == label)?.Key ?? "console");

    public static string Describe(string template) =>
        LoadSpecs().FirstOrDefault(t => t.Key == template)?.Description ?? template;

    /// <summary>驼峰（PascalCase）规范化：my-app / my app / my_app → MyApp。</summary>
    public static string ToPascalCase(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return name;

        var parts = Regex.Split(name, @"[^0-9A-Za-z]+")
            .Where(p => p.Length > 0)
            .Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1));
        var joined = string.Concat(parts);
        return joined.Length > 0 ? joined : name;
    }

    /// <summary>VS 风格生成：在 <paramref name="location"/> 下创建「解决方案目录 + 项目」。
    /// 默认布局 <c>&lt;location&gt;\&lt;solutionName&gt;\&lt;solutionName&gt;.cosln</c> +
    /// <c>&lt;location&gt;\&lt;solutionName&gt;\&lt;projectName&gt;\&lt;projectName&gt;.coproj</c>；
    /// <paramref name="sameDirectory"/> 为 true 时项目与解决方案同层。空白解决方案（Special=Solution）只生成 .cosln。</summary>
    public static NewProjectResult CreateWithSolution(
        string template, string projectName, string solutionName,
        string location, bool sameDirectory, string? dotnetRuntime = null, string? backend = null)
    {
        var projectPascal = ToPascalCase(projectName);
        var solutionPascal = ToPascalCase(solutionName);
        var solutionDir = Path.Combine(location, solutionPascal);
        Directory.CreateDirectory(solutionDir);

        var spec = LoadSpecs().FirstOrDefault(s => s.Key == template) ?? FallbackSpec(template);
        var created = new List<string>();
        string? projectPath = null;

        if (spec.Special != "Solution")
        {
            var projectDir = sameDirectory ? solutionDir : Path.Combine(solutionDir, projectPascal);
            Directory.CreateDirectory(projectDir);
            created.AddRange(CreateProject(spec, projectPascal, projectDir, dotnetRuntime));
            projectPath = Path.Combine(projectDir, projectPascal + ".coproj");
            ApplyBackend(projectPath, backend);
        }

        var solutionPath = Path.Combine(solutionDir, solutionPascal + ".cosln");
        var include = projectPath == null
            ? ""
            : $"  <Project Include=\"{Path.GetRelativePath(solutionDir, projectPath).Replace('\\', '/')}\" />\n";
        File.WriteAllText(solutionPath, $"<Solution Version=\"1\">\n{include}</Solution>\n");
        created.Insert(0, solutionPath);

        return new NewProjectResult(solutionPath, projectPath, created);
    }

    /// <summary>在当前解决方案目录下新建项目：生成 <c>&lt;solutionDir&gt;\&lt;Project&gt;\&lt;Project&gt;.coproj</c>，
    /// 返回 .coproj 路径（由调用方写入 .cosln）。</summary>
    public static string CreateProjectInto(string template, string projectName, string solutionDirectory, string? dotnetRuntime = null, string? backend = null)
    {
        var spec = LoadSpecs().FirstOrDefault(s => s.Key == template) ?? FallbackSpec(template);
        if (spec.Special == "Solution")
            throw new InvalidOperationException("空白解决方案不能作为项目添加");

        var projectPascal = ToPascalCase(projectName);
        var projectDir = Path.Combine(solutionDirectory, projectPascal);
        Directory.CreateDirectory(projectDir);
        CreateProject(spec, projectPascal, projectDir, dotnetRuntime);
        var projectPath = Path.Combine(projectDir, projectPascal + ".coproj");
        ApplyBackend(projectPath, backend);
        return projectPath;
    }

    /// <summary>把后端写入生成的 .coproj（backend = "Managed"/"Native"；空则不写）。</summary>
    private static void ApplyBackend(string projectPath, string? backend)
    {
        if (string.IsNullOrEmpty(backend)) return;
        // "Managed" 是新建项目向导的默认托管选项：保持省略 <Backend>，由 TargetFramework 推断 managed-fx/managed-net。
        if (string.Equals(backend, "Managed", StringComparison.OrdinalIgnoreCase)) return;
        ProjectFileService.UpdateProperties(
            projectPath,
            new Dictionary<string, string?> { ["Backend"] = backend },
            out _);
    }

    private static IReadOnlyList<string> CreateProject(TemplateSpec spec, string name, string targetDir, string? dotnetRuntime)
    {
        Directory.CreateDirectory(targetDir);

        var created = new List<string>();
        var templateDir = Path.Combine(TemplatesRoot, spec.Key);

        if (Directory.Exists(templateDir))
        {
            foreach (var mapping in spec.Files)
            {
                var sourcePath = Path.Combine(templateDir, mapping.Source);
                if (!File.Exists(sourcePath)) continue;

                var targetName = ReplaceTokens(mapping.Target, name, dotnetRuntime);
                var destPath = Path.Combine(targetDir, targetName);
                if (File.Exists(destPath)) continue;

                File.WriteAllText(destPath, ReplaceTokens(File.ReadAllText(sourcePath), name, dotnetRuntime));
                created.Add(destPath);
            }
        }
        else
        {
            if (spec.Key == "ui")
            {
                foreach (var (targetName, content) in BuildUiFallbackFiles(name, dotnetRuntime))
                {
                    var destPath = Path.Combine(targetDir, targetName);
                    if (File.Exists(destPath)) continue;
                    File.WriteAllText(destPath, content);
                    created.Add(destPath);
                }
            }
            else
            {
                // 兜底：内嵌模板内容
                var (coproj, sourceFileName, source) = BuildTemplateFallback(spec.Key, name, dotnetRuntime);
                var projectPath = Path.Combine(targetDir, name + ".coproj");
                if (!File.Exists(projectPath))
                {
                    File.WriteAllText(projectPath, coproj);
                    created.Add(projectPath);
                }
                var sourcePath = Path.Combine(targetDir, sourceFileName);
                if (!File.Exists(sourcePath))
                {
                    File.WriteAllText(sourcePath, source);
                    created.Add(sourcePath);
                }
            }
        }

        if (spec.Key == "ui")
            CopyUiRuntimeAssets(targetDir);

        return created;
    }

    private static string ReplaceTokens(string text, string name, string? dotnetRuntime)
    {
        var pascal = ToPascalCase(name);
        var tfm = dotnetRuntime ?? "net48";
        // 内容用双花括号 {{Name}}；文件名映射用单花括号 {Name}（见 template.xml Target）
        return text
            .Replace("{{Name}}", pascal).Replace("{{Tfm}}", tfm)
            .Replace("{Name}", pascal).Replace("{Tfm}", tfm);
    }

    // ─────────── XML 加载：每个模板目录一个 template.xml（VS .vstemplate 风格） ───────────

    private static IReadOnlyList<TemplateSpec>? LoadFromXml()
    {
        if (!Directory.Exists(TemplatesRoot)) return null;

        try
        {
            var specs = new List<TemplateSpec>();
            foreach (var dir in Directory.EnumerateDirectories(TemplatesRoot))
            {
                var xmlPath = Path.Combine(dir, "template.xml");
                if (!File.Exists(xmlPath)) continue;

                var doc = XDocument.Load(xmlPath);
                var el = doc.Root;
                if (el == null || el.Name.LocalName != "Template") continue;

                var key = (string?)el.Attribute("Key");
                if (string.IsNullOrEmpty(key)) continue;

                var orderText = (string?)el.Attribute("Order");
                var order = int.TryParse(orderText, out var parsedOrder) ? parsedOrder : 0;

                var files = el.Elements("File")
                    .Select(f => new FileMapping(
                        (string?)f.Attribute("Source") ?? "",
                        (string?)f.Attribute("Target") ?? ""))
                    .Where(f => f.Source.Length > 0)
                    .ToList();

                specs.Add(new TemplateSpec(
                    key,
                    (string?)el.Attribute("Label") ?? key,
                    (string?)el.Attribute("Description") ?? key,
                    (string?)el.Attribute("Special"),
                    files,
                    order,
                    (string?)el.Attribute("Category") ?? "Other",
                    (string?)el.Attribute("Language") ?? "Cocoa"));
            }

            return specs.Count > 0 ? specs : null;
        }
        catch
        {
            return null; // XML 损坏 → 兜底
        }
    }

    // ─────────── 内嵌兜底规格 ───────────

    private static IReadOnlyList<TemplateSpec> FallbackSpecs() => new[]
    {
        new TemplateSpec("library", "Library Cocoa", ".NET 类库：.co 源码、dll 输出", null, new[]
        {
            new FileMapping("Class1.co", "{Name}.co"),
            new FileMapping("Project.coproj", "{Name}.coproj"),
        }, Order: 1, Category: "Library", Language: "Cocoa"),
        new TemplateSpec("console", "Console Cocoa", "控制台应用：.co 源码、可执行、入口 main.co", null, new[]
        {
            new FileMapping("main.co", "main.co"),
            new FileMapping("Project.coproj", "{Name}.coproj"),
        }, Order: 2, Category: "Console", Language: "Cocoa"),
        new TemplateSpec("ui", "UI Cocoa", "界面应用：保留式 UI（System.UI / System.UI.Skia），含 MainWindow 与设计器文件", null, new[]
        {
            new FileMapping("Program.co", "Program.co"),
            new FileMapping("MainWindow.co", "MainWindow.co"),
            new FileMapping("MainWindow.Design.co", "MainWindow.Design.co"),
            new FileMapping("Project.coproj", "{Name}.coproj"),
        }, Order: 4, Category: "UI", Language: "Cocoa"),
        new TemplateSpec("solution", "BlankSolution", "空白解决方案：仅创建 .cosln（无项目）", "Solution", Array.Empty<FileMapping>(), Order: 3, Category: "Solution", Language: "Any"),
        new TemplateSpec("cocoa", "Cocoa Assembly", "Cocoa 程序集库：.coa 输出、.co 源码", null, new[]
        {
            new FileMapping("Class1.co", "{Name}.co"),
            new FileMapping("Project.coproj", "{Name}.coproj"),
        }, Order: 4, Category: "Cocoa Assembly", Language: "Cocoa"),
    };

    private static TemplateSpec FallbackSpec(string template)
    {
        var specs = FallbackSpecs();
        return specs.FirstOrDefault(s => s.Key == template) ?? specs[0];
    }

    // ─────────── 内嵌兜底文件内容（模板目录缺失时用，与 CLI cocoa new 一致） ───────────

    private static string WithHeader(string source) => CocoaBranding.SourceHeader + source;

    private static (string Coproj, string SourceFileName, string Source) BuildTemplateFallback(
        string template, string name, string? dotnetRuntime)
    {
        var tfm = dotnetRuntime ?? "net48";

        switch (template)
        {
            case "library":
                return (
                    BuildCoprojFallback(name, "Library", tfm),
                    name + ".co",
                    WithHeader($@"namespace {name}
{{
    public class Greeter
    {{
        public function Greet(name: string): string
        {{
            return ""Hello, "" + name + ""!""
        }}
    }}
}}
"));
            case "cocoa":
                return (
                    BuildCoprojFallback(name, "Cocoa", tfm),
                    name + ".co",
                    WithHeader($@"namespace {name}
{{
    function Add(a: int, b: int): int
    {{
        return a + b
    }}

    function Greet(name: string): string
    {{
        return ""Hello, "" + name
    }}
}}
"));
            default: // console — 类风格（namespace + class + static function Main）
                return (
                    BuildCoprojFallback(name, "Executable", tfm),
                    "main.co",
                    WithHeader($@"using System

namespace {name}
{{
    public class Program
    {{
        static function Factorial(n: i32): i32
        {{
            var result: i32 = 1
            for var i = 1 to n
            {{
                result = result * i
            }}
            return result
        }}

        static function Main()
        {{
            Console.WriteLine(""Hello from {name}!"")
            var values = new i32[5] {{1, 2, 3, 4, 5}}
            for var i = 0 to values.Length - 1
            {{
                Console.WriteLine(values[i].ToString() + "" -> "" + Factorial(values[i]).ToString())
            }}
        }}
    }}
}}
"));
        }
    }

    private static IReadOnlyList<(string Target, string Content)> BuildUiFallbackFiles(
        string name, string? dotnetRuntime)
    {
        var tfm = dotnetRuntime ?? "net48";
        var program = WithHeader(
            "using System\n" +
            "using System.UI\n" +
            "using System.UI.Skia\n" +
            "\n" +
            "// Cocoa UI 应用入口：Skia 后端启动保留式窗口（RetainedSkiaHost.Run）。\n" +
            "function Main(): i32\n" +
            "{\n" +
            "    return RetainedSkiaHost.Run(new MainWindow())\n" +
            "}\n");
        var window = WithHeader(
            "using System\n" +
            "using System.UI\n" +
            "using System.UI.Controls\n" +
            "\n" +
            "// 窗口业务逻辑代码；界面布局在 MainWindow.Design.co 中由窗体设计器维护。\n" +
            "public partial class MainWindow extends Window\n" +
            "{\n" +
            "    public constructor()\n" +
            "    {\n" +
            "        InitializeComponent()\n" +
            "    }\n" +
            "}\n");
        var design = WithHeader(
            "using System\n" +
            "using System.UI\n" +
            "using System.UI.Controls\n" +
            "\n" +
            "// 此文件由设计器生成；MainWindow.Design.co —— 勿手改，业务代码写入 MainWindow.co。\n" +
            "\n" +
            "public partial class MainWindow\n" +
            "{\n" +
            "    private field _titleText: TextBlock\n" +
            "\n" +
            "    private function InitializeComponent(): void\n" +
            "    {\n" +
            "        SuspendLayout()\n" +
            "\n" +
            "        Title = \"" + name + "\"\n" +
            "        Width = 800\n" +
            "        Height = 600\n" +
            "        Padding = f32(0.0)\n" +
            "\n" +
            "        var canvas = new Canvas()\n" +
            "        Content = canvas\n" +
            "\n" +
            "        _titleText = new TextBlock()\n" +
            "        _titleText.Name = \"_titleText\"\n" +
            "        _titleText.Left = f32(24.0)\n" +
            "        _titleText.Top = f32(24.0)\n" +
            "        _titleText.Width = f32(360.0)\n" +
            "        _titleText.Height = f32(24.0)\n" +
            "        _titleText.Text = \"Hello from " + name + "!\"\n" +
            "        canvas.Children.Add(_titleText)\n" +
            "\n" +
            "        ResumeLayout()\n" +
            "    }\n" +
            "}\n");
        return new[]
        {
            ("Program.co", program),
            ("MainWindow.co", window),
            ("MainWindow.Design.co", design),
            (name + ".coproj", BuildUiCoprojFallback(name, tfm)),
        };
    }

    private static string BuildUiCoprojFallback(string name, string tfm)
    {
        return $@"<Project Version=""1"">
  <PropertyGroup Label=""Language"">
    <Language>Cocoa</Language>
  </PropertyGroup>
  <PropertyGroup Label=""Assembly"">
    <AssemblyName>{name}</AssemblyName>
  </PropertyGroup>
  <PropertyGroup Label=""Target"">
    <Platform>anycpu</Platform>
    <TargetFramework>{tfm}</TargetFramework>
    <TargetOS>Windows</TargetOS>
  </PropertyGroup>
  <PropertyGroup Label=""Output"">
    <OutputType>Executable</OutputType>
    <Subsystem>Windows</Subsystem>
  </PropertyGroup>
  <PropertyGroup Label=""Build"">
  </PropertyGroup>
  <ItemGroup>
    <Source Include=""*.co"" />
    <Reference Include=""System.UI"" />
    <Reference Include=""System.UI.Skia"" />
  </ItemGroup>
  <ItemGroup>
    <Content Include=""libCocoaUISkia.dll"" CopyToOutput=""true"" />
    <Content Include=""libSkiaSharp.dll"" CopyToOutput=""true"" />
  </ItemGroup>
</Project>
";
    }

    private static readonly string[] UiRuntimeAssets = { "libCocoaUISkia.dll", "libSkiaSharp.dll" };

    private static void CopyUiRuntimeAssets(string targetDir)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var fileName in UiRuntimeAssets)
            {
                var dest = Path.Combine(targetDir, fileName);
                if (File.Exists(dest)) continue;
                var source = FindUiRuntimeAsset(fileName);
                if (source != null)
                    File.Copy(source, dest, overwrite: false);
            }
        }
        catch
        {
            // 运行时文件复制失败不阻断项目创建；构建/部署时仍可按 SDK 位置补齐。
        }
    }

    private static string? FindUiRuntimeAsset(string fileName)
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, fileName),
            Path.Combine(baseDir, "runtimes", "win-x64", "native", fileName),
            Path.Combine(baseDir, "SDK", fileName),
        };
        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 10 && current != null; depth++, current = current.Parent)
            candidates.Add(Path.Combine(current.FullName, "src", "Cocoa.UI.Skia", "native", "win-x64", fileName));
        foreach (var candidate in candidates)
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    private static string BuildCoprojFallback(string name, string outputType, string tfm)
    {
        return $@"<Project Version=""1"">
  <PropertyGroup Label=""Language"">
    <Language>Cocoa</Language>
  </PropertyGroup>
  <PropertyGroup Label=""Assembly"">
    <AssemblyName>{name}</AssemblyName>
  </PropertyGroup>
  <PropertyGroup Label=""Target"">
    <Platform>x64</Platform>
    <TargetFramework>{tfm}</TargetFramework>
  </PropertyGroup>
  <PropertyGroup Label=""Output"">
    <OutputType>{outputType}</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <Source Include=""*.co"" />
  </ItemGroup>
</Project>
";
    }
}