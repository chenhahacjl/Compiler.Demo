using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Cocoa.IDE.Design;

/// <summary>
/// 设计器画布上的控件预览：按 System.UI 默认暗色主题（ImGuiStyle）近似绘制，
/// 让设计器里的外观尽量接近 exe 运行时的样子（颜色取自 ImGuiStyle 默认值）。
/// </summary>
public sealed class DesignItemPreview : Control
{
    private static readonly Color TextColor = Color.FromRgb(220, 220, 220);
    private static readonly Color DisabledTextColor = Color.FromRgb(130, 130, 130);
    private static readonly IBrush TextBrush = new SolidColorBrush(TextColor);
    private static readonly IBrush ButtonFill = new SolidColorBrush(Color.FromRgb(60, 60, 60));
    private static readonly IBrush FrameFill = new SolidColorBrush(Color.FromRgb(45, 45, 45));
    private static readonly IBrush CheckFill = new SolidColorBrush(Color.FromRgb(78, 201, 176));
    private static readonly IBrush ListSelectionFill = new SolidColorBrush(Color.FromRgb(53, 80, 122));
    private static readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.FromRgb(70, 70, 70)), 1);
    private static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 122, 204)), 2);
    private static readonly IPen HoverPen = new Pen(new SolidColorBrush(Color.FromRgb(127, 180, 255)), 1);
    private static readonly IBrush HoverTint = new SolidColorBrush(Color.FromArgb(28, 127, 180, 255));
    private static readonly IBrush PanelFill = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
    private static readonly IBrush GroupHeaderFill = new SolidColorBrush(Color.FromRgb(45, 45, 48));
    private static readonly IBrush UserControlFill = new SolidColorBrush(Color.FromRgb(38, 48, 62));
    private static readonly IPen UserControlPen = new Pen(new SolidColorBrush(Color.FromRgb(76, 154, 255)), 1);
    private static readonly IBrush DockAccent = new SolidColorBrush(Color.FromRgb(76, 154, 255));
    private static readonly IBrush AnchorBadgeBg = new SolidColorBrush(Color.FromArgb(200, 30, 30, 30));
    private static readonly IBrush AnchorDot = new SolidColorBrush(Color.FromRgb(255, 209, 102));
    private static readonly IPen ContainerPen = new Pen(
        new SolidColorBrush(Color.FromRgb(140, 140, 140)), 1, new DashStyle(new double[] { 3, 2 }, 0));
    private static readonly Typeface Face = new("Segoe UI");

    private readonly DesignItem _item;
    private readonly IBrush? _customBackground;
    private readonly IBrush? _customForeground;
    private readonly IBrush _textBrush;
    private readonly double _fontSize;
    private bool _selected;
    private bool _hovered;

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            InvalidateVisual();
        }
    }

    /// <summary>编辑模式下鼠标悬停高亮（像 VS 设计器的可放置反馈）。</summary>
    public bool IsHovered
    {
        get => _hovered;
        set
        {
            if (_hovered == value) return;
            _hovered = value;
            InvalidateVisual();
        }
    }

    public DesignItemPreview(DesignItem item)
    {
        _item = item;
        _customBackground = item.Background == 0 ? null : DesignColors.ToBrush(item.Background);
        _customForeground = item.Foreground == 0 ? null : DesignColors.ToBrush(item.Foreground);
        _fontSize = item.FontSize > 0 ? Math.Max(6, item.FontSize) : 13;

        if (!item.Enabled)
        {
            var c = item.Foreground != 0 ? DesignColors.ToColor(item.Foreground) : DisabledTextColor;
            _textBrush = new SolidColorBrush(Color.FromArgb(110, c.R, c.G, c.B));
        }
        else
        {
            _textBrush = _customForeground ?? TextBrush;
        }
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        var textBrush = _textBrush;

        switch (_item.Kind)
        {
            case DesignItemKind.Button:
                context.DrawRectangle(_customBackground ?? ButtonFill, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1));
                DrawText(context, _item.Text, TextAlignment.Center, w, h, 4, textBrush);
                break;

            case DesignItemKind.TextBox:
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1));
                DrawText(context, _item.Text, TextAlignment.Left, w, h, 6, textBrush);
                break;

            case DesignItemKind.TextBlock:
                if (_customBackground != null)
                    context.FillRectangle(_customBackground, new Rect(0, 0, w, h));
                DrawText(context, _item.Text, TextAlignment.Left, w, h, 0, textBrush);
                break;

            case DesignItemKind.CheckBox:
            {
                if (_customBackground != null)
                    context.FillRectangle(_customBackground, new Rect(0, 0, w, h));
                var boxTop = (h - 14) / 2;
                context.DrawRectangle(FrameFill, BorderPen, new Rect(0.5, boxTop, 14, 14));
                if (_item.Checked)
                    context.FillRectangle(CheckFill, new Rect(4, boxTop + 3.5, 7, 7));
                DrawText(context, _item.Text, TextAlignment.Left, w, h, 20, textBrush);
                break;
            }

            case DesignItemKind.RadioButton:
            {
                if (_customBackground != null)
                    context.FillRectangle(_customBackground, new Rect(0, 0, w, h));
                context.DrawEllipse(FrameFill, BorderPen, new Point(7.5, h / 2), 7, 7);
                if (_item.Checked)
                    context.DrawEllipse(CheckFill, null, new Point(7.5, h / 2), 3.5, 3.5);
                DrawText(context, _item.Text, TextAlignment.Left, w, h, 20, textBrush);
                break;
            }

            case DesignItemKind.ComboBox:
                context.DrawRectangle(_customBackground ?? ButtonFill, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1));
                DrawText(context, FirstItem(_item.Text), TextAlignment.Left, w, h, 6, textBrush);
                DrawText(context, "▾", TextAlignment.Right, w, h, 6, textBrush);
                break;

            case DesignItemKind.ListBox:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1));
                var items = _item.Text.Split(';');
                var rowHeight = Math.Max(22, _fontSize * 1.2 + 4);
                var rows = Math.Min(items.Length, Math.Max(0, (int)((h - 4) / rowHeight)));
                for (var i = 0; i < rows; i++)
                {
                    var y = 2 + i * rowHeight;
                    if (i == _item.SelectedIndex)
                        context.FillRectangle(ListSelectionFill, new Rect(2, y, Math.Max(0, w - 4), rowHeight));
                    DrawTextAt(context, items[i], 6, y + (rowHeight - _fontSize * 1.2) / 2, textBrush);
                }
                break;
            }

            case DesignItemKind.ScrollViewer:
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1));
                DrawText(context, _item.Text, TextAlignment.Left, w, h, 6, textBrush);
                break;

            case DesignItemKind.Panel:
                context.DrawRectangle(_customBackground ?? PanelFill, null, new Rect(0, 0, w, h));
                context.DrawRectangle(null, ContainerPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;

            case DesignItemKind.UserControl:
                context.DrawRectangle(_customBackground ?? UserControlFill, null, new Rect(0, 0, w, h));
                context.DrawRectangle(null, UserControlPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                DrawText(context, _item.TypeName, TextAlignment.Center, w, h, 4, textBrush);
                break;

            case DesignItemKind.GroupBox:
                if (_customBackground != null)
                    context.FillRectangle(_customBackground, new Rect(0, 0, w, h));
                context.FillRectangle(GroupHeaderFill, new Rect(1, 1, Math.Max(0, w - 2), 21));
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                DrawTextAt(context, "v " + _item.Text, 6, 4, textBrush);
                break;
        }

        if (_item.Dock != DesignDockStyle.None)
            DrawDockAccent(context, w, h);

        if (IsSelected && _item.Anchor != 5)
            DrawAnchorGlyph(context, w, h);

        if (IsSelected)
        {
            context.DrawRectangle(null, SelectionPen, new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2)));
        }
        else if (IsHovered)
        {
            // 悬停：淡蓝色底 + 细边框，明确“可以点选/拖动”。
            context.DrawRectangle(HoverTint, HoverPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
        }
    }

    /// <summary>停靠边缘的蓝色标记条，便于在设计器里一眼看出 Dock 方向。</summary>
    private void DrawDockAccent(DrawingContext context, double w, double h)
    {
        const double thickness = 3;
        switch (_item.Dock)
        {
            case DesignDockStyle.Top:
                context.FillRectangle(DockAccent, new Rect(0, 0, w, thickness));
                break;
            case DesignDockStyle.Bottom:
                context.FillRectangle(DockAccent, new Rect(0, Math.Max(0, h - thickness), w, thickness));
                break;
            case DesignDockStyle.Left:
                context.FillRectangle(DockAccent, new Rect(0, 0, thickness, h));
                break;
            case DesignDockStyle.Right:
                context.FillRectangle(DockAccent, new Rect(Math.Max(0, w - thickness), 0, thickness, h));
                break;
            case DesignDockStyle.Fill:
                context.DrawRectangle(null, new Pen(DockAccent, 2), new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2)));
                break;
        }
    }

    /// <summary>选中非默认 Anchor 时，在右上角画定位点（类似 WinForms 锚定图示）。</summary>
    private void DrawAnchorGlyph(DrawingContext context, double w, double h)
    {
        const double size = 16;
        var gx = Math.Max(2, w - size - 3);
        var gy = 3;
        if (w < size + 6 || h < size + 6) return;
        context.FillRectangle(AnchorBadgeBg, new Rect(gx, gy, size, size));
        var a = _item.Anchor;
        var left = (a & 4) != 0;
        var right = (a & 8) != 0;
        var top = (a & 1) != 0;
        var bottom = (a & 2) != 0;
        var p0 = new Point(gx + 4, gy + 4);
        var p1 = new Point(gx + size - 4, gy + 4);
        var p2 = new Point(gx + 4, gy + size - 4);
        var p3 = new Point(gx + size - 4, gy + size - 4);
        if (left) { context.DrawEllipse(AnchorDot, null, p0, 2, 2); context.DrawEllipse(AnchorDot, null, p2, 2, 2); }
        if (right) { context.DrawEllipse(AnchorDot, null, p1, 2, 2); context.DrawEllipse(AnchorDot, null, p3, 2, 2); }
        if (top) { context.DrawEllipse(AnchorDot, null, p0, 2, 2); context.DrawEllipse(AnchorDot, null, p1, 2, 2); }
        if (bottom) { context.DrawEllipse(AnchorDot, null, p2, 2, 2); context.DrawEllipse(AnchorDot, null, p3, 2, 2); }
    }

    private static string FirstItem(string text) =>
        text.Split(';').FirstOrDefault() ?? "";

    private void DrawText(DrawingContext context, string text, TextAlignment align,
        double width, double height, double left, IBrush brush)
    {
        if (string.IsNullOrEmpty(text)) return;

        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Face, _fontSize, brush);
        var x = align switch
        {
            TextAlignment.Center => (width - formatted.Width) / 2,
            TextAlignment.Right => width - formatted.Width - left,
            _ => left,
        };
        var y = Math.Max(0, (height - formatted.Height) / 2);
        context.DrawText(formatted, new Point(Math.Max(0, x), y));
    }

    private void DrawTextAt(DrawingContext context, string text, double x, double y, IBrush brush)
    {
        if (string.IsNullOrEmpty(text)) return;
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Face, _fontSize, brush);
        context.DrawText(formatted, new Point(x, y));
    }
}
