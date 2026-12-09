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
    /// R6 控件/布局补强：DockPanel、NumericUpDown、TabControl、Min/Max 尺寸。
    /// </summary>
    public class RetainedDockTabTests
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

class Scene
{
    public field W: Window
    public field Dock: DockPanel
    public field TopBlock: TextBlock
    public field LeftBlock: TextBlock
    public field FillBlock: TextBlock
    public field Num: NumericUpDown
    public field Tabs: TabControl
    public field Page1: TextBlock
    public field Page2: TextBlock
    public field Limited: TextBlock

    public constructor()
    {
        W = new Window()
        var root = new StackPanel()
        root.Spacing = f32(6.0)

        Dock = new DockPanel()
        Dock.Width = f32(200.0)
        Dock.Height = f32(100.0)

        TopBlock = new TextBlock()
        TopBlock.Text = ""T""
        TopBlock.Dock = DockPosition.Top
        TopBlock.Height = f32(18.0)
        Dock.Children.Add(TopBlock)

        LeftBlock = new TextBlock()
        LeftBlock.Text = ""L""
        LeftBlock.Dock = DockPosition.Left
        LeftBlock.Width = f32(40.0)
        Dock.Children.Add(LeftBlock)

        FillBlock = new TextBlock()
        FillBlock.Text = ""F""
        Dock.Children.Add(FillBlock)

        root.Children.Add(Dock)

        Num = new NumericUpDown()
        Num.Minimum = 0
        Num.Maximum = 10
        Num.Value = 5
        root.Children.Add(Num)

        Tabs = new TabControl()
        Page1 = new TextBlock()
        Page1.Text = ""p1""
        Tabs.Add(""A"", Page1)
        Page2 = new TextBlock()
        Page2.Text = ""p2""
        Tabs.Add(""B"", Page2)
        root.Children.Add(Tabs)

        Limited = new TextBlock()
        Limited.Text = ""mx""
        Limited.MaxWidth = f32(120.0)
        Limited.MinHeight = f32(40.0)
        root.Children.Add(Limited)

        W.Content = root
        W.SetClientSize(300, 300)
    }
}

function Click(w: Window, io: ImGuiIO, x: f32, y: f32): void
{
    io.MouseX = x
    io.MouseY = y
    io.SetMouseButton(0, true)
    w.HandleInput(io)
    io.SetMouseButton(0, false)
    w.HandleInput(io)
}

function Main(): i32
{
    var s = new Scene()
    var dl = new ImGuiDrawList(4096)
    s.W.RenderTo(dl)
    var io = new ImGuiIO()

    Console.WriteLine(""dock:"" + i32(s.TopBlock.Bounds.X).ToString() + "","" + i32(s.TopBlock.Bounds.Y).ToString() + "","" + i32(s.TopBlock.Bounds.Width).ToString() + "","" + i32(s.TopBlock.Bounds.Height).ToString() + ""|"" + i32(s.LeftBlock.Bounds.X).ToString() + "","" + i32(s.LeftBlock.Bounds.Y).ToString() + "","" + i32(s.LeftBlock.Bounds.Width).ToString() + "","" + i32(s.LeftBlock.Bounds.Height).ToString() + ""|"" + i32(s.FillBlock.Bounds.X).ToString() + "","" + i32(s.FillBlock.Bounds.Y).ToString() + "","" + i32(s.FillBlock.Bounds.Width).ToString() + "","" + i32(s.FillBlock.Bounds.Height).ToString())

    Click(s.W, io, s.Num.Bounds.X + s.Num.Bounds.Width - f32(10.0), s.Num.Bounds.Y + f32(13.0))
    Console.WriteLine(""num:"" + s.Num.Value.ToString())
    io.SetKeyDown(38, true)
    s.W.HandleInput(io)
    io.SetKeyDown(38, false)
    s.W.HandleInput(io)
    Console.WriteLine(""num2:"" + s.Num.Value.ToString())

    Click(s.W, io, s.Tabs.Bounds.X + f32(60.0), s.Tabs.Bounds.Y + f32(10.0))
    dl.Clear()
    s.W.RenderTo(dl)
    Console.WriteLine(""tab:"" + s.Tabs.SelectedIndex.ToString() + "","" + i32(s.Page2.Bounds.Y).ToString())

    Console.WriteLine(""mm:"" + i32(s.Limited.Bounds.Width).ToString() + "","" + i32(s.Limited.Bounds.Height).ToString())
    return 0
}";

        private const string Expected =
            "dock:8,8,200,18|8,26,40,82|48,26,160,82\n" +
            "num:6\n" +
            "num2:7\n" +
            "tab:1,174\n" +
            "mm:120,40\n";

        [Fact]
        public void Retained_DockNumericTab_MinMax_Evaluator()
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
