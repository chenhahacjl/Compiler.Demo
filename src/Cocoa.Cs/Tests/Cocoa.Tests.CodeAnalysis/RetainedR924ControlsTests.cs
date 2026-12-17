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
    /// R9.24 运行时控件增强：
    /// 1) ComboBox 弹层固定 6 行，支持滚轮（不穿透到底层 ScrollViewer）、滚动条拖动、
    ///    键盘 Up/Down 自动滚动，且点击弹层外关闭后不会在同一次点击重新打开；
    /// 2) NumericUpDown 聚焦后直接键入整数（Enter/Tab/失焦提交并钳制，Esc 取消，
    ///    Backspace/Delete、步进按钮/方向键/滚轮仍有效，外部 Value 赋值退出编辑态）；
    /// 3) ListView / DataGridView 拖动表头分隔线调整列宽（相邻列联动、最小宽度、
    ///    列/数据变更重置、调整后命中测试使用新列宽）。
    /// </summary>
    public class RetainedR924ControlsTests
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

        private static void EvaluateHarness(string harness, string expected)
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(harness));
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());

            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                var output = writer.ToString().Replace("\r\n", "\n");
                Assert.Equal(expected, output);
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                Assert.True(false, "EX: " + ex.Message + "\nOUT:\n" + writer.ToString());
            }
            finally
            {
                Console.SetOut(original);
            }
        }

        private const string ComboHarness = @"
using System
using System.UI
using System.UI.Controls

function TenItems(): string[]
{
    var a = new string[10]
    var i: i32 = 0
    while i < 10
    {
        a[i] = ""Item "" + i.ToString()
        i = i + 1
    }

    return a
}

function Press(w: Window, io: ImGuiIO, vk: i32): void
{
    io.SetKeyDown(vk, true)
    w.HandleInput(io)
    io.SetKeyDown(vk, false)
    w.HandleInput(io)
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

function Wheel(w: Window, io: ImGuiIO, x: f32, y: f32, delta: f32): void
{
    io.MouseX = x
    io.MouseY = y
    io.MouseWheel = delta
    w.HandleInput(io)
}

function Main(): i32
{
    var w = new Window()
    w.Padding = f32(0.0)
    w.SetClientSize(420, 420)
    var canvas = new Canvas()
    w.Content = canvas

    var combo = new ComboBox()
    combo.Left = f32(20.0)
    combo.Top = f32(20.0)
    combo.Width = f32(200.0)
    combo.Height = f32(28.0)
    combo.Items = TenItems()
    combo.SelectedIndex = 0
    canvas.Children.Add(combo)

    var scroll = new ScrollViewer()
    scroll.Left = f32(20.0)
    scroll.Top = f32(70.0)
    scroll.Width = f32(200.0)
    scroll.Height = f32(120.0)
    var lines = new StackPanel()
    lines.Spacing = f32(2.0)
    var k: i32 = 0
    while k < 10
    {
        var line = new TextBlock()
        line.Text = ""line "" + k.ToString()
        lines.Children.Add(line)
        k = k + 1
    }

    scroll.Content = lines
    canvas.Children.Add(scroll)

    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)
    var io = new ImGuiIO()

    combo.Focus()
    w.HandleInput(io)
    Press(w, io, 13)
    Console.WriteLine(""open="" + combo.IsDropDownOpen.ToString() + "",sel="" + combo.SelectedIndex.ToString() + "",top="" + combo.TopIndex.ToString())
    // 弹层从 y=48 起，6 行 * 28 = 168；第 6 行中心命中，第 7 行之外不命中。
    Console.WriteLine(""hit="" + combo.PopupHitTest(f32(30.0), f32(48.0 + 28.0 * 5.5)).ToString() + "","" + combo.PopupHitTest(f32(30.0), f32(48.0 + 28.0 * 6.5)).ToString())

    // 弹层覆盖 y=48..216，底层 ScrollViewer 位于 y=70..190：滚轮只滚弹层。
    Wheel(w, io, f32(120.0), f32(150.0), f32(-1.0))
    Console.WriteLine(""wheel="" + combo.TopIndex.ToString() + "",under="" + i32(scroll.VerticalOffset).ToString())

    var i: i32 = 0
    while i < 10
    {
        Wheel(w, io, f32(120.0), f32(150.0), f32(-1.0))
        i = i + 1
    }

    Console.WriteLine(""max="" + combo.TopIndex.ToString())
    i = 0
    while i < 10
    {
        Wheel(w, io, f32(120.0), f32(150.0), f32(1.0))
        i = i + 1
    }

    Console.WriteLine(""min="" + combo.TopIndex.ToString())

    i = 0
    while i < 7
    {
        Press(w, io, 40)
        i = i + 1
    }

    Console.WriteLine(""keys="" + combo.SelectedIndex.ToString() + "","" + combo.TopIndex.ToString())
    i = 0
    while i < 7
    {
        Press(w, io, 38)
        i = i + 1
    }

    Console.WriteLine(""keys2="" + combo.SelectedIndex.ToString() + "","" + combo.TopIndex.ToString())

    // 滚动条位于 x=210..220；按下底部滑块拖到顶部。
    io.MouseX = f32(212.0)
    io.MouseY = f32(212.0)
    io.SetMouseButton(0, true)
    w.HandleInput(io)
    Console.WriteLine(""d1="" + combo.TopIndex.ToString() + "","" + combo.IsDropDownOpen.ToString())
    io.MouseY = f32(120.0)
    w.HandleInput(io)
    Console.WriteLine(""d2="" + combo.TopIndex.ToString())
    io.MouseY = f32(52.0)
    w.HandleInput(io)
    Console.WriteLine(""d3="" + combo.TopIndex.ToString())
    io.SetMouseButton(0, false)
    w.HandleInput(io)
    Console.WriteLine(""d4="" + combo.TopIndex.ToString() + "","" + combo.IsDropDownOpen.ToString())

    // 再次从顶部拖到底部。
    io.MouseX = f32(212.0)
    io.MouseY = f32(52.0)
    io.SetMouseButton(0, true)
    w.HandleInput(io)
    io.MouseY = f32(212.0)
    w.HandleInput(io)
    io.SetMouseButton(0, false)
    w.HandleInput(io)
    Console.WriteLine(""d5="" + combo.TopIndex.ToString())
    w.RenderTo(dl)

    // top=4 时点击首行：应选中下标 4 并关闭。
    Click(w, io, f32(100.0), f32(62.0))
    Console.WriteLine(""pick="" + combo.SelectedIndex.ToString() + "","" + combo.IsDropDownOpen.ToString())

    // 点击下拉框打开；打开状态下再次点击下拉框应关闭而不是立即重开。
    Click(w, io, f32(100.0), f32(34.0))
    Console.WriteLine(""reopen="" + combo.IsDropDownOpen.ToString())
    Click(w, io, f32(100.0), f32(34.0))
    Console.WriteLine(""reclick="" + combo.IsDropDownOpen.ToString())

    // 弹层关闭后滚轮应正常滚动底层 ScrollViewer。
    Wheel(w, io, f32(100.0), f32(150.0), f32(-1.0))
    Console.WriteLine(""under2="" + i32(scroll.VerticalOffset + f32(0.5)).ToString())
    w.RenderTo(dl)
    return 0
}";

        private const string ComboExpected =
            "open=True,sel=0,top=0\n" +
            "hit=True,False\n" +
            "wheel=1,under=0\n" +
            "max=4\n" +
            "min=0\n" +
            "keys=7,2\n" +
            "keys2=0,0\n" +
            "d1=4,True\n" +
            "d2=1\n" +
            "d3=0\n" +
            "d4=0,True\n" +
            "d5=4\n" +
            "pick=4,False\n" +
            "reopen=True\n" +
            "reclick=False\n" +
            "under2=30\n";

        [Fact]
        public void ComboBox_PopupScrollDragAndWheel_Evaluator()
        {
            EvaluateHarness(ComboHarness, ComboExpected);
        }

        private const string NumericHarness = @"
using System
using System.UI
using System.UI.Controls

class NumProbe extends NumericUpDown
{
    public field Changes: i32

    public constructor()
    {
        Changes = 0
    }
}

class CountCommand extends ICommand
{
    public field Calls: i32

    public constructor()
    {
        Calls = 0
    }

    public function Execute(): void
    {
        Calls = Calls + 1
    }
}

function OnNumChanged(sender: Object, e: EventArgs): void
{
    let p = sender as NumProbe
    p.Changes = p.Changes + 1
}

function Press(w: Window, io: ImGuiIO, vk: i32): void
{
    io.SetKeyDown(vk, true)
    w.HandleInput(io)
    io.SetKeyDown(vk, false)
    w.HandleInput(io)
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

function TypeText(w: Window, io: ImGuiIO, text: string): void
{
    var i: i32 = 0
    while i < text.Length
    {
        io.AddInputCharacter(i32(text[i]))
        i = i + 1
    }

    w.HandleInput(io)
}

function Main(): i32
{
    var w = new Window()
    w.Padding = f32(0.0)
    w.SetClientSize(360, 200)
    var canvas = new Canvas()
    w.Content = canvas

    var num = new NumProbe()
    num.Left = f32(20.0)
    num.Top = f32(20.0)
    num.Width = f32(140.0)
    num.Height = f32(28.0)
    num.Minimum = -10
    num.Maximum = 50
    num.Value = 5
    var cmd = new CountCommand()
    num.Command = cmd
    num.ValueChanged += OnNumChanged
    num.Changes = 0
    cmd.Calls = 0
    canvas.Children.Add(num)

    var box = new TextBox()
    box.Left = f32(20.0)
    box.Top = f32(70.0)
    box.Width = f32(140.0)
    box.Height = f32(28.0)
    canvas.Children.Add(box)

    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)
    var io = new ImGuiIO()

    num.Focus()
    w.HandleInput(io)
    TypeText(w, io, ""42"")
    Console.WriteLine(""type="" + num.Value.ToString() + "","" + num.IsEditing.ToString() + "","" + num.Changes.ToString())
    w.RenderTo(dl)
    Press(w, io, 13)
    Console.WriteLine(""enter="" + num.Value.ToString() + "","" + num.IsEditing.ToString() + "","" + num.Changes.ToString())

    TypeText(w, io, ""99"")
    Press(w, io, 13)
    Console.WriteLine(""clamp="" + num.Value.ToString())

    TypeText(w, io, ""-7"")
    Press(w, io, 9)
    Console.WriteLine(""tab="" + num.Value.ToString() + "","" + num.IsEditing.ToString() + "","" + box.IsFocused.ToString())

    num.Focus()
    w.HandleInput(io)
    TypeText(w, io, ""60"")
    Press(w, io, 13)
    Console.WriteLine(""clamp2="" + num.Value.ToString())

    TypeText(w, io, ""25"")
    Press(w, io, 27)
    Console.WriteLine(""esc="" + num.Value.ToString() + "","" + num.IsEditing.ToString())

    TypeText(w, io, ""a"")
    Console.WriteLine(""alpha="" + num.IsEditing.ToString())
    TypeText(w, io, ""-"")
    Press(w, io, 13)
    Console.WriteLine(""invalid="" + num.Value.ToString() + "","" + num.IsEditing.ToString())

    TypeText(w, io, ""-12"")
    Press(w, io, 13)
    Console.WriteLine(""neg="" + num.Value.ToString())

    TypeText(w, io, ""123"")
    Press(w, io, 8)
    Press(w, io, 13)
    Console.WriteLine(""back="" + num.Value.ToString())

    TypeText(w, io, ""77"")
    num.Value = 30
    Console.WriteLine(""ext="" + num.Value.ToString() + "","" + num.IsEditing.ToString())

    Press(w, io, 38)
    Press(w, io, 40)
    Console.WriteLine(""arrow="" + num.Value.ToString())

    io.MouseX = f32(80.0)
    io.MouseY = f32(34.0)
    io.MouseWheel = f32(-1.0)
    w.HandleInput(io)
    Console.WriteLine(""wheel="" + num.Value.ToString())

    // 右侧按钮：x=120..140 减，x=140..160 加。
    Click(w, io, f32(150.0), f32(34.0))
    Click(w, io, f32(130.0), f32(34.0))
    Console.WriteLine(""buttons="" + num.Value.ToString())

    TypeText(w, io, ""7"")
    Click(w, io, f32(150.0), f32(34.0))
    Console.WriteLine(""editStep="" + num.Value.ToString() + "","" + num.IsEditing.ToString())

    TypeText(w, io, ""-"")
    Press(w, io, 38)
    Console.WriteLine(""dashStep="" + num.Value.ToString())
    Console.WriteLine(""events="" + num.Changes.ToString() + "","" + cmd.Calls.ToString())
    w.RenderTo(dl)
    return 0
}";

        private const string NumericExpected =
            "type=5,True,0\n" +
            "enter=42,False,1\n" +
            "clamp=50\n" +
            "tab=-7,False,True\n" +
            "clamp2=50\n" +
            "esc=50,False\n" +
            "alpha=False\n" +
            "invalid=50,False\n" +
            "neg=-10\n" +
            "back=12\n" +
            "ext=30,False\n" +
            "arrow=30\n" +
            "wheel=29\n" +
            "buttons=29\n" +
            "editStep=8,False\n" +
            "dashStep=9\n" +
            "events=14,14\n";

        [Fact]
        public void NumericUpDown_DirectTypingAndCommit_Evaluator()
        {
            EvaluateHarness(NumericHarness, NumericExpected);
        }

        private const string ColumnResizeHarness = @"
using System
using System.UI
using System.UI.Controls

function RowItems3(): string[]
{
    var a = new string[3]
    a[0] = ""Alice|30""
    a[1] = ""Bob|25""
    a[2] = ""Carol|41""
    return a
}

function RowItems10(): string[]
{
    var a = new string[10]
    var i: i32 = 0
    while i < 10
    {
        a[i] = ""Name"" + i.ToString() + ""|"" + i.ToString()
        i = i + 1
    }

    return a
}

function GridRows3(): string[]
{
    var a = new string[3]
    a[0] = ""1|Alpha""
    a[1] = ""2|Beta""
    a[2] = ""3|Gamma""
    return a
}

function RoundW(v: f32): i32
{
    return i32(v + f32(0.5))
}

function OrderName(o: SortOrder): string
{
    if o == SortOrder.Ascending
    {
        return ""Ascending""
    }

    if o == SortOrder.Descending
    {
        return ""Descending""
    }

    return ""None""
}

function Main(): i32
{
    var w = new Window()
    w.Padding = f32(0.0)
    w.SetClientSize(480, 360)
    var canvas = new Canvas()
    w.Content = canvas

    var lv = new ListView()
    lv.Left = f32(10.0)
    lv.Top = f32(20.0)
    lv.Width = f32(300.0)
    lv.Height = f32(140.0)
    lv.Columns = ""Name;Age"".Split(';')
    lv.Items = RowItems3()
    canvas.Children.Add(lv)

    var grid = new DataGridView()
    grid.Left = f32(10.0)
    grid.Top = f32(180.0)
    grid.Width = f32(280.0)
    grid.Height = f32(160.0)
    grid.Columns = ""ID;Name"".Split(';')
    grid.Rows = GridRows3()
    canvas.Children.Add(grid)

    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)

    // 行区宽 300-2=298，两列各 149。
    Console.WriteLine(""l0="" + RoundW(lv.GetColumnWidth(0)).ToString() + "","" + RoundW(lv.GetColumnWidth(1)).ToString())

    // 表头位于 y=21..45，首条分隔线 x=10+1+149=160；右拖 60 -> 209/89。
    lv.OnPointerDown(f32(160.0), f32(32.0))
    lv.OnPointerMove(f32(220.0), f32(32.0))
    lv.OnPointerUp(f32(220.0), f32(32.0))
    Console.WriteLine(""l1="" + RoundW(lv.GetColumnWidth(0)).ToString() + "","" + RoundW(lv.GetColumnWidth(1)).ToString())

    // 调整后 x=190 落在第 0 列（原等宽布局下属于第 1 列）：点击表头排序应选第 0 列。
    lv.OnPointerDown(f32(190.0), f32(32.0))
    lv.OnPointerUp(f32(190.0), f32(32.0))
    Console.WriteLine(""sort="" + lv.SortColumn.ToString() + "","" + OrderName(lv.SortOrder))

    // 左拖超过边界：最小列宽 20 -> 20/278。
    lv.OnPointerDown(f32(220.0), f32(32.0))
    lv.OnPointerMove(f32(-500.0), f32(32.0))
    lv.OnPointerUp(f32(-500.0), f32(32.0))
    Console.WriteLine(""lmin="" + RoundW(lv.GetColumnWidth(0)).ToString() + "","" + RoundW(lv.GetColumnWidth(1)).ToString())

    // 修改 Columns 重置等宽（3 列 -> 298/3 = 99.33）。
    lv.Columns = ""A;B;C"".Split(';')
    Console.WriteLine(""lreset="" + RoundW(lv.GetColumnWidth(0)).ToString() + "","" + RoundW(lv.GetColumnWidth(1)).ToString() + "","" + RoundW(lv.GetColumnWidth(2)).ToString())

    // 修改 Items（10 行触发滚动条，行区宽 288）重置等宽 -> 96。
    lv.Items = RowItems10()
    Console.WriteLine(""litems="" + RoundW(lv.GetColumnWidth(0)).ToString() + "","" + RoundW(lv.GetColumnWidth(1)).ToString() + "","" + RoundW(lv.GetColumnWidth(2)).ToString())

    // DataGridView：表区宽 280-2=278，两列各 139；表头 y=181..207，分隔线 x=10+1+139=150。
    Console.WriteLine(""g0="" + RoundW(grid.GetColumnWidth(0)).ToString() + "","" + RoundW(grid.GetColumnWidth(1)).ToString())
    grid.OnPointerDown(f32(150.0), f32(194.0))
    grid.OnPointerMove(f32(200.0), f32(194.0))
    grid.OnPointerUp(f32(200.0), f32(194.0))
    Console.WriteLine(""g1="" + RoundW(grid.GetColumnWidth(0)).ToString() + "","" + RoundW(grid.GetColumnWidth(1)).ToString())

    // 调整后 x=170 属于第 0 列（等宽布局下应为第 1 列）：点击第 0 行应选 (0,0)。
    grid.SelectedIndex = 0
    grid.SelectedColumn = 1
    grid.OnPointerDown(f32(170.0), f32(212.0))
    grid.OnPointerUp(f32(170.0), f32(212.0))
    Console.WriteLine(""gcell="" + grid.SelectedIndex.ToString() + "","" + grid.SelectedColumn.ToString())

    // 非分隔线的表头点击保持忽略，不改变选中。
    grid.OnPointerDown(f32(170.0), f32(194.0))
    grid.OnPointerUp(f32(170.0), f32(194.0))
    Console.WriteLine(""ghdr="" + grid.SelectedIndex.ToString() + "","" + grid.SelectedColumn.ToString())

    // 再拖一次（分隔线在 x=200）与最小宽度钳制。
    grid.OnPointerDown(f32(203.0), f32(194.0))
    grid.OnPointerMove(f32(253.0), f32(194.0))
    grid.OnPointerUp(f32(253.0), f32(194.0))
    Console.WriteLine(""g2="" + RoundW(grid.GetColumnWidth(0)).ToString() + "","" + RoundW(grid.GetColumnWidth(1)).ToString())

    grid.OnPointerDown(f32(253.0), f32(194.0))
    grid.OnPointerMove(f32(753.0), f32(194.0))
    grid.OnPointerUp(f32(753.0), f32(194.0))
    Console.WriteLine(""gmin="" + RoundW(grid.GetColumnWidth(0)).ToString() + "","" + RoundW(grid.GetColumnWidth(1)).ToString())

    // 修改 Rows 重置等宽。
    grid.Rows = GridRows3()
    Console.WriteLine(""greset="" + RoundW(grid.GetColumnWidth(0)).ToString() + "","" + RoundW(grid.GetColumnWidth(1)).ToString())

    w.RenderTo(dl)
    return 0
}";

        private const string ColumnResizeExpected =
            "l0=149,149\n" +
            "l1=209,89\n" +
            "sort=0,Ascending\n" +
            "lmin=20,278\n" +
            "lreset=99,99,99\n" +
            "litems=96,96,96\n" +
            "g0=139,139\n" +
            "g1=189,89\n" +
            "gcell=0,0\n" +
            "ghdr=0,0\n" +
            "g2=239,39\n" +
            "gmin=258,20\n" +
            "greset=139,139\n";

        [Fact]
        public void ListView_DataGridView_DraggableColumnWidths_Evaluator()
        {
            EvaluateHarness(ColumnResizeHarness, ColumnResizeExpected);
        }
    }
}
