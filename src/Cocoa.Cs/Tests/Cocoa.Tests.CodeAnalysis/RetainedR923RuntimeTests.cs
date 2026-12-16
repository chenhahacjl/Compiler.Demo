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
    /// R9.23 运行时质量：命中测试按父容器/窗口边界裁剪、窗口布局失效、
    /// 禁用控件重画并清除焦点、DrawList 自动扩容、WPF 风格 DPI 语义
    /// （DpiScale / 自动 DPI / 宿主逻辑↔物理换算 / Headless 消息循环）、
    /// 以及 Viewbox 缩放容器（渲染变换 / 命中 / 点击 / Stretch 模式）。
    /// </summary>
    public class RetainedR923RuntimeTests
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
            files.Add(Path.Combine(root, "Backends", "RetainedHost.co"));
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

        private const string RuntimeHarness = @"
using System
using System.UI
using System.UI.Controls

class HostWindow extends Window
{
    public field Loads: i32
    public field Showns: i32
    public field DpiEvents: i32
    public field LastDpiX: f32

    public constructor()
    {
        Loads = 0
        Showns = 0
        DpiEvents = 0
        LastDpiX = f32(0.0)
        Load += OnHostLoad
        Shown += OnHostShown
        DpiChanged += OnHostDpiChanged
    }
}

function OnHostLoad(sender: Object, e: EventArgs): void
{
    let w = sender as HostWindow
    w.Loads = w.Loads + 1
}

function OnHostShown(sender: Object, e: EventArgs): void
{
    let w = sender as HostWindow
    w.Showns = w.Showns + 1
}

function OnHostDpiChanged(sender: Object, e: DpiChangedEventArgs): void
{
    let w = sender as HostWindow
    w.DpiEvents = w.DpiEvents + 1
    w.LastDpiX = e.NewDpi.DpiScaleX
}

function Main(): i32
{
    // 祖先边界裁剪：ScrollViewer 视口外的子按钮不再拦截点击。
    var w = new Window()
    w.Padding = f32(0.0)
    w.SetClientSize(300, 200)
    var root = new Canvas()
    w.Content = root

    var scroll = new ScrollViewer()
    scroll.Left = f32(10.0)
    scroll.Top = f32(10.0)
    scroll.Width = f32(100.0)
    scroll.Height = f32(80.0)
    var content = new StackPanel()
    content.Spacing = f32(0.0)
    var b0: Button = null
    var b2: Button = null
    var i: i32 = 0
    while i < 10
    {
        var b = new Button()
        b.Content = ""B"" + i.ToString()
        content.Children.Add(b)
        if i == 0
        {
            b0 = b
        }

        if i == 2
        {
            b2 = b
        }

        i = i + 1
    }

    scroll.Content = content
    root.Children.Add(scroll)

    var outButton = new Button()
    outButton.Left = f32(320.0)
    outButton.Top = f32(150.0)
    outButton.Width = f32(60.0)
    outButton.Height = f32(20.0)
    root.Children.Add(outButton)

    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)
    Console.WriteLine(""inside="" + (w.HitTest(f32(20.0), f32(20.0)) == b0).ToString())
    Console.WriteLine(""clipped="" + (scroll.HitTest(f32(20.0), f32(100.0)) == null).ToString())
    Console.WriteLine(""outside="" + (w.HitTest(f32(20.0), f32(100.0)) == null).ToString())
    Console.WriteLine(""windowClip="" + (w.HitTest(f32(340.0), f32(160.0)) == null).ToString())

    scroll.VerticalOffset = f32(56.0)
    Console.WriteLine(""scrolled="" + (w.HitTest(f32(20.0), f32(20.0)) == b2).ToString())
    Console.WriteLine(""scrollClip="" + (w.HitTest(f32(20.0), f32(120.0)) == null).ToString())

    // 窗口 InvalidateMeasure 标记布局/渲染脏；禁用控件触发重画并清除焦点。
    w.RenderTo(dl)
    w.MarkRendered()
    Console.WriteLine(""clean="" + w.NeedsRender().ToString())
    w.InvalidateMeasure()
    Console.WriteLine(""measureDirty="" + w.NeedsRender().ToString())
    w.ActiveControl = b0
    w.MarkRendered()
    b0.IsEnabled = false
    Console.WriteLine(""disableDirty="" + w.NeedsRender().ToString())
    Console.WriteLine(""focusCleared="" + (w.ActiveControl == null).ToString())

    // HeadlessWindowHost：完整 Application.Run 消息循环（无 HWND/无 native），模拟 150% DPI。
    var w2 = new HostWindow()
    w2.Padding = f32(8.0)
    var label = new TextBlock()
    label.Text = ""HEADLESS""
    w2.Content = label
    var host = new HeadlessWindowHost(320, 200, 512)
    host.Scale = f32(1.5)
    host.CloseAfterFrames = 1
    let code = Application.Run(w2, host)
    Console.WriteLine(""run="" + code.ToString())
    Console.WriteLine(""loaded="" + w2.Loads.ToString() + "","" + w2.Showns.ToString())
    Console.WriteLine(""renders="" + host.RenderCount.ToString())
    Console.WriteLine(""layout="" + (label.Bounds.X == f32(8.0) && label.Bounds.Y == f32(8.0) && label.Bounds.Width > f32(0.0)).ToString())
    Console.WriteLine(""snapshot="" + (host.LastSnapshot().Length > 0).ToString() + "","" + (host.LastDrawList().TextCount >= 1).ToString())
    Console.WriteLine(""dpi="" + (w2.DpiScale.DpiScaleX == f32(1.5)).ToString() + "","" + (w2.DpiScale.PixelsPerInchX == f32(144.0)).ToString() + "","" + w2.DpiEvents.ToString() + "","" + (w2.LastDpiX == f32(1.5)).ToString())
    Console.WriteLine(""running="" + Application.IsRunning().ToString())
    return 0
}";

        private const string RuntimeExpected =
            "inside=True\nclipped=True\noutside=True\nwindowClip=True\n" +
            "scrolled=True\nscrollClip=True\n" +
            "clean=False\nmeasureDirty=True\ndisableDirty=True\nfocusCleared=True\n" +
            "run=0\nloaded=1,1\nrenders=1\nlayout=True\nsnapshot=True,True\n" +
            "dpi=True,True,1,True\nrunning=False\n";

        [Fact]
        public void R923_Runtime_HitTestClipping_Invalidation_HeadlessHost_Evaluator()
        {
            EvaluateHarness(RuntimeHarness, RuntimeExpected);
        }

        private const string DrawListHarness = @"
using System
using System.UI

function Main(): i32
{
    // 初始容量 4：超过容量后顶点/索引/文本缓冲自动倍增，不丢图元/不越界。
    var dl = new ImGuiDrawList(4)
    var i: i32 = 0
    while i < 50
    {
        dl.AddRectFilled(f32(0.0), f32(i), f32(10.0), f32(i + 1), 123)
        dl.AddText(f32(i), f32(0.0), 456, ""T"" + i.ToString())
        i = i + 1
    }

    Console.WriteLine(""v="" + dl.VertexCount.ToString())
    Console.WriteLine(""i="" + dl.IndexCount.ToString())
    Console.WriteLine(""t="" + dl.TextCount.ToString())
    Console.WriteLine(""last="" + dl.Text(49))
    Console.WriteLine(""snapshot="" + (dl.Snapshot().Length > 0).ToString())

    // Clear 后容量保留，可继续复用。
    dl.Clear()
    dl.AddText(f32(1.0), f32(2.0), 3, ""ok"")
    Console.WriteLine(""cleared="" + dl.VertexCount.ToString() + "","" + dl.IndexCount.ToString() + "","" + dl.TextCount.ToString() + "","" + dl.Text(0))
    return 0
}";

        private const string DrawListExpected =
            "v=200\ni=300\nt=50\nlast=T49\nsnapshot=True\ncleared=0,0,1,ok\n";

        [Fact]
        public void R923_DrawList_AutoGrow_Evaluator()
        {
            EvaluateHarness(DrawListHarness, DrawListExpected);
        }

        private const string ScaleHarness = @"
using System
using System.UI
using System.UI.Rendering

function Main(): i32
{
    let dpi = new DpiScale(f32(1.5), f32(1.5))
    Console.WriteLine(""dpi="" + (dpi.DpiScaleX == f32(1.5)).ToString() + "","" + (dpi.DpiScaleY == f32(1.5)).ToString() + "","" + (dpi.PixelsPerInchX == f32(144.0)).ToString() + "","" + (dpi.PixelsPerInchY == f32(144.0)).ToString())
    let clamped = new DpiScale(f32(0.0), f32(99.0))
    Console.WriteLine(""clamp="" + (clamped.DpiScaleX == f32(1.0)).ToString() + "","" + (clamped.DpiScaleY == f32(4.0)).ToString())

    var options = new RenderOptions()
    Console.WriteLine(""options="" + (options.Backend == RenderBackendKind.Skia).ToString() + "","" + options.ClearColor.ToString() + "","" + options.VSync.ToString())

    Console.WriteLine(""normZero="" + (ViewScale.Normalize(f32(0.0)) == f32(1.0)).ToString())
    Console.WriteLine(""normLow="" + (ViewScale.Normalize(f32(0.1)) == f32(0.25)).ToString())
    Console.WriteLine(""normHigh="" + (ViewScale.Normalize(f32(9.0)) == f32(4.0)).ToString())
    Console.WriteLine(""phys="" + (ViewScale.ToPhysical(f32(100.0), f32(1.5)) == f32(150.0)).ToString())
    Console.WriteLine(""logi="" + (ViewScale.ToLogical(f32(150.0), f32(1.5)) == f32(100.0)).ToString())
    Console.WriteLine(""psize="" + ViewScale.PhysicalSize(800, f32(1.5)).ToString())
    Console.WriteLine(""lsize="" + ViewScale.LogicalSize(1200, f32(1.5)).ToString())
    Console.WriteLine(""lsize0="" + ViewScale.LogicalSize(0, f32(1.5)).ToString())
    Console.WriteLine(""round="" + ViewScale.Round(f32(2.6)).ToString() + "","" + ViewScale.Round(f32(2.4)).ToString())
    return 0
}";

        private const string ScaleExpected =
            "dpi=True,True,True,True\nclamp=True,True\noptions=True,0,False\n" +
            "normZero=True\nnormLow=True\nnormHigh=True\nphys=True\nlogi=True\n" +
            "psize=1200\nlsize=800\nlsize0=0\nround=3,2\n";

        [Fact]
        public void R923_DpiScale_AndViewScale_Convert_Evaluator()
        {
            EvaluateHarness(ScaleHarness, ScaleExpected);
        }

        private const string DpiHostHarness = @"
using System
using System.UI
using System.UI.Backends
using System.UI.Platform
using System.UI.Rendering
using System.UI.Text

class FakePlatform extends IPlatformWindow
{
    public field PhysicalW: i32
    public field PhysicalH: i32
    public field ScaleValue: f32
    public field MouseX: f32
    public field MouseY: f32
    public field Repaint: bool
    public field Destroyed: bool

    public constructor()
    {
        PhysicalW = 0
        PhysicalH = 0
        ScaleValue = f32(1.0)
        MouseX = f32(0.0)
        MouseY = f32(0.0)
        Repaint = false
        Destroyed = false
    }

    public function CreateWith(options: WindowOptions): bool { return true }
    public function Create(title: string, width: i32, height: i32, style: i32, exStyle: i32, showCmd: i32): bool { return true }
    public function Pump(io: ImGuiIO): bool
    {
        if io != null
        {
            io.MouseX = MouseX
            io.MouseY = MouseY
            io.DisplayWidth = f32(PhysicalW)
            io.DisplayHeight = f32(PhysicalH)
        }

        return true
    }
    public function Width(): i32 { return PhysicalW }
    public function Height(): i32 { return PhysicalH }
    public function DpiScale(): f32 { return ScaleValue }
    public function NativeHandle(): nint { return 0 }
    public function NowMillis(): i64 { return i64(0) }
    public function NeedsRepaint(): bool
    {
        let v = Repaint
        Repaint = false
        return v
    }
    public function Sleep(ms: i32): void { }
    public function Destroy(): void { Destroyed = true }
}

class FakeTarget extends IRenderTarget
{
    private field _w: i32
    private field _h: i32
    public constructor(w: i32, h: i32) { _w = w; _h = h }
    public function Width(): i32 { return _w }
    public function Height(): i32 { return _h }
    public function NativeHandle(): nint { return 0 }
}

class FakeBackend extends IRenderBackend
{
    public field Initialized: bool
    public field Disposed: bool
    public field LastScale: f32
    public field ScaleUpdates: i32
    public field ResizeW: i32
    public field ResizeH: i32

    public constructor()
    {
        Initialized = false
        Disposed = false
        LastScale = f32(0.0)
        ScaleUpdates = 0
        ResizeW = 0
        ResizeH = 0
    }

    public function Kind(): RenderBackendKind { return RenderBackendKind.Skia }
    public function Initialize(target: IRenderTarget, options: RenderOptions): bool { Initialized = true; return true }
    public function Resize(width: i32, height: i32): void { ResizeW = width; ResizeH = height }
    public function BeginFrame(clearColor: i32): void { }
    public function Submit(drawList: ImGuiDrawList): void { }
    public function EndFrame(): void { }
    public function IsHardwareAccelerated(): bool { return false }
    public function SetScale(scale: f32): void { LastScale = scale; ScaleUpdates = ScaleUpdates + 1 }
    public function TextEngine(): ITextEngine { return null }
    public function Dispose(): void { Disposed = true }
}

function Main(): i32
{
    var platform = new FakePlatform()
    platform.PhysicalW = 960
    platform.PhysicalH = 630
    platform.ScaleValue = f32(1.5)
    var target = new FakeTarget(960, 630)
    var backend = new FakeBackend()
    var options = new RenderOptions()
    var host = new RetainedHost(platform, target, backend, options, 256)
    var w = new Window()

    Console.WriteLine(""start="" + host.Start(w).ToString() + "","" + backend.Initialized.ToString() + "","" + (backend.LastScale == f32(1.5)).ToString())
    Console.WriteLine(""logical="" + host.Width().ToString() + ""x"" + host.Height().ToString())
    Console.WriteLine(""hostDpi="" + (host.DpiScale() == f32(1.5)).ToString())

    var io = new ImGuiIO()
    platform.MouseX = f32(150.0)
    platform.MouseY = f32(90.0)
    Console.WriteLine(""pump="" + host.Pump(io).ToString() + "","" + (io.MouseX == f32(100.0)).ToString() + "","" + (io.MouseY == f32(60.0)).ToString())

    // 跨显示器 DPI 1.5 → 1.0：物理窗口随之变化，逻辑客户区仍 640x420。
    platform.ScaleValue = f32(1.0)
    platform.PhysicalW = 640
    platform.PhysicalH = 420
    platform.MouseX = f32(200.0)
    platform.MouseY = f32(100.0)
    platform.Repaint = true
    let alive = host.Pump(io)
    Console.WriteLine(""changed="" + alive.ToString() + "","" + (host.DpiScale() == f32(1.0)).ToString() + "","" + (backend.LastScale == f32(1.0)).ToString() + "","" + (io.MouseX == f32(200.0)).ToString())
    Console.WriteLine(""resize="" + backend.ResizeW.ToString() + ""x"" + backend.ResizeH.ToString() + "","" + host.Width().ToString() + ""x"" + host.Height().ToString())
    Console.WriteLine(""scaleUpdates="" + backend.ScaleUpdates.ToString())

    host.Stop()
    Console.WriteLine(""stopped="" + backend.Disposed.ToString() + "","" + platform.Destroyed.ToString())
    return 0
}";

        private const string DpiHostExpected =
            "start=True,True,True\nlogical=640x420\nhostDpi=True\npump=True,True,True\n" +
            "changed=True,True,True,True\nresize=640x420,640x420\nscaleUpdates=2\nstopped=True,True\n";

        [Fact]
        public void R923_DpiHost_LogicalPhysicalInputConversion_Evaluator()
        {
            EvaluateHarness(DpiHostHarness, DpiHostExpected);
        }

        private const string ViewboxHarness = @"
using System
using System.UI
using System.UI.Controls

class CountButton extends Button
{
    public field Clicks: i32
    public constructor() { Clicks = 0 }
}

function OnCountClick(sender: Object, e: EventArgs): void
{
    let b = sender as CountButton
    if b != null
    {
        b.Clicks = b.Clicks + 1
    }
}

function Main(): i32
{
    var w = new Window()
    w.Padding = f32(0.0)
    w.SetClientSize(300, 220)
    var root = new Canvas()
    w.Content = root

    var vb = new Viewbox()
    vb.Left = f32(0.0)
    vb.Top = f32(0.0)
    vb.Width = f32(200.0)
    vb.Height = f32(200.0)
    var btn = new CountButton()
    btn.Content = ""X""
    btn.Width = f32(100.0)
    btn.Height = f32(50.0)
    btn.Click += OnCountClick
    vb.Child = btn
    root.Children.Add(vb)

    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)

    // Uniform：100x50 → 200x100（scale 2），垂直居中 offsetY=50。
    Console.WriteLine(""uniformHit="" + (w.HitTest(f32(100.0), f32(100.0)) == btn).ToString())
    Console.WriteLine(""uniformTop="" + (w.HitTest(f32(100.0), f32(40.0)) == null).ToString())
    Console.WriteLine(""uniformBottom="" + (w.HitTest(f32(100.0), f32(160.0)) == null).ToString())
    var okText = false
    var ti: i32 = 0
    while ti < dl.TextCount
    {
        if dl.Text(ti) == ""X""
        {
            okText = dl.TextX(ti) == f32(92.0) && dl.TextY(ti) == f32(82.0) && dl.TextSize(ti) == f32(30.0)
        }

        ti = ti + 1
    }
    Console.WriteLine(""textTransform="" + okText.ToString())

    // 点击：Window 命中后逆变换到控件局部坐标，Button 仍按自身 Bounds 判定。
    var io = new ImGuiIO()
    io.MouseX = f32(100.0)
    io.MouseY = f32(100.0)
    io.SetMouseButton(0, true)
    w.HandleInput(io)
    io.SetMouseButton(0, false)
    w.HandleInput(io)
    Console.WriteLine(""clicks="" + btn.Clicks.ToString())

    // Fill：非等比拉伸填满 200x100（sx=2, sy=2）。
    vb.Height = f32(100.0)
    vb.Stretch = Stretch.Fill
    w.RenderTo(dl)
    Console.WriteLine(""fillHit="" + (w.HitTest(f32(190.0), f32(90.0)) == btn).ToString())

    // UniformToFill：200x200 中 scale 4，水平溢出裁到 Viewbox 边界。
    vb.Height = f32(200.0)
    vb.Stretch = Stretch.UniformToFill
    w.RenderTo(dl)
    Console.WriteLine(""fillToHit="" + (w.HitTest(f32(50.0), f32(100.0)) == btn).ToString())
    Console.WriteLine(""fillToClip="" + (w.HitTest(f32(250.0), f32(100.0)) == null).ToString())

    // DownOnly：200x200 中 Uniform 2 被限制为 1，100x50 居中于 (50,75)。
    vb.Stretch = Stretch.Uniform
    vb.StretchDirection = StretchDirection.DownOnly
    w.RenderTo(dl)
    Console.WriteLine(""downOnly="" + (w.HitTest(f32(100.0), f32(100.0)) == btn).ToString() + "","" + (w.HitTest(f32(40.0), f32(100.0)) == null).ToString())

    // UpOnly：50x25 中 Uniform 0.5 被限制为 1，只显示裁到 Viewbox 的部分。
    vb.Width = f32(50.0)
    vb.Height = f32(25.0)
    vb.StretchDirection = StretchDirection.UpOnly
    w.RenderTo(dl)
    Console.WriteLine(""upOnly="" + (w.HitTest(f32(25.0), f32(12.0)) == btn).ToString())

    // None：保持自然尺寸居中（Viewbox 200x200 → offset 50,75）。
    vb.Width = f32(200.0)
    vb.Height = f32(200.0)
    vb.Stretch = Stretch.None
    w.RenderTo(dl)
    Console.WriteLine(""none="" + (w.HitTest(f32(100.0), f32(100.0)) == btn).ToString() + "","" + (w.HitTest(f32(25.0), f32(30.0)) == null).ToString())
    return 0
}";

        private const string ViewboxExpected =
            "uniformHit=True\nuniformTop=True\nuniformBottom=True\ntextTransform=True\nclicks=1\n" +
            "fillHit=True\nfillToHit=True\nfillToClip=True\ndownOnly=True,True\nupOnly=True\nnone=True,True\n";

        [Fact]
        public void R923_Viewbox_ScaleRenderHitAndInput_Evaluator()
        {
            EvaluateHarness(ViewboxHarness, ViewboxExpected);
        }
    }
}
