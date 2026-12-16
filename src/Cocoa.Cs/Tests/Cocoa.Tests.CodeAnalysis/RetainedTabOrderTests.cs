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
    /// Tab 顺序：TabIndex 稳定排序（同值保持视觉树顺序）以及隐藏/禁用控件不参与焦点遍历。
    /// </summary>
    public class RetainedTabOrderTests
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
    public field B1: Button
    public field B2: Button
    public field B3: Button
    public field B4: Button
    public field Box: GroupBox
    public field Child: Button

    public constructor()
    {
        W = new Window()
        var panel = new StackPanel()
        panel.Spacing = f32(4.0)

        B1 = new Button()
        B1.Content = ""1""
        panel.Children.Add(B1)
        B2 = new Button()
        B2.Content = ""2""
        panel.Children.Add(B2)
        B3 = new Button()
        B3.Content = ""3""
        panel.Children.Add(B3)
        B4 = new Button()
        B4.Content = ""4""
        panel.Children.Add(B4)

        Child = new Button()
        Child.Content = ""child""
        Box = new GroupBox()
        Box.Header = ""group""
        Box.Content = Child
        panel.Children.Add(Box)

        W.Content = panel
        W.SetClientSize(240, 320)
    }
}

function NextIs(w: Window, target: Control, label: string): void
{
    w.FocusNext(false)
    Console.WriteLine(label + ""="" + (w.ActiveControl == target).ToString())
}

function BackIs(w: Window, target: Control, label: string): void
{
    w.FocusNext(true)
    Console.WriteLine(label + ""="" + (w.ActiveControl == target).ToString())
}

function Main(): i32
{
    var s = new Scene()

    // 默认 TabIndex = 0：保持视觉树顺序。
    NextIs(s.W, s.B1, ""default1"")
    NextIs(s.W, s.B2, ""default2"")
    NextIs(s.W, s.B3, ""default3"")
    NextIs(s.W, s.B4, ""default4"")
    NextIs(s.W, s.Child, ""default5"")
    NextIs(s.W, s.B1, ""defaultwrap"")

    // 显式 TabIndex：B3(0) -> B1/B2(1，同值按视觉树) -> B4(2) -> Child(3)。
    s.B3.TabIndex = 0
    s.B1.TabIndex = 1
    s.B2.TabIndex = 1
    s.B4.TabIndex = 2
    s.Child.TabIndex = 3
    s.W.ClearFocus()

    NextIs(s.W, s.B3, ""order1"")
    NextIs(s.W, s.B1, ""order2"")
    NextIs(s.W, s.B2, ""order3"")
    NextIs(s.W, s.B4, ""order4"")
    NextIs(s.W, s.Child, ""order5"")
    BackIs(s.W, s.B4, ""back"")

    // 禁用自身：跳过。
    s.B2.IsEnabled = false
    s.W.ActiveControl = s.B1
    NextIs(s.W, s.B4, ""skipdisabled"")

    // 隐藏：跳过（B2 仍禁用）。
    s.B4.Visible = false
    s.W.ActiveControl = s.B1
    NextIs(s.W, s.Child, ""skiphidden"")

    // 禁用 GroupBox：整棵子树跳过。
    s.B4.Visible = true
    s.B2.IsEnabled = true
    s.Box.IsEnabled = false
    s.W.ActiveControl = s.B4
    NextIs(s.W, s.B3, ""skipgroup"")

    // 禁用 GroupBox 内的控件：同样跳过。
    s.Box.IsEnabled = true
    s.Child.IsEnabled = false
    s.W.ActiveControl = s.B4
    NextIs(s.W, s.B3, ""skipchild"")

    // 反向：从第一个绕回最后一个可用控件。
    s.W.ActiveControl = s.B3
    BackIs(s.W, s.B4, ""backwrap"")

    return 0
}";

        private const string Expected =
            "default1=True\ndefault2=True\ndefault3=True\ndefault4=True\ndefault5=True\ndefaultwrap=True\n" +
            "order1=True\norder2=True\norder3=True\norder4=True\norder5=True\nback=True\n" +
            "skipdisabled=True\nskiphidden=True\nskipgroup=True\nskipchild=True\nbackwrap=True\n";

        [Fact]
        public void Retained_TabOrder_TabIndexAndDisabled_Evaluator()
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
