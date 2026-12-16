namespace Cocoa.IDE.Design;

public enum DesignPropertySortMode
{
    Category,
    Alphabetical,
    Original,
}

/// <summary>设计器属性面板分类与搜索规则（纯逻辑）。</summary>
public static class DesignPropertyCatalog
{
    public static readonly string[] CategoryOrder = { "设计", "布局", "外观", "行为", "数据", "其他" };

    public static string GetCategory(string? propertyName) => propertyName switch
    {
        "(Name)" or "Locked" or "Parent" => "设计",
        "Left" or "Top" or "Width" or "Height" or "Margin" or "MinWidth" or "MaxWidth"
            or "MinHeight" or "MaxHeight" or "Anchor" or "Dock" or "Padding" or "TabIndex" => "布局",
        "Background" or "Foreground" or "FontSize" or "Text" or "Header" or "Title" => "外观",
        "Visible" or "Enabled" or "Focusable" or "Checked" or "ReadOnly" or "Multiline"
            or "PasswordChar" or "MaxLength" or "DialogResult" or "ContextMenu" or "ToolTip" => "行为",
        "Items" or "SelectedIndex" or "TabPages" or "Pages" or "Columns" or "Rows" or "Nodes"
            or "Minimum" or "Maximum" or "Value" or "IsInteger" or "FlowDirection" or "WrapContents"
            or "Orientation" or "SplitterDistance" or "SplitterWidth" or "CheckBoxes" => "数据",
        _ => "其他",
    };

    public static bool Matches(string? name, string? description, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        if (!string.IsNullOrEmpty(name) && name!.Contains(q, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrEmpty(description) && description!.Contains(q, StringComparison.OrdinalIgnoreCase))
            return true;
        return GetCategory(name).Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    public static DesignPropertySortMode NextMode(DesignPropertySortMode mode) => mode switch
    {
        DesignPropertySortMode.Category => DesignPropertySortMode.Alphabetical,
        DesignPropertySortMode.Alphabetical => DesignPropertySortMode.Original,
        _ => DesignPropertySortMode.Category,
    };

    public static string ModeLabel(DesignPropertySortMode mode) => mode switch
    {
        DesignPropertySortMode.Category => "分类",
        DesignPropertySortMode.Alphabetical => "A-Z",
        _ => "原序",
    };
}
