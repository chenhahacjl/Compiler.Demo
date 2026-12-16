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
    /// UserControl 运行时：Content 布局/Padding、背景绘制、命中测试、子控件焦点遍历。
    /// </summary>
    public class RetainedUserControlTests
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

class Card extends UserControl
{
    public field Btn: Button

    public constructor()
    {
        Padding = f32(4.0)
        Background = ImGuiStyle.Abgr(30, 60, 90, 255)
        var canvas = new Canvas()
        Content = canvas

        Btn = new Button()
        Btn.Left = f32(2.0)
        Btn.Top = f32(3.0)
        Btn.Width = f32(80.0)
        Btn.Height = f32(24.0)
        Btn.Content = ""Card""
        canvas.Children.Add(Btn)
    }
}

function Main(): i32
{
    var w = new Window()
    w.Padding = f32(0.0)
    var root = new Canvas()
    w.Content = root

    var card = new Card()
    card.Left = f32(50.0)
    card.Top = f32(40.0)
    card.Width = f32(140.0)
    card.Height = f32(90.0)
    root.Children.Add(card)

    var other = new Button()
    other.Left = f32(300.0)
    other.Top = f32(40.0)
    other.Width = f32(80.0)
    other.Height = f32(24.0)
    other.Content = ""Other""
    root.Children.Add(other)

    w.SetClientSize(420, 220)
    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)

    let bg = ImGuiStyle.Abgr(30, 60, 90, 255)
    var bgFound = false
    var k: i32 = 0
    while k < dl.VertexCount
    {
        if dl.Color(k) == bg
        {
            bgFound = true
        }
        k = k + 1
    }

    // 命中：内容区空白返回 UserControl 自身；子按钮区域返回子按钮。
    let hitSelf = card.HitTest(f32(50.0), f32(42.0))
    let hitChild = card.HitTest(f32(60.0), f32(51.0))
    // 默认 UserControl 不抢焦点，Tab 先到内部按钮，再到 root 上的 Other。
    w.ClearFocus()
    w.FocusNext(false)
    let firstFocus = w.ActiveControl == card.Btn
    w.FocusNext(false)
    let secondFocus = w.ActiveControl == other

    Console.WriteLine(""card="" + (card.Bounds.X == f32(50.0) && card.Bounds.Y == f32(40.0) && card.Bounds.Width == f32(140.0) && card.Bounds.Height == f32(90.0)).ToString())
    Console.WriteLine(""btn="" + (card.Btn.Bounds.X == f32(56.0) && card.Btn.Bounds.Y == f32(47.0)).ToString())
    Console.WriteLine(""bg="" + bgFound.ToString())
    Console.WriteLine(""hitself="" + (hitSelf == card).ToString())
    Console.WriteLine(""hitchild="" + (hitChild == card.Btn).ToString())
    Console.WriteLine(""focus="" + firstFocus.ToString() + "","" + secondFocus.ToString())
    return 0
}";

        private const string Expected =
            "card=True\nbtn=True\nbg=True\nhitself=True\nhitchild=True\nfocus=True,True\n";

        [Fact]
        public void Retained_UserControl_LayoutPaintHitFocus_Evaluator()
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
