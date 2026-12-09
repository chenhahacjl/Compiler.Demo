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
    /// R7：ScrollViewer 滚动条拖动 + ToolTip 悬停延迟显示。
    /// </summary>
    public class RetainedScrollToolTipTests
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
    public field Scroll: ScrollViewer
    public field Hover: Button

    public constructor()
    {
        W = new Window()
        var root = new StackPanel()
        root.Spacing = f32(6.0)

        Scroll = new ScrollViewer()
        Scroll.ViewportHeight = f32(50.0)
        var lines = new StackPanel()
        lines.Spacing = f32(2.0)
        var i: i32 = 0
        while i < 10
        {
            var line = new TextBlock()
            line.Text = ""line "" + i.ToString()
            lines.Children.Add(line)
            i = i + 1
        }

        Scroll.Content = lines
        root.Children.Add(Scroll)

        Hover = new Button()
        Hover.Content = ""Hover""
        Hover.ToolTip = ""tooltip text""
        root.Children.Add(Hover)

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

    Click(s.W, io, s.Scroll.Bounds.X + s.Scroll.Bounds.Width - f32(5.0), s.Scroll.Bounds.Y + s.Scroll.Bounds.Height - f32(5.0))
    Console.WriteLine(""offset:"" + (s.Scroll.VerticalOffset > f32(0.0)).ToString())

    dl.Clear()
    s.W.RenderTo(dl)
    var before = dl.TextCount

    io.DeltaTime = f32(0.6)
    io.MouseX = s.Hover.Bounds.X + f32(10.0)
    io.MouseY = s.Hover.Bounds.Y + f32(10.0)
    s.W.HandleInput(io)
    io.DeltaTime = f32(0.6)
    s.W.HandleInput(io)

    dl.Clear()
    s.W.RenderTo(dl)
    Console.WriteLine(""tip:"" + (dl.TextCount > before).ToString())
    return 0
}";

        private const string Expected = "offset:True\ntip:True\n";

        [Fact]
        public void Retained_ScrollbarToolTip_Evaluator()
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
