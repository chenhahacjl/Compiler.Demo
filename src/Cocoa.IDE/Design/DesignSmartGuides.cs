using System;
using System.Collections.Generic;

namespace Cocoa.IDE.Design;

/// <summary>对齐/等间距参考线（文档坐标）。</summary>
public readonly record struct DesignGuideLine(bool Vertical, int Position);

/// <summary>等间距提示：沿 Horizontal 轴（水平间距）时 GapStart/GapEnd 是 X 范围，CrossPosition 是 Y 中线。</summary>
public readonly record struct DesignSpacingGuide(bool Horizontal, int GapStart, int GapEnd, int CrossPosition, int Gap);

/// <summary>拖动吸附计算结果：候选位置需要叠加的修正量、参考线与等间距提示。</summary>
public sealed class DesignSnapResult
{
    public int DeltaX { get; set; }
    public int DeltaY { get; set; }
    public List<DesignGuideLine> Guides { get; } = new();
    public List<DesignSpacingGuide> Spacing { get; } = new();
}

/// <summary>
/// 设计器智能参考线（纯几何计算）：
/// 1) 边/中线吸附到其他控件或画布中心；
/// 2) 等间距吸附：把被拖控件放到两控件之间使左右（或上下）间距相等，
///    或贴近已有控件间距，并输出间距段用于画布提示。
/// </summary>
public static class DesignSmartGuides
{
    public static DesignSnapResult Compute(IReadOnlyList<DesignItem> items, int movingIndex,
        int left, int top, int width, int height, int docWidth, int docHeight, int threshold = 4)
    {
        var result = new DesignSnapResult();
        if (threshold <= 0) return result;

        var others = new List<DesignItem>();
        for (var i = 0; i < items.Count; i++)
        {
            if (i == movingIndex) continue;
            others.Add(items[i]);
        }

        var xs = new List<int> { docWidth / 2 };
        var ys = new List<int> { docHeight / 2 };
        foreach (var other in others)
        {
            xs.Add(other.Left);
            xs.Add(other.Left + other.Width / 2);
            xs.Add(other.Left + other.Width);
            ys.Add(other.Top);
            ys.Add(other.Top + other.Height / 2);
            ys.Add(other.Top + other.Height);
        }

        // ─── 边界/中线对齐候选 ───
        var right = left + width;
        var bottom = top + height;
        var cx = left + width / 2;
        var cy = top + height / 2;

        var alignBestX = threshold + 1;
        var alignDeltaX = 0;
        var guideX = 0;
        foreach (var target in xs)
        {
            foreach (var moving in new[] { left, cx, right })
            {
                var d = target - moving;
                if (Math.Abs(d) <= threshold && Math.Abs(d) < Math.Abs(alignBestX))
                {
                    alignBestX = Math.Abs(d);
                    alignDeltaX = d;
                    guideX = target;
                }
            }
        }

        var alignBestY = threshold + 1;
        var alignDeltaY = 0;
        var guideY = 0;
        foreach (var target in ys)
        {
            foreach (var moving in new[] { top, cy, bottom })
            {
                var d = target - moving;
                if (Math.Abs(d) <= threshold && Math.Abs(d) < Math.Abs(alignBestY))
                {
                    alignBestY = Math.Abs(d);
                    alignDeltaY = d;
                    guideY = target;
                }
            }
        }

        // ─── 等间距候选 ───
        var spacingX = FindHorizontalSpacing(others, left, top, width, height, threshold);
        var spacingY = FindVerticalSpacing(others, left, top, width, height, threshold);

        var useSpacingX = spacingX != null &&
                          (alignBestX > threshold || spacingX.Value.AbsDelta < alignBestX);
        if (useSpacingX && spacingX != null)
        {
            var pick = spacingX.Value;
            result.DeltaX = pick.Delta;
            foreach (var guide in pick.Guides)
                result.Spacing.Add(guide);
        }
        else if (alignBestX <= threshold)
        {
            result.DeltaX = alignDeltaX;
            result.Guides.Add(new DesignGuideLine(true, guideX));
        }

        var useSpacingY = spacingY != null &&
                          (alignBestY > threshold || spacingY.Value.AbsDelta < alignBestY);
        if (useSpacingY && spacingY != null)
        {
            var pick = spacingY.Value;
            result.DeltaY = pick.Delta;
            foreach (var guide in pick.Guides)
                result.Spacing.Add(guide);
        }
        else if (alignBestY <= threshold)
        {
            result.DeltaY = alignDeltaY;
            result.Guides.Add(new DesignGuideLine(false, guideY));
        }

        return result;
    }

    private readonly record struct SpacingCandidate(int Delta, int AbsDelta, List<DesignSpacingGuide> Guides);

    private static SpacingCandidate? FindHorizontalSpacing(List<DesignItem> others,
        int left, int top, int width, int height, int threshold)
    {
        var right = left + width;
        // 只与纵向有重叠的控件比较水平间距（同一行）。
        var row = new List<DesignItem>();
        foreach (var other in others)
        {
            if (other.Top < top + height && other.Top + other.Height > top)
                row.Add(other);
        }
        if (row.Count == 0) return null;
        row.Sort((a, b) => a.Left.CompareTo(b.Left));

        SpacingCandidate? best = null;
        void Consider(int delta, List<DesignSpacingGuide> guides)
        {
            var abs = Math.Abs(delta);
            if (abs > threshold) return;
            if (best == null || abs < best.Value.AbsDelta)
                best = new SpacingCandidate(delta, abs, guides);
        }

        int topCross = top + height / 2;

        // 1) 位于两个同行控件之间：调整使左右间距相等。
        DesignItem? nearestLeft = null;
        DesignItem? nearestRight = null;
        foreach (var item in row)
        {
            var itemRight = item.Left + item.Width;
            if (itemRight <= left)
            {
                if (nearestLeft == null || itemRight > nearestLeft.Left + nearestLeft.Width)
                    nearestLeft = item;
            }
            if (item.Left >= right)
            {
                if (nearestRight == null || item.Left < nearestRight.Left)
                    nearestRight = item;
            }
        }

        if (nearestLeft != null && nearestRight != null)
        {
            var lr = nearestLeft.Left + nearestLeft.Width;
            var rl = nearestRight.Left;
            if (rl - lr >= width)
            {
                var desiredLeft = (lr + rl - width) / 2;
                var delta = desiredLeft - left;
                var gap = (rl - lr - width) / 2;
                var newLeft = left + delta;
                var guides = new List<DesignSpacingGuide>
                {
                    new(true, lr, newLeft, topCross, gap),
                    new(true, newLeft + width, rl, topCross, gap),
                };
                Consider(delta, guides);
            }
        }

        // 2) 贴近已有相邻控件间距：gap(moving,N) 与另一对同行控件的间距相等。
        var gaps = new List<(int Start, int End, int Gap)>();
        for (var i = 0; i + 1 < row.Count; i++)
        {
            var a = row[i];
            var b = row[i + 1];
            var aRight = a.Left + a.Width;
            if (b.Left > aRight)
                gaps.Add((aRight, b.Left, b.Left - aRight));
        }

        if (nearestLeft != null)
        {
            var lr = nearestLeft.Left + nearestLeft.Width;
            var currentGap = left - lr;
            foreach (var g in gaps)
            {
                if (g.Start == lr) continue; // 避免与自己左侧紧邻的同一段重复
                var delta = g.Gap - currentGap;
                var newLeft = left + delta;
                var guides = new List<DesignSpacingGuide>
                {
                    new(true, lr, newLeft, topCross, g.Gap),
                    new(true, g.Start, g.End, topCross, g.Gap),
                };
                Consider(delta, guides);
            }
        }

        if (nearestRight != null)
        {
            var rl = nearestRight.Left;
            var currentGap = rl - right;
            foreach (var g in gaps)
            {
                if (g.End == rl) continue;
                var delta = (rl - g.Gap - width) - left;
                var newLeft = left + delta;
                var guides = new List<DesignSpacingGuide>
                {
                    new(true, newLeft + width, rl, topCross, g.Gap),
                    new(true, g.Start, g.End, topCross, g.Gap),
                };
                Consider(delta, guides);
            }
        }

        return best;
    }

    private static SpacingCandidate? FindVerticalSpacing(List<DesignItem> others,
        int left, int top, int width, int height, int threshold)
    {
        var bottom = top + height;
        // 只与横向有重叠的控件比较垂直间距（同一列）。
        var column = new List<DesignItem>();
        foreach (var other in others)
        {
            if (other.Left < left + width && other.Left + other.Width > left)
                column.Add(other);
        }
        if (column.Count == 0) return null;
        column.Sort((a, b) => a.Top.CompareTo(b.Top));

        SpacingCandidate? best = null;
        void Consider(int delta, List<DesignSpacingGuide> guides)
        {
            var abs = Math.Abs(delta);
            if (abs > threshold) return;
            if (best == null || abs < best.Value.AbsDelta)
                best = new SpacingCandidate(delta, abs, guides);
        }

        int midCross = left + width / 2;

        DesignItem? nearestTop = null;
        DesignItem? nearestBottom = null;
        foreach (var item in column)
        {
            var itemBottom = item.Top + item.Height;
            if (itemBottom <= top)
            {
                if (nearestTop == null || itemBottom > nearestTop.Top + nearestTop.Height)
                    nearestTop = item;
            }
            if (item.Top >= bottom)
            {
                if (nearestBottom == null || item.Top < nearestBottom.Top)
                    nearestBottom = item;
            }
        }

        if (nearestTop != null && nearestBottom != null)
        {
            var tb = nearestTop.Top + nearestTop.Height;
            var bt = nearestBottom.Top;
            if (bt - tb >= height)
            {
                var desiredTop = (tb + bt - height) / 2;
                var delta = desiredTop - top;
                var gap = (bt - tb - height) / 2;
                var newTop = top + delta;
                var guides = new List<DesignSpacingGuide>
                {
                    new(false, tb, newTop, midCross, gap),
                    new(false, newTop + height, bt, midCross, gap),
                };
                Consider(delta, guides);
            }
        }

        var gaps = new List<(int Start, int End, int Gap)>();
        for (var i = 0; i + 1 < column.Count; i++)
        {
            var a = column[i];
            var b = column[i + 1];
            var aBottom = a.Top + a.Height;
            if (b.Top > aBottom)
                gaps.Add((aBottom, b.Top, b.Top - aBottom));
        }

        if (nearestTop != null)
        {
            var tb = nearestTop.Top + nearestTop.Height;
            var currentGap = top - tb;
            foreach (var g in gaps)
            {
                if (g.Start == tb) continue;
                var delta = g.Gap - currentGap;
                var newTop = top + delta;
                var guides = new List<DesignSpacingGuide>
                {
                    new(false, tb, newTop, midCross, g.Gap),
                    new(false, g.Start, g.End, midCross, g.Gap),
                };
                Consider(delta, guides);
            }
        }

        if (nearestBottom != null)
        {
            var bt = nearestBottom.Top;
            var currentGap = bt - bottom;
            foreach (var g in gaps)
            {
                if (g.End == bt) continue;
                var delta = (bt - g.Gap - height) - top;
                var newTop = top + delta;
                var guides = new List<DesignSpacingGuide>
                {
                    new(false, newTop + height, bt, midCross, g.Gap),
                    new(false, g.Start, g.End, midCross, g.Gap),
                };
                Consider(delta, guides);
            }
        }

        return best;
    }
}
