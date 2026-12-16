using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Cocoa.IDE.Design;

/// <summary>设计器工具栏图标（16×16 纯矢量，VS 风格；不依赖图标字体）。</summary>
internal static class DesignToolIcons
{
    private static readonly IBrush Shape = new SolidColorBrush(Color.Parse("#D4D4D4"));
    private static readonly IBrush Guide = new SolidColorBrush(Color.Parse("#4C9AFF"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8A8A8A"));

    // ─── 文件 ───

    /// <summary>保存（软盘）。</summary>
    public static Control Save() => Make(
        Outline(3, 2, 10, 12, Shape, 1, 2),
        Bar(5, 3.5, 6, 3, Muted, 0.5),
        Bar(5, 9, 6, 3.5, Guide, 0.5));

    /// <summary>载入（打开的文件夹）。</summary>
    public static Control Open()
    {
        var folder = new Polygon
        {
            Stroke = Shape,
            StrokeThickness = 1,
            Fill = Brushes.Transparent,
        };
        folder.Points.Add(new Point(2, 13));
        folder.Points.Add(new Point(2, 4));
        folder.Points.Add(new Point(6, 4));
        folder.Points.Add(new Point(7.5, 6));
        folder.Points.Add(new Point(14, 6));
        folder.Points.Add(new Point(14, 13));
        return Make(folder, Bar(3.5, 7.5, 9, 1, Guide));
    }

    // ─── 编辑 ───

    /// <summary>删除（垃圾桶）。</summary>
    public static Control Delete() => Make(
        Bar(6.5, 1.5, 3, 1.5, Muted),
        Bar(3.5, 3.5, 9, 1.5, Guide),
        Outline(4.5, 5.5, 7, 9, Shape),
        Bar(6.5, 7.5, 1, 5, Muted),
        Bar(9, 7.5, 1, 5, Muted));

    // ─── 对齐 ───

    public static Control AlignLeft() => Make(
        Bar(2, 2, 1.5, 12, Guide),
        Bar(4.5, 3, 9, 3.5, Shape),
        Bar(4.5, 9.5, 5.5, 3.5, Shape));

    public static Control AlignRight() => Make(
        Bar(12.5, 2, 1.5, 12, Guide),
        Bar(2.5, 3, 9, 3.5, Shape),
        Bar(6, 9.5, 5.5, 3.5, Shape));

    public static Control AlignTop() => Make(
        Bar(2, 2, 12, 1.5, Guide),
        Bar(3, 4.5, 3.5, 9, Shape),
        Bar(9.5, 4.5, 3.5, 5.5, Shape));

    public static Control AlignBottom() => Make(
        Bar(2, 12.5, 12, 1.5, Guide),
        Bar(3, 2.5, 3.5, 9, Shape),
        Bar(9.5, 6, 3.5, 5.5, Shape));

    public static Control AlignCenterH() => Make(
        Bar(7.25, 2, 1.5, 12, Guide),
        Bar(2, 3, 12, 3.5, Shape),
        Bar(4, 9.5, 8, 3.5, Shape));

    public static Control AlignCenterV() => Make(
        Bar(2, 7.25, 12, 1.5, Guide),
        Bar(3, 2, 3.5, 12, Shape),
        Bar(9.5, 4, 3.5, 8, Shape));

    // ─── 尺寸 ───

    public static Control SameWidth() => Make(
        Bar(3, 2, 10, 1.5, Guide),
        Bar(3, 4, 10, 4, Shape),
        Bar(3, 10, 10, 4, Shape));

    public static Control SameHeight() => Make(
        Bar(2, 3, 1.5, 10, Guide),
        Bar(4, 3, 4, 10, Shape),
        Bar(10, 3, 4, 10, Shape));

    public static Control SameSize() => Make(
        Outline(2.5, 2.5, 7, 7, Guide),
        Outline(6.5, 6.5, 7, 7, Shape));

    // ─── 间距 ───

    public static Control SpaceHorizontal() => Make(
        Bar(2, 3, 2.5, 10, Shape),
        Bar(6.75, 3, 2.5, 10, Guide),
        Bar(11.5, 3, 2.5, 10, Shape));

    public static Control SpaceVertical() => Make(
        Bar(3, 2, 10, 2.5, Shape),
        Bar(3, 6.75, 10, 2.5, Guide),
        Bar(3, 11.5, 10, 2.5, Shape));

    // ─── 吸附 ───

    public static Control Snap() => Make(
        Bar(2, 2, 12, 1, Muted),
        Bar(2, 7.5, 12, 1, Muted),
        Bar(2, 13, 12, 1, Muted),
        Bar(2, 2, 1, 12, Muted),
        Bar(7.5, 2, 1, 12, Muted),
        Bar(13, 2, 1, 12, Muted),
        Bar(6, 6, 4, 4, Guide));

    // ─── Tab 顺序 ───

    /// <summary>Tab 顺序（两个带编号的焦点框）。</summary>
    public static Control TabOrder()
    {
        var one = new TextBlock
        {
            Text = "1",
            FontSize = 7,
            FontWeight = FontWeight.SemiBold,
            Foreground = Guide,
            Width = 6,
            Height = 8,
            TextAlignment = TextAlignment.Center,
        };
        Canvas.SetLeft(one, 2);
        Canvas.SetTop(one, 0.5);

        var two = new TextBlock
        {
            Text = "2",
            FontSize = 7,
            FontWeight = FontWeight.SemiBold,
            Foreground = Shape,
            Width = 6,
            Height = 8,
            TextAlignment = TextAlignment.Center,
        };
        Canvas.SetLeft(two, 9);
        Canvas.SetTop(two, 7.5);

        return Make(
            Outline(1.5, 1.5, 6, 6, Guide, 1, 1),
            Outline(8.5, 8.5, 6, 6, Shape, 1, 1),
            one,
            two);
    }

    // ─── 基础绘制 ───

    private static Canvas Make(params Control[] children)
    {
        var canvas = new Canvas
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var child in children)
            canvas.Children.Add(child);
        return canvas;
    }

    private static Rectangle Bar(double x, double y, double w, double h, IBrush fill, double radius = 1)
    {
        var bar = new Rectangle
        {
            Width = w,
            Height = h,
            RadiusX = radius,
            RadiusY = radius,
            Fill = fill,
        };
        Canvas.SetLeft(bar, x);
        Canvas.SetTop(bar, y);
        return bar;
    }

    private static Border Outline(double x, double y, double w, double h, IBrush stroke,
        double thickness = 1, double radius = 1)
    {
        var border = new Border
        {
            Width = w,
            Height = h,
            BorderBrush = stroke,
            BorderThickness = new Thickness(thickness),
            CornerRadius = new CornerRadius(radius),
        };
        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, y);
        return border;
    }
}
