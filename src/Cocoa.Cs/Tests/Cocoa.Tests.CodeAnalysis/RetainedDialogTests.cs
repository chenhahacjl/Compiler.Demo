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
    /// 对话框面：DialogResult / Owner / AcceptButton / CancelButton / Button.Click /
    /// Button.DialogResult / ShowDialog（嵌套模态循环 + 宿主工厂）。
    /// </summary>
    public class RetainedDialogTests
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

class ClickProbe extends Button
{
    public field Hits: i32

    public constructor()
    {
        Hits = 0
    }
}

function OnClicked(sender: Object, e: EventArgs): void
{
    let probe = sender as ClickProbe
    probe.Hits = probe.Hits + 1
}

function Press(w: Window, io: ImGuiIO, vk: i32): void
{
    io.SetKeyDown(vk, true)
    w.HandleInput(io)
    io.SetKeyDown(vk, false)
    w.HandleInput(io)
}

class FakeHost extends IWindowHost
{
    public field Started: bool
    public field Stopped: bool
    public field Frames: i32
    public field ClickAcceptOnFirstFrame: bool
    public field ClickCancelOnFirstFrame: bool
    public field ReturnFalseAfter: i32
    private field _window: Window
    private field _now: i64

    public constructor()
    {
        Started = false
        Stopped = false
        Frames = 0
        ClickAcceptOnFirstFrame = false
        ClickCancelOnFirstFrame = false
        ReturnFalseAfter = 0
        _window = null
        _now = 0
    }

    public function Start(window: Window): bool
    {
        _window = window
        Started = true
        return true
    }

    public function Pump(io: ImGuiIO): bool
    {
        Frames = Frames + 1
        if ClickAcceptOnFirstFrame && Frames == 1 && _window != null
        {
            if _window.AcceptButton != null
            {
                _window.AcceptButton.PerformClick()
            }
        }

        if ClickCancelOnFirstFrame && Frames == 1 && _window != null
        {
            if _window.CancelButton != null
            {
                _window.CancelButton.PerformClick()
            }
        }

        if ReturnFalseAfter > 0 && Frames >= ReturnFalseAfter
        {
            return false
        }

        return true
    }

    public function Width(): i32
    {
        return 400
    }

    public function Height(): i32
    {
        return 300
    }

    public function DpiScale(): f32
    {
        return f32(1.0)
    }

    public function NowMillis(): i64
    {
        _now = _now + 16
        return _now
    }

    public function NeedsRepaint(): bool
    {
        return false
    }

    public function Render(window: Window): void
    {
    }

    public function Sleep(ms: i32): void
    {
    }

    public function Stop(): void
    {
        Stopped = true
    }
}

class FakeFactory extends IWindowHostFactory
{
    public field Created: i32
    public field Host: FakeHost
    public field ClickAcceptOnFirstFrame: bool
    public field ClickCancelOnFirstFrame: bool
    public field ReturnFalseAfter: i32

    public constructor()
    {
        Created = 0
        Host = null
        ClickAcceptOnFirstFrame = false
        ClickCancelOnFirstFrame = false
        ReturnFalseAfter = 0
    }

    public function CreateHost(window: Window): IWindowHost
    {
        Created = Created + 1
        var h = new FakeHost()
        h.ClickAcceptOnFirstFrame = ClickAcceptOnFirstFrame
        h.ClickCancelOnFirstFrame = ClickCancelOnFirstFrame
        h.ReturnFalseAfter = ReturnFalseAfter
        Host = h
        return h
    }
}

function Main(): i32
{
    // 默认值
    var d = new Window()
    Console.WriteLine(""def="" + i32(d.DialogResult).ToString() + ""|"" + (d.Owner == null).ToString() + ""|"" + (d.AcceptButton == null).ToString() + ""|"" + (d.CancelButton == null).ToString() + ""|"" + d.Modal.ToString() + ""|"" + d.IsClosed().ToString())

    // Button.Click + Button.DialogResult 回写并关闭
    var f = new Window()
    f.SetClientSize(240, 160)
    var panel = new StackPanel()
    var probe = new ClickProbe()
    probe.Content = ""OK""
    probe.DialogResult = DialogResult.OK
    probe.Click += OnClicked
    panel.Children.Add(probe)
    f.Content = panel
    probe.PerformClick()
    Console.WriteLine(""click="" + probe.Hits.ToString() + ""|"" + i32(f.DialogResult).ToString() + ""|"" + f.IsClosed().ToString())

    // 焦点在 TextBox 时 Enter 触发 AcceptButton
    var f2 = new Window()
    f2.SetClientSize(240, 160)
    var p2 = new StackPanel()
    var box = new TextBox()
    var ok = new Button()
    ok.Content = ""OK""
    ok.DialogResult = DialogResult.OK
    p2.Children.Add(box)
    p2.Children.Add(ok)
    f2.Content = p2
    f2.AcceptButton = ok
    var io = new ImGuiIO()
    box.Focus()
    f2.HandleInput(io)
    Press(f2, io, 13)
    Console.WriteLine(""enter="" + i32(f2.DialogResult).ToString() + ""|"" + f2.IsClosed().ToString())

    // Esc 触发 CancelButton
    var f3 = new Window()
    f3.SetClientSize(240, 160)
    var p3 = new StackPanel()
    var cancel = new Button()
    cancel.Content = ""Cancel""
    cancel.DialogResult = DialogResult.Cancel
    p3.Children.Add(cancel)
    f3.Content = p3
    f3.CancelButton = cancel
    f3.HandleInput(io)
    Press(f3, io, 27)
    Console.WriteLine(""esc="" + i32(f3.DialogResult).ToString() + ""|"" + f3.IsClosed().ToString())

    // 焦点在按钮上时 Enter 由该按钮处理（不触发 AcceptButton）
    var f4 = new Window()
    f4.SetClientSize(240, 160)
    var p4 = new StackPanel()
    var ok4 = new Button()
    ok4.Content = ""Accept""
    var other = new Button()
    other.Content = ""Other""
    other.DialogResult = DialogResult.Yes
    p4.Children.Add(ok4)
    p4.Children.Add(other)
    f4.Content = p4
    f4.AcceptButton = ok4
    f4.HandleInput(io)
    other.Focus()
    f4.HandleInput(io)
    Press(f4, io, 13)
    Console.WriteLine(""focused="" + i32(f4.DialogResult).ToString() + ""|"" + f4.IsClosed().ToString())

    // ShowDialog：假宿主在第一帧点击 AcceptButton → 返回 OK，并在退出后恢复 Application 状态
    var owner = new Window()
    var dlg = new Window()
    var dp = new StackPanel()
    var dok = new Button()
    dok.Content = ""OK""
    dok.DialogResult = DialogResult.OK
    dp.Children.Add(dok)
    dlg.Content = dp
    dlg.AcceptButton = dok
    var factory = new FakeFactory()
    factory.ClickAcceptOnFirstFrame = true
    Application.SetHostFactory(factory)
    let r = dlg.ShowDialog(owner)
    Console.WriteLine(""dialog="" + i32(r).ToString() + ""|"" + (dlg.Owner == owner).ToString() + ""|"" + dlg.Modal.ToString() + ""|"" + dlg.IsClosed().ToString() + ""|"" + factory.Created.ToString() + ""|"" + factory.Host.Started.ToString() + ""|"" + factory.Host.Stopped.ToString() + ""|"" + Application.IsRunning().ToString())

    // 宿主直接关闭（X）：未设置结果时按 Cancel 返回
    var dlg2 = new Window()
    var factory2 = new FakeFactory()
    factory2.ReturnFalseAfter = 1
    Application.SetHostFactory(factory2)
    let r2 = dlg2.ShowDialog(owner)
    Console.WriteLine(""cancel="" + i32(r2).ToString() + ""|"" + dlg2.IsClosed().ToString() + ""|"" + dlg2.Modal.ToString())

    // WPF 风格三态（bool? 等价）：OK → True
    var dlg3 = new Window()
    var dp3 = new StackPanel()
    var dok3 = new Button()
    dok3.Content = ""OK""
    dok3.DialogResult = DialogResult.OK
    dp3.Children.Add(dok3)
    dlg3.Content = dp3
    dlg3.AcceptButton = dok3
    var factory3 = new FakeFactory()
    factory3.ClickAcceptOnFirstFrame = true
    Application.SetHostFactory(factory3)
    let o1 = dlg3.ShowDialogOutcome(owner)
    Console.WriteLine(""outcomeOK="" + i32(o1).ToString())

    // 宿主直接关闭 → None（WPF null）
    var dlg4 = new Window()
    var factory4 = new FakeFactory()
    factory4.ReturnFalseAfter = 1
    Application.SetHostFactory(factory4)
    let o2 = dlg4.ShowDialogOutcome(owner)
    Console.WriteLine(""outcomeNull="" + i32(o2).ToString())

    // Cancel → False
    var dlg5 = new Window()
    var dp5 = new StackPanel()
    var dcancel = new Button()
    dcancel.Content = ""Cancel""
    dcancel.DialogResult = DialogResult.Cancel
    dp5.Children.Add(dcancel)
    dlg5.Content = dp5
    dlg5.CancelButton = dcancel
    var factory5 = new FakeFactory()
    factory5.ClickCancelOnFirstFrame = true
    Application.SetHostFactory(factory5)
    let o3 = dlg5.ShowDialogOutcome(owner)
    Console.WriteLine(""outcomeCancel="" + i32(o3).ToString())

    Console.WriteLine(""map="" + i32(Application.ToDialogOutcome(DialogResult.Yes)).ToString() + "","" + i32(Application.ToDialogOutcome(DialogResult.No)).ToString() + "","" + i32(Application.ToDialogOutcome(DialogResult.None)).ToString())
    return 0
}";

        private const string Expected =
            "def=0|True|True|True|False|False\n" +
            "click=1|1|True\n" +
            "enter=1|True\n" +
            "esc=2|True\n" +
            "focused=6|True\n" +
            "dialog=1|True|False|True|1|True|True|False\n" +
            "cancel=2|True|False\n" +
            "outcomeOK=1\n" +
            "outcomeNull=0\n" +
            "outcomeCancel=2\n" +
            "map=1,2,0\n";

        [Fact]
        public void Retained_Dialog_Api_And_ShowDialog_Evaluator()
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
