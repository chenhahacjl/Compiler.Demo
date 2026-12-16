using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Symbols;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// DockStyle / Anchor：Canvas 根画布的停靠与窗体缩放时的锚定/拉伸（WinForms 语义）。
    /// </summary>
    public class RetainedDockAnchorTests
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

function Main(): i32
{
    var w = new Window()
    w.Padding = f32(0.0)
    var canvas = new Canvas()
    w.Content = canvas

    var top = new Button()
    top.Width = f32(100.0)
    top.Height = f32(24.0)
    top.DockStyle = DockStyle.Top
    canvas.Children.Add(top)

    var fill = new Button()
    fill.Width = f32(50.0)
    fill.Height = f32(20.0)
    fill.DockStyle = DockStyle.Fill
    canvas.Children.Add(fill)

    var right = new Button()
    right.Left = f32(300.0)
    right.Top = f32(10.0)
    right.Width = f32(60.0)
    right.Height = f32(20.0)
    right.Anchor = AnchorStyles.Top | AnchorStyles.Right
    canvas.Children.Add(right)

    var stretch = new Button()
    stretch.Left = f32(20.0)
    stretch.Top = f32(40.0)
    stretch.Width = f32(60.0)
    stretch.Height = f32(20.0)
    stretch.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
    canvas.Children.Add(stretch)

    w.SetClientSize(400, 300)
    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)

    Console.WriteLine(""initTop="" + (top.Bounds.X == f32(0.0) && top.Bounds.Y == f32(0.0) && top.Bounds.Width == f32(400.0) && top.Bounds.Height == f32(24.0)).ToString())
    Console.WriteLine(""initFill="" + (fill.Bounds.X == f32(0.0) && fill.Bounds.Y == f32(24.0) && fill.Bounds.Width == f32(400.0) && fill.Bounds.Height == f32(276.0)).ToString())
    Console.WriteLine(""initRight="" + (right.Bounds.X == f32(300.0) && right.Bounds.Y == f32(10.0) && right.Bounds.Width == f32(60.0)).ToString())
    Console.WriteLine(""initStretch="" + (stretch.Bounds.X == f32(20.0) && stretch.Bounds.Y == f32(40.0) && stretch.Bounds.Width == f32(60.0)).ToString())

    w.SetClientSize(500, 360)
    w.RenderTo(dl)

    Console.WriteLine(""resizeTop="" + (top.Bounds.Width == f32(500.0) && top.Bounds.Height == f32(24.0)).ToString())
    Console.WriteLine(""resizeFill="" + (fill.Bounds.X == f32(0.0) && fill.Bounds.Y == f32(24.0) && fill.Bounds.Width == f32(500.0) && fill.Bounds.Height == f32(336.0)).ToString())
    Console.WriteLine(""resizeRight="" + (right.Bounds.X == f32(400.0) && right.Bounds.Y == f32(10.0) && right.Bounds.Width == f32(60.0)).ToString())
    Console.WriteLine(""resizeStretch="" + (stretch.Bounds.X == f32(20.0) && stretch.Bounds.Y == f32(40.0) && stretch.Bounds.Width == f32(160.0)).ToString())
    return 0
}";

        private const string Expected =
            "initTop=True\ninitFill=True\ninitRight=True\ninitStretch=True\n" +
            "resizeTop=True\nresizeFill=True\nresizeRight=True\nresizeStretch=True\n";

        [Fact]
        public void Retained_DockAnchor_Canvas_Evaluator()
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
