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
    /// 文本裁剪：控件文字不得画出自身 Bounds（窗口变窄时 TextBox/TextBlock 不再越界）。
    /// 校验 DrawList 为每条文本记录的裁剪矩形（后端据此裁剪）。
    /// </summary>
    public class RetainedTextClipTests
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

class Scene
{
    public field W: Window
    public field Block: TextBlock
    public field Box: TextBox

    public constructor()
    {
        W = new Window()
        var root = new StackPanel()
        root.Spacing = f32(4.0)

        Block = new TextBlock()
        Block.Text = ""0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ""
        Block.Margin = new Thickness(f32(10.0), f32(0.0), f32(0.0), f32(0.0))
        Block.Width = f32(60.0)
        root.Children.Add(Block)

        Box = new TextBox()
        Box.Text = ""type here""
        Box.Width = f32(40.0)
        root.Children.Add(Box)

        W.Content = root
        W.SetClientSize(200, 100)
    }
}

function Main(): i32
{
    var s = new Scene()
    var dl = new ImGuiDrawList(4096)
    s.W.RenderTo(dl)
    Console.WriteLine(""blockbounds:"" + i32(s.Block.Bounds.X).ToString() + "","" + i32(s.Block.Bounds.Width).ToString())
    Console.WriteLine(""boxbounds:"" + i32(s.Box.Bounds.X).ToString() + "","" + i32(s.Box.Bounds.Width).ToString())
    var i: i32 = 0
    while i < dl.TextCount
    {
        var line = ""text"" + i.ToString() + "":"" + dl.TextHasClip(i).ToString()
        line = line + "":"" + i32(dl.TextClipX0(i)).ToString() + "".."" + i32(dl.TextClipX1(i)).ToString()
        line = line + "":"" + i32(dl.TextClipY0(i)).ToString() + "".."" + i32(dl.TextClipY1(i)).ToString()
        Console.WriteLine(line)
        i = i + 1
    }

    return 0
}";

        [Fact]
        public void Retained_TextClip_BoundsEvaluator()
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
            }
            catch (Exception ex)
            {
                Assert.True(false, "EX: " + ex.Message + "\nOUT:\n" + writer.ToString());
            }
            finally
            {
                Console.SetOut(original);
            }

            // 文本裁剪矩形 = 控件 Bounds（TextBox 内部再内缩 2px），文字不会画出控件。
            var lines = writer.ToString().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            Assert.Equal("blockbounds:18,60", lines[0]);
            Assert.Equal("boxbounds:8,40", lines[1]);
            Assert.Equal("text0:True:18..78:8..26", lines[2]);
            Assert.Equal("text1:True:10..46:31..53", lines[3]);
        }

        [Fact]
        public void TextClip_NestedIntersection()
        {
            var source = @"
using System
using System.UI
using System.UI.Controls

function Main(): i32
{
    var dl = new ImGuiDrawList(64)
    dl.PushTextClipRect(f32(0.0), f32(0.0), f32(100.0), f32(100.0))
    dl.PushTextClipRect(f32(20.0), f32(20.0), f32(200.0), f32(80.0))
    dl.AddText(f32(10.0), f32(10.0), 0, ""x"")
    Console.WriteLine(i32(dl.TextClipX0(0)).ToString() + "".."" + i32(dl.TextClipX1(0)).ToString() + "":"" + i32(dl.TextClipY0(0)).ToString() + "".."" + i32(dl.TextClipY1(0)).ToString())
    dl.PopTextClipRect()
    dl.AddText(f32(10.0), f32(10.0), 0, ""y"")
    Console.WriteLine(i32(dl.TextClipX0(1)).ToString() + "".."" + i32(dl.TextClipX1(1)).ToString())
    dl.PopTextClipRect()
    dl.AddText(f32(10.0), f32(10.0), 0, ""z"")
    Console.WriteLine(dl.TextHasClip(2).ToString())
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
            finally
            {
                Console.SetOut(original);
            }

            var lines = writer.ToString().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            Assert.Equal("20..100:20..80", lines[0]);
            Assert.Equal("0..100", lines[1]);
            Assert.Equal("False", lines[2]);
        }

        /// <summary>
        /// 不透明弹层文本遮蔽：后端先画全部几何再画全部文本，弹层背景盖不住更早登记的底层文字。
        /// HideTextInRect 只隐藏相交的旧文本，不误伤矩形外/之后登记的文本。
        /// </summary>
        [Fact]
        public void TextClip_OpaqueLayerHidesUnderlyingText()
        {
            var source = @"
using System
using System.UI
using System.UI.Controls

function Main(): i32
{
    var dl = new ImGuiDrawList(64)
    dl.AddText(f32(10.0), f32(10.0), 0, ""under"")
    dl.AddText(f32(10.0), f32(100.0), 0, ""outside"")
    dl.HideTextInRect(f32(0.0), f32(0.0), f32(100.0), f32(30.0))
    dl.AddText(f32(10.0), f32(15.0), 0, ""later"")
    Console.WriteLine(dl.TextHidden(0).ToString())
    Console.WriteLine(dl.TextHidden(1).ToString())
    Console.WriteLine(dl.TextHidden(2).ToString())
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
            finally
            {
                Console.SetOut(original);
            }

            var lines = writer.ToString().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            Assert.Equal("True", lines[0]);
            Assert.Equal("False", lines[1]);
            Assert.Equal("False", lines[2]);
        }

        /// <summary>
        /// ComboBox 下拉弹层：打开后弹层矩形下的既有文字必须被遮蔽，弹层自身条目文字不受影响。
        /// 回归“下拉与原有内容重叠”。
        /// </summary>
        [Fact]
        public void ComboBox_PopupOccludesUnderlyingText()
        {
            var source = @"
using System
using System.UI
using System.UI.Controls

class Scene
{
    public field W: Window
    public field Combo: ComboBox

    public constructor()
    {
        W = new Window()
        Combo = new ComboBox()
        var items = new string[4]
        items[0] = ""Alpha""
        items[1] = ""Beta""
        items[2] = ""Gamma""
        items[3] = ""Delta""
        Combo.Items = items
        var a = new TextBlock()
        a.Text = ""underA""
        var b = new TextBlock()
        b.Text = ""underB""
        var panel = new StackPanel()
        panel.Children.Add(Combo)
        panel.Children.Add(a)
        panel.Children.Add(b)
        W.Content = panel
        W.SetClientSize(200, 160)
    }
}

function Main(): i32
{
    var s = new Scene()
    var dl = new ImGuiDrawList(4096)
    var io = new ImGuiIO()
    s.W.RenderTo(dl)
    s.Combo.Focus()
    s.W.HandleInput(io)
    io.SetKeyDown(13, true)
    s.W.HandleInput(io)
    io.SetKeyDown(13, false)
    s.W.HandleInput(io)
    dl.Clear()
    s.W.RenderTo(dl)
    Console.WriteLine(""open="" + (s.W.Popup == s.Combo).ToString())
    var i: i32 = 0
    while i < dl.TextCount
    {
        Console.WriteLine(dl.Text(i) + "":"" + dl.TextHidden(i).ToString())
        i = i + 1
    }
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
            finally
            {
                Console.SetOut(original);
            }

            var lines = writer.ToString().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            Assert.Equal("open=True", lines[0]);
            // 弹层覆盖的底层文字被隐藏
            Assert.Contains("underA:True", lines);
            Assert.Contains("underB:True", lines);
            // 弹层自身条目文字保持可见
            Assert.Contains("Beta:False", lines);
            Assert.Contains("Gamma:False", lines);
            Assert.Contains("Delta:False", lines);
        }
    }
}
