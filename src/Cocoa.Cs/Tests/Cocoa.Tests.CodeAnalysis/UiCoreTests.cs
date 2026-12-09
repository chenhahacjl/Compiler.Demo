using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>6e-M25 1b：System.UI 纯逻辑核心（FNV-1a ID / ImGuiStorage / ImGuiDrawList）行为验证。</summary>
    public class UiCoreTests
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
                Path.Combine(root, "Declarative.co"),
            };
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Rendering"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Platform"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Text"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Widgets"), "*.co"));
            return files.ToArray();
        }

        private const string Harness = @"using System
using System.UI

function Main(): i32
{
    Console.WriteLine(ImGuiID.HashString("""") == -2128831035)
    Console.WriteLine(ImGuiID.HashString(""a"") == -468965076)

    var st = new ImGuiStorage(8)
    Console.WriteLine(st.GetInt(100, 7))
    st.SetInt(100, 42)
    Console.WriteLine(st.GetInt(100, 7))
    st.SetInt(101, 43)
    Console.WriteLine(st.GetInt(101, 7))
    st.SetBool(200, true)
    Console.WriteLine(st.GetBool(200, false))
    st.SetFloat(300, f32(1.5))
    Console.WriteLine(i32(st.GetFloat(300, f32(0.0)) * f32(2.0)))

    var dl = new ImGuiDrawList(64)
    dl.AddRectFilled(f32(0.0), f32(0.0), f32(10.0), f32(20.0), 123)
    Console.WriteLine(dl.VertexCount)
    Console.WriteLine(dl.IndexCount)

    var style = new ImGuiStyle()
    style.MakeDark()
    Console.WriteLine(style.GetColor(1) != 0)

    var io = new ImGuiIO()
    io.SetMouseButton(0, true)
    Console.WriteLine(io.IsMouseDown(0))
    Console.WriteLine(io.IsMouseDown(1))
    io.SetKeyDown(65, true)
    Console.WriteLine(io.IsKeyDown(65))
    io.SetMouseButton(0, false)
    Console.WriteLine(io.IsMouseDown(0))

    var win = new ImGuiWindow(""W"", f32(0.0), f32(0.0), f32(100.0), f32(100.0))
    ImGuiLayout.ItemSize(win, f32(50.0), f32(20.0))
    ImGuiLayout.ItemSize(win, f32(50.0), f32(20.0))
    Console.WriteLine(i32(win.CursorY))

    win.Title = ""X""
    win.ScrollY = f32(3.0)
    Console.WriteLine(win.Title)
    Console.WriteLine(i32(win.ScrollY))
    return 0
}";

        private const string Expected = "True\nTrue\n7\n42\n43\nTrue\n3\n4\n6\nTrue\nTrue\nFalse\nTrue\nFalse\n20\nX\n3\n";

        [Fact]
        public void UiCore_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(Harness));
            AssertExpected(trees, Expected);
        }

        private const string WidgetHarness = @"using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(256, 16)
    var io = new ImGuiIO()
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(gui.TrackBar(""v"", 1, 0, 10))
    Console.WriteLine(gui.GroupBox(""h"", 2))
    Console.WriteLine(gui.TreeView(""n"", 3))
    gui.EndTreeView()
    gui.Label(""hello"")
    gui.End()
    Console.WriteLine(gui.DrawList.VertexCount > 0)
    Console.WriteLine(gui.DrawList.TextCount)
    return 0
}";

        private const string WidgetExpected = "0\nTrue\nFalse\nTrue\n4\n";

        [Fact]
        public void ImGui_Widgets_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(WidgetHarness));
            AssertExpected(trees, WidgetExpected);
        }

        private const string InputHarness = @"using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(256, 16)
    var io = new ImGuiIO()
    io.SetMouseButton(0, true)
    io.MouseX = f32(50.0)
    io.MouseY = f32(10.0)
    io.AddInputCharacter(65)
    io.AddInputCharacter(66)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(gui.TextBox(""t"", 1, 16))
    gui.End()
    gui.Render()
    return 0
}";

        private const string InputExpected = "AB\n";

        [Fact]
        public void ImGui_InputText_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(InputHarness));
            AssertExpected(trees, InputExpected);
        }

        private const string ChildHarness = @"using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(512, 16)
    var io = new ImGuiIO()
    io.MouseX = f32(50.0)
    io.MouseY = f32(50.0)
    io.MouseWheel = f32(0.0) - f32(2.0)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.BeginPanel(30, f32(200.0), f32(80.0))
    gui.Label(""in child"")
    gui.EndPanel()
    gui.End()
    gui.Render()
    Console.WriteLine(gui.Storage.GetFloat(30, f32(0.0)))

    var dl = new ImGuiDrawList(64)
    dl.SetClipRect(f32(0.0), f32(0.0), f32(100.0), f32(50.0))
    dl.AddRectFilled(f32(0.0), f32(0.0), f32(100.0), f32(50.0), 0)
    Console.WriteLine(dl.VertexCount)
    dl.AddRectFilled(f32(200.0), f32(200.0), f32(300.0), f32(300.0), 0)
    Console.WriteLine(dl.VertexCount)
    dl.ClearClip()
    dl.AddRectFilled(f32(0.0), f32(0.0), f32(10.0), f32(10.0), 0)
    Console.WriteLine(dl.VertexCount)
    return 0
}";

        private const string ChildExpected = "48\n4\n4\n8\n";

        [Fact]
        public void ImGui_ChildScrollClip_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(ChildHarness));
            AssertExpected(trees, ChildExpected);
        }

        private const string StyleHarness = @"using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(256, 16)
    var io = new ImGuiIO()
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.PushStyleColor(0, ImGuiStyle.Abgr(255, 0, 0, 255))
    gui.Label(""red"")
    gui.PopStyleColor()
    gui.Label(""normal"")
    gui.PushStyleVar(ImGuiStyleVar.ItemSpacingY, f32(20.0))
    gui.Label(""spaced"")
    gui.PopStyleVar()
    gui.End()
    Console.WriteLine(gui.DrawList.TextColor(0) == ImGuiStyle.Abgr(255, 0, 0, 255))
    Console.WriteLine(gui.DrawList.TextColor(1) == gui.Style.GetColor(0))
    Console.WriteLine(gui.DrawList.TextColor(2) == gui.Style.GetColor(0))
    var st = new ImGuiStyle()
    st.MakeClassic()
    Console.WriteLine(st.GetColor(1) == ImGuiStyle.Abgr(0, 0, 0, 255))
    return 0
}";

        private const string StyleExpected = "True\nTrue\nTrue\nTrue\n";

        [Fact]
        public void ImGui_PushStyle_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(StyleHarness));
            AssertExpected(trees, StyleExpected);
        }

        private const string DeclarativeHarness = @"using System
using System.UI

class Form extends UIView
{
    public override function Body(gui: ImGui): void
    {
        Ui.VStack(gui, () => {
            gui.Label(""title"")
            Ui.HStack(gui, () => {
                gui.Label(""a"")
                gui.Label(""b"")
            })
            Ui.Panel(gui, 5, f32(200.0), f32(60.0), () => {
                gui.Label(""in panel"")
            })
        })
    }
}

function Main(): i32
{
    var gui = new ImGui(512, 16)
    var io = new ImGuiIO()
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    var form = new Form()
    Ui.Render(gui, form)
    gui.End()
    Console.WriteLine(gui.DrawList.TextX(1) < gui.DrawList.TextX(2))
    Console.WriteLine(gui.DrawList.TextY(1) == gui.DrawList.TextY(2))
    Console.WriteLine(gui.DrawList.TextCount)
    return 0
}";

        private const string DeclarativeExpected = "True\nTrue\n4\n";

        [Fact]
        public void ImGui_Declarative_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(DeclarativeHarness));
            AssertExpected(trees, DeclarativeExpected);
        }

        private const string RenderBackendHarness = @"using System
using System.UI
using System.UI.Rendering
using System.UI.Text

class ProbeTarget extends IRenderTarget
{
    private field _hwnd: nint
    private field _width: i32
    private field _height: i32

    public constructor(hwnd: nint, width: i32, height: i32)
    {
        _hwnd = hwnd
        _width = width
        _height = height
    }

    public function Width(): i32
    {
        return _width
    }

    public function Height(): i32
    {
        return _height
    }

    public function NativeHandle(): nint
    {
        return _hwnd
    }
}

class ProbeBackend extends IRenderBackend
{
    private field _log: i32[]

    public constructor(log: i32[])
    {
        _log = log
    }

    public function Kind(): RenderBackendKind
    {
        return RenderBackendKind.Skia
    }

    public function Initialize(target: IRenderTarget, options: RenderOptions): bool
    {
        _log[0] = _log[0] + 1
        return i32(options.Backend) == i32(RenderBackendKind.Skia)
    }

    public function Resize(width: i32, height: i32): void
    {
        _log[1] = _log[1] + 1
    }

    public function BeginFrame(clearColor: i32): void
    {
        _log[2] = _log[2] + 1
    }

    public function Submit(drawList: ImGuiDrawList): void
    {
        _log[3] = _log[3] + 1
    }

    public function EndFrame(): void
    {
        _log[4] = _log[4] + 1
    }

    public function IsHardwareAccelerated(): bool
    {
        return false
    }

    public function TextEngine(): ITextEngine
    {
        return new ApproximateTextEngine()
    }

    public function Dispose(): void
    {
        _log[5] = _log[5] + 1
    }
}

function Main(): i32
{
    var log = new i32[6]
    var target = new ProbeTarget(0, 640, 480)
    var options = new RenderOptions()
    options.Backend = RenderBackendKind.Skia
    options.ClearColor = 123

    var concrete = new ProbeBackend(log)
    var backend: IRenderBackend = concrete
    var ifaceTarget: IRenderTarget = target

    Console.WriteLine(i32(backend.Kind()))
    Console.WriteLine(backend.Initialize(ifaceTarget, options))
    Console.WriteLine(ifaceTarget.Width())
    Console.WriteLine(ifaceTarget.Height())
    Console.WriteLine(backend.IsHardwareAccelerated())

    backend.Resize(800, 600)
    backend.BeginFrame(options.ClearColor)
    var dl = new ImGuiDrawList(64)
    dl.AddRectFilled(f32(0.0), f32(0.0), f32(10.0), f32(10.0), 7)
    backend.Submit(dl)
    backend.Submit(dl)
    backend.EndFrame()
    backend.Dispose()

    Console.WriteLine(log[0])
    Console.WriteLine(log[1])
    Console.WriteLine(log[2])
    Console.WriteLine(log[3])
    Console.WriteLine(log[4])
    Console.WriteLine(log[5])
    return 0
}";

        private const string RenderBackendExpected = "1\nTrue\n640\n480\nFalse\n1\n1\n1\n2\n1\n1\n";

        [Fact]
        public void RenderBackend_Contract_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(RenderBackendHarness));
            AssertExpected(trees, RenderBackendExpected);
        }

        private const string UiHostHarness = @"using System
using System.UI
using System.UI.Platform
using System.UI.Rendering

class FakeTarget extends IRenderTarget
{
    private field _width: i32
    private field _height: i32

    public constructor(width: i32, height: i32)
    {
        _width = width
        _height = height
    }

    public function Width(): i32 { return _width }
    public function Height(): i32 { return _height }
    public function NativeHandle(): nint { return 0 }
}

class FakeWindow extends IPlatformWindow
{
    private field _pumps: i32
    private field _destroyed: i32

    public constructor()
    {
        _pumps = 0
        _destroyed = 0
    }

    public function Create(title: string, width: i32, height: i32): bool { return true }
    public function Pump(io: ImGuiIO): bool
    {
        _pumps = _pumps + 1
        return _pumps < 3
    }

    public function Width(): i32 { return 640 }
    public function Height(): i32 { return 480 }
    public function NativeHandle(): nint { return 0 }
    public function Sleep(ms: i32): void { }
    public function Destroy(): void { _destroyed = _destroyed + 1 }
    public function Pumps(): i32 { return _pumps }
    public function Destroyed(): i32 { return _destroyed }
}

class LogBackend extends IRenderBackend
{
    private field _log: i32[]

    public constructor(log: i32[])
    {
        _log = log
    }

    public function Kind(): RenderBackendKind { return RenderBackendKind.Gdi }
    public function Initialize(target: IRenderTarget, options: RenderOptions): bool
    {
        _log[0] = _log[0] + 1
        return true
    }

    public function Resize(width: i32, height: i32): void { _log[1] = _log[1] + 1 }
    public function BeginFrame(clearColor: i32): void { _log[2] = _log[2] + 1 }
    public function Submit(drawList: ImGuiDrawList): void { _log[3] = _log[3] + 1 }
    public function EndFrame(): void { _log[4] = _log[4] + 1 }
    public function IsHardwareAccelerated(): bool { return false }
    public function TextEngine(): ITextEngine { return new ApproximateTextEngine() }
    public function Dispose(): void { _log[5] = _log[5] + 1 }
}

class TestView extends UIView
{
    private field _draws: i32

    public constructor()
    {
        _draws = 0
    }

    public override function Body(gui: ImGui): void
    {
        _draws = _draws + 1
        gui.Label(""hi"")
    }

    public function Draws(): i32 { return _draws }
}

function Main(): i32
{
    var log = new i32[6]
    var window = new FakeWindow()
    var target = new FakeTarget(640, 480)
    var backend: IRenderBackend = new LogBackend(log)
    var options = new RenderOptions()
    options.Backend = RenderBackendKind.Gdi
    options.ClearColor = 30

    var view = new TestView()
    var host = new UiHost(""UiHostTest"", window, target, backend, options, 256, 16)
    var code = host.Run(view)

    Console.WriteLine(code)
    Console.WriteLine(log[0])
    Console.WriteLine(log[1])
    Console.WriteLine(log[2])
    Console.WriteLine(log[3])
    Console.WriteLine(log[4])
    Console.WriteLine(log[5])
    Console.WriteLine(window.Pumps())
    Console.WriteLine(window.Destroyed())
    Console.WriteLine(view.Draws())
    return 0
}";

        private const string UiHostExpected = "0\n1\n0\n2\n2\n2\n1\n3\n1\n2\n";

        [Fact]
        public void UiHost_Run_Loop_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(UiHostHarness));
            AssertExpected(trees, UiHostExpected);
        }

        private const string TextAndDrawListHarness = @"using System
using System.UI
using System.UI.Text

function Main(): i32
{
    var engine: ITextEngine = new ApproximateTextEngine()
    Console.WriteLine(engine.Measure(""abcd""))

    var gui = new ImGui(64, 8)
    Console.WriteLine(gui.MeasureText(""abc""))
    gui.TextEngine = new ApproximateTextEngine()
    Console.WriteLine(gui.MeasureText(""abc""))

    var dl = new ImGuiDrawList(64)
    dl.AddRectFilled(f32(10.0), f32(20.0), f32(30.0), f32(40.0), 7)
    Console.WriteLine(dl.VertexCount)
    Console.WriteLine(dl.U(0))
    Console.WriteLine(dl.V(2))

    var xs = new f32[8]
    var ys = new f32[8]
    var us = new f32[8]
    var vs = new f32[8]
    var cols = new i32[8]
    dl.CopyVertexData(xs, ys, us, vs, cols)
    Console.WriteLine(xs[2])
    Console.WriteLine(ys[2])
    Console.WriteLine(us[2])
    Console.WriteLine(cols[2])

    var idx = new i32[8]
    dl.CopyIndexData(idx)
    Console.WriteLine(dl.IndexCount)
    Console.WriteLine(idx[1])
    return 0
}";

        private const string TextAndDrawListExpected = "32\n24\n24\n4\n0\n1\n30\n40\n1\n7\n6\n1\n";

        [Fact]
        public void TextEngine_And_DrawList_Bulk_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(TextAndDrawListHarness));
            AssertExpected(trees, TextAndDrawListExpected);
        }

        private const string FocusKeyboardHarness = @"using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(512, 16)
    var io = new ImGuiIO()

    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.ButtonID(101, ""A"")
    gui.ButtonID(102, ""B"")
    gui.End()
    gui.Render()
    Console.WriteLine(gui.IsFocused(101))

    io.SetKeyDown(9, true)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.ButtonID(101, ""A"")
    gui.ButtonID(102, ""B"")
    gui.End()
    gui.Render()
    Console.WriteLine(gui.IsFocused(101))
    Console.WriteLine(gui.IsFocused(102))
    io.SetKeyDown(9, false)

    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.ButtonID(101, ""A"")
    gui.ButtonID(102, ""B"")
    gui.End()
    gui.Render()

    io.SetKeyDown(9, true)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.ButtonID(101, ""A"")
    gui.ButtonID(102, ""B"")
    gui.End()
    gui.Render()
    Console.WriteLine(gui.IsFocused(102))
    io.SetKeyDown(9, false)

    io.SetKeyDown(32, true)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.ButtonID(101, ""A"")
    var b = gui.ButtonID(102, ""B"")
    gui.End()
    gui.Render()
    Console.WriteLine(b)
    io.SetKeyDown(32, false)

    io.SetKeyDown(16, true)
    io.SetKeyDown(9, true)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    gui.ButtonID(101, ""A"")
    gui.ButtonID(102, ""B"")
    gui.End()
    gui.Render()
    Console.WriteLine(gui.IsFocused(101))
    return 0
}";

        private const string FocusKeyboardExpected = "False\nTrue\nFalse\nTrue\nTrue\nTrue\n";

        [Fact]
        public void ImGui_FocusKeyboard_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(FocusKeyboardHarness));
            AssertExpected(trees, FocusKeyboardExpected);
        }

        private const string TextBoxEditingHarness = @"using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(512, 16)
    var io = new ImGuiIO()
    io.MouseX = f32(50.0)
    io.MouseY = f32(12.0)
    io.SetMouseButton(0, true)

    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(gui.TextBox(""T"", 7, 16))
    gui.End()
    gui.Render()
    io.SetMouseButton(0, false)

    io.AddInputCharacter(65)
    io.AddInputCharacter(66)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(gui.TextBox(""T"", 7, 16))
    gui.End()
    gui.Render()

    io.SetKeyDown(37, true)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(gui.TextBox(""T"", 7, 16))
    gui.End()
    gui.Render()
    io.SetKeyDown(37, false)

    io.SetKeyDown(8, true)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(gui.TextBox(""T"", 7, 16))
    gui.End()
    gui.Render()
    io.SetKeyDown(8, false)

    io.AddInputCharacter(67)
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(300.0), f32(200.0))
    Console.WriteLine(gui.TextBox(""T"", 7, 16))
    gui.End()
    gui.Render()
    return 0
}";

        private const string TextBoxEditingExpected = "\nAB\nAB\nB\nCB\n";

        [Fact]
        public void ImGui_TextBoxEditing_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(TextBoxEditingHarness));
            AssertExpected(trees, TextBoxEditingExpected);
        }

        private const string LayoutContainerHarness = @"using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(512, 16)
    var io = new ImGuiIO()
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(400.0), f32(300.0))
    gui.BeginVBox(1, f32(200.0), f32(0.0))
    gui.Label(""a"")
    gui.Label(""b"")
    gui.EndVBox()
    gui.Label(""c"")
    gui.BeginHBox(2, f32(200.0), f32(40.0))
    gui.Label(""x"")
    gui.Label(""y"")
    gui.EndHBox()
    gui.End()
    Console.WriteLine(gui.DrawList.TextY(1) > gui.DrawList.TextY(0))
    Console.WriteLine(gui.DrawList.TextY(2) > gui.DrawList.TextY(1))
    Console.WriteLine(gui.DrawList.TextX(4) > gui.DrawList.TextX(3))
    Console.WriteLine(gui.DrawList.TextY(4) == gui.DrawList.TextY(3))
    Console.WriteLine(gui.DrawList.TextY(3) > gui.DrawList.TextY(2))
    return 0
}";

        private const string LayoutContainerExpected = "True\nTrue\nTrue\nTrue\nTrue\n";

        [Fact]
        public void ImGui_LayoutContainers_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(LayoutContainerHarness));
            AssertExpected(trees, LayoutContainerExpected);
        }

        private const string GoldenSceneHarness = @"
using System
using System.UI

function Frame(gui: ImGui, io: ImGuiIO, tag: string): void
{
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(320.0), f32(340.0))
    gui.BeginVBox(1, f32(260.0), f32(0.0))
    gui.Label(""Golden"")
    if gui.Button(""Add"") { gui.Storage.SetInt(99, gui.Storage.GetInt(99, 0) + 1) }
    gui.Label(""count = "" + gui.Storage.GetInt(99, 0).ToString())
    var flag = gui.CheckBox(""Flag"", 1)
    gui.Label(""flag = "" + flag.ToString())
    gui.Separator()
    var name = gui.TextBox(""Name"", 2, 16)
    gui.Label(""name = "" + name)
    gui.EndVBox()
    gui.BeginHBox(3, f32(260.0), f32(36.0))
    gui.ButtonSized(""A"", f32(60.0), f32(24.0))
    gui.ButtonSized(""B"", f32(60.0), f32(24.0))
    gui.EndHBox()
    gui.End()
    gui.Render()
    if tag != """"
    {
        Console.WriteLine(""--- "" + tag)
        Console.WriteLine(gui.DrawList.Snapshot())
    }
}

function Main(): i32
{
    var gui = new ImGui(4096, 32)
    var io = new ImGuiIO()
    Frame(gui, io, ""frame0"")
    return 0
}
";

        [Fact]
        public void ImGui_GoldenScene_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(GoldenSceneHarness));
            AssertGolden(trees, "ui-golden-scene.txt");
        }

        private const string InputReplayHarness = @"
using System
using System.UI

function Frame(gui: ImGui, io: ImGuiIO, tag: string): void
{
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(320.0), f32(340.0))
    gui.BeginVBox(1, f32(260.0), f32(0.0))
    gui.Label(""Replay"")
    if gui.Button(""Add"") { gui.Storage.SetInt(99, gui.Storage.GetInt(99, 0) + 1) }
    gui.Label(""count = "" + gui.Storage.GetInt(99, 0).ToString())
    var flag = gui.CheckBox(""Flag"", 1)
    gui.Label(""flag = "" + flag.ToString())
    gui.Separator()
    var name = gui.TextBox(""Name"", 2, 16)
    gui.Label(""name = "" + name)
    gui.EndVBox()
    gui.End()
    gui.Render()
    if tag != """"
    {
        Console.WriteLine(""--- "" + tag)
        Console.WriteLine(gui.DrawList.Snapshot())
    }
}

function Key(gui: ImGui, io: ImGuiIO, vk: i32, tag: string): void
{
    io.SetKeyDown(vk, true)
    Frame(gui, io, tag)
    io.SetKeyDown(vk, false)
    Frame(gui, io, """")
}

function Main(): i32
{
    var gui = new ImGui(4096, 32)
    var io = new ImGuiIO()

    Frame(gui, io, ""f0-initial"")
    Key(gui, io, 9, ""f1-tab-button"")
    Key(gui, io, 32, ""f2-space-count"")
    Key(gui, io, 9, """")
    Key(gui, io, 32, ""f3-space-flag"")
    Key(gui, io, 9, """")
    Frame(gui, io, ""f4-typing"")
    io.AddInputCharacter(72)
    io.AddInputCharacter(105)
    Frame(gui, io, ""f5-hi"")
    Key(gui, io, 37, ""f6-left"")
    Key(gui, io, 8, ""f7-backspace"")
    io.AddInputCharacter(88)
    Frame(gui, io, ""f8-HX"")
    Key(gui, io, 36, ""f9-home"")
    Key(gui, io, 46, ""f10-delete"")
    Key(gui, io, 9, ""f11-tab-wrap"")
    Key(gui, io, 13, ""f12-enter-count"")
    return 0
}
";

        [Fact]
        public void ImGui_InputReplay_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(InputReplayHarness));
            AssertGolden(trees, "ui-input-replay.txt");
        }

        private const string TextBoxScrollHarness = @"
using System
using System.UI

function Main(): i32
{
    var gui = new ImGui(1024, 16)
    var io = new ImGuiIO()
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(320.0), f32(200.0))
    gui.TextBox(""Name"", 7, 64)
    gui.End()
    gui.Render()
    gui.SetFocus(7)

    var i: i32 = 0
    while i < 30
    {
        io.AddInputCharacter(48 + i % 10)
        i = i + 1
    }

    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(320.0), f32(200.0))
    gui.TextBox(""Name"", 7, 64)
    gui.End()
    gui.Render()
    Console.WriteLine(gui.DrawList.TextCount)
    Console.WriteLine(i32(gui.DrawList.TextX(0)))
    Console.WriteLine(i32(gui.DrawList.TextY(0)))
    return 0
}";

        private const string TextBoxScrollExpected = "2\n-44\n6\n";

        [Fact]
        public void ImGui_TextBoxHorizontalScroll_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(TextBoxScrollHarness));
            AssertExpected(trees, TextBoxScrollExpected);
        }

        private const string ClipboardHarness = @"
using System
using System.UI
using System.UI.Platform

class TestClipboard extends IClipboard
{
    private field _text: string

    public constructor()
    {
        _text = """"
    }

    public function GetText(): string
    {
        return _text
    }

    public function SetText(text: string): bool
    {
        _text = text
        return true
    }
}

function Frame(gui: ImGui, io: ImGuiIO, tag: string): void
{
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(320.0), f32(200.0))
    var name = gui.TextBox(""Name"", 7, 16)
    gui.End()
    gui.Render()
    if tag != """"
    {
        Console.WriteLine(tag + ""="" + name)
    }
}

function Main(): i32
{
    var gui = new ImGui(1024, 16)
    var io = new ImGuiIO()
    var clip = new TestClipboard()
    gui.Clipboard = clip

    Frame(gui, io, ""f0"")
    gui.SetFocus(7)
    io.AddInputCharacter(65)
    io.AddInputCharacter(66)
    io.AddInputCharacter(67)
    Frame(gui, io, ""f1"")

    io.SetKeyDown(17, true)
    io.SetKeyDown(65, true)
    Frame(gui, io, ""select"")
    io.SetKeyDown(65, false)
    io.SetKeyDown(67, true)
    Frame(gui, io, ""copy"")
    Console.WriteLine(""clip1="" + clip.GetText())
    io.SetKeyDown(67, false)
    io.SetKeyDown(88, true)
    Frame(gui, io, ""cut"")
    io.SetKeyDown(88, false)
    io.SetKeyDown(86, true)
    Frame(gui, io, ""paste"")
    io.SetKeyDown(86, false)
    Frame(gui, io, """")
    io.SetKeyDown(17, false)

    clip.SetText(""XYZ"")
    io.SetKeyDown(17, true)
    io.SetKeyDown(86, true)
    Frame(gui, io, ""paste2"")
    io.SetKeyDown(86, false)
    io.SetKeyDown(17, false)
    return 0
}";

        private const string ClipboardExpected = "f0=\nf1=ABC\nselect=ABC\ncopy=ABC\nclip1=ABC\ncut=\npaste=ABC\npaste2=ABCXYZ\n";

        [Fact]
        public void ImGui_Clipboard_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(ClipboardHarness));
            AssertExpected(trees, ClipboardExpected);
        }

        private const string ImeCompositionHarness = @"
using System
using System.UI

function Frame(gui: ImGui, io: ImGuiIO): string
{
    gui.NewFrame(io)
    gui.Begin(""W"", f32(0.0), f32(0.0), f32(320.0), f32(200.0))
    var name = gui.TextBox(""Name"", 7, 32)
    gui.End()
    gui.Render()
    return name
}

function Main(): i32
{
    var gui = new ImGui(1024, 16)
    var io = new ImGuiIO()

    Frame(gui, io)
    gui.SetFocus(7)
    io.AddInputCharacter(97)
    io.AddInputCharacter(98)
    Frame(gui, io)

    io.SetComposition(""ni"", 1)
    Frame(gui, io)
    Console.WriteLine(gui.DrawList.TextCount)
    Console.WriteLine(i32(gui.DrawList.TextX(1)))
    Console.WriteLine(i32(gui.DrawList.TextY(1)))

    io.AddInputCharacter(20320)
    io.ClearComposition()
    var result = Frame(gui, io)
    Console.WriteLine(""name="" + result)
    return 0
}";

        private const string ImeCompositionExpected = "3\n20\n6\nname=ab你\n";

        [Fact]
        public void ImGui_ImeComposition_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(ImeCompositionHarness));
            AssertExpected(trees, ImeCompositionExpected);
        }

        private static string GoldenDirectory()
        {
            return Path.Combine(RepoRoot(), "src", "Cocoa.Cs", "Tests", "Cocoa.Tests.CodeAnalysis", "Golden");
        }

        private static void AssertGolden(List<SyntaxTree> trees, string name)
        {
            var actual = RunToText(trees);
            var directory = GoldenDirectory();
            var path = Path.Combine(directory, name);
            if (Environment.GetEnvironmentVariable("COCOA_UI_UPDATE_GOLDEN") == "1")
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(path, actual, new System.Text.UTF8Encoding(false));
                return;
            }

            Assert.True(File.Exists(path), "Missing golden file: " + path + " (run with COCOA_UI_UPDATE_GOLDEN=1 to create)\n--- actual ---\n" + actual);
            Assert.Equal(File.ReadAllText(path).Replace("\r\n", "\n"), actual);
        }

        private static void AssertExpected(List<SyntaxTree> trees, string expected)
        {
            Assert.Equal(expected, RunToText(trees));
        }

        private static string RunToText(List<SyntaxTree> trees)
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
            catch (Exception ex)
            {
                Assert.True(false, "EX: " + ex.Message + "\nOUT:\n" + writer.ToString());
                return "";
            }
            finally
            {
                Console.SetOut(original);
            }
        }
    }
}
