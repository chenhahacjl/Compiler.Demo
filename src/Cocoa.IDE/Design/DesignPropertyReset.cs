namespace Cocoa.IDE.Design;

/// <summary>
/// R9.30：设计器属性重置纯逻辑。
/// 按控件类型恢复属性面板各属性的默认值（与 <see cref="DesignDocument.AddItem"/> 的初始默认一致）；
/// 重置单属性/布局属性/外观属性/全部属性/窗体根属性均保留控件名称、父容器、自定义类型与事件绑定。
/// </summary>
public static class DesignPropertyReset
{
    public static readonly IReadOnlyList<string> ItemPropertyNames = new[]
    {
        "Locked", "Left", "Top", "Width", "Height", "Margin",
        "MinWidth", "MaxWidth", "MinHeight", "MaxHeight", "Anchor", "Dock",
        "Background", "Foreground", "FontSize", "Text", "Header", "Items", "Rows", "Pages",
        "Columns", "CheckBoxes", "ReadOnly", "FlowDirection", "WrapContents", "Orientation",
        "SplitterDistance", "SplitterWidth", "Minimum", "Maximum", "Value", "IsInteger",
        "Nodes", "Checked", "Multiline", "PasswordChar", "MaxLength", "DialogResult",
        "ContextMenu", "ToolTip", "TabIndex", "Visible", "Enabled", "Focusable", "Command",
    };

    public static readonly IReadOnlyList<string> LayoutPropertyNames = new[]
    {
        "Left", "Top", "Width", "Height", "Margin",
        "MinWidth", "MaxWidth", "MinHeight", "MaxHeight", "Anchor", "Dock",
    };

    public static readonly IReadOnlyList<string> AppearancePropertyNames = new[]
    {
        "Background", "Foreground", "FontSize", "Visible", "Enabled", "ToolTip",
    };

    public static readonly IReadOnlyList<string> FormPropertyNames = new[]
    {
        "Title", "Width", "Height", "Padding", "Background",
    };

    public static bool CanResetItemProperty(string? propertyName)
        => !string.IsNullOrEmpty(propertyName) && ItemPropertyNames.Contains(propertyName);

    public static bool CanResetFormProperty(string? propertyName)
        => !string.IsNullOrEmpty(propertyName) && FormPropertyNames.Contains(propertyName);

    public static int DefaultWidth(DesignItemKind kind) => kind switch
    {
        DesignItemKind.TextBlock => 100,
        DesignItemKind.TextBox => 160,
        DesignItemKind.CheckBox => 100,
        DesignItemKind.RadioButton => 100,
        DesignItemKind.ComboBox => 160,
        DesignItemKind.ScrollViewer => 180,
        DesignItemKind.ListBox => 160,
        DesignItemKind.Panel => 260,
        DesignItemKind.GroupBox => 240,
        DesignItemKind.UserControl => 200,
        DesignItemKind.NumericUpDown => 120,
        DesignItemKind.ProgressBar => 200,
        DesignItemKind.Slider => 220,
        DesignItemKind.Separator => 220,
        DesignItemKind.TreeView => 180,
        DesignItemKind.TabControl => 360,
        DesignItemKind.ListView => 280,
        DesignItemKind.DataGridView => 300,
        DesignItemKind.MenuStrip => 320,
        DesignItemKind.ToolStrip => 240,
        DesignItemKind.StatusStrip => 320,
        DesignItemKind.FlowLayoutPanel => 320,
        DesignItemKind.SplitContainer => 360,
        DesignItemKind.ContextMenuStrip => 180,
        _ => 120,
    };

    public static int DefaultHeight(DesignItemKind kind) => kind switch
    {
        DesignItemKind.TextBlock => 18,
        DesignItemKind.TextBox => 24,
        DesignItemKind.CheckBox => 18,
        DesignItemKind.RadioButton => 18,
        DesignItemKind.ComboBox => 24,
        DesignItemKind.ScrollViewer => 120,
        DesignItemKind.ListBox => 100,
        DesignItemKind.Panel => 160,
        DesignItemKind.GroupBox => 160,
        DesignItemKind.UserControl => 120,
        DesignItemKind.NumericUpDown => 26,
        DesignItemKind.ProgressBar => 16,
        DesignItemKind.Slider => 22,
        DesignItemKind.Separator => 9,
        DesignItemKind.TreeView => 140,
        DesignItemKind.TabControl => 240,
        DesignItemKind.ListView => 160,
        DesignItemKind.DataGridView => 180,
        DesignItemKind.MenuStrip => 26,
        DesignItemKind.ToolStrip => 30,
        DesignItemKind.StatusStrip => 24,
        DesignItemKind.FlowLayoutPanel => 160,
        DesignItemKind.SplitContainer => 200,
        DesignItemKind.ContextMenuStrip => 104,
        _ => 28,
    };

    public static bool DefaultFocusable(DesignItemKind kind) => kind is not (
        DesignItemKind.Panel or DesignItemKind.GroupBox or DesignItemKind.UserControl
        or DesignItemKind.ProgressBar or DesignItemKind.Separator or DesignItemKind.TabControl
        or DesignItemKind.MenuStrip or DesignItemKind.StatusStrip or DesignItemKind.FlowLayoutPanel
        or DesignItemKind.SplitContainer or DesignItemKind.ContextMenuStrip);

    private static string DefaultText(DesignItemKind kind) => kind switch
    {
        DesignItemKind.TextBlock => "Label",
        DesignItemKind.TextBox => "",
        DesignItemKind.CheckBox => "Check",
        DesignItemKind.RadioButton => "Radio",
        DesignItemKind.ComboBox => "Alpha;Beta;Gamma",
        DesignItemKind.ScrollViewer => "scroll content",
        DesignItemKind.ListBox => "Alpha;Beta;Gamma",
        DesignItemKind.GroupBox => "Group",
        DesignItemKind.Slider => "Slider",
        DesignItemKind.TreeView => "Root;>Child;>>Leaf;>Child2;Second",
        DesignItemKind.TabControl => "Tab 1;Tab 2",
        DesignItemKind.ListView => "Alpha|1;Beta|2;Gamma|3",
        DesignItemKind.DataGridView => "1|Alpha|Ready;2|Beta|Busy;3|Gamma|Ready",
        DesignItemKind.MenuStrip => "File;Edit;View;Help",
        DesignItemKind.ToolStrip => "New;Open;Save",
        DesignItemKind.StatusStrip => "Ready;Ln 1, Col 1",
        DesignItemKind.ContextMenuStrip => "Cut;Copy;Paste",
        DesignItemKind.Button => "Button",
        _ => "",
    };

    /// <summary>重置单个控件属性；返回 false 表示该属性不支持重置（如 (Name)/Parent/未知名称）。</summary>
    public static bool ResetItemProperty(DesignDocument doc, DesignItem item, string? propertyName)
    {
        if (doc == null || item == null || string.IsNullOrWhiteSpace(propertyName)) return false;
        var name = propertyName.Trim();
        switch (name)
        {
            case "Locked":
                item.IsLocked = false;
                return true;
            case "Left":
                item.Left = item.Parent?.ContentOrigin.X ?? 0;
                return true;
            case "Top":
                item.Top = item.Parent?.ContentOrigin.Y ?? 0;
                return true;
            case "Width":
                item.Width = DefaultWidth(item.Kind);
                return true;
            case "Height":
                item.Height = DefaultHeight(item.Kind);
                return true;
            case "Margin":
                item.MarginLeft = item.MarginTop = item.MarginRight = item.MarginBottom = 0;
                return true;
            case "MinWidth":
                item.MinWidth = 0;
                return true;
            case "MaxWidth":
                item.MaxWidth = 0;
                return true;
            case "MinHeight":
                item.MinHeight = 0;
                return true;
            case "MaxHeight":
                item.MaxHeight = 0;
                return true;
            case "Anchor":
                item.Anchor = 5;
                return true;
            case "Dock":
                item.Dock = DesignDockStyle.None;
                return true;
            case "Background":
                item.Background = 0;
                return true;
            case "Foreground":
                item.Foreground = 0;
                return true;
            case "FontSize":
                item.FontSize = 0;
                return true;
            case "Text":
                item.Text = DefaultText(item.Kind);
                return true;
            case "Header":
                if (item.Kind != DesignItemKind.GroupBox) return false;
                item.Text = "Group";
                return true;
            case "Items":
                switch (item.Kind)
                {
                    case DesignItemKind.ComboBox:
                    case DesignItemKind.ListBox:
                    case DesignItemKind.ListView:
                    case DesignItemKind.DataGridView:
                    case DesignItemKind.MenuStrip:
                    case DesignItemKind.ToolStrip:
                    case DesignItemKind.StatusStrip:
                    case DesignItemKind.ContextMenuStrip:
                        item.Text = DefaultText(item.Kind);
                        return true;
                    default:
                        return false;
                }
            case "Rows":
                if (item.Kind is not (DesignItemKind.ListView or DesignItemKind.DataGridView)) return false;
                item.Text = DefaultText(item.Kind);
                return true;
            case "Pages":
                if (item.Kind != DesignItemKind.TabControl) return false;
                item.Text = "Tab 1;Tab 2";
                return true;
            case "Columns":
                if (item.Kind == DesignItemKind.ListView)
                {
                    item.Columns = "Name;Value";
                    return true;
                }
                if (item.Kind == DesignItemKind.DataGridView)
                {
                    item.Columns = "ID;Name;Status";
                    return true;
                }
                return false;
            case "SelectedIndex":
                item.SelectedIndex = item.Kind is DesignItemKind.MenuStrip or DesignItemKind.ToolStrip
                    or DesignItemKind.StatusStrip or DesignItemKind.ContextMenuStrip
                    ? -1
                    : 0;
                return true;
            case "CheckBoxes":
                item.ListCheckBoxes = false;
                return true;
            case "ReadOnly":
                item.ReadOnly = false;
                return true;
            case "FlowDirection":
                item.FlowDirection = DesignFlowDirection.LeftToRight;
                return true;
            case "WrapContents":
                item.WrapContents = true;
                return true;
            case "Orientation":
                if (item.Kind != DesignItemKind.SplitContainer) return false;
                item.SplitVertical = true;
                return true;
            case "SplitterDistance":
                if (item.Kind != DesignItemKind.SplitContainer) return false;
                item.SplitterDistance = 100;
                return true;
            case "SplitterWidth":
                if (item.Kind != DesignItemKind.SplitContainer) return false;
                item.SplitterWidth = 4;
                return true;
            case "Minimum":
                if (item.Kind is not (DesignItemKind.NumericUpDown or DesignItemKind.Slider)) return false;
                item.Minimum = 0;
                return true;
            case "Maximum":
                if (item.Kind == DesignItemKind.NumericUpDown)
                {
                    item.Maximum = 100;
                    return true;
                }
                if (item.Kind is DesignItemKind.Slider or DesignItemKind.ProgressBar)
                {
                    item.Maximum = 1;
                    return true;
                }
                return false;
            case "Value":
                if (item.Kind == DesignItemKind.NumericUpDown)
                {
                    item.Value = 0;
                    return true;
                }
                if (item.Kind is DesignItemKind.Slider or DesignItemKind.ProgressBar)
                {
                    item.Value = 0.5;
                    return true;
                }
                return false;
            case "IsInteger":
                if (item.Kind != DesignItemKind.Slider) return false;
                item.IsInteger = false;
                return true;
            case "Nodes":
                if (item.Kind != DesignItemKind.TreeView) return false;
                item.Text = DefaultText(DesignItemKind.TreeView);
                return true;
            case "Checked":
                item.Checked = false;
                return true;
            case "Multiline":
                if (item.Kind != DesignItemKind.TextBox) return false;
                item.Multiline = false;
                return true;
            case "PasswordChar":
                if (item.Kind != DesignItemKind.TextBox) return false;
                item.PasswordChar = "";
                return true;
            case "MaxLength":
                if (item.Kind != DesignItemKind.TextBox) return false;
                item.MaxLength = 128;
                return true;
            case "DialogResult":
                if (item.Kind != DesignItemKind.Button) return false;
                item.DialogResult = "None";
                return true;
            case "ContextMenu":
                item.ContextMenuName = "";
                return true;
            case "ToolTip":
                item.ToolTip = "";
                return true;
            case "TabIndex":
                item.TabIndex = 0;
                item.TabIndexSet = false;
                return true;
            case "Visible":
                item.Visible = true;
                return true;
            case "Enabled":
                item.Enabled = true;
                return true;
            case "Focusable":
                item.Focusable = DefaultFocusable(item.Kind);
                return true;
            case "Command":
                item.Command = "";
                return true;
            default:
                return false;
        }
    }

    public static bool ResetAllItemProperties(DesignDocument doc, DesignItem item)
    {
        if (doc == null || item == null) return false;
        var recognized = false;
        foreach (var name in ItemPropertyNames)
            recognized |= ResetItemProperty(doc, item, name);
        return recognized;
    }

    public static bool ResetLayoutProperties(DesignDocument doc, DesignItem item)
    {
        if (doc == null || item == null) return false;
        var recognized = false;
        foreach (var name in LayoutPropertyNames)
            recognized |= ResetItemProperty(doc, item, name);
        return recognized;
    }

    public static bool ResetAppearanceProperties(DesignDocument doc, DesignItem item)
    {
        if (doc == null || item == null) return false;
        var recognized = false;
        foreach (var name in AppearancePropertyNames)
            recognized |= ResetItemProperty(doc, item, name);
        return recognized;
    }

    public static bool ResetFormProperty(DesignDocument doc, string? propertyName)
    {
        if (doc == null || string.IsNullOrWhiteSpace(propertyName)) return false;
        switch (propertyName.Trim())
        {
            case "Title":
                doc.Title = doc.IsUserControl ? doc.ClassName : (string.IsNullOrWhiteSpace(doc.ClassName) ? "Form1" : doc.ClassName);
                return true;
            case "Width":
                doc.Width = 640;
                return true;
            case "Height":
                doc.Height = 480;
                return true;
            case "Padding":
                doc.Padding = 0;
                return true;
            case "Background":
                doc.Background = 0;
                return true;
            default:
                return false;
        }
    }

    public static bool ResetAllFormProperties(DesignDocument doc)
    {
        if (doc == null) return false;
        var recognized = false;
        foreach (var name in FormPropertyNames)
            recognized |= ResetFormProperty(doc, name);
        return recognized;
    }
}
