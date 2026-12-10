using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// P4：ControlStyles / OnPaint / Paint 事件 / Invalidate(Rect) 脏矩形。
    /// </summary>
    public class RetainedPaintTests
    {
        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "Exception.co")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return dir!;
        }

        private static string[] CoreSources()
        {
            var root = Path.Combine(RepoRoot(), "src", "Cocoa.UI");
            var files = new List<string>
            {
                Path.Combine(root, "ImTypes.co"),
                Path.Combine(root, "ImGuiID.co"),
                Path.Combine(root, "ImGuiStorage.co"),
                Path.Combine(root, "ImGuiDrawList.co"),
                Path.Combine(root, "ImGuiStyle.co"),
                Path.Combine(root, "ImGuiIO.co"),
                Path.Combine(root, "ImGuiWindow.co"),
                Path.Combine(root, "ImGui.co"),
            };
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Rendering"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Platform"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Text"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Retained"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Threading"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Controls"), "*.co"));
            return files.ToArray();
        }

        private const string Harness = @"
using System
using System.UI
using System.UI.Controls

class PaintProbe extends Control
{
    public field Calls: i32
    public field ClipW: f32
    public field ClipH: f32

    public constructor()
    {
        Calls = 0
        ClipW = f32(0.0)
        ClipH = f32(0.0)
    }

    public override function OnPaint(e: PaintEventArgs): void
    {
        Calls = Calls + 1
        ClipW = e.ClipRectangle.Width
        ClipH = e.ClipRectangle.Height
        RenderCore(e.Context)
    }
}

class EventProbe extends Control
{
    public field Hits: i32

    public constructor()
    {
        Hits = 0
    }
}

function OnEventPaint(sender: UIElement, e: PaintEventArgs): void
{
    let probe = sender as EventProbe
    probe.Hits = probe.Hits + 1
}

function Main(): i32
{
    // ControlStyles 位标志 + Selectable 同步 Focusable
    var c = new EventProbe()
    Console.WriteLine(""userPaint="" + c.GetStyle(ControlStyles.UserPaint).ToString())
    c.SetStyle(ControlStyles.UserPaint, false)
    Console.WriteLine(""userPaintOff="" + c.GetStyle(ControlStyles.UserPaint).ToString())
    Console.WriteLine(""selectable="" + c.Focusable.ToString())
    c.SetStyle(ControlStyles.Selectable, false)
    Console.WriteLine(""selectableOff="" + c.Focusable.ToString())
    c.SetStyle(ControlStyles.Selectable, true)
    Console.WriteLine(""selectableOn="" + c.Focusable.ToString())

    // OnPaint 覆盖：每次渲染调用一次，裁剪矩形 = 控件 Bounds
    var w = new Window()
    w.SetClientSize(200, 120)
    var p = new PaintProbe()
    w.Content = p
    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)
    Console.WriteLine(""calls="" + p.Calls.ToString())
    Console.WriteLine(""clip="" + p.ClipW.ToString() + ""x"" + p.ClipH.ToString())

    // Paint 事件：默认绘制前触发
    var w2 = new Window()
    w2.SetClientSize(200, 120)
    var e2 = new EventProbe()
    e2.Paint += OnEventPaint
    w2.Content = e2
    var dl2 = new ImGuiDrawList(4096)
    w2.RenderTo(dl2)
    Console.WriteLine(""hits="" + e2.Hits.ToString())

    // Invalidate(Rect)：累积 + 并集；整帧失效清空脏矩形
    var w3 = new Window()
    w3.SetClientSize(200, 120)
    w3.PerformLayout()
    w3.MarkRendered()
    Console.WriteLine(""clean="" + w3.NeedsRender().ToString() + "","" + w3.HasDirtyRect().ToString())
    w3.Invalidate(new Rect(f32(10.0), f32(10.0), f32(20.0), f32(20.0)))
    let r1 = w3.DirtyRect()
    Console.WriteLine(""dirty1="" + r1.X.ToString() + "","" + r1.Y.ToString() + "","" + r1.Width.ToString() + "","" + r1.Height.ToString())
    w3.Invalidate(new Rect(f32(0.0), f32(0.0), f32(5.0), f32(5.0)))
    let r2 = w3.DirtyRect()
    Console.WriteLine(""dirty2="" + r2.X.ToString() + "","" + r2.Y.ToString() + "","" + r2.Width.ToString() + "","" + r2.Height.ToString())
    w3.MarkRendered()
    Console.WriteLine(""afterRender="" + w3.HasDirtyRect().ToString())
    w3.Invalidate(new Rect(f32(1.0), f32(2.0), f32(3.0), f32(4.0)))
    w3.Invalidate()
    Console.WriteLine(""fullClears="" + w3.HasDirtyRect().ToString())

    // InvalidateVisual：按控件 Bounds 标记脏区
    w3.MarkRendered()
    w3.Content = new EventProbe()
    var dl3 = new ImGuiDrawList(4096)
    w3.RenderTo(dl3)
    w3.MarkRendered()
    w3.Content.InvalidateVisual()
    let r3 = w3.DirtyRect()
    Console.WriteLine(""visual="" + r3.X.ToString() + "","" + r3.Y.ToString() + "","" + r3.Width.ToString() + "","" + r3.Height.ToString())
    return 0
}";

        private const string Expected =
            "userPaint=True\nuserPaintOff=False\nselectable=True\nselectableOff=False\nselectableOn=True\n" +
            "calls=1\nclip=184x104\nhits=1\n" +
            "clean=False,False\ndirty1=10,10,20,20\ndirty2=0,0,30,30\nafterRender=False\nfullClears=False\n" +
            "visual=8,8,184,104\n";

        [Fact]
        public void Retained_Paint_ControlStyles_InvalidateRect_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(Harness));
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());

            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal(Expected, writer.ToString().Replace("\r\n", "\n"));
            }
            catch (Exception ex)
            {
                Assert.True(false, "EX: " + ex.Message + "\nOUT:\n" + writer.ToString());
            }
            finally
            {
                Console.SetOut(original);
            }
        }
    }
}
