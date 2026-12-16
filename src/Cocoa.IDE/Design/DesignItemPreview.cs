using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;

namespace Cocoa.IDE.Design;

/// <summary>
/// 设计器画布上的控件预览：按 System.UI 默认暗色主题（ImGuiStyle）近似绘制，
/// 让设计器里的外观尽量接近 exe 运行时的样子（颜色取自 ImGuiStyle 默认值）。
/// </summary>
public sealed class DesignItemPreview : Control, ICustomHitTest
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
    private static readonly IBrush ProgressFill = new SolidColorBrush(Color.FromRgb(120, 120, 120));
    private static readonly IBrush SliderKnob = new SolidColorBrush(Color.FromRgb(0, 122, 204));
    private static readonly IBrush SeparatorLine = new SolidColorBrush(Color.FromRgb(63, 63, 70));
    private static readonly IBrush UserControlFill = new SolidColorBrush(Color.FromRgb(38, 48, 62));
    private static readonly IPen UserControlPen = new Pen(new SolidColorBrush(Color.FromRgb(76, 154, 255)), 1);
    private static readonly IBrush DockAccent = new SolidColorBrush(Color.FromRgb(76, 154, 255));
    private static readonly IBrush AnchorBadgeBg = new SolidColorBrush(Color.FromArgb(200, 30, 30, 30));
    private static readonly IBrush AnchorDot = new SolidColorBrush(Color.FromRgb(255, 209, 102));
    private static readonly IPen ContainerPen = new Pen(
        new SolidColorBrush(Color.FromRgb(140, 140, 140)), 1, new DashStyle(new double[] { 3, 2 }, 0));
    private static readonly Typeface Face = new("Segoe UI");

    private readonly DesignItem _item;
    private readonly UserControlPreviewResolver? _resolver;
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

    public DesignItemPreview(DesignItem item, UserControlPreviewResolver? resolver = null)
    {
        _item = item;
        _resolver = resolver;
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

    public override void Render(DrawingContext context) =>
        RenderCore(context, Bounds.Width, Bounds.Height, null);

    /// <summary>
    /// Avalonia 默认按实际绘制像素命中自定义绘制控件：TextBlock 空白区、CheckBox/RadioButton
    /// 文字右侧、GroupBox 内容区、Slider 下半部等没有绘制内容的位置会漏掉点击（选不中或点到下层）。
    /// 设计器预览整个矩形都应可点击选中，这里显式覆盖为完整边界命中。
    /// </summary>
    bool ICustomHitTest.HitTest(Point point) => HitTestBounds(new Rect(0, 0, Bounds.Width, Bounds.Height), point);

    /// <summary>预览命中判定（独立函数便于回归测试）。</summary>
    public static bool HitTestBounds(Rect bounds, Point point) =>
        point.X >= bounds.X && point.Y >= bounds.Y &&
        point.X <= bounds.X + bounds.Width && point.Y <= bounds.Y + bounds.Height;

    /// <summary>
    /// 绘制控件预览。activeUserControls 记录递归渲染链上的 UserControl 类型，防止循环引用导致无限递归。
    /// </summary>
    internal void RenderCore(DrawingContext context, double w, double h, HashSet<string>? activeUserControls)
    {
        if (w <= 0 || h <= 0) return;

        var textBrush = _textBrush;

        switch (_item.Kind)
        {
            case DesignItemKind.Button:
                context.DrawRectangle(_customBackground ?? ButtonFill, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1));
                DrawText(context, _item.Text, TextAlignment.Center, w, h, 4, textBrush);
                break;

            case DesignItemKind.TextBox:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1));
                var display = _item.Text ?? "";
                if (!string.IsNullOrEmpty(_item.PasswordChar) && display.Length > 0)
                    display = new string(_item.PasswordChar[0], display.Length);
                if (_item.Multiline)
                {
                    using (context.PushClip(new Rect(0, 0, w, h)))
                    {
                        var lines = display.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                        var lineH = _fontSize * 1.25;
                        for (var line = 0; line < lines.Length; line++)
                        {
                            var y = 4 + line * lineH;
                            if (y > h) break;
                            DrawTextAt(context, lines[line], 6, y, textBrush);
                        }
                    }
                }
                else
                {
                    DrawText(context, display, TextAlignment.Left, w, h, 6, textBrush);
                }
                break;
            }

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

            case DesignItemKind.NumericUpDown:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                var valueText = ((int)Math.Round(_item.Value)).ToString(CultureInfo.InvariantCulture);
                DrawText(context, valueText, TextAlignment.Left, w, h, 8, textBrush);
                const double btnW = 20;
                var btnH = Math.Max(0, h - 2);
                if (w >= btnW * 2 + 4)
                {
                    var btnY = 1.0;
                    context.FillRectangle(ButtonFill, new Rect(w - btnW * 2, btnY, btnW, btnH));
                    context.FillRectangle(ButtonFill, new Rect(w - btnW, btnY, btnW, btnH));
                    context.DrawRectangle(null, BorderPen, new Rect(w - btnW * 2 + 0.5, btnY + 0.5, btnW * 2 - 1, Math.Max(0, btnH - 1)));
                    DrawCentered(context, "-", w - btnW * 1.5, btnY, btnW, btnH, textBrush);
                    DrawCentered(context, "+", w - btnW * 0.5, btnY, btnW, btnH, textBrush);
                }
                break;
            }

            case DesignItemKind.ProgressBar:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, null, new Rect(0, 0, w, h));
                var fraction = Math.Clamp(_item.Value, 0.0, 1.0);
                if (fraction > 0)
                    context.FillRectangle(_customForeground ?? ProgressFill,
                        new Rect(0, 0, Math.Max(0, w * fraction), h));
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.Slider:
            {
                if (_customBackground != null)
                    context.FillRectangle(_customBackground, new Rect(0, 0, w, h));
                var tw = Math.Min(180.0, w);
                var trackH = Math.Min(18.0, h);
                var trackY = 2.0;
                if (tw > 0 && trackH > 0)
                {
                    context.FillRectangle(FrameFill, new Rect(0, trackY, tw, trackH));
                    var fraction = _item.Maximum > _item.Minimum
                        ? Math.Clamp((_item.Value - _item.Minimum) / (_item.Maximum - _item.Minimum), 0.0, 1.0)
                        : 0.0;
                    if (fraction > 0)
                        context.FillRectangle(ProgressFill, new Rect(0, trackY, tw * fraction, trackH));
                    context.DrawRectangle(null, BorderPen,
                        new Rect(0.5, trackY + 0.5, Math.Max(0, tw - 1), Math.Max(0, trackH - 1)));
                    context.DrawEllipse(SliderKnob, null, new Point(tw * fraction, trackY + trackH / 2), 6, 6);
                    var valueText = _item.IsInteger
                        ? ((int)Math.Round(_item.Value)).ToString(CultureInfo.InvariantCulture)
                        : _item.Value.ToString("0.###", CultureInfo.InvariantCulture);
                    var label = _item.Text + "  " + valueText;
                    DrawTextAt(context, label, tw + 8, (h - _fontSize * 1.2) / 2, textBrush);
                }
                break;
            }

            case DesignItemKind.Separator:
            {
                if (_customBackground != null)
                    context.FillRectangle(_customBackground, new Rect(0, 0, w, h));
                context.FillRectangle(_customForeground ?? SeparatorLine, new Rect(0, Math.Min(4, Math.Max(0, h - 1)), w, 1));
                break;
            }

            case DesignItemKind.TreeView:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, null, new Rect(0, 0, w, h));
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                var nodes = DesignCodec.ParseTreeNodes(_item.Text);
                const double rowHeight = 20;
                var maxRows = Math.Max(0, (int)((h - 8) / rowHeight));
                for (var i = 0; i < nodes.Count && i < maxRows; i++)
                {
                    var node = nodes[i];
                    var hasChild = i + 1 < nodes.Count && nodes[i + 1].Depth > node.Depth;
                    var prefix = hasChild ? "v " : "  ";
                    var textX = 8 + node.Depth * 16;
                    var textY = 4 + i * rowHeight + (rowHeight - _fontSize * 1.2) / 2;
                    DrawTextAt(context, prefix + node.Header, textX, textY, textBrush);
                }
                break;
            }

            case DesignItemKind.TabControl:
            {
                var stripH = Math.Min(28.0, h);
                if (_customBackground != null)
                    context.FillRectangle(_customBackground, new Rect(0, 0, w, h));
                else if (h > stripH)
                    context.FillRectangle(FrameFill, new Rect(0, stripH, w, h - stripH));
                context.FillRectangle(GroupHeaderFill, new Rect(0, 0, w, stripH));
                var headers = DesignCodec.ParseTabPages(_item.Text);
                var selected = Math.Clamp(_item.SelectedIndex, 0, headers.Count - 1);
                var tx = 4.0;
                for (var i = 0; i < headers.Count && tx < w; i++)
                {
                    var tw = Math.Max(48.0, MeasureTextWidth(headers[i], _fontSize) + 24);
                    var drawW = Math.Min(tw, w - tx);
                    context.FillRectangle(i == selected ? ButtonFill : FrameFill, new Rect(tx, 0, drawW, stripH));
                    context.DrawRectangle(null, BorderPen,
                        new Rect(tx + 0.5, 0.5, Math.Max(0, drawW - 1), Math.Max(0, stripH - 1)));
                    DrawCentered(context, headers[i], tx, 0, drawW, stripH, textBrush);
                    tx += tw;
                }
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.ListView:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                var cols = DesignCodec.ParseList(_item.Columns);
                var rows = DesignCodec.ParseList(_item.Text);
                var colCount = Math.Max(1, cols.Count);
                var parsedRows = new List<string?[]>();
                foreach (var row in rows)
                {
                    var cells = DesignCodec.ParseCells(row).ToArray();
                    colCount = Math.Max(colCount, cells.Length);
                    parsedRows.Add(cells);
                }
                var checkW = _item.ListCheckBoxes ? 18.0 : 0.0;
                var colW = Math.Max(1.0, (w - 2 - checkW) / colCount);
                var headerH = cols.Count > 0 ? Math.Min(22.0, Math.Max(0.0, h - 2)) : 0.0;
                var rowH = Math.Max(22.0, _fontSize * 1.2 + 6);
                using (context.PushClip(new Rect(0, 0, w, h)))
                {
                    if (headerH > 0)
                    {
                        context.FillRectangle(GroupHeaderFill, new Rect(1, 1, Math.Max(0, w - 2), headerH));
                        for (var c = 0; c < cols.Count; c++)
                        {
                            var cx = 1 + checkW + c * colW;
                            if (c > 0)
                                context.FillRectangle(SeparatorLine, new Rect(cx, 1, 1, headerH));
                            using (context.PushClip(new Rect(cx + 1, 1, Math.Max(0, colW - 1), headerH)))
                                DrawTextAt(context, cols[c], cx + 4, (headerH - _fontSize * 1.2) / 2, textBrush);
                        }
                    }
                    for (var i = 0; i < parsedRows.Count; i++)
                    {
                        var y = 1 + headerH + i * rowH;
                        if (i == _item.SelectedIndex)
                            context.FillRectangle(ListSelectionFill, new Rect(1, y, Math.Max(0, w - 2), rowH));
                        if (_item.ListCheckBoxes)
                        {
                            var boxSize = Math.Min(12.0, Math.Max(0.0, rowH - 8));
                            var boxY = y + (rowH - boxSize) / 2;
                            context.DrawRectangle(FrameFill, BorderPen, new Rect(4, boxY, boxSize, boxSize));
                        }
                        var cells = parsedRows[i];
                        for (var c = 0; c < colCount; c++)
                        {
                            var cx = 1 + checkW + c * colW;
                            if (c > 0)
                                context.FillRectangle(SeparatorLine, new Rect(cx, y, 1, rowH));
                            if (c < cells.Length && !string.IsNullOrEmpty(cells[c]))
                            {
                                using (context.PushClip(new Rect(cx + 1, y, Math.Max(0, colW - 1), rowH)))
                                    DrawTextAt(context, cells[c]!, cx + 4, y + (rowH - _fontSize * 1.2) / 2, textBrush);
                            }
                        }
                        context.FillRectangle(SeparatorLine, new Rect(1, y + rowH, Math.Max(0, w - 2), 1));
                    }
                }
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.DataGridView:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                var cols = DesignCodec.ParseList(_item.Columns);
                var rows = DesignCodec.ParseList(_item.Text);
                var colCount = Math.Max(1, cols.Count);
                var parsedRows = new List<string?[]>();
                foreach (var row in rows)
                {
                    var cells = DesignCodec.ParseCells(row).ToArray();
                    colCount = Math.Max(colCount, cells.Length);
                    parsedRows.Add(cells);
                }
                var colW = Math.Max(1.0, (w - 2) / colCount);
                var headerH = Math.Min(24.0, Math.Max(0.0, h - 2));
                var rowH = Math.Max(24.0, _fontSize * 1.2 + 8);
                using (context.PushClip(new Rect(0, 0, w, h)))
                {
                    context.FillRectangle(GroupHeaderFill, new Rect(1, 1, Math.Max(0, w - 2), headerH));
                    for (var c = 0; c < colCount; c++)
                    {
                        var cx = 1 + c * colW;
                        if (c > 0)
                            context.FillRectangle(SeparatorLine, new Rect(cx, 1, 1, headerH));
                        if (c < cols.Count)
                        {
                            using (context.PushClip(new Rect(cx + 1, 1, Math.Max(0, colW - 1), headerH)))
                                DrawTextAt(context, cols[c], cx + 4, (headerH - _fontSize * 1.2) / 2, textBrush);
                        }
                    }
                    for (var i = 0; i < parsedRows.Count; i++)
                    {
                        var y = 1 + headerH + i * rowH;
                        var cells = parsedRows[i];
                        for (var c = 0; c < colCount; c++)
                        {
                            var cx = 1 + c * colW;
                            if (i == _item.SelectedIndex && c == 0)
                                context.FillRectangle(ListSelectionFill, new Rect(cx, y, colW, rowH));
                            if (c > 0)
                                context.FillRectangle(SeparatorLine, new Rect(cx, y, 1, rowH));
                            if (c < cells.Length && !string.IsNullOrEmpty(cells[c]))
                            {
                                using (context.PushClip(new Rect(cx + 1, y, Math.Max(0, colW - 1), rowH)))
                                    DrawTextAt(context, cells[c]!, cx + 4, y + (rowH - _fontSize * 1.2) / 2, textBrush);
                            }
                        }
                        context.FillRectangle(SeparatorLine, new Rect(1, y + rowH, Math.Max(0, w - 2), 1));
                    }
                }
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                if (_item.ReadOnly && w > 36 && h > 20)
                {
                    var label = "只读";
                    var labelW = MeasureTextWidth(label, 10);
                    DrawTextAt(context, label, Math.Max(2, w - labelW - 4), 3, new SolidColorBrush(DisabledTextColor));
                }
                break;
            }

            case DesignItemKind.MenuStrip:
            {
                context.FillRectangle(_customBackground ?? GroupHeaderFill, new Rect(0, 0, w, h));
                var items = DesignCodec.ParseList(_item.Text);
                var x = 4.0;
                for (var i = 0; i < items.Count; i++)
                {
                    var raw = items[i];
                    if (raw == "-")
                    {
                        context.FillRectangle(SeparatorLine, new Rect(x + 4, Math.Max(0, h / 2), 1, Math.Max(0, h / 2)));
                        x += 9;
                        continue;
                    }
                    var label = MenuLabel(raw);
                    var shortcut = MenuShortcut(raw);
                    var shown = shortcut.Length > 0 ? label + "  " + shortcut : label;
                    var iw = Math.Max(40.0, MeasureTextWidth(shown, _fontSize) + 24);
                    if (i == _item.SelectedIndex)
                        context.FillRectangle(ListSelectionFill, new Rect(x, 0, iw, Math.Max(0, h - 1)));
                    DrawCentered(context, shown, x, 0, iw, Math.Max(0, h - 1), textBrush);
                    x += iw;
                }
                context.FillRectangle(SeparatorLine, new Rect(0, Math.Max(0, h - 1), w, 1));
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.ContextMenuStrip:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                var items = DesignCodec.ParseList(_item.Text);
                var rowH = Math.Max(20.0, _fontSize * 1.2 + 8);
                var selected = Math.Clamp(_item.SelectedIndex, -1, Math.Max(0, items.Count - 1));
                using (context.PushClip(new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2))))
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        var y = 2 + i * rowH;
                        if (y > h - 2) break;
                        var raw = items[i];
                        if (raw == "-")
                        {
                            context.FillRectangle(SeparatorLine, new Rect(6, y + rowH / 2, Math.Max(0, w - 12), 1));
                            continue;
                        }
                        if (i == selected)
                            context.FillRectangle(ListSelectionFill, new Rect(2, y, Math.Max(0, w - 4), rowH));
                        var label = MenuLabel(raw);
                        var shortcut = MenuShortcut(raw);
                        var lineH = _fontSize * 1.2;
                        DrawTextAt(context, label, 8, y + (rowH - lineH) / 2, textBrush);
                        if (shortcut.Length > 0)
                        {
                            var sw = MeasureTextWidth(shortcut, _fontSize);
                            DrawTextAt(context, shortcut, Math.Max(8, w - sw - 8), y + (rowH - lineH) / 2, textBrush);
                        }
                    }
                }
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.ToolStrip:
            {
                context.FillRectangle(_customBackground ?? GroupHeaderFill, new Rect(0, 0, w, h));
                var items = DesignCodec.ParseList(_item.Text);
                var x = 4.0;
                for (var i = 0; i < items.Count; i++)
                {
                    var iw = Math.Max(40.0, MeasureTextWidth(items[i], _fontSize) + 24);
                    var rect = new Rect(x + 2, 3, Math.Max(0, iw - 4), Math.Max(0, h - 6));
                    context.FillRectangle(i == _item.SelectedIndex ? ListSelectionFill : ButtonFill, rect);
                    context.DrawRectangle(null, BorderPen, rect);
                    DrawCentered(context, items[i], x + 2, 3, Math.Max(0, iw - 4), Math.Max(0, h - 6), textBrush);
                    x += iw;
                }
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.StatusStrip:
            {
                context.FillRectangle(_customBackground ?? GroupHeaderFill, new Rect(0, 0, w, h));
                context.FillRectangle(SeparatorLine, new Rect(0, 0, w, 1));
                var items = DesignCodec.ParseList(_item.Text);
                var x = 4.0;
                for (var i = 0; i < items.Count; i++)
                {
                    var iw = Math.Max(40.0, MeasureTextWidth(items[i], _fontSize) + 24);
                    if (i == _item.SelectedIndex)
                        context.FillRectangle(ListSelectionFill, new Rect(x, 1, iw, Math.Max(0, h - 1)));
                    if (i > 0)
                        context.FillRectangle(SeparatorLine, new Rect(x, 4, 1, Math.Max(0, h - 8)));
                    DrawCentered(context, items[i], x, 1, iw, Math.Max(0, h - 1), textBrush);
                    x += iw;
                }
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.Panel:
                context.DrawRectangle(_customBackground ?? PanelFill, null, new Rect(0, 0, w, h));
                context.DrawRectangle(null, ContainerPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;

            case DesignItemKind.FlowLayoutPanel:
                context.DrawRectangle(_customBackground ?? PanelFill, null, new Rect(0, 0, w, h));
                context.DrawRectangle(null, ContainerPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                var flowGlyph = _item.FlowDirection switch
                {
                    DesignFlowDirection.TopDown => "↓",
                    DesignFlowDirection.RightToLeft => "←",
                    DesignFlowDirection.BottomUp => "↑",
                    _ => "→",
                };
                if (_item.WrapContents) flowGlyph += " ↳";
                DrawTextAt(context, flowGlyph, 4, 3, textBrush);
                break;

            case DesignItemKind.SplitContainer:
            {
                context.DrawRectangle(_customBackground ?? FrameFill, null, new Rect(0, 0, w, h));
                var splitter = Math.Max(2.0, _item.SplitterWidth);
                if (_item.SplitVertical)
                {
                    var d = Math.Clamp(_item.SplitterDistance, 0, Math.Max(0, w - splitter));
                    context.DrawRectangle(GroupHeaderFill, null, new Rect(d, 0, Math.Min(splitter, w - d), h));
                    context.DrawRectangle(SeparatorLine, null, new Rect(d, 0, 1, h));
                    context.DrawRectangle(SeparatorLine, null, new Rect(d + splitter - 1, 0, 1, h));
                }
                else
                {
                    var d = Math.Clamp(_item.SplitterDistance, 0, Math.Max(0, h - splitter));
                    context.DrawRectangle(GroupHeaderFill, null, new Rect(0, d, w, Math.Min(splitter, h - d)));
                    context.DrawRectangle(SeparatorLine, null, new Rect(0, d, w, 1));
                    context.DrawRectangle(SeparatorLine, null, new Rect(0, d + splitter - 1, w, 1));
                }
                context.DrawRectangle(null, BorderPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                break;
            }

            case DesignItemKind.UserControl:
                RenderUserControl(context, w, h, textBrush, activeUserControls);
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

    /// <summary>
    /// UserControl 实例：若项目内存在对应 `.Design.co`，按实例当前尺寸只读合成渲染其子控件
    ///（支持递归嵌套 UserControl、Padding、Dock/Anchor、TabControl 当前页）。
    /// 未找到/解析失败或循环引用时退回占位框。
    /// </summary>
    private void RenderUserControl(DrawingContext context, double w, double h, IBrush textBrush,
        HashSet<string>? activeUserControls)
    {
        var typeName = _item.CustomType;
        DesignDocument? content = null;
        if (_resolver != null && !string.IsNullOrWhiteSpace(typeName) &&
            (activeUserControls == null || !activeUserControls.Contains(typeName)))
        {
            content = _resolver.Resolve(typeName);
        }

        if (content == null)
        {
            context.DrawRectangle(_customBackground ?? UserControlFill, null, new Rect(0, 0, w, h));
            context.DrawRectangle(null, UserControlPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
            DrawText(context, _item.TypeName, TextAlignment.Center, w, h, 4, textBrush);
            return;
        }

        HashSet<string>? next = null;
        if (!string.IsNullOrWhiteSpace(typeName))
        {
            next = activeUserControls != null
                ? new HashSet<string>(activeUserControls, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            next.Add(typeName);
        }

        var fill = _customBackground ??
            (content.Background != 0 ? DesignColors.ToBrush(content.Background) : UserControlFill);
        context.DrawRectangle(fill, null, new Rect(0, 0, w, h));

        var hasContent = false;
        if (content.Count > 0)
        {
            var bounds = DesignLayout.ComputeDisplayBounds(content, (int)Math.Round(w), (int)Math.Round(h));
            using (context.PushClip(new Rect(0, 0, w, h)))
            {
                for (var i = 0; i < content.Count; i++)
                {
                    var child = content[i];
                    if (!DesignLayout.IsItemVisibleInSelectedPage(child)) continue;
                    var rect = bounds[i];
                    if (rect.W <= 0 || rect.H <= 0) continue;
                    hasContent = true;
                    var childPreview = new DesignItemPreview(child, _resolver);
                    using (context.PushTransform(Matrix.CreateTranslation(rect.X, rect.Y)))
                        childPreview.RenderCore(context, rect.W, rect.H, next);
                }
            }
        }

        context.DrawRectangle(null, UserControlPen, new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
        if (!hasContent)
            DrawText(context, _item.TypeName, TextAlignment.Center, w, h, 4, textBrush);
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

    /// <summary>MenuStrip/ContextMenuStrip 条目的显示主文本：`&amp;` 助记符去掉，`&gt;` 子菜单与 `\t` 快捷键截断。</summary>
    private static string MenuLabel(string raw)
    {
        var label = raw;
        var tab = label.IndexOf('\t');
        if (tab >= 0) label = label.Substring(0, tab);
        var gt = label.IndexOf('>');
        if (gt >= 0) label = label.Substring(0, gt);
        label = label.Replace("&", "");
        return label;
    }

    private static string MenuShortcut(string raw)
    {
        var tab = raw.IndexOf('\t');
        return tab >= 0 ? raw.Substring(tab + 1).Trim() : "";
    }

    /// <summary>命中 TabControl 顶部页签条中的第几个页签（设计画布点击切换当前页用）；未命中返回 -1。</summary>
    public static int HitTestTabPage(DesignItem item, double x, double y)
    {
        if (item.Kind != DesignItemKind.TabControl) return -1;
        var stripH = Math.Min(28.0, item.Height);
        if (x < 0 || y < 0 || y > stripH) return -1;
        var headers = DesignCodec.ParseTabPages(item.Text);
        var fontSize = item.FontSize > 0 ? Math.Max(6, item.FontSize) : 13;
        var tx = 4.0;
        for (var i = 0; i < headers.Count; i++)
        {
            var tw = Math.Max(48.0, MeasureTextWidth(headers[i], fontSize) + 24);
            if (x >= tx && x < tx + tw) return i;
            tx += tw;
        }
        return -1;
    }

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

    private static double MeasureTextWidth(string text, double fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Face, fontSize, Brushes.White);
        return formatted.Width;
    }

    private void DrawCentered(DrawingContext context, string text, double x, double y,
        double width, double height, IBrush brush)
    {
        if (string.IsNullOrEmpty(text)) return;
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Face, _fontSize, brush);
        context.DrawText(formatted, new Point(
            x + Math.Max(0, (width - formatted.Width) / 2),
            y + Math.Max(0, (height - formatted.Height) / 2)));
    }
}
