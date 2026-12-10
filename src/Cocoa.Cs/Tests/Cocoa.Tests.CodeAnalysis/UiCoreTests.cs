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
    /// System.UI 底层设施：FNV-1a ID / ImGuiStorage / ImGuiDrawList / 样式 / 渲染后端契约。
    /// R5c 起即时控件 API（Widgets/Declarative/UiHost）已删除，控件行为见 Retained* 测试。
    /// </summary>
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
            };
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Rendering"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Platform"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Text"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Retained"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Threading"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Controls"), "*.co"));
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

        private const string RenderBackendExpected = "0\nTrue\n640\n480\nFalse\n1\n1\n1\n2\n1\n1\n";

        [Fact]
        public void RenderBackend_Contract_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(RenderBackendHarness));
            AssertExpected(trees, RenderBackendExpected);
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
