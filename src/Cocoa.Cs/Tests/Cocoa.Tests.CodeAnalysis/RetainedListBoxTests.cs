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
    /// ListBox：条目/选中/键盘/鼠标/滚轮/滚动条/SelectedIndexChanged/渲染文本。
    /// </summary>
    public class RetainedListBoxTests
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
using System.UI.Text

class ListProbe extends ListBox
{
    public field Changes: i32

    public constructor()
    {
        Changes = 0
    }
}

function OnProbeChanged(sender: Object, e: EventArgs): void
{
    let probe = sender as ListProbe
    probe.Changes = probe.Changes + 1
}

function Main(): i32
{
    var lb = new ListBox()
    lb.Add(""Alpha"")
    lb.Add(""Beta"")
    lb.Add(""Gamma"")
    Console.WriteLine(""count="" + lb.Count.ToString())
    Console.WriteLine(""item="" + lb.Item(1))
    Console.WriteLine(""sel="" + lb.SelectedIndex.ToString())

    lb.SelectedIndex = 2
    Console.WriteLine(""sel2="" + lb.SelectedIndex.ToString() + "","" + lb.SelectedItem)

    lb.SelectedIndex = 99
    Console.WriteLine(""clamp="" + lb.SelectedIndex.ToString())

    lb.SelectedIndex = -5
    Console.WriteLine(""neg="" + lb.SelectedIndex.ToString())

    lb.SelectedIndex = -1
    lb.OnKeyPressed(40)
    Console.WriteLine(""down1="" + lb.SelectedIndex.ToString())
    lb.OnKeyPressed(40)
    Console.WriteLine(""down2="" + lb.SelectedIndex.ToString())
    lb.OnKeyPressed(36)
    Console.WriteLine(""home="" + lb.SelectedIndex.ToString())
    lb.OnKeyPressed(35)
    Console.WriteLine(""end="" + lb.SelectedIndex.ToString())

    lb.Width = f32(200.0)
    lb.Height = f32(100.0)
    lb.Measure(f32(200.0), f32(100.0))
    lb.ArrangeIn(f32(0.0), f32(0.0), f32(200.0), f32(100.0))
    let rowY = lb.Bounds.Y + f32(2.0) + f32(22.0) + f32(5.0)
    lb.OnPointerDown(f32(20.0), rowY)
    Console.WriteLine(""click="" + lb.SelectedIndex.ToString())

    var probe = new ListProbe()
    probe.Add(""A"")
    probe.Add(""B"")
    probe.Add(""C"")
    probe.SelectedIndexChanged += OnProbeChanged
    probe.SelectedIndex = 1
    Console.WriteLine(""changes="" + probe.Changes.ToString())

    var bulk = new ListBox()
    var arr = new string[3]
    arr[0] = ""X""
    arr[1] = ""Y""
    arr[2] = ""Z""
    bulk.Items = arr
    Console.WriteLine(""bulk="" + bulk.Count.ToString() + "","" + bulk.Item(2))

    var sc = new ListBox()
    var i: i32 = 0
    while i < 30
    {
        sc.Add(""row"" + i.ToString())
        i = i + 1
    }

    sc.Width = f32(160.0)
    sc.Height = f32(80.0)
    sc.Measure(f32(160.0), f32(80.0))
    sc.ArrangeIn(f32(0.0), f32(0.0), f32(160.0), f32(80.0))
    var dl = new ImGuiDrawList(4096)
    var style = new ImGuiStyle()
    style.MakeDark()
    var ctx = new RenderContext(dl, style, new ApproximateTextEngine())
    sc.Render(ctx)
    Console.WriteLine(""visible="" + (dl.TextCount >= 3 && dl.TextCount <= 5).ToString())

    sc.OnMouseWheel(f32(20.0), f32(20.0), f32(-1.0))
    Console.WriteLine(""scroll="" + sc.ScrollOffset.ToString())
    sc.SelectedIndex = 29
    Console.WriteLine(""endOffset="" + sc.ScrollOffset.ToString())
    return 0
}";

        private const string Expected =
            "count=3\nitem=Beta\nsel=-1\nsel2=2,Gamma\nclamp=2\nneg=-1\n" +
            "down1=0\ndown2=1\nhome=0\nend=2\nclick=1\nchanges=1\n" +
            "bulk=3,Z\nvisible=True\nscroll=30\nendOffset=584\n";

        [Fact]
        public void Retained_ListBox_ItemsSelectionKeyboardWheel_Evaluator()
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
