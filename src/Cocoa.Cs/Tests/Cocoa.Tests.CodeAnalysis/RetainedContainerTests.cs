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
    /// 容器（Panel / GroupBox）：嵌套子控件的运行时布局、Panel 背景绘制、GroupBox 内容 Canvas 偏移。
    /// </summary>
    public class RetainedContainerTests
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

    var panel = new Panel()
    panel.Left = f32(20.0)
    panel.Top = f32(20.0)
    panel.Width = f32(260.0)
    panel.Height = f32(160.0)
    let bg = ImGuiStyle.Abgr(40, 80, 120, 255)
    panel.Background = bg
    canvas.Children.Add(panel)

    var btn = new Button()
    btn.Left = f32(8.0)
    btn.Top = f32(8.0)
    btn.Width = f32(120.0)
    btn.Height = f32(28.0)
    btn.Content = ""Inside""
    panel.Children.Add(btn)

    // 嵌套 Panel：inner 在 panel 内 (10,10)，btn3 在 inner 内 (5,5) → 绝对 (35,35)。
    var inner = new Panel()
    inner.Left = f32(10.0)
    inner.Top = f32(10.0)
    inner.Width = f32(100.0)
    inner.Height = f32(60.0)
    panel.Children.Add(inner)

    var btn3 = new Button()
    btn3.Left = f32(5.0)
    btn3.Top = f32(5.0)
    btn3.Width = f32(60.0)
    btn3.Height = f32(24.0)
    btn3.Content = ""Nested""
    inner.Children.Add(btn3)

    // GroupBox：内部 Canvas 内容区偏移 (8, 24)。
    var gb = new GroupBox()
    gb.Left = f32(300.0)
    gb.Top = f32(40.0)
    gb.Width = f32(200.0)
    gb.Height = f32(140.0)
    gb.Header = ""Group""
    canvas.Children.Add(gb)

    var gbContent = new Canvas()
    gb.Content = gbContent

    var btn2 = new Button()
    btn2.Left = f32(8.0)
    btn2.Top = f32(8.0)
    btn2.Width = f32(120.0)
    btn2.Height = f32(28.0)
    btn2.Content = ""Grouped""
    gbContent.Children.Add(btn2)

    w.SetClientSize(540, 360)
    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)

    Console.WriteLine(""panel="" + (panel.Bounds.X == f32(20.0) && panel.Bounds.Y == f32(20.0) && panel.Bounds.Width == f32(260.0) && panel.Bounds.Height == f32(160.0)).ToString())
    Console.WriteLine(""btn="" + (btn.Bounds.X == f32(28.0) && btn.Bounds.Y == f32(28.0)).ToString())
    Console.WriteLine(""inner="" + (inner.Bounds.X == f32(30.0) && inner.Bounds.Y == f32(30.0)).ToString())
    Console.WriteLine(""btn3="" + (btn3.Bounds.X == f32(35.0) && btn3.Bounds.Y == f32(35.0)).ToString())
    Console.WriteLine(""gb="" + (gb.Bounds.X == f32(300.0) && gb.Bounds.Y == f32(40.0)).ToString())
    Console.WriteLine(""btn2="" + (btn2.Bounds.X == f32(316.0) && btn2.Bounds.Y == f32(72.0)).ToString())

    var bgFound = false
    var k: i32 = 0
    while k < dl.VertexCount
    {
        if dl.Color(k) == bg
        {
            bgFound = true
        }
        k = k + 1
    }
    Console.WriteLine(""panelbg="" + bgFound.ToString())
    return 0
}";

        private const string Expected =
            "panel=True\nbtn=True\ninner=True\nbtn3=True\ngb=True\nbtn2=True\npanelbg=True\n";

        [Fact]
        public void Retained_Container_PanelGroupBox_LayoutAndPaint_Evaluator()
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
