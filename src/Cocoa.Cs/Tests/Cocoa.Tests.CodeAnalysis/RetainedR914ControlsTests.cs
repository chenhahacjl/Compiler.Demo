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
    /// R9.14 控件与通用对话框：MessageBox/Open/Save/Folder/ColorDialog（可注入 provider）、
    /// ContextMenuStrip、MenuStrip 子菜单/分隔线/快捷键、TextBox 多行/密码/只读、
    /// FlowLayoutPanel、SplitContainer、DataGridView 单元格编辑、ListView 排序/复选框。
    /// </summary>
    public class RetainedR914ControlsTests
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
using System.UI.Platform

class FakeDialogs extends INativeDialogs
{
    public field OpenPath: string
    public field SavePath: string
    public field FolderPath: string
    public field ColorAccepted: bool
    public field ColorValue: i32
    public field OpenCalls: i32
    public field SaveCalls: i32
    public field FolderCalls: i32
    public field ColorCalls: i32
    public field LastExt: string
    public field MsgFlags: i32
    public field MsgResult: i32
    public field MsgCalls: i32

    public constructor()
    {
        MsgFlags = 0
        MsgResult = 1
        MsgCalls = 0
        OpenPath = """"
        SavePath = """"
        FolderPath = """"
        ColorAccepted = false
        ColorValue = 0
        OpenCalls = 0
        SaveCalls = 0
        FolderCalls = 0
        ColorCalls = 0
        LastExt = """"
    }

    public function OpenFile(title: string, filter: string, initialDir: string, fileName: string): string
    {
        OpenCalls = OpenCalls + 1
        return OpenPath
    }

    public function SaveFile(title: string, filter: string, initialDir: string, fileName: string, defaultExt: string): string
    {
        SaveCalls = SaveCalls + 1
        LastExt = defaultExt
        return SavePath
    }

    public function PickFolder(title: string, initialDir: string): string
    {
        FolderCalls = FolderCalls + 1
        return FolderPath
    }

    public function PickColor(initialColor: i32): ColorPickResult
    {
        ColorCalls = ColorCalls + 1
        var r = new ColorPickResult()
        r.Accepted = ColorAccepted
        r.Color = ColorValue
        return r
    }

    public function ShowMessage(text: string, title: string, flags: i32): i32
    {
        MsgCalls = MsgCalls + 1
        MsgFlags = flags
        return MsgResult
    }
}

class CtxProbe extends ContextMenuStrip
{
    public field Clicks: i32
    public field Changes: i32
    public constructor()
    {
        Clicks = 0
        Changes = 0
    }
}

class MenuProbe2 extends MenuStrip
{
    public field Clicks: i32
    public field Changes: i32
    public constructor()
    {
        Clicks = 0
        Changes = 0
    }
}

function OnCtxClicked(sender: Object, e: EventArgs): void
{
    let p = sender as CtxProbe
    p.Clicks = p.Clicks + 1
}

function OnCtxChanged(sender: Object, e: EventArgs): void
{
    let p = sender as CtxProbe
    p.Changes = p.Changes + 1
}

function OnMenu2Clicked(sender: Object, e: EventArgs): void
{
    let p = sender as MenuProbe2
    p.Clicks = p.Clicks + 1
}

function OnMenu2Changed(sender: Object, e: EventArgs): void
{
    let p = sender as MenuProbe2
    p.Changes = p.Changes + 1
}

function KeyDownUp(w: Window, io: ImGuiIO, vk: i32): void
{
    io.SetKeyDown(vk, true)
    w.HandleInput(io)
    io.SetKeyDown(vk, false)
    w.HandleInput(io)
}

function Main(): i32
{
    // ── 通用对话框（注入假 provider）──
    var fake = new FakeDialogs()
    fake.OpenPath = ""C:\\tmp\\a.txt""
    fake.SavePath = ""C:\\tmp\\b.txt""
    fake.FolderPath = ""C:\\tmp\\dir""
    fake.ColorAccepted = true
    fake.ColorValue = -1
    Application.SetNativeDialogs(fake)

    var ofd = new OpenFileDialog()
    ofd.Title = ""Open""
    ofd.Filter = ""Text|*.txt""
    ofd.FileName = ""init.txt""
    let r1 = ofd.ShowDialog()
    var ofd2 = new OpenFileDialog()
    fake.OpenPath = """"
    let r2 = ofd2.ShowDialog()
    Console.WriteLine(""dlg1="" + i32(r1).ToString() + "","" + ofd.FileName + "","" + i32(r2).ToString() + "","" + ofd2.FileName + "","" + fake.OpenCalls.ToString())

    var sfd = new SaveFileDialog()
    sfd.DefaultExt = ""txt""
    let sr = sfd.ShowDialog()
    Console.WriteLine(""dlg2="" + i32(sr).ToString() + "","" + sfd.FileName + "","" + fake.LastExt)

    var fbd = new FolderBrowserDialog()
    fbd.Description = ""Pick""
    let fr = fbd.ShowDialog()
    Console.WriteLine(""dlg3="" + i32(fr).ToString() + "","" + fbd.SelectedPath)

    var cd = new ColorDialog()
    cd.Color = 0
    let cr = cd.ShowDialog()
    Console.WriteLine(""dlg4="" + i32(cr).ToString() + "","" + cd.Color.ToString())
    fake.ColorAccepted = false
    let cr2 = cd.ShowDialog()
    Console.WriteLine(""dlg5="" + i32(cr2).ToString() + "","" + cd.Color.ToString())

    // MessageBox：按钮/图标/默认按钮标志与结果映射
    fake.MsgResult = 6
    let mr = MessageBox.Show(""Save?"", ""Title"", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
    Console.WriteLine(""msg="" + i32(mr).ToString() + "","" + fake.MsgFlags.ToString() + "","" + fake.MsgCalls.ToString())

    // ── ContextMenuStrip：右键弹出 + 键盘跳过分隔线 + Enter 触发 ──
    var w = new Window()
    var btn = new Button()
    btn.Content = ""Ctx""
    btn.Left = f32(20.0)
    btn.Top = f32(20.0)
    btn.Width = f32(120.0)
    btn.Height = f32(32.0)
    var root = new Canvas()
    root.Children.Add(btn)
    w.Content = root
    w.SetClientSize(500, 360)
    var dl0 = new ImGuiDrawList(4096)
    w.RenderTo(dl0)

    var ctx = new CtxProbe()
    ctx.Items = ""Copy\tCtrl+C;-;Paste"".Split(';')
    ctx.ItemClicked += OnCtxClicked
    ctx.SelectedIndexChanged += OnCtxChanged
    btn.ContextMenuStrip = ctx
    var io = new ImGuiIO()
    io.MouseX = f32(50.0)
    io.MouseY = f32(30.0)
    io.SetMouseButton(1, true)
    w.HandleInput(io)
    io.SetMouseButton(1, false)
    w.HandleInput(io)
    Console.WriteLine(""ctx1="" + (w.Popup == ctx).ToString() + "","" + ctx.IsOpen.ToString() + "","" + ctx.Count.ToString())
    KeyDownUp(w, io, 40)
    KeyDownUp(w, io, 40)
    Console.WriteLine(""ctx2="" + ctx.SelectedItem + "","" + ctx.SelectedIndex.ToString() + "","" + ctx.Changes.ToString())
    KeyDownUp(w, io, 13)
    Console.WriteLine(""ctx3="" + ctx.IsOpen.ToString() + "","" + ctx.Clicks.ToString() + "","" + (w.Popup == null).ToString())
    // 再次右键后点击菜单项
    io.MouseX = f32(50.0)
    io.MouseY = f32(30.0)
    io.SetMouseButton(1, true)
    w.HandleInput(io)
    io.SetMouseButton(1, false)
    w.HandleInput(io)
    io.MouseX = ctx.Bounds.X + f32(12.0)
    io.MouseY = ctx.Bounds.Y + f32(10.0)
    io.SetMouseButton(0, true)
    w.HandleInput(io)
    io.SetMouseButton(0, false)
    w.HandleInput(io)
    Console.WriteLine(""ctx4="" + ctx.SelectedItem + "","" + ctx.Clicks.ToString() + "","" + (w.Popup == null).ToString())

    // ── MenuStrip：子菜单 / 分隔线 / 快捷键提示 / 助记符 ──
    var menu = new MenuProbe2()
    menu.Items = ""&File>New|Open|-|Exit;Edit>-|Cut\tCtrl+X|Copy;View"".Split(';')
    menu.ItemClicked += OnMenu2Clicked
    menu.SelectedIndexChanged += OnMenu2Changed
    menu.Width = f32(420.0)
    menu.Height = f32(28.0)
    menu.Measure(f32(420.0), f32(28.0))
    menu.Arrange(f32(0.0), f32(0.0), f32(420.0), f32(28.0))
    menu.OnPointerDown(f32(10.0), f32(14.0))
    Console.WriteLine(""m1="" + menu.SelectedIndex.ToString() + "","" + menu.SelectedSubItem + "","" + menu.SelectedItem + "","" + menu.IsPopupOpen.ToString() + "","" + menu.Clicks.ToString())
    menu.PopupKeyPressed(40)
    menu.PopupKeyPressed(40)
    Console.WriteLine(""m2="" + menu.SelectedSubIndex.ToString() + "","" + menu.SelectedSubItem)
    menu.PopupKeyPressed(13)
    Console.WriteLine(""m3="" + menu.IsPopupOpen.ToString() + "","" + menu.Clicks.ToString() + "","" + menu.SelectedItem)
    // 点击 Edit（第二项）：首项是分隔线，自动跳过到 Cut
    menu.OnPointerDown(f32(80.0), f32(14.0))
    Console.WriteLine(""m4="" + menu.SelectedIndex.ToString() + "","" + menu.SelectedSubItem + "","" + (menu.SelectedSubIndex == 1).ToString())
    menu.PopupKeyPressed(13)
    Console.WriteLine(""m5="" + menu.Clicks.ToString() + "","" + menu.SelectedItem)
    // 点击 View（第三项）：普通项立即触发
    menu.OnPointerDown(f32(160.0), f32(14.0))
    Console.WriteLine(""m6="" + menu.SelectedItem + "","" + menu.Clicks.ToString() + "","" + menu.IsPopupOpen.ToString())

    // ── TextBox：只读 / 选区属性 / 多行 ──
    var tb = new TextBox()
    tb.Text = ""abc""
    tb.SelectionStart = 1
    tb.SelectionLength = 2
    Console.WriteLine(""tb1="" + tb.SelectedText + "","" + tb.SelectionStart.ToString() + "","" + tb.SelectionLength.ToString())
    tb.ReadOnly = true
    tb.SelectionStart = 0
    tb.SelectionLength = 0
    tb.OnTextInput(65)
    tb.OnKeyPressed(8)
    Console.WriteLine(""tb2="" + tb.Text)
    tb.SelectAll()
    Console.WriteLine(""tb3="" + tb.SelectedText + "","" + tb.SelectionLength.ToString())
    tb.ReadOnly = false
    tb.PasswordChar = '*'
    Console.WriteLine(""tb4="" + tb.Text + "","" + tb.PasswordChar.ToString())
    tb.PasswordChar = (char)0

    var mt = new TextBox()
    mt.Multiline = true
    mt.Text = ""ab""
    mt.OnKeyPressed(13)
    mt.OnTextInput(99)
    Console.WriteLine(""mt1="" + mt.Text.Length.ToString() + "","" + i32(mt.Text[2]).ToString() + "","" + i32(mt.Text[3]).ToString())
    // caret 在第二行末尾；Up 移到第一行第 1 列，End 到行尾，插入 X
    mt.OnKeyPressed(38)
    mt.OnKeyPressed(35)
    mt.OnTextInput(88)
    Console.WriteLine(""mt2="" + mt.Text.Length.ToString() + "","" + i32(mt.Text[2]).ToString())
    mt.OnKeyPressed(40)
    mt.OnKeyPressed(36)
    mt.OnTextInput(89)
    Console.WriteLine(""mt3="" + mt.Text.Length.ToString() + "","" + i32(mt.Text[4]).ToString() + "","" + i32(mt.Text[5]).ToString())

    // ── FlowLayoutPanel：自动换行 ──
    var flow = new FlowLayoutPanel()
    var b1 = new Button()
    var b2 = new Button()
    var b3 = new Button()
    b1.Width = f32(60.0)
    b1.Height = f32(20.0)
    b2.Width = f32(60.0)
    b2.Height = f32(20.0)
    b3.Width = f32(60.0)
    b3.Height = f32(20.0)
    flow.Children.Add(b1)
    flow.Children.Add(b2)
    flow.Children.Add(b3)
    flow.Measure(f32(150.0), f32(100.0))
    flow.Arrange(f32(0.0), f32(0.0), f32(150.0), f32(100.0))
    Console.WriteLine(""flow="" + i32(b1.Bounds.X).ToString() + "","" + i32(b1.Bounds.Y).ToString() + "","" + i32(b2.Bounds.X).ToString() + "","" + i32(b3.Bounds.X).ToString() + "","" + i32(b3.Bounds.Y).ToString())

    // ── SplitContainer：双面板布局 + 拖动分隔条 ──
    var split = new SplitContainer()
    split.Width = f32(300.0)
    split.Height = f32(200.0)
    split.Measure(f32(300.0), f32(200.0))
    split.Arrange(f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(""sp1="" + i32(split.Panel1.Bounds.Width).ToString() + "","" + i32(split.Panel2.Bounds.X).ToString() + "","" + i32(split.Panel2.Bounds.Width).ToString())
    split.Panel1MinSize = f32(40.0)
    split.Panel2MinSize = f32(50.0)
    split.OnPointerDown(f32(101.0), f32(50.0))
    split.OnPointerMove(f32(170.0), f32(50.0))
    split.OnPointerUp(f32(170.0), f32(50.0))
    split.Arrange(f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(""sp2="" + i32(split.SplitterDistance).ToString() + "","" + i32(split.Panel1.Bounds.Width).ToString() + "","" + i32(split.Panel2.Bounds.X).ToString())
    split.OnPointerDown(f32(171.0), f32(50.0))
    split.OnPointerMove(f32(999.0), f32(50.0))
    split.OnPointerUp(f32(999.0), f32(50.0))
    Console.WriteLine(""sp3="" + i32(split.SplitterDistance).ToString())

    // ── DataGridView：单元格编辑（F2/输入/Backspace/Enter/Esc/ReadOnly）──
    var grid = new DataGridView()
    grid.Columns = ""ID;Name"".Split(';')
    grid.Rows = ""1|Alpha;2|Beta"".Split(';')
    grid.Width = f32(260.0)
    grid.Height = f32(150.0)
    grid.Measure(f32(260.0), f32(150.0))
    grid.Arrange(f32(0.0), f32(0.0), f32(260.0), f32(150.0))
    grid.SelectedIndex = 1
    grid.SelectedColumn = 1
    grid.OnKeyPressed(113)
    Console.WriteLine(""dg1="" + grid.IsEditing.ToString() + "","" + grid.CellText(1, 1))
    grid.OnKeyPressed(8)
    grid.OnKeyPressed(8)
    grid.OnKeyPressed(8)
    grid.OnKeyPressed(8)
    grid.OnTextInput(71)
    grid.OnTextInput(97)
    grid.OnTextInput(109)
    grid.OnTextInput(109)
    grid.OnTextInput(97)
    grid.OnKeyPressed(13)
    Console.WriteLine(""dg2="" + grid.IsEditing.ToString() + "","" + grid.CellText(1, 1) + "","" + grid.SelectedItem)
    grid.OnTextInput(88)
    grid.OnKeyPressed(27)
    Console.WriteLine(""dg3="" + grid.IsEditing.ToString() + "","" + grid.CellText(1, 1))
    grid.ReadOnly = true
    grid.OnKeyPressed(113)
    Console.WriteLine(""dg4="" + grid.IsEditing.ToString())
    Console.WriteLine(""dg5="" + grid.SetCellText(0, 1, ""AA"").ToString() + "","" + grid.CellText(0, 1))

    // ── ListView：列头排序 + 复选框 ──
    var lv = new ListView()
    lv.Columns = ""Name;N"".Split(';')
    lv.Items = ""Carol|3;Alice|1;Bob|2"".Split(';')
    lv.CheckBoxes = true
    lv.Width = f32(300.0)
    lv.Height = f32(140.0)
    lv.Measure(f32(300.0), f32(140.0))
    lv.Arrange(f32(0.0), f32(0.0), f32(300.0), f32(140.0))
    lv.SortColumn = 0
    Console.WriteLine(""lv1="" + lv.Item(0, 0) + "","" + lv.Item(1, 0) + "","" + lv.Item(2, 0))
    lv.SortOrder = SortOrder.Descending
    Console.WriteLine(""lv2="" + lv.Item(0, 0) + "","" + lv.SortColumn.ToString() + "","" + i32(lv.SortOrder).ToString())
    lv.SortOrder = SortOrder.None
    lv.OnPointerDown(f32(8.0), f32(30.0))
    Console.WriteLine(""lv3="" + lv.IsItemChecked(0).ToString() + "","" + lv.SelectedIndex.ToString())
    lv.OnPointerDown(f32(10.0), f32(10.0))
    Console.WriteLine(""lv4="" + lv.Item(0, 0) + "","" + i32(lv.SortOrder).ToString())

    // ── 渲染冒烟 ──
    var w2 = new Window()
    var root2 = new Canvas()
    w2.Content = root2
    root2.Children.Add(mt)
    root2.Children.Add(flow)
    root2.Children.Add(split)
    root2.Children.Add(grid)
    root2.Children.Add(lv)
    root2.Children.Add(menu)
    w2.SetClientSize(900, 700)
    var dl = new ImGuiDrawList(32768)
    w2.RenderTo(dl)
    Console.WriteLine(""render="" + (dl.VertexCount > 0).ToString())
    return 0
}";

        private const string Expected =
            "dlg1=1,C:\\tmp\\a.txt,2,,2\n" +
            "dlg2=1,C:\\tmp\\b.txt,txt\n" +
            "dlg3=1,C:\\tmp\\dir\n" +
            "dlg4=1,-1\n" +
            "dlg5=2,-1\n" +
            "msg=6,308,1\n" +
            "ctx1=True,True,3\n" +
            "ctx2=Paste,2,2\n" +
            "ctx3=False,1,True\n" +
            "ctx4=Copy,2,True\n" +
            "m1=0,New,New,True,0\n" +
            "m2=3,Exit\n" +
            "m3=False,1,Exit\n" +
            "m4=1,Cut,True\n" +
            "m5=2,Cut\n" +
            "m6=View,3,False\n" +
            "tb1=bc,1,2\n" +
            "tb2=abc\n" +
            "tb3=abc,3\n" +
            "tb4=abc,*\n" +
            "mt1=4,10,99\n" +
            "mt2=5,88\n" +
            "mt3=6,89,99\n" +
            "flow=0,0,60,0,20\n" +
            "sp1=100,104,196\n" +
            "sp2=170,170,174\n" +
            "sp3=246\n" +
            "dg1=True,Beta\n" +
            "dg2=False,Gamma,Gamma\n" +
            "dg3=False,Gamma\n" +
            "dg4=False\n" +
            "dg5=True,AA\n" +
            "lv1=Alice,Bob,Carol\n" +
            "lv2=Carol,0,2\n" +
            "lv3=True,-1\n" +
            "lv4=Alice,1\n" +
            "render=True\n";

        [Fact]
        public void Retained_R914Controls_DialogsMenusEditingLayout_Evaluator()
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
