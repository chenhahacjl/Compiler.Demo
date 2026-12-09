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
    /// Retained（WPF 风格）控件树核心：布局、命中、Tab 焦点、键盘/鼠标命令、渲染。
    /// </summary>
    public class RetainedCoreTests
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
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Retained"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Controls"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Widgets"), "*.co"));
            return files.ToArray();
        }

        private const string Harness = @"
using System
using System.UI
using System.UI.Controls

class Counter
{
    public field N: i32

    public constructor()
    {
        N = 0
    }
}

class IncCommand extends ICommand
{
    private field _counter: Counter

    public constructor(counter: Counter)
    {
        _counter = counter
    }

    public function Execute(): void
    {
        _counter.N = _counter.N + 1
    }
}

class Scene
{
    public field W: Window
    public field B1: Button
    public field B2: Button
    public field C: Counter

    public constructor()
    {
        W = new Window()
        C = new Counter()
        var root = new Border()
        root.Padding = f32(10.0)
        var panel = new StackPanel()
        panel.Spacing = f32(6.0)
        var title = new TextBlock()
        title.Text = ""retained""
        panel.Children.Add(title)
        B1 = new Button()
        B1.Content = ""A""
        B1.Command = new IncCommand(C)
        panel.Children.Add(B1)
        B2 = new Button()
        B2.Content = ""B""
        B2.Command = new IncCommand(C)
        panel.Children.Add(B2)
        root.Content = panel
        W.Content = root
        W.SetClientSize(320, 240)
    }
}

function Main(): i32
{
    var s = new Scene()
    var dl = new ImGuiDrawList(1024)
    s.W.Render(dl)
    Console.WriteLine(""layout:"" + (s.B1.Bounds.Y < s.B2.Bounds.Y).ToString())
    Console.WriteLine(""texts:"" + (dl.TextCount >= 2).ToString())
    let hit = s.W.HitTest(s.B1.Bounds.X + f32(5.0), s.B1.Bounds.Y + f32(5.0))
    Console.WriteLine(""hit:"" + (hit == s.B1).ToString())

    var io = new ImGuiIO()
    io.SetKeyDown(9, true)
    s.W.HandleInput(io)
    Console.WriteLine(""tab1:"" + (s.W.Focused == s.B1).ToString())
    io.SetKeyDown(9, false)
    s.W.HandleInput(io)
    io.SetKeyDown(9, true)
    s.W.HandleInput(io)
    Console.WriteLine(""tab2:"" + (s.W.Focused == s.B2).ToString())
    io.SetKeyDown(9, false)
    s.W.HandleInput(io)

    io.SetKeyDown(32, true)
    s.W.HandleInput(io)
    Console.WriteLine(""keycount:"" + s.C.N.ToString())
    io.SetKeyDown(32, false)
    s.W.HandleInput(io)

    io.MouseX = s.B1.Bounds.X + f32(5.0)
    io.MouseY = s.B1.Bounds.Y + f32(5.0)
    io.SetMouseButton(0, true)
    s.W.HandleInput(io)
    io.SetMouseButton(0, false)
    s.W.HandleInput(io)
    Console.WriteLine(""mousecount:"" + s.C.N.ToString())
    Console.WriteLine(""mousefocus:"" + (s.W.Focused == s.B1).ToString())

    dl.Clear()
    s.W.Render(dl)
    Console.WriteLine(""ok"")
    return 0
}";

        private const string Expected =
            "layout:True\ntexts:True\nhit:True\ntab1:True\ntab2:True\nkeycount:1\nmousecount:2\nmousefocus:True\nok\n";

        [Fact]
        public void Retained_LayoutInputFocus_Evaluator()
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
