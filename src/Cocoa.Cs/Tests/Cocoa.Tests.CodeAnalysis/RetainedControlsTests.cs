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
    /// Retained R2 输入控件：TextBox 编辑/选区/剪贴板/IME、CheckBox、RadioButton。
    /// </summary>
    public class RetainedControlsTests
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

        private const string Harness2 = @"
using System
using System.UI
using System.UI.Controls

function Items(): string[]
{
    var items = new string[4]
    items[0] = ""Alpha""
    items[1] = ""Beta""
    items[2] = ""Gamma""
    items[3] = ""Delta""
    return items
}

class Scene2
{
    public field W: Window
    public field Combo: ComboBox
    public field Scroll: ScrollViewer

    public constructor()
    {
        W = new Window()
        Combo = new ComboBox()
        Combo.Items = Items()
        Scroll = new ScrollViewer()
        Scroll.ViewportHeight = f32(60.0)
        var lines = new StackPanel()
        lines.Spacing = f32(2.0)
        var i: i32 = 0
        while i < 6
        {
            var line = new TextBlock()
            line.Text = ""line "" + i.ToString()
            lines.Children.Add(line)
            i = i + 1
        }

        Scroll.Content = lines
        var panel = new StackPanel()
        panel.Children.Add(Combo)
        panel.Children.Add(Scroll)
        W.Content = panel
        W.SetClientSize(400, 400)
    }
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

function Main(): i32
{
    var s = new Scene2()
    var dl = new ImGuiDrawList(4096)
    var io = new ImGuiIO()
    s.W.RenderTo(dl)

    s.Combo.Focus()
    s.W.HandleInput(io)
    Press(s.W, io, 40)
    Console.WriteLine(""down1="" + s.Combo.SelectedIndex.ToString())
    Press(s.W, io, 40)
    Console.WriteLine(""down2="" + s.Combo.SelectedIndex.ToString())
    Press(s.W, io, 38)
    Console.WriteLine(""up="" + s.Combo.SelectedIndex.ToString())

    Press(s.W, io, 13)
    Console.WriteLine(""open="" + (s.W.Popup == s.Combo).ToString())
    Press(s.W, io, 13)
    Console.WriteLine(""close="" + (s.W.Popup == null).ToString())

    let cy = s.Combo.Bounds.Y + s.Combo.Bounds.Height * f32(0.5)
    Click(s.W, io, s.Combo.Bounds.X + f32(10.0), cy)
    s.W.RenderTo(dl)
    let iy = s.Combo.Bounds.Y + s.Combo.Bounds.Height + s.Combo.Bounds.Height * f32(2.5)
    Click(s.W, io, s.Combo.Bounds.X + f32(10.0), iy)
    Console.WriteLine(""sel="" + s.Combo.SelectedIndex.ToString())
    Console.WriteLine(""popup="" + (s.W.Popup == null).ToString())

    io.MouseX = s.Scroll.Bounds.X + f32(10.0)
    io.MouseY = s.Scroll.Bounds.Y + f32(10.0)
    io.MouseWheel = f32(-1.0)
    s.W.HandleInput(io)
    Console.WriteLine(""off="" + i32(s.Scroll.VerticalOffset).ToString())
    io.MouseWheel = f32(0.0)
    s.W.RenderTo(dl)
    return 0
}";

        private const string Expected2 =
            "down1=1\ndown2=2\nup=1\nopen=True\nclose=True\nsel=2\npopup=True\noff=30\n";

        [Fact]
        public void Retained_ComboBoxScrollViewer_Evaluator()
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(Harness2));
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());

            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal(Expected2, writer.ToString().Replace("\r\n", "\n"));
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

        private const string Harness = @"
using System
using System.UI
using System.UI.Controls
using System.UI.Platform

class TestClip extends IClipboard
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

class Scene
{
    public field W: Window
    public field Box: TextBox
    public field Cb: CheckBox
    public field R1: RadioButton
    public field R2: RadioButton
    public field G: RadioGroup
    public field Clip: TestClip

    public constructor()
    {
        W = new Window()
        Clip = new TestClip()
        W.Clipboard = Clip
        Box = new TextBox()
        Box.Text = ""abc""
        Cb = new CheckBox()
        Cb.Content = ""check""
        G = new RadioGroup()
        R1 = new RadioButton()
        R1.Content = ""one""
        R1.Group = G
        R2 = new RadioButton()
        R2.Content = ""two""
        R2.Group = G
        var panel = new StackPanel()
        panel.Children.Add(Box)
        panel.Children.Add(Cb)
        panel.Children.Add(R1)
        panel.Children.Add(R2)
        W.Content = panel
        W.SetClientSize(400, 320)
    }
}

function Press(w: Window, io: ImGuiIO, vk: i32): void
{
    io.SetKeyDown(vk, true)
    w.HandleInput(io)
    io.SetKeyDown(vk, false)
    w.HandleInput(io)
}

function Main(): i32
{
    var s = new Scene()
    var dl = new ImGuiDrawList(2048)
    var io = new ImGuiIO()
    s.W.RenderTo(dl)
    s.Box.Focus()
    s.W.HandleInput(io)

    io.AddInputCharacter(65)
    s.W.HandleInput(io)
    Console.WriteLine(""t1="" + s.Box.Text)

    Press(s.W, io, 37)
    io.AddInputCharacter(66)
    s.W.HandleInput(io)
    Console.WriteLine(""t2="" + s.Box.Text)

    Press(s.W, io, 8)
    Console.WriteLine(""t3="" + s.Box.Text)

    io.SetKeyDown(17, true)
    Press(s.W, io, 65)
    Press(s.W, io, 67)
    Console.WriteLine(""clip="" + s.Clip.GetText())
    Press(s.W, io, 86)
    io.SetKeyDown(17, false)
    s.W.HandleInput(io)
    Press(s.W, io, 35)
    io.AddInputCharacter(90)
    s.W.HandleInput(io)
    Console.WriteLine(""t4="" + s.Box.Text)

    io.SetComposition(""ni"", 1)
    s.W.HandleInput(io)
    Console.WriteLine(""comp="" + s.Box.CompositionText)
    io.ClearComposition()

    s.Cb.Focus()
    io.SetKeyDown(32, true)
    s.W.HandleInput(io)
    io.SetKeyDown(32, false)
    s.W.HandleInput(io)
    Console.WriteLine(""cb="" + s.Cb.IsChecked.ToString())
    io.SetKeyDown(32, true)
    s.W.HandleInput(io)
    io.SetKeyDown(32, false)
    s.W.HandleInput(io)
    Console.WriteLine(""cb2="" + s.Cb.IsChecked.ToString())

    s.R1.Focus()
    io.SetKeyDown(32, true)
    s.W.HandleInput(io)
    io.SetKeyDown(32, false)
    s.W.HandleInput(io)
    Console.WriteLine(""r1="" + (s.G.Selected == s.R1).ToString())
    s.R2.Focus()
    io.SetKeyDown(32, true)
    s.W.HandleInput(io)
    io.SetKeyDown(32, false)
    s.W.HandleInput(io)
    Console.WriteLine(""r2="" + (s.G.Selected == s.R2).ToString())

    // WinForms 习惯：点标签文字也应切换（控件 Bounds 覆盖 框+文字）。
    io.MouseX = s.Cb.Bounds.X + f32(60.0)
    io.MouseY = s.Cb.Bounds.Y + f32(8.0)
    io.SetMouseButton(0, true)
    s.W.HandleInput(io)
    io.SetMouseButton(0, false)
    s.W.HandleInput(io)
    Console.WriteLine(""cb3="" + s.Cb.IsChecked.ToString())

    io.MouseX = s.R1.Bounds.X + f32(60.0)
    io.MouseY = s.R1.Bounds.Y + f32(8.0)
    io.SetMouseButton(0, true)
    s.W.HandleInput(io)
    io.SetMouseButton(0, false)
    s.W.HandleInput(io)
    Console.WriteLine(""r3="" + (s.G.Selected == s.R1).ToString())

    return 0
}";

        private const string Expected =
            "t1=abcA\nt2=abcBA\nt3=abcA\nclip=abcA\nt4=abcAZ\ncomp=ni\ncb=True\ncb2=False\nr1=True\nr2=True\ncb3=True\nr3=True\n";

        [Fact]
        public void Retained_TextBoxCheckBoxRadio_Evaluator()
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

        /// <summary>
        /// ScrollViewer 滚动条拖动：拖动必须真正移动内容（Arrange 重排），而不只是改 VerticalOffset。
        /// 回归“滚动条无效”。
        /// </summary>
        [Fact]
        public void Retained_ScrollViewer_ScrollbarDragMovesContent()
        {
            var source = @"
using System
using System.UI
using System.UI.Controls

class Scene
{
    public field W: Window
    public field S: ScrollViewer

    public constructor()
    {
        W = new Window()
        S = new ScrollViewer()
        S.ViewportHeight = f32(60.0)
        var lines = new StackPanel()
        lines.Spacing = f32(2.0)
        var i: i32 = 0
        while i < 6
        {
            var line = new TextBlock()
            line.Text = ""line "" + i.ToString()
            lines.Children.Add(line)
            i = i + 1
        }

        S.Content = lines
        W.Content = S
        W.SetClientSize(200, 120)
    }
}

function Main(): i32
{
    var s = new Scene()
    var dl = new ImGuiDrawList(4096)
    var io = new ImGuiIO()
    s.W.RenderTo(dl)
    Console.WriteLine(""before="" + i32(s.S.VerticalOffset).ToString() + "","" + i32(s.S.Content.Bounds.Y).ToString())

    let sx = s.S.Bounds.X + s.S.Bounds.Width - f32(5.0)
    let topY = s.S.Bounds.Y + f32(2.0)
    let botY = s.S.Bounds.Y + s.S.Bounds.Height - f32(2.0)

    // 滚轮：增量消费一次后清零，重复 HandleInput 不得重复滚动。
    io.MouseX = s.S.Bounds.X + s.S.Bounds.Width * f32(0.5)
    io.MouseY = s.S.Bounds.Y + s.S.Bounds.Height * f32(0.5)
    io.MouseWheel = f32(-1.0)
    s.W.HandleInput(io)
    Console.WriteLine(""wheel1="" + i32(s.S.VerticalOffset).ToString())
    s.W.HandleInput(io)
    Console.WriteLine(""wheel2="" + i32(s.S.VerticalOffset).ToString())
    s.S.VerticalOffset = f32(0.0)

    io.MouseX = sx
    io.MouseY = topY
    io.SetMouseButton(0, true)
    s.W.HandleInput(io)
    io.MouseY = botY
    s.W.HandleInput(io)
    io.SetMouseButton(0, false)
    s.W.HandleInput(io)
    dl.Clear()
    s.W.RenderTo(dl)
    Console.WriteLine(""scrollY="" + i32(s.S.Bounds.Y).ToString())
    Console.WriteLine(""after="" + i32(s.S.VerticalOffset).ToString() + "","" + i32(s.S.Content.Bounds.Y).ToString())
    return 0
}";
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(source));
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());

            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            }
            catch (Exception ex)
            {
                Assert.True(false, "EX: " + ex.Message + "\nOUT:\n" + writer.ToString());
            }
            finally
            {
                Console.SetOut(original);
            }

            var lines = writer.ToString().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            var scrollY = int.Parse(lines[3].Substring("scrollY=".Length));
            var before = lines[0].Substring("before=".Length).Split(',');
            Assert.Equal(0, int.Parse(before[0]));
            Assert.Equal(scrollY, int.Parse(before[1]));
            var wheel1 = int.Parse(lines[1].Substring("wheel1=".Length));
            var wheel2 = int.Parse(lines[2].Substring("wheel2=".Length));
            Assert.True(wheel1 > 0, "wheel must scroll, got " + lines[1]);
            Assert.Equal(wheel1, wheel2);
            var after = lines[4].Substring("after=".Length).Split(',');
            var offset = int.Parse(after[0]);
            var contentY = int.Parse(after[1]);
            Assert.True(offset > 0, "scrollbar drag must change VerticalOffset, got " + lines[4]);
            Assert.Equal(scrollY - offset, contentY);
        }
    }
}
