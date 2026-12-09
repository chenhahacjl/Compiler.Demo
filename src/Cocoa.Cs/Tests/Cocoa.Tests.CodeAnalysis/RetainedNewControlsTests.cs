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
    /// R5c 新保留式控件：ProgressBar / Slider / GroupBox / TreeView / TextBox.ChangeCommand。
    /// </summary>
    public class RetainedNewControlsTests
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

class SetLabelCommand extends ICommand
{
    private field _box: TextBox
    private field _label: TextBlock

    public constructor(box: TextBox, label: TextBlock)
    {
        _box = box
        _label = label
    }

    public function Execute(): void
    {
        _label.Text = ""text="" + _box.Text
    }
}

class Scene
{
    public field W: Window
    public field Bar: ProgressBar
    public field Slider: Slider
    public field Group: GroupBox
    public field Tree: TreeView
    public field Box: TextBox
    public field Label: TextBlock

    public constructor()
    {
        W = new Window()
        var root = new StackPanel()
        root.Spacing = f32(6.0)

        Bar = new ProgressBar()
        Bar.Value = f32(0.5)
        root.Children.Add(Bar)

        Slider = new Slider()
        Slider.Label = ""S""
        Slider.Minimum = f32(0.0)
        Slider.Maximum = f32(100.0)
        Slider.Value = f32(0.0)
        root.Children.Add(Slider)

        Group = new GroupBox()
        Group.Header = ""Group""
        var content = new StackPanel()
        Tree = new TreeView()
        var opt = Tree.Add(""Options"")
        opt.Add(""A"")
        opt.Add(""B"")
        content.Children.Add(Tree)
        Group.Content = content
        root.Children.Add(Group)

        Label = new TextBlock()
        Label.Text = ""text=""
        Box = new TextBox()
        Box.ChangeCommand = new SetLabelCommand(Box, Label)
        root.Children.Add(Box)
        root.Children.Add(Label)

        W.Content = root
        W.SetClientSize(300, 300)
    }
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
    var s = new Scene()
    var dl = new ImGuiDrawList(2048)
    s.W.RenderTo(dl)
    var io = new ImGuiIO()

    Click(s.W, io, s.Slider.Bounds.X + f32(135.0), s.Slider.Bounds.Y + f32(9.0))
    Console.WriteLine(""slider:"" + (s.Slider.Value > f32(70.0) && s.Slider.Value < f32(80.0)).ToString())

    Console.WriteLine(""treeBounds:"" + i32(s.Tree.Bounds.Y).ToString() + "","" + i32(s.Tree.Bounds.Height).ToString())
    Click(s.W, io, s.Tree.Bounds.X + f32(10.0), s.Tree.Bounds.Y + f32(10.0))
    Console.WriteLine(""tree:"" + s.Tree.Items[0].IsExpanded.ToString())

    Click(s.W, io, s.Group.Bounds.X + f32(10.0), s.Group.Bounds.Y + f32(5.0))
    Console.WriteLine(""group1:"" + s.Group.IsExpanded.ToString())
    Click(s.W, io, s.Group.Bounds.X + f32(10.0), s.Group.Bounds.Y + f32(5.0))
    Console.WriteLine(""group2:"" + s.Group.IsExpanded.ToString())

    s.Box.Text = ""hi""
    Console.WriteLine(s.Label.Text)
    return 0
}";

        private const string Expected = "slider:True\ntreeBounds:82,28\ntree:True\ngroup1:False\ngroup2:True\ntext=hi\n";

        [Fact]
        public void Retained_NewControls_Interaction_Evaluator()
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
