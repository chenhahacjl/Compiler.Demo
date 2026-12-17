namespace Cocoa.IDE.Models;

/// <summary>
/// R9.28：编辑器会话快照（写入 settings.json 的 IdeSettings.EditorSession）。
/// 记录上次打开的解决方案/项目、各标签组及其标签页顺序、预览状态与光标位置。
/// </summary>
public sealed class EditorSessionState
{
    public int Version { get; set; } = 1;

    /// <summary>上次加载的解决方案或项目文件路径（恢复时若仍存在则重新打开）。</summary>
    public string? SolutionPath { get; set; }

    /// <summary>上次活动的标签组 Id（找不到时回退到第一个组）。</summary>
    public string? ActiveGroupId { get; set; }

    public List<EditorSessionGroup> Groups { get; set; } = new();

    /// <summary>是否没有可恢复的标签（仍可能有 SolutionPath）。</summary>
    public bool IsEmpty => Groups == null || Groups.Count == 0 ||
                           Groups.All(g => g == null || g.Tabs == null || g.Tabs.Count == 0);
}

/// <summary>会话中的一个标签组。</summary>
public sealed class EditorSessionGroup
{
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";

    /// <summary>该组活动标签在 Tabs 中的索引（-1 表示无）。</summary>
    public int ActiveTabIndex { get; set; } = -1;

    public List<EditorSessionTab> Tabs { get; set; } = new();
}

/// <summary>会话中的一个标签页。</summary>
public sealed class EditorSessionTab
{
    public string FilePath { get; set; } = "";

    public bool IsDesigner { get; set; }

    public bool IsPreview { get; set; }

    public int CursorLine { get; set; } = 1;

    public int CursorColumn { get; set; } = 1;
}
