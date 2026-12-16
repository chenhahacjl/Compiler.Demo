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
    /// R9.7 设计器新增控件：NumericUpDown / Slider / TreeView 的事件与交互。
    /// </summary>
    public class RetainedDesignerControlsTests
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

class NumProbe extends NumericUpDown
{
    public field Changes: i32

    public constructor()
    {
        Changes = 0
    }
}

class SliderProbe extends Slider
{
    public field Changes: i32

    public constructor()
    {
        Changes = 0
    }
}

class TreeProbe extends TreeView
{
    public field Changes: i32

    public constructor()
    {
        Changes = 0
    }
}

class TabProbe extends TabControl
{
    public field Changes: i32

    public constructor()
    {
        Changes = 0
    }
}

function OnNumChanged(sender: Object, e: EventArgs): void
{
    let p = sender as NumProbe
    p.Changes = p.Changes + 1
}

function OnSliderChanged(sender: Object, e: EventArgs): void
{
    let p = sender as SliderProbe
    p.Changes = p.Changes + 1
}

function OnTreeChanged(sender: Object, e: EventArgs): void
{
    let p = sender as TreeProbe
    p.Changes = p.Changes + 1
}

function OnTabChanged(sender: Object, e: EventArgs): void
{
    let p = sender as TabProbe
    p.Changes = p.Changes + 1
}

function Main(): i32
{
    var num = new NumProbe()
    num.ValueChanged += OnNumChanged
    num.Value = 5
    num.Value = 5
    num.Value = 200
    Console.WriteLine(""num="" + num.Value.ToString() + "","" + num.Changes.ToString())

    var sl = new SliderProbe()
    sl.Maximum = f32(100.0)
    sl.ValueChanged += OnSliderChanged
    sl.Value = f32(26.0)
    sl.Value = f32(26.0)
    sl.IsInteger = true
    sl.Value = f32(26.4)
    sl.Value = f32(27.6)
    Console.WriteLine(""slider="" + sl.IntValue.ToString() + "","" + sl.Changes.ToString())

    var tree = new TreeProbe()
    var root = tree.Add(""Root"")
    root.Add(""Child"")
    tree.Add(""Second"")
    tree.SelectedChanged += OnTreeChanged
    tree.Width = f32(180.0)
    tree.Height = f32(120.0)
    tree.Measure(f32(180.0), f32(120.0))
    tree.ArrangeIn(f32(0.0), f32(0.0), f32(180.0), f32(120.0))
    tree.OnPointerDown(tree.Bounds.X + f32(10.0), tree.Bounds.Y + f32(10.0))
    Console.WriteLine(""tree1="" + tree.Selected.Header + "","" + tree.Changes.ToString())
    tree.OnKeyPressed(40)
    Console.WriteLine(""tree2="" + tree.Selected.Header + "","" + tree.Changes.ToString())

    var tabs = new TabProbe()
    tabs.Add(""A"", new Canvas())
    tabs.Add(""B"", new Canvas())
    tabs.SelectedIndexChanged += OnTabChanged
    tabs.SelectedIndex = 1
    tabs.SelectedIndex = 1
    tabs.OnKeyPressed(37)
    Console.WriteLine(""tabs="" + tabs.SelectedIndex.ToString() + "","" + tabs.Changes.ToString())
    return 0
}";

        private const string Expected = "num=100,2\nslider=28,2\ntree1=Root,1\ntree2=Child,2\ntabs=0,2\n";

        [Fact]
        public void Retained_DesignerControls_Events_Evaluator()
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
