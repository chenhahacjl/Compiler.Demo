namespace Cocoa.IDE.Toolbar;

/// <summary>R9.26：内置工具栏项定义（默认显隐与顺序；隐藏项可在“自定义工具栏”中启用）。</summary>
public static class ToolbarDefaults
{
    public static IReadOnlyList<ToolbarItemDefinition> CreateBuiltIns()
    {
        var items = new List<ToolbarItemDefinition>();

        void Add(
            string id,
            string title,
            ToolbarItemKind kind,
            string group,
            string tooltip,
            string? iconKey = null,
            string? commandId = null,
            bool visible = true)
        {
            items.Add(new ToolbarItemDefinition(
                id,
                title,
                kind,
                group,
                tooltip,
                iconKey,
                commandId ?? id,
                items.Count,
                visible));
        }

        // 文件
        Add("newproject", "新建项目", ToolbarItemKind.Button, "文件", "新建项目 (Ctrl+Shift+N)", "NewProject", "NewProject");
        Add("openfile", "打开文件", ToolbarItemKind.Button, "文件", "打开文件 (Ctrl+O)", "OpenFile", "OpenFile");
        Add("opensolution", "打开解决方案", ToolbarItemKind.Button, "文件", "打开解决方案 (Ctrl+Shift+O)", "OpenSolution", "OpenSolutionPicker");
        Add("save", "保存", ToolbarItemKind.Button, "文件", "保存 (Ctrl+S)", "Save", "Save", visible: false);
        Add("saveall", "全部保存", ToolbarItemKind.Button, "文件", "全部保存 (Ctrl+Shift+S)", "SaveAll", "SaveAll", visible: false);

        // 历史 / 剪贴板
        Add("undo", "撤销", ToolbarItemKind.Button, "历史", "撤销 (Ctrl+Z)", "Undo", "Undo");
        Add("redo", "重做", ToolbarItemKind.Button, "历史", "重做 (Ctrl+Y)", "Redo", "Redo");
        Add("cut", "剪切", ToolbarItemKind.Button, "剪贴", "剪切 (Ctrl+X)", "Cut", "Cut");
        Add("copy", "复制", ToolbarItemKind.Button, "剪贴", "复制 (Ctrl+C)", "Copy", "Copy");
        Add("paste", "粘贴", ToolbarItemKind.Button, "剪贴", "粘贴 (Ctrl+V)", "Paste", "Paste");

        // 生成 / 调试
        Add("build", "生成", ToolbarItemKind.Button, "生成", "生成 (F6)", "Build", "Build");
        Add("rebuild", "重新生成", ToolbarItemKind.Button, "生成", "重新生成", "Rebuild", "Rebuild", visible: false);
        Add("clean", "清理", ToolbarItemKind.Button, "生成", "清理生成输出", "Clean", "Clean", visible: false);
        Add("run", "运行", ToolbarItemKind.Button, "生成", "运行 (Ctrl+F5)", "Run", "Run");
        Add("debug", "调试", ToolbarItemKind.Button, "生成", "调试 (F5)", "Debug", "DebugStart");
        Add("stop", "停止", ToolbarItemKind.Button, "生成", "停止运行/调试", "Stop", "Stop");
        Add("bookmark", "切换书签", ToolbarItemKind.Button, "调试", "切换书签 (Ctrl+F2)", "Bookmark", "ToggleBookmark", visible: false);
        Add("breakpoint", "切换断点", ToolbarItemKind.Button, "调试", "切换断点 (F9)", "Breakpoint", "ToggleBreakpoint", visible: false);
        Add("designer", "代码 ⇄ 设计器", ToolbarItemKind.Button, "视图", "代码 ⇄ 设计器 (F7)", "Form", "ToggleDesigner", visible: false);

        // 搜索 / 配置
        Add("findinfiles", "在文件中查找", ToolbarItemKind.Button, "搜索", "在文件中查找 (Ctrl+Shift+F)", "Find", "FindInFiles", visible: false);
        Add("quickopen", "快速打开", ToolbarItemKind.Button, "搜索", "快速打开 (Ctrl+P)", "QuickOpen", "QuickOpen", visible: false);
        Add("config", "配置:", ToolbarItemKind.BuildConfiguration, "配置", "生成配置");
        Add("startargs", "启动参数…", ToolbarItemKind.Text, "配置", "编辑启动项目命令行参数", null, "startargs");

        return items;
    }
}
