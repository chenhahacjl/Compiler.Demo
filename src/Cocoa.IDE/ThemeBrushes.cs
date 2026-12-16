using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Cocoa.IDE;

/// <summary>IDE 统一尺寸/字号/间距令牌（XAML 与代码构建界面共用同一套规范）。</summary>
public static class IdeMetrics
{
    public const double CaptionFontSize = 11;
    public const double BodyFontSize = 12;
    public const double SectionFontSize = 14;
    public const double TitleFontSize = 18;
    public const double ControlHeight = 26;
    public const double CompactHeight = 24;
    public const double ToolbarButtonSize = 26;
    public const double PanelHeaderHeight = 28;
    public const double DialogPadding = 16;
    public const double DialogButtonMinWidth = 88;
    public const double RowSpacing = 8;
    public const double SectionSpacing = 12;
}

/// <summary>M6：从应用主题资源取画刷（代码构建的对话框/设计器用），取不到时回退统一调色板。</summary>
public static class ThemeBrushes
{
    private static readonly Dictionary<string, string> Fallbacks = new()
    {
        ["ChromeBrush"] = "#2D2D30",
        ["PanelBrush"] = "#252526",
        ["PanelHeaderBrush"] = "#333337",
        ["SeparatorBrush"] = "#3F3F46",
        ["TextBrush"] = "#D4D4D4",
        ["SubtleTextBrush"] = "#9A9A9A",
        ["EditorBackgroundBrush"] = "#1E1E1E",
        ["EditorForegroundBrush"] = "#D4D4D4",
        ["AccentBrush"] = "#007ACC",
        ["AccentHoverBrush"] = "#1C97EA",
        ["AccentPressedBrush"] = "#006CAC",
        ["ErrorBrush"] = "#F48771",
        ["StatusBarBrush"] = "#007ACC",
        ["StatusBarTextBrush"] = "#FFFFFF",
        ["IdentifierBrush"] = "#9CDCFE",
        ["TypeBrush"] = "#4EC9B0",
        ["TabActiveBrush"] = "#1E1E1E",
        ["TabInactiveBrush"] = "#2D2D30",
        ["TabHoverBrush"] = "#3E3E42",
        ["TabActiveTextBrush"] = "#FFFFFF",
        ["InspectorRowHoverBrush"] = "#2A2D2E",
        ["InspectorSelectedBrush"] = "#35507A",
        ["InspectorSelectedHoverBrush"] = "#3F5E8A",
        ["SelectedTextBrush"] = "#FFFFFF",
        ["InspectorLockedBrush"] = "#FFD166",
        ["EmptyStateTextBrush"] = "#6E6E6E",
    };

    public static IBrush Brush(string key, string fallback)
    {
        if (Application.Current is { } app &&
            app.TryFindResource(key, out var value) &&
            value is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Color.Parse(fallback));
    }

    public static IBrush Brush(string key) => Brush(key, Fallbacks.TryGetValue(key, out var fallback) ? fallback : "#FF00FF");

    /// <summary>把控件属性绑定到主题动态资源（代码构建界面随深/浅色主题即时切换）。</summary>
    public static void Bind(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        target.Bind(property, new DynamicResourceExtension(key));
    }
}
