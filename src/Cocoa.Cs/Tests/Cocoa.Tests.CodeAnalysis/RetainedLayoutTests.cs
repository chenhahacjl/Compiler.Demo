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
    /// R5a 布局：Grid（Auto/Pixel/Star/Span）、Margin、Horizontal/VerticalAlignment，
    /// 以及 StackPanel 默认行为的回归。
    /// </summary>
    public class RetainedLayoutTests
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

function Cell(g: Grid, row: i32, col: i32): TextBlock
{
    var t = new TextBlock()
    t.Text = ""x""
    t.GridRow = row
    t.GridColumn = col
    g.Children.Add(t)
    return t
}

function Main(): i32
{
    // 1) 2x2 固定像素：100/60 列，40/30 行。
    var g1 = new Grid()
    g1.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(100.0)))
    g1.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(60.0)))
    g1.AddRow(new RowDefinition(GridUnitType.Pixel, f32(40.0)))
    g1.AddRow(new RowDefinition(GridUnitType.Pixel, f32(30.0)))
    var a = Cell(g1, 0, 0)
    var b = Cell(g1, 0, 1)
    var c = Cell(g1, 1, 0)
    var d = Cell(g1, 1, 1)
    g1.MeasureIn(f32(160.0), f32(70.0))
    g1.ArrangeIn(f32(0.0), f32(0.0), f32(160.0), f32(70.0))
    Console.WriteLine(""px:"" + i32(a.Bounds.X).ToString() + "","" + i32(a.Bounds.Y).ToString() + "","" + i32(a.Bounds.Width).ToString() + "","" + i32(a.Bounds.Height).ToString())
    Console.WriteLine(""pb:"" + i32(b.Bounds.X).ToString() + "","" + i32(b.Bounds.Y).ToString() + "","" + i32(b.Bounds.Width).ToString() + "","" + i32(b.Bounds.Height).ToString())
    Console.WriteLine(""pc:"" + i32(c.Bounds.X).ToString() + "","" + i32(c.Bounds.Y).ToString() + "","" + i32(c.Bounds.Width).ToString() + "","" + i32(c.Bounds.Height).ToString())
    Console.WriteLine(""pd:"" + i32(d.Bounds.X).ToString() + "","" + i32(d.Bounds.Y).ToString() + "","" + i32(d.Bounds.Width).ToString() + "","" + i32(d.Bounds.Height).ToString())

    // 2) Star 1*/2*：300 宽 -> 100/200。
    var g2 = new Grid()
    g2.AddColumn(new ColumnDefinition(GridUnitType.Star, f32(1.0)))
    g2.AddColumn(new ColumnDefinition(GridUnitType.Star, f32(2.0)))
    g2.AddRow(new RowDefinition(GridUnitType.Pixel, f32(40.0)))
    var s1 = Cell(g2, 0, 0)
    var s2 = Cell(g2, 0, 1)
    g2.MeasureIn(f32(300.0), f32(40.0))
    g2.ArrangeIn(f32(0.0), f32(0.0), f32(300.0), f32(40.0))
    Console.WriteLine(""star:"" + i32(s1.Bounds.Width).ToString() + "","" + i32(s2.Bounds.X).ToString() + "","" + i32(s2.Bounds.Width).ToString())

    // 3) ColumnSpan=3：3 列各 50 -> 跨格 150。
    var g3 = new Grid()
    g3.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(50.0)))
    g3.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(50.0)))
    g3.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(50.0)))
    g3.AddRow(new RowDefinition(GridUnitType.Pixel, f32(20.0)))
    var span = new TextBlock()
    span.Text = ""span""
    span.GridRow = 0
    span.GridColumn = 0
    span.GridColumnSpan = 3
    g3.Children.Add(span)
    g3.MeasureIn(f32(150.0), f32(20.0))
    g3.ArrangeIn(f32(0.0), f32(0.0), f32(150.0), f32(20.0))
    Console.WriteLine(""span:"" + i32(span.Bounds.X).ToString() + "","" + i32(span.Bounds.Width).ToString())

    // 4) Margin：单格 200x100，子元素四边 10 -> 10,10,180x80。
    var g4 = new Grid()
    g4.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(200.0)))
    g4.AddRow(new RowDefinition(GridUnitType.Pixel, f32(100.0)))
    var m = Cell(g4, 0, 0)
    m.Margin = Thickness.Uniform(f32(10.0))
    g4.MeasureIn(f32(200.0), f32(100.0))
    g4.ArrangeIn(f32(0.0), f32(0.0), f32(200.0), f32(100.0))
    Console.WriteLine(""margin:"" + i32(m.Bounds.X).ToString() + "","" + i32(m.Bounds.Y).ToString() + "","" + i32(m.Bounds.Width).ToString() + "","" + i32(m.Bounds.Height).ToString())

    // 5) 对齐：3 个 100 宽格子；Left/Top、Center/Center、Right/Bottom，子元素 20x10。
    var g5 = new Grid()
    g5.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(100.0)))
    g5.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(100.0)))
    g5.AddColumn(new ColumnDefinition(GridUnitType.Pixel, f32(100.0)))
    g5.AddRow(new RowDefinition(GridUnitType.Pixel, f32(50.0)))
    var al = Cell(g5, 0, 0)
    al.Width = f32(20.0)
    al.Height = f32(10.0)
    al.HorizontalAlignment = HorizontalAlignment.Left
    al.VerticalAlignment = VerticalAlignment.Top
    var ac = Cell(g5, 0, 1)
    ac.Width = f32(20.0)
    ac.Height = f32(10.0)
    ac.HorizontalAlignment = HorizontalAlignment.Center
    ac.VerticalAlignment = VerticalAlignment.Center
    var ar = Cell(g5, 0, 2)
    ar.Width = f32(20.0)
    ar.Height = f32(10.0)
    ar.HorizontalAlignment = HorizontalAlignment.Right
    ar.VerticalAlignment = VerticalAlignment.Bottom
    g5.MeasureIn(f32(300.0), f32(50.0))
    g5.ArrangeIn(f32(0.0), f32(0.0), f32(300.0), f32(50.0))
    Console.WriteLine(""align:"" + i32(al.Bounds.X).ToString() + "","" + i32(al.Bounds.Y).ToString() + ""|"" + i32(ac.Bounds.X).ToString() + "","" + i32(ac.Bounds.Y).ToString() + ""|"" + i32(ar.Bounds.X).ToString() + "","" + i32(ar.Bounds.Y).ToString())

    // 6) StackPanel 回归：纵向两个 TextBlock，间距 6；宽度拉伸到 120。
    var sp = new StackPanel()
    sp.Spacing = f32(6.0)
    var t1 = new TextBlock()
    t1.Text = ""one""
    sp.Children.Add(t1)
    var t2 = new TextBlock()
    t2.Text = ""two""
    sp.Children.Add(t2)
    sp.MeasureIn(f32(120.0), f32(200.0))
    sp.ArrangeIn(f32(0.0), f32(0.0), f32(120.0), f32(200.0))
    Console.WriteLine(""stack:"" + i32(t1.Bounds.Y).ToString() + "","" + i32(t1.Bounds.Width).ToString() + "","" + i32(t2.Bounds.Y).ToString())

    // 7) 显式 Height 参与 DesiredSize：StackPanel 槽位应保留 50。
    var sp2 = new StackPanel()
    var fixedBlock = new TextBlock()
    fixedBlock.Text = ""fixed""
    fixedBlock.Height = f32(50.0)
    sp2.Children.Add(fixedBlock)
    sp2.MeasureIn(f32(120.0), f32(200.0))
    sp2.ArrangeIn(f32(0.0), f32(0.0), f32(120.0), f32(200.0))
    Console.WriteLine(""fixedh:"" + i32(fixedBlock.Bounds.Height).ToString())
    return 0
}";

        private const string Expected =
            "px:0,0,100,40\n" +
            "pb:100,0,60,40\n" +
            "pc:0,40,100,30\n" +
            "pd:100,40,60,30\n" +
            "star:100,100,200\n" +
            "span:0,150\n" +
            "margin:10,10,180,80\n" +
            "align:0,0|140,20|280,40\n" +
            "stack:0,120,24\n" +
            "fixedh:50\n";

        [Fact]
        public void Retained_Layout_GridMarginAlignment_Evaluator()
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

        private const string KeyHookHarness = @"
using System
using System.UI
using System.UI.Controls

class KeyWindow extends Window
{
    public field Last: i32
    public field Fired: i32

    public constructor()
    {
        Last = -1
        Fired = 0
        var b = new Button()
        b.Content = ""ok""
        b.Command = new FireCommand(this)
        Content = b
        KeyHandler = new HookHandler(this)
    }
}

class HookHandler extends IKeyHandler
{
    private field _w: KeyWindow

    public constructor(w: KeyWindow)
    {
        _w = w
    }

    public function OnKey(vk: i32): void
    {
        _w.Last = vk
    }
}

class FireCommand extends ICommand
{
    private field _w: KeyWindow

    public constructor(w: KeyWindow)
    {
        _w = w
    }

    public function Execute(): void
    {
        _w.Fired = _w.Fired + 1
    }
}

function Main(): i32
{
    var w = new KeyWindow()
    w.SetClientSize(200, 100)
    var dl = new ImGuiDrawList(256)
    w.RenderTo(dl)

    var io = new ImGuiIO()
    io.SetKeyDown(65, true)
    w.HandleInput(io)
    Console.WriteLine(""hook1:"" + w.Last.ToString())
    io.SetKeyDown(65, false)
    w.HandleInput(io)

    w.FocusNext(false)
    io.SetKeyDown(13, true)
    w.HandleInput(io)
    Console.WriteLine(""hook2:"" + w.Last.ToString() + "","" + w.Fired.ToString())
    io.SetKeyDown(13, false)
    w.HandleInput(io)
    return 0
}";

        private const string KeyHookExpected = "hook1:65\nhook2:13,1\n";

        [Fact]
        public void Retained_WindowKeyHook_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(KeyHookHarness));
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());

            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal(KeyHookExpected, writer.ToString().Replace("\r\n", "\n"));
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
