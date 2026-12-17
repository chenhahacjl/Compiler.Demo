namespace Cocoa.IDE.Models;

/// <summary>M6：IDE 持久化设置（%LOCALAPPDATA%\Cocoa\IDE\settings.json）。</summary>
public sealed class IdeSettings
{
    /// <summary>"Dark" / "Light"。</summary>
    public string ThemeVariant { get; set; } = "Dark";

    public string EditorFontFamily { get; set; } = "Cascadia Code, Consolas, Courier New";

    public double EditorFontSize { get; set; } = 14;

    /// <summary>启动时是否弹出「最近/固定项目」窗口。</summary>
    public bool ShowStartDialog { get; set; } = true;

    /// <summary>当前生成配置："Debug" / "Release"（工具栏配置下拉与构建/运行共用）。</summary>
    public string BuildConfiguration { get; set; } = "Debug";

    /// <summary>各解决方案/项目记住的启动项目路径（解决方案或项目文件路径 → 项目文件路径）。</summary>
    public Dictionary<string, string> StartupProjects { get; set; } = new();

    public List<RecentEntry> RecentProjects { get; set; } = new();

    public List<RecentEntry> RecentFiles { get; set; } = new();

    /// <summary>R9.25：自研停靠外壳布局（工具窗口所在侧/顺序/显隐/活动页签与四侧尺寸）。</summary>
    public Docking.DockLayoutState DockLayout { get; set; } = new();

    /// <summary>R9.26：可扩展工具栏布局（显隐/排序）与自定义外部工具命令。</summary>
    public Toolbar.ToolbarState Toolbar { get; set; } = new();

    /// <summary>R9.27：可自定义键位覆盖（命令 id → 快捷键；空字符串表示禁用）。</summary>
    public Keybindings.KeybindingState Keybindings { get; set; } = new();

    /// <summary>R9.28：上次编辑器会话（解决方案路径、标签组/标签顺序、预览状态与光标位置）。</summary>
    public EditorSessionState EditorSession { get; set; } = new();

    /// <summary>R9.29：全局查找/替换历史（最近 20 条）。</summary>
    public SearchHistory SearchHistory { get; set; } = new();
}

/// <summary>最近打开的解决方案/项目/文件（弹窗与「文件 → 最近」共用）。</summary>
public sealed class RecentEntry
{
    public string Path { get; set; } = "";

    public bool Pinned { get; set; }

    public DateTime LastOpenedUtc { get; set; } = DateTime.UtcNow;
}
