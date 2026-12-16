using System;
using System.Collections.Generic;

namespace Cocoa.IDE.Design;

/// <summary>
/// 设计期布局计算：设计画布与 UserControl 合成预览共用，保证 Dock/Anchor/Padding/Margin/Min-Max 语义一致。
/// </summary>
public static class DesignLayout
{
    /// <summary>TabControl 的页签下标钳制到有效范围。</summary>
    public static int TabPageIndexFor(DesignItem tabControl, int pageIndex)
    {
        var count = DesignCodec.ParseTabPages(tabControl.Text).Count;
        return Math.Clamp(pageIndex, 0, Math.Max(0, count - 1));
    }

    /// <summary>控件是否位于其祖先 TabControl 的当前选中页（未选中的页在设计画布中隐藏）。</summary>
    public static bool IsItemVisibleInSelectedPage(DesignItem item)
    {
        var child = item;
        var parent = item.Parent;
        while (parent != null)
        {
            if (parent.Kind == DesignItemKind.TabControl)
            {
                var selected = TabPageIndexFor(parent, parent.SelectedIndex);
                var page = TabPageIndexFor(parent, child.TabPageIndex);
                if (page != selected) return false;
            }
            child = parent;
            parent = parent.Parent;
        }
        return true;
    }

    /// <summary>
    /// 计算画布上每个控件的显示矩形：DockStyle 按运行时 Canvas 规则重新排布，
    /// 停靠容器里的子控件随父容器的显示位置平移；Anchor 在设计期不改变位置。
    /// 返回值与 doc.Items 一一对应。rootWidth/rootHeight 为空时使用文档自身尺寸
    ///（UserControl 合成预览传入宿主实例尺寸，模拟运行时按实例大小布局）。
    /// </summary>
    public static List<(int X, int Y, int W, int H)> ComputeDisplayBounds(
        DesignDocument doc, int? rootWidth = null, int? rootHeight = null)
    {
        var bounds = new List<(int X, int Y, int W, int H)>(doc.Count);
        var pad = (int)Math.Round(doc.Padding);
        var rw = rootWidth ?? doc.Width;
        var rh = rootHeight ?? doc.Height;
        var rootContent = (X: pad, Y: pad, W: Math.Max(0, rw - pad * 2), H: Math.Max(0, rh - pad * 2));
        var rootDelta = (DX: pad, DY: pad);
        var contentRects = new Dictionary<DesignItem, (int X, int Y, int W, int H)>();
        var deltas = new Dictionary<DesignItem, (int DX, int DY)>();

        for (var i = 0; i < doc.Count; i++)
        {
            var item = doc[i];
            var parent = item.Parent != null && doc.IndexOf(item.Parent) >= 0 ? item.Parent : null;
            var content = parent == null
                ? rootContent
                : contentRects.TryGetValue(parent, out var cr) ? cr : rootContent;
            var delta = parent == null
                ? rootDelta
                : deltas.TryGetValue(parent, out var d) ? d : rootDelta;

            int x, y, w, h;
            if (item.Dock != DesignDockStyle.None)
            {
                switch (item.Dock)
                {
                    case DesignDockStyle.Top:
                        x = content.X; y = content.Y; w = content.W; h = item.Height;
                        content = (content.X, content.Y + h, content.W, Math.Max(0, content.H - h));
                        break;
                    case DesignDockStyle.Bottom:
                        h = item.Height;
                        x = content.X; y = content.Y + Math.Max(0, content.H - h); w = content.W;
                        content = (content.X, content.Y, content.W, Math.Max(0, content.H - h));
                        break;
                    case DesignDockStyle.Left:
                        x = content.X; y = content.Y; w = item.Width; h = content.H;
                        content = (content.X + w, content.Y, Math.Max(0, content.W - w), content.H);
                        break;
                    case DesignDockStyle.Right:
                        w = item.Width;
                        x = content.X + Math.Max(0, content.W - w); y = content.Y; h = content.H;
                        content = (content.X, content.Y, Math.Max(0, content.W - w), content.H);
                        break;
                    default: // Fill
                        x = content.X; y = content.Y; w = content.W; h = content.H;
                        break;
                }
                if (parent == null) rootContent = content;
                else contentRects[parent] = content;
            }
            else
            {
                x = item.Left + delta.DX;
                y = item.Top + delta.DY;
                w = item.Width;
                h = item.Height;

                // 默认锚定（Top|Left）由 Canvas 的 ArrangeIn 排布：外边距偏移 + Min/Max 尺寸限制。
                if (item.Anchor == 5)
                {
                    x += (int)Math.Round(item.MarginLeft);
                    y += (int)Math.Round(item.MarginTop);
                    if (item.MinWidth > 0 && w < item.MinWidth) w = (int)Math.Round(item.MinWidth);
                    if (item.MaxWidth > 0 && w > item.MaxWidth) w = (int)Math.Round(item.MaxWidth);
                    if (item.MinHeight > 0 && h < item.MinHeight) h = (int)Math.Round(item.MinHeight);
                    if (item.MaxHeight > 0 && h > item.MaxHeight) h = (int)Math.Round(item.MaxHeight);
                }
            }

            bounds.Add((x, y, w, h));
            deltas[item] = (x - item.Left, y - item.Top);
            if (item.Kind == DesignItemKind.GroupBox)
                contentRects[item] = (x + 8, y + 24, Math.Max(0, w - 16), Math.Max(0, h - 32));
            else if (item.Kind == DesignItemKind.TabControl)
                contentRects[item] = (x, y + 28, w, Math.Max(0, h - 28));
            else if (item.Kind is DesignItemKind.Panel or DesignItemKind.FlowLayoutPanel)
                contentRects[item] = (x, y, w, h);
        }
        return bounds;
    }
}
