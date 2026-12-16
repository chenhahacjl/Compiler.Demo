using Cocoa.Build;
using Cocoa.Targeting;

namespace Cocoa.IDE.Services;

/// <summary>IDE 侧解析项目引用的辅助器：`.coproj` 项目引用按当前生成配置解析为被引用项目的产物路径，
/// 与 <see cref="ProjectBuilder"/> 的 CollectReferences 保持同一规则。</summary>
public static class ProjectReferenceResolver
{
    public static string ResolveReferencePath(
        CocoaProjectFile owner,
        string reference,
        ProjectConfiguration configuration)
    {
        var path = Path.IsPathRooted(reference)
            ? reference
            : Path.GetFullPath(Path.Combine(owner.Directory, reference));

        if (!path.EndsWith(".coproj", StringComparison.OrdinalIgnoreCase))
            return path;

        try
        {
            if (!File.Exists(path)) return path;
            var referenced = CocoaProjectFile.Load(path);
            var backend = referenced.Backend ?? ProjectBuildOptions.DefaultBackend;
            var dir = referenced.GetOutputDirectory(
                configuration,
                backend,
                referenced.Arch,
                referenced.DotnetRuntime);
            return Path.Combine(dir, referenced.GetDefaultOutputFileName(referenced.TargetOs, backend));
        }
        catch
        {
            return path;
        }
    }

    /// <summary>解析项目全部引用；默认只返回存在的引用文件，便于编译/诊断直接使用。</summary>
    public static IReadOnlyList<string> ResolveReferences(
        CocoaProjectFile owner,
        ProjectConfiguration configuration,
        bool existingOnly = true)
    {
        var result = new List<string>();
        foreach (var reference in owner.References)
        {
            var resolved = ResolveReferencePath(owner, reference, configuration);
            if (existingOnly && !File.Exists(resolved))
                continue;
            if (!result.Contains(resolved, StringComparer.OrdinalIgnoreCase))
                result.Add(resolved);
        }
        return result;
    }

    /// <summary>检查添加 projectRef 到 owner 是否形成循环项目引用。</summary>
    public static bool WouldCreateCycle(string ownerProjectPath, string referencedProjectPath)
    {
        var ownerFull = NormalizeProjectPath(ownerProjectPath);
        var referenceFull = NormalizeProjectPath(referencedProjectPath);
        if (string.Equals(ownerFull, referenceFull, StringComparison.OrdinalIgnoreCase))
            return true;

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return Reaches(referenceFull, ownerFull, visited);
    }

    private static bool Reaches(string currentProjectPath, string targetProjectPath, HashSet<string> visited)
    {
        if (!visited.Add(currentProjectPath)) return false;
        if (!File.Exists(currentProjectPath)) return false;

        CocoaProjectFile project;
        try { project = CocoaProjectFile.Load(currentProjectPath); }
        catch { return false; }

        foreach (var reference in project.References)
        {
            var path = Path.IsPathRooted(reference)
                ? reference
                : Path.GetFullPath(Path.Combine(project.Directory, reference));
            if (!path.EndsWith(".coproj", StringComparison.OrdinalIgnoreCase)) continue;
            var full = NormalizeProjectPath(path);
            if (string.Equals(full, targetProjectPath, StringComparison.OrdinalIgnoreCase))
                return true;
            if (Reaches(full, targetProjectPath, visited))
                return true;
        }
        return false;
    }

    private static string NormalizeProjectPath(string path) => Path.GetFullPath(path);
}

/// <summary>多项目启动项目选择：显式启动项目优先，其次唯一可执行项目/当前活动文件所属项目。</summary>
public static class StartupProjectSelector
{
    public static CocoaProjectFile? Select(
        IReadOnlyList<CocoaProjectFile> projects,
        string? explicitStartupPath,
        string? activeFilePath,
        out string? info,
        out string? error)
    {
        info = null;
        error = null;

        if (!string.IsNullOrEmpty(explicitStartupPath))
        {
            var startup = projects.FirstOrDefault(p =>
                string.Equals(p.FilePath, explicitStartupPath, StringComparison.OrdinalIgnoreCase));
            if (startup is { Output: ProjectOutputFormat.Executable })
                return startup;
        }

        var executables = projects.Where(p => p.Output == ProjectOutputFormat.Executable).ToList();
        if (executables.Count == 0)
        {
            error = "解决方案中没有可执行项目";
            return null;
        }
        if (executables.Count == 1)
            return executables[0];

        if (!string.IsNullOrEmpty(activeFilePath))
        {
            var fullActive = Path.GetFullPath(activeFilePath);
            var activeProject = projects
                .Where(p => IsUnderDirectory(fullActive, p.Directory))
                .OrderByDescending(p => p.Directory.Length)
                .FirstOrDefault();
            if (activeProject is { Output: ProjectOutputFormat.Executable })
            {
                info = $"未设置启动项目，按当前文档启动：{activeProject.Name}";
                return activeProject;
            }
        }

        var names = string.Join("、", executables.Select(p => p.Name));
        error = $"解决方案有多个可执行项目（{names}）；请在解决方案资源管理器右键项目选择“设为启动项目”，或打开目标项目中的文件后重试";
        return null;
    }

    private static bool IsUnderDirectory(string filePath, string directory)
    {
        try
        {
            var dir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                      + Path.DirectorySeparatorChar;
            return filePath.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>输出路径/启动项目选择相关的纯逻辑辅助。</summary>
public static class ProjectLaunchHelper
{
    public static CodeBackend EffectiveBackend(CocoaProjectFile project)
        => project.Backend ?? ProjectBuildOptions.DefaultBackend;

    public static string GetOutputDirectory(CocoaProjectFile project, ProjectConfiguration configuration)
        => project.GetOutputDirectory(configuration, EffectiveBackend(project), project.Arch, project.DotnetRuntime);

    public static string GetExecutablePath(CocoaProjectFile project, ProjectConfiguration configuration)
        => Path.Combine(GetOutputDirectory(project, configuration),
            project.GetDefaultOutputFileName(project.TargetOs, EffectiveBackend(project)));
}
