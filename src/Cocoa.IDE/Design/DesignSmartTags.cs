using System.Globalization;

namespace Cocoa.IDE.Design;

public enum DesignSmartTagActionKind
{
    SetDock,
    SetAnchor,
    BringToFront,
    SendToBack,
    ToggleLock,
    CenterInParent,
    ResetLayout,
    ResetAllProperties,
    ResetAppearance,
}

/// <summary>R9.30：智能标记菜单项（纯数据，便于测试；Group 用于 UI 生成子菜单/分隔）。</summary>
public sealed record DesignSmartTagDescriptor(
    DesignSmartTagActionKind Kind,
    string Group,
    string Label,
    string Description,
    int Value = 0,
    bool IsChecked = false);

/// <summary>R9.30：设计器智能标记目录——根据选中控件状态生成停靠/锚定/顺序/锁定/重置等快捷操作。</summary>
public static class DesignSmartTagCatalog
{
    public static readonly IReadOnlyList<(string Label, int Value)> AnchorPresets = new[]
    {
        ("左上（默认）", 5),
        ("右上", 9),
        ("左下", 6),
        ("右下", 10),
        ("水平拉伸", 13),
        ("垂直拉伸", 7),
        ("四边拉伸", 15),
    };

    private static readonly (string Label, DesignDockStyle Dock)[] DockPresets =
    {
        ("无（自由定位）", DesignDockStyle.None),
        ("填满父容器", DesignDockStyle.Fill),
        ("顶部", DesignDockStyle.Top),
        ("底部", DesignDockStyle.Bottom),
        ("左侧", DesignDockStyle.Left),
        ("右侧", DesignDockStyle.Right),
    };

    public static IReadOnlyList<DesignSmartTagDescriptor> Build(DesignItem? item)
    {
        if (item == null) return Array.Empty<DesignSmartTagDescriptor>();

        var actions = new List<DesignSmartTagDescriptor>();
        foreach (var (label, dock) in DockPresets)
        {
            actions.Add(new DesignSmartTagDescriptor(
                DesignSmartTagActionKind.SetDock,
                "Dock",
                "停靠：" + label,
                "设置 Dock = " + dock,
                (int)dock,
                item.Dock == dock));
        }
        foreach (var (label, value) in AnchorPresets)
        {
            actions.Add(new DesignSmartTagDescriptor(
                DesignSmartTagActionKind.SetAnchor,
                "Anchor",
                "锚定：" + label,
                "设置 Anchor 边集合（位值 " + value + "）",
                value,
                item.Anchor == value));
        }

        actions.Add(new DesignSmartTagDescriptor(
            DesignSmartTagActionKind.CenterInParent, "布局", "在父容器中居中",
            "清除停靠并把控件居中到父容器 / 窗体客户区"));
        actions.Add(new DesignSmartTagDescriptor(
            DesignSmartTagActionKind.ResetLayout, "布局", "重置布局属性",
            "重置位置、尺寸、外边距、最小/最大尺寸、Dock 与 Anchor"));
        actions.Add(new DesignSmartTagDescriptor(
            DesignSmartTagActionKind.BringToFront, "顺序", "置于顶层", "把选中控件移到同级最前"));
        actions.Add(new DesignSmartTagDescriptor(
            DesignSmartTagActionKind.SendToBack, "顺序", "置于底层", "把选中控件移到同级最后"));
        actions.Add(new DesignSmartTagDescriptor(
            DesignSmartTagActionKind.ToggleLock, "行为",
            item.IsLocked ? "解锁控件" : "锁定控件",
            item.IsLocked ? "允许在画布上编辑该控件" : "禁止在画布上移动/缩放/删除该控件"));
        actions.Add(new DesignSmartTagDescriptor(
            DesignSmartTagActionKind.ResetAppearance, "重置", "重置外观属性",
            "重置字体、字号、前景/背景色与可见性等外观属性"));
        actions.Add(new DesignSmartTagDescriptor(
            DesignSmartTagActionKind.ResetAllProperties, "重置", "重置全部属性",
            "重置该控件所有可重置属性（保留名称、父容器与事件绑定）"));
        return actions;
    }

    /// <summary>在指定区域内居中控件（左上角整数坐标，结果不会超出区域左/上边界）。</summary>
    public static (int X, int Y) CenterPosition(double areaX, double areaY, double areaWidth, double areaHeight,
        int itemWidth, int itemHeight)
    {
        var x = (int)Math.Round(areaX + Math.Max(0, areaWidth - itemWidth) / 2.0);
        var y = (int)Math.Round(areaY + Math.Max(0, areaHeight - itemHeight) / 2.0);
        return (Math.Max((int)Math.Round(areaX), x), Math.Max((int)Math.Round(areaY), y));
    }
}

/// <summary>R9.30：工具箱拖放数据格式（文本前缀 + 控件类型 + 自定义 UserControl 类型）。</summary>
public static class DesignToolboxDrag
{
    public const string Prefix = "cocoa-designer-toolbox:";

    public static string Encode(DesignItemKind kind, string? customType = null)
        => Prefix + ((int)kind).ToString(CultureInfo.InvariantCulture) + "|" + (customType ?? "").Trim();

    public static bool TryDecode(string? text, out DesignItemKind kind, out string? customType)
    {
        kind = default;
        customType = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var rest = text[Prefix.Length..];
        var bar = rest.IndexOf('|');
        var numberText = bar >= 0 ? rest[..bar] : rest;
        var custom = bar >= 0 ? rest[(bar + 1)..].Trim() : "";
        if (!int.TryParse(numberText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return false;
        if (!Enum.IsDefined(typeof(DesignItemKind), value)) return false;
        kind = (DesignItemKind)value;
        customType = custom.Length > 0 ? custom : null;
        return true;
    }
}

/// <summary>R9.30：工具箱拖放到画布时的父容器判定与落点计算。</summary>
public static class DesignToolboxDrop
{
    /// <summary>找到落点所在的顶层容器（未锁定、可见且可容纳）；无则返回 null（窗体根）。</summary>
    public static DesignItem? FindDropParent(DesignDocument doc, double x, double y,
        Func<DesignItem, bool>? canContain = null)
    {
        if (doc == null) return null;
        DesignItem? best = null;
        var bestDepth = -1;
        var bestOrder = -1;
        for (var i = 0; i < doc.Count; i++)
        {
            var item = doc[i];
            if (!item.IsContainer || IsLockedOrAncestorLocked(item)) continue;
            if (canContain != null && !canContain(item)) continue;
            if (x < item.Left || x >= item.Left + item.Width || y < item.Top || y >= item.Top + item.Height)
                continue;
            var depth = doc.GetDepth(i);
            if (depth > bestDepth || (depth == bestDepth && i > bestOrder))
            {
                best = item;
                bestDepth = depth;
                bestOrder = i;
            }
        }
        return best;
    }

    private static bool IsLockedOrAncestorLocked(DesignItem item)
    {
        for (var current = item; current != null; current = current.Parent)
        {
            if (current.IsLocked) return true;
        }
        return false;
    }

    /// <summary>按落点居中放置新控件并钳制在父容器内容区/窗体客户区内。</summary>
    public static (int Left, int Top) ResolvePlacement(DesignDocument doc, DesignItem? parent,
        int width, int height, double dropX, double dropY)
    {
        double areaX = 0, areaY = 0;
        double areaWidth = doc?.Width ?? 640;
        double areaHeight = doc?.Height ?? 480;
        if (parent != null)
        {
            var origin = parent.ContentOrigin;
            areaX = origin.X;
            areaY = origin.Y;
            areaWidth = Math.Max(0, parent.Width - (origin.X - parent.Left));
            areaHeight = Math.Max(0, parent.Height - (origin.Y - parent.Top));
        }

        var maxLeft = Math.Max(areaX, areaX + areaWidth - width);
        var maxTop = Math.Max(areaY, areaY + areaHeight - height);
        var left = Math.Clamp((int)Math.Round(dropX - width / 2.0), (int)Math.Round(areaX), (int)Math.Round(maxLeft));
        var top = Math.Clamp((int)Math.Round(dropY - height / 2.0), (int)Math.Round(areaY), (int)Math.Round(maxTop));
        return (left, top);
    }
}
