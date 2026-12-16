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
    /// R9.12 新控件：ListView / DataGridView / MenuStrip / ToolStrip / StatusStrip 的选择、点击与键盘交互。
    /// </summary>
    public class RetainedR912ControlsTests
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

class ListProbe extends ListView
{
    public field Changes: i32
    public constructor()
    {
        Changes = 0
    }
}

class GridProbe extends DataGridView
{
    public field Changes: i32
    public constructor()
    {
        Changes = 0
    }
}

class MenuProbe extends MenuStrip
{
    public field Changes: i32
    public field Clicks: i32
    public constructor()
    {
        Changes = 0
        Clicks = 0
    }
}

class ToolProbe extends ToolStrip
{
    public field Changes: i32
    public field Clicks: i32
    public constructor()
    {
        Changes = 0
        Clicks = 0
    }
}

class StatusProbe extends StatusStrip
{
    public field Changes: i32
    public field Clicks: i32
    public constructor()
    {
        Changes = 0
        Clicks = 0
    }
}

function OnListChanged(sender: Object, e: EventArgs): void
{
    let p = sender as ListProbe
    p.Changes = p.Changes + 1
}

function OnGridChanged(sender: Object, e: EventArgs): void
{
    let p = sender as GridProbe
    p.Changes = p.Changes + 1
}

function OnMenuChanged(sender: Object, e: EventArgs): void
{
    let p = sender as MenuProbe
    p.Changes = p.Changes + 1
}

function OnMenuClicked(sender: Object, e: EventArgs): void
{
    let p = sender as MenuProbe
    p.Clicks = p.Clicks + 1
}

function OnToolChanged(sender: Object, e: EventArgs): void
{
    let p = sender as ToolProbe
    p.Changes = p.Changes + 1
}

function OnToolClicked(sender: Object, e: EventArgs): void
{
    let p = sender as ToolProbe
    p.Clicks = p.Clicks + 1
}

function OnStatusChanged(sender: Object, e: EventArgs): void
{
    let p = sender as StatusProbe
    p.Changes = p.Changes + 1
}

function OnStatusClicked(sender: Object, e: EventArgs): void
{
    let p = sender as StatusProbe
    p.Clicks = p.Clicks + 1
}

function Main(): i32
{
    var lv = new ListProbe()
    lv.Columns = ""Name;Age"".Split(';')
    lv.Items = ""Alice|30;Bob|25;Carol|41"".Split(';')
    lv.SelectedIndexChanged += OnListChanged
    lv.SelectedIndex = 1
    lv.SelectedIndex = 1
    Console.WriteLine(""lv1="" + lv.SelectedItem + "","" + lv.Item(1, 1) + "","" + lv.SelectedIndex.ToString() + "","" + lv.Changes.ToString())
    lv.Width = f32(300.0)
    lv.Height = f32(140.0)
    lv.Measure(f32(300.0), f32(140.0))
    lv.ArrangeIn(f32(10.0), f32(20.0), f32(300.0), f32(140.0))
    // 行区从 y=20+1+24=45 开始，行高 24；点击第 2 行（索引 2）。
    lv.OnPointerDown(f32(30.0), f32(105.0))
    Console.WriteLine(""lv2="" + lv.SelectedItem + "","" + lv.SelectedIndex.ToString() + "","" + lv.Changes.ToString())
    lv.OnKeyPressed(40)
    Console.WriteLine(""lv3="" + lv.SelectedIndex.ToString() + "","" + lv.Changes.ToString())

    var g = new GridProbe()
    g.Columns = ""ID;Name"".Split(';')
    g.Rows = ""1|Alpha;2|Beta;3|Gamma"".Split(';')
    g.SelectionChanged += OnGridChanged
    g.SelectedIndex = 1
    Console.WriteLine(""g1="" + g.SelectedItem + "","" + g.CellText(1, 1) + "","" + g.SelectedIndex.ToString() + "","" + g.SelectedColumn.ToString() + "","" + g.Changes.ToString())
    g.SelectedColumn = 1
    Console.WriteLine(""g2="" + g.SelectedItem + "","" + g.Changes.ToString())
    g.Width = f32(220.0)
    g.Height = f32(160.0)
    g.Measure(f32(220.0), f32(160.0))
    g.ArrangeIn(f32(10.0), f32(20.0), f32(220.0), f32(160.0))
    // 表格区从 y=20+1+26=47 开始，行高 26，列宽 109；点击第 2 行（索引 2）第 0 列。
    g.OnPointerDown(f32(31.0), f32(112.0))
    Console.WriteLine(""g3="" + g.SelectedItem + "","" + g.SelectedIndex.ToString() + "","" + g.SelectedColumn.ToString() + "","" + g.Changes.ToString())
    g.OnKeyPressed(39)
    Console.WriteLine(""g4="" + g.SelectedItem + "","" + g.SelectedColumn.ToString() + "","" + g.Changes.ToString())
    g.OnKeyPressed(38)
    Console.WriteLine(""g5="" + g.SelectedItem + "","" + g.SelectedIndex.ToString() + "","" + g.SelectedColumn.ToString() + "","" + g.Changes.ToString())
    g.OnKeyPressed(40)
    g.OnKeyPressed(40)
    Console.WriteLine(""g6="" + g.SelectedIndex.ToString() + "","" + g.Changes.ToString())

    var menu = new MenuProbe()
    menu.Items = ""File;Edit;View"".Split(';')
    menu.SelectedIndexChanged += OnMenuChanged
    menu.ItemClicked += OnMenuClicked
    menu.Width = f32(300.0)
    menu.Height = f32(26.0)
    menu.Measure(f32(300.0), f32(26.0))
    menu.ArrangeIn(f32(10.0), f32(20.0), f32(300.0), f32(26.0))
    menu.OnPointerDown(f32(20.0), f32(30.0))
    menu.OnKeyPressed(39)
    menu.OnKeyPressed(13)
    Console.WriteLine(""menu="" + menu.SelectedItem + "","" + menu.SelectedIndex.ToString() + "","" + menu.Changes.ToString() + "","" + menu.Clicks.ToString() + "","" + menu.Focusable.ToString())

    var tool = new ToolProbe()
    tool.Items = ""New;Open;Save"".Split(';')
    tool.SelectedIndexChanged += OnToolChanged
    tool.ItemClicked += OnToolClicked
    tool.Width = f32(240.0)
    tool.Height = f32(30.0)
    tool.Measure(f32(240.0), f32(30.0))
    tool.ArrangeIn(f32(0.0), f32(0.0), f32(240.0), f32(30.0))
    tool.OnPointerDown(f32(15.0), f32(15.0))
    tool.OnKeyPressed(39)
    tool.OnKeyPressed(13)
    Console.WriteLine(""tool="" + tool.SelectedItem + "","" + tool.SelectedIndex.ToString() + "","" + tool.Changes.ToString() + "","" + tool.Clicks.ToString() + "","" + tool.Focusable.ToString())

    var status = new StatusProbe()
    status.Items = ""Ready;Ln 1"".Split(';')
    status.SelectedIndexChanged += OnStatusChanged
    status.ItemClicked += OnStatusClicked
    status.Width = f32(200.0)
    status.Height = f32(24.0)
    status.Measure(f32(200.0), f32(24.0))
    status.ArrangeIn(f32(0.0), f32(0.0), f32(200.0), f32(24.0))
    status.OnPointerDown(f32(15.0), f32(12.0))
    status.OnKeyPressed(39)
    status.OnKeyPressed(13)
    Console.WriteLine(""status="" + status.SelectedItem + "","" + status.SelectedIndex.ToString() + "","" + status.Changes.ToString() + "","" + status.Clicks.ToString() + "","" + status.Focusable.ToString())

    // 渲染冒烟：把新控件放进 Canvas/Window 渲染到 DrawList，确保各 RenderCore 在真实布局下不崩溃。
    var win = new Window()
    var root = new Canvas()
    win.Content = root
    root.Children.Add(lv)
    root.Children.Add(g)
    root.Children.Add(menu)
    root.Children.Add(tool)
    root.Children.Add(status)
    win.SetClientSize(840, 600)
    var dl = new ImGuiDrawList(16384)
    win.RenderTo(dl)
    Console.WriteLine(""render="" + (dl.VertexCount > 0).ToString())
    return 0
}";

        private const string Expected =
            "lv1=Bob|25,25,1,1\n" +
            "lv2=Carol|41,2,2\n" +
            "lv3=2,2\n" +
            "g1=2,Beta,1,0,1\n" +
            "g2=Beta,2\n" +
            "g3=3,2,0,3\n" +
            "g4=Gamma,1,4\n" +
            "g5=Beta,1,1,5\n" +
            "g6=2,6\n" +
            "menu=Edit,1,2,2,False\n" +
            "tool=Open,1,2,2,True\n" +
            "status=Ln 1,1,2,2,False\n" +
            "render=True\n";

        [Fact]
        public void Retained_R912Controls_EventsAndNavigation_Evaluator()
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
