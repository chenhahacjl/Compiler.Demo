using Avalonia.Media;

namespace Cocoa.IDE.Design;

/// <summary>设计期颜色工具：运行时 ABGR 整数 ↔ Avalonia Color。</summary>
public static class DesignColors
{
    /// <summary>ABGR 整数（ImGuiStyle.Abgr 打包）→ Avalonia Color。</summary>
    public static Color ToColor(int abgr)
    {
        var a = (byte)((abgr >> 24) & 0xFF);
        var b = (byte)((abgr >> 16) & 0xFF);
        var g = (byte)((abgr >> 8) & 0xFF);
        var r = (byte)(abgr & 0xFF);
        return Color.FromArgb(a, r, g, b);
    }

    public static IBrush ToBrush(int abgr) => new SolidColorBrush(ToColor(abgr));
}
