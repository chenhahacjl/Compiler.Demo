namespace Cocoa.IDE.Keybindings;

/// <summary>R9.27：内置可自定义键位（默认值与菜单/编辑器现有快捷键一致）。</summary>
public static class KeybindingDefaults
{
    public static IReadOnlyList<KeybindingDefinition> CreateBuiltIns() => new List<KeybindingDefinition>
    {
        // 文件
        new("file.newproject", "新建项目", "Ctrl+Shift+N", "文件"),
        new("file.openfile", "打开文件", "Ctrl+O", "文件"),
        new("file.opensolution", "打开解决方案", "Ctrl+Shift+O", "文件"),
        new("file.save", "保存", "Ctrl+S", "文件"),
        new("file.saveall", "全部保存", "Ctrl+Shift+S", "文件"),
        new("file.closetab", "关闭标签页", "Ctrl+W", "文件"),

        // 编辑 / 导航
        new("edit.find", "查找", "Ctrl+F", "编辑"),
        new("edit.findinfiles", "在文件中查找", "Ctrl+Shift+F", "编辑"),
        new("edit.replaceinfiles", "在文件中替换", "Ctrl+Shift+H", "编辑"),
        new("edit.quickopen", "快速打开", "Ctrl+P", "编辑"),
        new("edit.quickopen.alt", "快速打开（备选）", "Ctrl+Shift+P", "编辑"),
        new("edit.gotoline", "转到行", "Ctrl+G", "编辑"),
        new("nav.back", "向后导航", "Alt+Left", "导航"),
        new("nav.forward", "向前导航", "Alt+Right", "导航"),
        new("edit.complete", "代码补全", "Ctrl+Space", "编辑"),
        new("edit.gotodefinition", "转到定义", "F12", "编辑"),
        new("edit.peekdefinition", "查看定义 (Peek)", "Alt+F12", "编辑"),
        new("edit.findreferences", "查找所有引用", "Shift+F12", "编辑"),
        new("edit.renamesymbol", "重命名符号", "Ctrl+R", "编辑"),
        new("edit.commentselection", "注释选中行", "Ctrl+K,C", "编辑"),
        new("edit.uncommentselection", "取消注释选中行", "Ctrl+K,U", "编辑"),
        new("edit.formatdocument", "格式化文档", "Ctrl+K,D", "编辑"),
        new("edit.togglebookmark", "切换书签", "Ctrl+F2", "书签"),
        new("edit.nextbookmark", "下一个书签", "F2", "书签"),
        new("edit.previousbookmark", "上一个书签", "Shift+F2", "书签"),

        // 生成 / 调试
        new("build.build", "生成", "F6", "生成"),
        new("build.run", "运行(不调试)", "Ctrl+F5", "生成"),
        new("debug.start", "开始调试", "F5", "调试"),
        new("debug.stepover", "逐过程", "F10", "调试"),
        new("debug.stepinto", "逐语句", "F11", "调试"),
        new("debug.stepout", "跳出", "Shift+F11", "调试"),
        new("debug.togglebreakpoint", "切换断点", "F9", "调试"),

        // 视图
        new("view.toggledesigner", "代码 ⇄ 设计器", "F7", "视图"),
    };
}
