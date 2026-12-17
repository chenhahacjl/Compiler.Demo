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
    /// R3 窗体设计器核心：DesignDocument 代码生成/回读、生成代码可编译可运行、DesignSurface 选择/拖动/删除。
    /// </summary>
    public class RetainedDesignTests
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
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Design"), "*.co"));
            return files.ToArray();
        }

        private static string Run(List<SyntaxTree> trees)
        {
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());
            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                return writer.ToString().Replace("\r\n", "\n");
            }
            finally
            {
                Console.SetOut(original);
            }
        }

        private const string RoundTripHarness = @"
using System
using System.UI
using System.UI.Controls
using System.UI.Design

function Main(): i32
{
    var doc = new DesignDocument()
    doc.Namespace = ""DesignerDemo""
    doc.ClassName = ""Form2""
    doc.Title = ""Demo""
    doc.Width = 800
    doc.Height = 600

    var b = doc.AddItem(DesignItemKind.Button)
    b.Left = 10
    b.Top = 12
    b.Width = 90
    b.Height = 30
    b.Text = ""OK""

    var t = doc.AddItem(DesignItemKind.TextBox)
    t.Left = 40
    t.Top = 60
    t.Width = 150
    t.Height = 24
    t.Text = ""hello""

    var r = doc.AddItem(DesignItemKind.RadioButton)
    r.Left = 200
    r.Top = 12
    r.Width = 100
    r.Height = 18
    r.Text = ""R1""

    var c = doc.AddItem(DesignItemKind.ComboBox)
    c.Left = 10
    c.Top = 100
    c.Width = 140
    c.Height = 24
    c.Text = ""A;B;C""
    c.SelectedIndex = 1

    var sc = doc.AddItem(DesignItemKind.ScrollViewer)
    sc.Left = 20
    sc.Top = 140
    sc.Width = 180
    sc.Height = 80
    sc.Text = ""scroll""

    var code = DesignCodeWriter.ToCode(doc)
    var back = DesignCodeReader.FromCode(code)
    Console.WriteLine(back.ClassName + ""|"" + back.Title + ""|"" + back.Width.ToString() + ""|"" + back.Height.ToString() + ""|"" + back.Count.ToString())
    var i: i32 = 0
    while i < back.Count
    {
        var item = back.Item(i)
        Console.WriteLine(item.Name + ""|"" + i32(item.Kind).ToString() + ""|"" + item.Left.ToString() + ""|"" + item.Top.ToString() + ""|"" + item.Width.ToString() + ""|"" + item.Height.ToString() + ""|"" + item.Text)
        i = i + 1
    }

    Console.WriteLine(code.Contains(""public partial class Form2"").ToString())
    Console.WriteLine(code.StartsWith(""//  _______"").ToString())
    Console.WriteLine((!code.Contains("" extends Window"")).ToString())
    Console.WriteLine(code.Contains(""private field button1: Button"").ToString())
    Console.WriteLine(code.Contains(""public constructor()"").ToString())
    Console.WriteLine(code.Contains(""InitializeComponent()"").ToString())
    Console.WriteLine(code.Contains(""SuspendLayout()"").ToString())
    Console.WriteLine(code.Contains(""ResumeLayout()"").ToString())
    return 0
}";

        private const string RoundTripExpected =
            "Form2|Demo|800|600|5\n" +
            "button1|0|10|12|90|30|OK\n" +
            "textBox2|2|40|60|150|24|hello\n" +
            "radioButton3|4|200|12|100|18|R1\n" +
            "comboBox4|5|10|100|140|24|A;B;C\n" +
            "scrollViewer5|6|20|140|180|80|scroll\n" +
            "True\nTrue\nTrue\nTrue\nFalse\nTrue\nTrue\nTrue\n";

        [Fact]
        public void Design_CodeWriterReader_RoundTrip_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(RoundTripHarness));
            Assert.Equal(RoundTripExpected, Run(trees));
        }

        private const string CodeOnlyHarness = @"
using System
using System.UI
using System.UI.Design

function Main(): i32
{
    var doc = new DesignDocument()
    doc.Namespace = ""DesignerDemo""
    doc.ClassName = ""Form2""
    doc.Title = ""Demo""
    doc.Width = 800
    doc.Height = 600
    var b = doc.AddItem(DesignItemKind.Button)
    b.Left = 20
    b.Top = 20
    b.Width = 120
    b.Height = 28
    b.Text = ""OK""
    var t = doc.AddItem(DesignItemKind.TextBox)
    t.Left = 128
    t.Top = 78
    t.Width = 160
    t.Height = 24
    var c = doc.AddItem(DesignItemKind.ComboBox)
    c.Left = 20
    c.Top = 100
    c.Width = 140
    c.Height = 24
    c.Text = ""A;B;C""
    var s = doc.AddItem(DesignItemKind.ScrollViewer)
    s.Left = 20
    s.Top = 140
    s.Width = 180
    s.Height = 80
    s.Text = ""scroll""
    Console.Write(DesignCodeWriter.ToCode(doc))
    Console.Write(""\n//===USER===\n"")
    Console.Write(DesignCodeWriter.ToUserCode(doc))
    return 0
}";

        private const string GeneratedConsumer = @"
using System
using System.UI
using DesignerDemo

function Main(): i32
{
    var f = new Form2()
    Console.WriteLine(f.Title)
    f.SetClientSize(640, 480)
    var dl = new ImGuiDrawList(1024)
    f.RenderTo(dl)
    var c0 = f.Content.Children[0]
    var c1 = f.Content.Children[1]
    var c2 = f.Content.Children[2]
    var c3 = f.Content.Children[3]
    Console.WriteLine(i32(c0.Bounds.X).ToString() + ""|"" + i32(c0.Bounds.Y).ToString())
    Console.WriteLine(i32(c1.Bounds.X).ToString() + ""|"" + i32(c1.Bounds.Y).ToString())
    Console.WriteLine(i32(c2.Bounds.X).ToString() + ""|"" + i32(c2.Bounds.Y).ToString())
    Console.WriteLine(i32(c3.Bounds.X).ToString() + ""|"" + i32(c3.Bounds.Y).ToString())
    Console.WriteLine(f.Content.Children.Count.ToString())
    return 0
}";

        private const string ListBoxDesignHarness = @"
using System
using System.UI
using System.UI.Design

function Main(): i32
{
    var doc = new DesignDocument()
    doc.Namespace = ""DesignerDemo""
    doc.ClassName = ""Form3""
    var lb = doc.AddItem(DesignItemKind.ListBox)
    lb.Left = 5
    lb.Top = 6
    lb.Width = 120
    lb.Height = 90
    lb.Text = ""A;B;C""
    lb.SelectedIndex = 2
    var code = DesignCodeWriter.ToCode(doc)
    var back = DesignCodeReader.FromCode(code)
    Console.WriteLine(back.Count.ToString())
    let item = back.Item(0)
    Console.WriteLine(item.Name + ""|"" + i32(item.Kind).ToString() + ""|"" + item.Text + ""|"" + item.SelectedIndex.ToString())
    Console.WriteLine(code.Contains(""new ListBox()"").ToString())
    Console.WriteLine(code.Contains(""listBox1.Items = SplitItems("").ToString())
    return 0
}";

        [Fact]
        public void Design_ListBox_CodeRoundTrip_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(ListBoxDesignHarness));
            Assert.Equal("1\nlistBox1|7|A;B;C|2\nTrue\nTrue\n", Run(trees));
        }

        [Fact]
        public void Design_GeneratedCode_CompilesAndRuns()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(CodeOnlyHarness));
            var code = Run(trees);

            // 分层校验：设计器生成 .Design.co 与用户 partial 分开输出，合并编译。
            const string marker = "\n//===USER===\n";
            var index = code.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(index >= 0, code);
            var designCode = code.Substring(0, index);
            var userCode = code.Substring(index + marker.Length);

            var compiled = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            compiled.Add(SyntaxTree.Parse(designCode));
            compiled.Add(SyntaxTree.Parse(userCode));
            compiled.Add(SyntaxTree.Parse(GeneratedConsumer));
            Assert.Equal("Demo\n20|20\n128|78\n20|100\n20|140\n4\n", Run(compiled));
        }

        private const string SurfaceHarness = @"
using System
using System.UI
using System.UI.Controls
using System.UI.Design

function Main(): i32
{
    var surface = new DesignSurface()
    var w = new Window()
    w.Content = surface
    w.SetClientSize(500, 420)
    surface.AddItem(DesignItemKind.Button)
    surface.AddItem(DesignItemKind.TextBox)
    var dl = new ImGuiDrawList(2048)
    w.RenderTo(dl)

    var io = new ImGuiIO()
    let ix = surface.Bounds.X + f32(25.0)
    let iy = surface.Bounds.Y + f32(22.0)
    io.MouseX = ix
    io.MouseY = iy
    io.SetMouseButton(0, true)
    w.HandleInput(io)
    io.SetMouseButton(0, false)
    w.HandleInput(io)
    Console.WriteLine(""sel="" + surface.SelectedIndex.ToString())

    io.MouseX = ix
    io.MouseY = iy
    io.SetMouseButton(0, true)
    w.HandleInput(io)
    io.MouseX = ix + f32(40.0)
    io.MouseY = iy + f32(20.0)
    w.HandleInput(io)
    io.SetMouseButton(0, false)
    w.HandleInput(io)
    var item = surface.Document.Item(0)
    Console.WriteLine(""move="" + item.Left.ToString() + "","" + item.Top.ToString())

    io.SetKeyDown(46, true)
    w.HandleInput(io)
    io.SetKeyDown(46, false)
    w.HandleInput(io)
    Console.WriteLine(""count="" + surface.Document.Count.ToString())
    return 0
}";

        private const string SurfaceExpected = "sel=0\nmove=60,40\ncount=1\n";

        [Fact]
        public void Design_Surface_SelectDragDelete_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(SurfaceHarness));
            Assert.Equal(SurfaceExpected, Run(trees));
        }

        private const string HistoryHarness = @"
using System
using System.UI
using System.UI.Design

function Main(): i32
{
    var surface = new DesignSurface()
    var history = new DesignHistory()
    surface.History = history

    surface.AddItem(DesignItemKind.Button)
    surface.AddItem(DesignItemKind.TextBox)
    Console.WriteLine(""count="" + surface.Document.Count.ToString())

    Console.WriteLine(""undo="" + surface.Undo().ToString())
    Console.WriteLine(""afterUndo="" + surface.Document.Count.ToString())

    Console.WriteLine(""redo="" + surface.Redo().ToString())
    Console.WriteLine(""afterRedo="" + surface.Document.Count.ToString())

    surface.SelectedIndex = 0
    surface.NudgeSelected(5, 3)
    var item = surface.Document.Item(0)
    Console.WriteLine(""moved="" + item.Left.ToString() + "","" + item.Top.ToString())

    var clone = surface.Document.Clone()
    clone.Item(0).Left = 999
    Console.WriteLine(""indep="" + (surface.Document.Item(0).Left != 999).ToString())

    surface.SelectedIndex = 0
    surface.RemoveSelected()
    Console.WriteLine(""removed="" + surface.Document.Count.ToString())
    Console.WriteLine(""undoRemove="" + surface.Undo().ToString())
    Console.WriteLine(""restored="" + surface.Document.Count.ToString())
    return 0
}";

        private const string HistoryExpected =
            "count=2\nundo=True\nafterUndo=1\nredo=True\nafterRedo=2\nmoved=25,23\nindep=True\nremoved=1\nundoRemove=True\nrestored=2\n";

        [Fact]
        public void Design_History_UndoRedoClone_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(HistoryHarness));
            Assert.Equal(HistoryExpected, Run(trees));
        }

        private const string MultiHarness = @"
using System
using System.UI
using System.UI.Design

function Main(): i32
{
    var surface = new DesignSurface()
    surface.History = new DesignHistory()

    surface.AddItem(DesignItemKind.Button)
    surface.AddItem(DesignItemKind.Button)
    surface.AddItem(DesignItemKind.Button)

    surface.ClearSelection()
    surface.SelectOnly(0)
    surface.ToggleSelected(1)
    surface.ToggleSelected(2)
    Console.WriteLine(""sel="" + surface.SelectedCount.ToString())

    surface.AlignLeft()
    var a = surface.Document.Item(0)
    var b = surface.Document.Item(1)
    var c = surface.Document.Item(2)
    Console.WriteLine(""left="" + a.Left.ToString() + "","" + b.Left.ToString() + "","" + c.Left.ToString())

    surface.AlignTop()
    Console.WriteLine(""top="" + a.Top.ToString() + "","" + b.Top.ToString() + "","" + c.Top.ToString())

    surface.MoveItem(0, 2)
    Console.WriteLine(""order="" + surface.Document.Item(0).Name + "","" + surface.Document.Item(1).Name + "","" + surface.Document.Item(2).Name)

    surface.Undo()
    Console.WriteLine(""undoOrder="" + surface.Document.Item(0).Name + "","" + surface.Document.Item(1).Name + "","" + surface.Document.Item(2).Name)
    return 0
}";

        private const string MultiExpected =
            "sel=3\nleft=20,20,20\ntop=20,20,20\norder=button2,button3,button1\nundoOrder=button1,button2,button3\n";

        [Fact]
        public void Design_MultiSelectAlignReorder_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(MultiHarness));
            Assert.Equal(MultiExpected, Run(trees));
        }
    }
}
