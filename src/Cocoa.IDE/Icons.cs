using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Cocoa.IDE;

/// <summary>内置矢量图标（24x24 填充路径），无外部资源、随主题/前景色渲染。</summary>
public static class Icons
{
    // 单闭合填充形状，避免多子路径填充异常
    public const string Solution = "M12 2 22 12 12 22 2 12Z";
    public const string Project = "M3 4H11L13 7H21V20H3Z";
    public const string Folder = "M3 5H10L12 8H21V19H3Z";
    public const string Reference = "M4 4H20V20H4Z";
    public const string File = "M6 2H15L20 7V22H6Z";

    // 窗体：带标题栏和两行内容的窗口（F0 = EvenOdd，内框挖空）。
    public const string Form =
        "F0 M3 3H21V21H3Z M5 8H19V19H5Z M7 10H11V12H7Z M7 15H17V17H7Z";

    // UserControl：窗口框 + 两块内部子控件（复合控件）。
    public const string UserControl =
        "F0 M3 3H21V21H3Z M5 5H19V19H5Z M7 7H11V11H7Z M13 13H17V17H13Z";

    private static readonly Dictionary<string, Geometry> Cache = new();

    // ── 工具栏 / 面板动作图标（24×24 单色矢量，随前景色/主题渲染）──
    public static readonly Geometry NewProject = Get("F1 M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z");
    public static readonly Geometry OpenFile = Get("F1 M20 6h-8l-2-2H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2zm0 12H4V8h16v10z");
    public static readonly Geometry OpenSolution = Get("F1 M10 4H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z");
    public static readonly Geometry Undo = Get("F1 M12.5 8c-2.65 0-5.05.99-6.9 2.6L2 7v9h9l-3.62-3.62c1.39-1.16 3.16-1.88 5.12-1.88 3.54 0 6.55 2.31 7.6 5.5l2.37-.78C21.08 11.03 17.15 8 12.5 8z");
    public static readonly Geometry Redo = Get("F1 M18.4 10.6C16.55 8.99 14.15 8 11.5 8c-4.65 0-8.58 3.03-9.96 7.22L3.9 16c1.05-3.19 4.05-5.5 7.6-5.5 1.95 0 3.73.72 5.12 1.88L13 16h9V7l-3.6 3.6z");
    public static readonly Geometry Cut = Get("F1 M9.64 7.64c.23-.5.36-1.05.36-1.64 0-2.21-1.79-4-4-4S2 3.79 2 6s1.79 4 4 4c.59 0 1.14-.13 1.64-.36L10 12l-2.36 2.36C7.14 14.13 6.59 14 6 14c-2.21 0-4 1.79-4 4s1.79 4 4 4 4-1.79 4-4c0-.59-.13-1.14-.36-1.64L12 14l7 7h3v-1L9.64 7.64zM6 8c-1.1 0-2-.89-2-2s.9-2 2-2 2 .89 2 2-.9 2-2 2zm0 12c-1.1 0-2-.89-2-2s.9-2 2-2 2 .89 2 2-.9 2-2 2zm6-7.5c-.28 0-.5-.22-.5-.5s.22-.5.5-.5.5.22.5.5-.22.5-.5.5zM19 3l-6 6 2 2 7-7V3z");
    public static readonly Geometry Copy = Get("F1 M16 1H4c-1.1 0-2 .9-2 2v14h2V3h12V1zm3 4H8c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm0 16H8V7h11v14z");
    public static readonly Geometry Paste = Get("F1 M19 2h-4.18C14.4.84 13.3 0 12 0c-1.3 0-2.4.84-2.82 2H5c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm-7 0c.55 0 1 .45 1 1s-.45 1-1 1-1-.45-1-1 .45-1 1-1zm7 18H5V4h2v3h10V4h2v16z");
    public static readonly Geometry Build = Get("F1 M22.7 19l-9.1-9.1c.9-2.3.4-5-1.5-6.9-2-2-5-2.4-7.4-1.3L9 6 6 9 1.6 4.7C.4 7.1.9 10.1 2.9 12.1c1.9 1.9 4.6 2.4 6.9 1.5l9.1 9.1c.4.4 1 .4 1.4 0l2.3-2.3c.5-.4.5-1.1.1-1.4z");
    public static readonly Geometry Run = Get("F1 M8 5v14l11-7z");
    public static readonly Geometry Debug = Get("F1 M20 8h-2.81c-.45-.78-1.07-1.45-1.82-1.96L17 4.41 15.59 3l-2.17 2.17C12.96 5.06 12.49 5 12 5c-.49 0-.96.06-1.41.17L8.41 3 7 4.41l1.62 1.63C7.88 6.55 7.26 7.22 6.81 8H4v2h2.09c-.05.33-.09.66-.09 1v1H4v2h2v1c0 .34.04.67.09 1H4v2h2.81c1.04 1.79 2.97 3 5.19 3s4.15-1.21 5.19-3H20v-2h-2.09c.05-.33.09-.66.09-1v-1h2v-2h-2v-1c0-.34-.04-.67-.09-1H20V8zm-6 8h-4v-2h4v2zm0-4h-4v-2h4v2z");
    public static readonly Geometry Stop = Get("F1 M6 6h12v12H6z");
    public static readonly Geometry Save = Get("F1 M17 3H5c-1.11 0-2 .9-2 2v14c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V7l-4-4zm-5 16c-1.66 0-3-1.34-3-3s1.34-3 3-3 3 1.34 3 3-1.34 3-3 3zm3-10H5V5h10v4z");
    public static readonly Geometry SaveAll = Get("F1 M18 7l-1.41-1.41-6.34 6.34 1.41 1.41L18 7zm4.24-1.41L11.66 16.17 7.48 12l-1.41 1.41L11.66 19l12-12-1.42-1.41zM.41 13.41L6 19l1.41-1.41L1.83 12 .41 13.41z");
    public static readonly Geometry Clean = Get("F1 M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z");
    public static readonly Geometry Find = Get("F1 M15.5 14h-.79l-.28-.27C15.41 12.59 16 11.11 16 9.5 16 5.91 13.09 3 9.5 3S3 5.91 3 9.5 5.91 16 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z");
    public static readonly Geometry QuickOpen = Get("F1 M7 2v11h3v9l7-12h-4l4-8z");
    public static readonly Geometry Bookmark = Get("F1 M17 3H7c-1.1 0-2 .9-2 2v16l7-3 7 3V5c0-1.1-.9-2-2-2z");
    public static readonly Geometry Breakpoint = Get("F0 M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 13c-1.66 0-3-1.34-3-3s1.34-3 3-3 3 1.34 3 3-1.34 3-3 3z");
    public static readonly Geometry Refresh = Get("F1 M17.65 6.35C16.2 4.9 14.21 4 12 4c-4.42 0-7.99 3.58-8 8s3.58 8 8 8c3.73 0 6.84-2.55 7.73-6h-2.08c-.82 2.33-3.04 4-5.65 4-3.31 0-6-2.69-6-6s2.69-6 6-6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z");
    public static readonly Geometry CollapseAll = Get("F1 M16.59 8.59L12 13.17 7.41 8.59 6 10l6 6 6-6z");
    public static readonly Geometry Sync = Get("F1 M6.99 11L3 15l3.99 4v-3H14v-2H6.99v-3zM21 9l-3.99-4v3H10v2h7.01v3L21 9z");
    public static readonly Geometry ShowAllFiles = Get("F1 M12 4.5C7 4.5 2.73 7.61 1 12c1.73 4.39 6 7.5 11 7.5s9.27-3.11 11-7.5c-1.73-4.39-6-7.5-11-7.5zM12 17c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5zm0-8c-1.66 0-3 1.34-3 3s1.34 3 3 3 3-1.34 3-3-1.34-3-3-3z");
    public static readonly Geometry Info = Get("F1 M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z");

    public static Geometry Get(string data)
    {
        if (Cache.TryGetValue(data, out var geometry)) return geometry;
        geometry = Geometry.Parse(data);
        Cache[data] = geometry;
        return geometry;
    }

    /// <summary>按当前主题取色（深色/浅色两套，保证浅色下图标可见）。</summary>
    private static bool IsLight => Application.Current?.ActualThemeVariant == ThemeVariant.Light;

    private static IBrush B(string dark, string light) => new SolidColorBrush(Color.Parse(IsLight ? light : dark));

    /// <summary>模板种类 →（图标, 强调色）。</summary>
    public static (Geometry Geometry, IBrush Brush) ForTemplate(string templateKey) => templateKey switch
    {
        "console" => (Get(Project), B("#4EC9B0", "#267F99")),
        "ui" => (Get(Form), B("#4C9AFF", "#0066CC")),
        "library" => (Get(Project), B("#DCDCAA", "#8A6D1B")),
        "cocoa" => (Get(Project), B("#E37933", "#B85C00")),
        "solution" => (Get(Solution), B("#007ACC", "#007ACC")),
        _ => (Get(File), B("#CCCCCC", "#555555")),
    };

    /// <summary>窗体节点（`X.co` 且同目录存在 `X.Design.co`）→ 窗口图标。</summary>
    public static (Geometry Geometry, IBrush Brush) ForForm() =>
        (Get(Form), B("#E37933", "#B85C00"));

    /// <summary>UserControl 节点（`X.co` 声明 extends UserControl 且有 `X.Design.co`）→ 蓝色复合控件图标。</summary>
    public static (Geometry Geometry, IBrush Brush) ForUserControl() =>
        (Get(UserControl), B("#4C9AFF", "#0066CC"));

    /// <summary>树节点种类 →（图标, 强调色）；源文件按扩展名区色。</summary>
    public static (Geometry Geometry, IBrush Brush) ForNode(ViewModels.NodeKind kind, string name)
    {
        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        return kind switch
        {
            ViewModels.NodeKind.Solution => (Get(Solution), B("#007ACC", "#007ACC")),
            ViewModels.NodeKind.Project => (Get(Project), B("#DCDCAA", "#8A6D1B")),
            ViewModels.NodeKind.Folder => (Get(Folder), B("#DCDCAA", "#8A6D1B")),
            ViewModels.NodeKind.Dependencies => (Get(Folder), B("#AAAAAA", "#777777")),
            ViewModels.NodeKind.Reference => (Get(Reference), B("#4EC9B0", "#267F99")),
            // 设计器生成文件与普通源码区分（VS 的 Designer.cs 同款思路）。
            _ when name.EndsWith(".Design.co", StringComparison.OrdinalIgnoreCase) =>
                (Get(File), B("#C586C0", "#AF00DB")),
            _ => ext switch
            {
                ".co" => (Get(File), B("#E37933", "#B85C00")),
                _ => (Get(File), B("#CCCCCC", "#555555")),
            },
        };
    }
}
