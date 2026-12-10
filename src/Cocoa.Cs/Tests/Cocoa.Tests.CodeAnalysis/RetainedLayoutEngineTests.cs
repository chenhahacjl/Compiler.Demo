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
    /// P3 布局门面：PerformLayout / SuspendLayout / ResumeLayout / OnLayout、
    /// DockStyle、Anchor、AutoSize、自定义 LayoutEngine。
    /// </summary>
    public class RetainedLayoutEngineTests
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

        private static string Run(string harness)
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
                return writer.ToString().Replace("\r\n", "\n").TrimEnd('\n');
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

        [Fact]
        public void PerformLayout_SuspendResume_DispatchesLayoutEvent()
        {
            var output = Run(@"
using System
using System.UI
using System.UI.Controls

class CountWindow extends Window
{
    public field LayoutCount: i32

    public constructor()
    {
        LayoutCount = 0
    }

    protected override function OnLayout(args: LayoutEventArgs): void
    {
        LayoutCount = LayoutCount + 1
    }
}

function Main(): i32
{
    var w = new CountWindow()
    w.SetClientSize(200, 120)
    var panel = new Panel()
    var child = new Button()
    child.Width = f32(10.0)
    child.Height = f32(10.0)
    panel.Children.Add(child)
    w.Content = panel

    w.PerformLayout()
    Console.WriteLine(""first="" + w.LayoutCount.ToString())

    w.SuspendLayout()
    w.SuspendLayout()
    child.Width = f32(60.0)
    child.Height = f32(30.0)
    w.ResumeLayout()
    w.ResumeLayout()
    Console.WriteLine(""afterResume="" + w.LayoutCount.ToString())
    Console.WriteLine(""child="" + i32(child.Bounds.Width).ToString() + "","" + i32(child.Bounds.Height).ToString())
    Console.WriteLine(""disp="" + i32(w.DisplayRectangle.X).ToString() + "","" + i32(w.DisplayRectangle.Y).ToString() + "","" + i32(w.DisplayRectangle.Width).ToString() + "","" + i32(w.DisplayRectangle.Height).ToString())

    // ResumeLayout(false) 不立即布局
    w.SuspendLayout()
    w.ResumeLayout(false)
    Console.WriteLine(""noLayout="" + w.LayoutCount.ToString())
    return 0
}");
            var lines = output.Split('\n');
            // 第一次 PerformLayout + ResumeLayout 各一次 OnLayout
            Assert.True(int.Parse(lines[0].Substring("first=".Length)) == 1, output);
            Assert.True(int.Parse(lines[1].Substring("afterResume=".Length)) == 2, output);
            // AutoSize 关闭时显式尺寸生效
            Assert.Equal("child=60,30", lines[2]);
            // DisplayRectangle = 客户区扣 Padding（Window 默认 Padding=8）
            Assert.Equal("disp=8,8,184,104", lines[3]);
            // ResumeLayout(false) 不触发 OnLayout
            Assert.Equal(2, int.Parse(lines[4].Substring("noLayout=".Length)));
        }

        [Fact]
        public void DockStyle_Anchor_AutoSize()
        {
            var output = Run(@"
using System
using System.UI
using System.UI.Controls

function Main(): i32
{
    var w = new Window()
    w.SetClientSize(200, 120)
    var panel = new Panel()
    w.Content = panel

    var top = new Button()
    top.Height = f32(20.0)
    top.DockStyle = DockStyle.Top
    panel.Children.Add(top)

    var left = new Button()
    left.Width = f32(30.0)
    left.DockStyle = DockStyle.Left
    panel.Children.Add(left)

    var fill = new Button()
    fill.DockStyle = DockStyle.Fill
    panel.Children.Add(fill)

    var anchorRight = new Button()
    anchorRight.Left = f32(100.0)
    anchorRight.Top = f32(10.0)
    anchorRight.Width = f32(40.0)
    anchorRight.Height = f32(20.0)
    anchorRight.Anchor = AnchorStyles.Top | AnchorStyles.Right
    panel.Children.Add(anchorRight)

    var stretchX = new Button()
    stretchX.Left = f32(10.0)
    stretchX.Top = f32(40.0)
    stretchX.Width = f32(40.0)
    stretchX.Height = f32(20.0)
    stretchX.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
    panel.Children.Add(stretchX)

    w.PerformLayout()
    Console.WriteLine(""top="" + i32(top.Bounds.X).ToString() + "","" + i32(top.Bounds.Y).ToString() + "","" + i32(top.Bounds.Width).ToString() + "","" + i32(top.Bounds.Height).ToString())
    Console.WriteLine(""left="" + i32(left.Bounds.X).ToString() + "","" + i32(left.Bounds.Y).ToString() + "","" + i32(left.Bounds.Width).ToString() + "","" + i32(left.Bounds.Height).ToString())
    Console.WriteLine(""fill="" + i32(fill.Bounds.X).ToString() + "","" + i32(fill.Bounds.Y).ToString() + "","" + i32(fill.Bounds.Width).ToString() + "","" + i32(fill.Bounds.Height).ToString())
    Console.WriteLine(""ar1="" + i32(anchorRight.Bounds.X).ToString() + "","" + i32(stretchX.Bounds.Width).ToString())

    w.SetClientSize(300, 120)
    w.PerformLayout()
    Console.WriteLine(""ar2="" + i32(anchorRight.Bounds.X).ToString() + "","" + i32(stretchX.Bounds.Width).ToString())

    // AutoSize：TextBlock 不拉伸
    var w2 = new Window()
    w2.SetClientSize(200, 100)
    var text = new TextBlock()
    text.Text = ""abc""
    text.AutoSize = true
    w2.Content = text
    w2.PerformLayout()
    Console.WriteLine(""auto="" + i32(text.Bounds.Width).ToString() + "","" + i32(text.DesiredSize.Width).ToString())
    return 0
}");
            var lines = output.Split('\n');
            // top: panel 起点 (8,8)，宽 184，高 20
            Assert.Equal("top=8,8,184,20", lines[0]);
            // left: 在 top 下方，高 = 104-20 = 84
            Assert.Equal("left=8,28,30,84", lines[1]);
            // fill: 剩余区域
            Assert.Equal("fill=38,28,154,84", lines[2]);
            // 初始：anchorRight (108,18)，stretchX 宽 40
            Assert.Equal("ar1=108,40", lines[3]);
            // 宽 +100：右锚定 x +100；左右锚定宽 +100
            Assert.Equal("ar2=208,140", lines[4]);
            // AutoSize 宽度 = 文本期望宽度（3 字符 * 8 = 24）
            Assert.Equal("auto=24,24", lines[5]);
        }

        [Fact]
        public void CustomLayoutEngine_OverridesDefaultLayout()
        {
            var output = Run(@"
using System
using System.UI
using System.UI.Controls

class CountingEngine extends LayoutEngine
{
    public field Calls: i32

    public constructor()
    {
        Calls = 0
    }

    public override function Layout(container: UIElement, args: LayoutEventArgs): bool
    {
        Calls = Calls + 1
        return true
    }
}

function Main(): i32
{
    var w = new Window()
    w.SetClientSize(200, 100)
    var panel = new Panel()
    w.Content = panel
    var engine = new CountingEngine()
    w.LayoutEngine = engine
    w.PerformLayout()
    Console.WriteLine(""calls="" + engine.Calls.ToString())
    Console.WriteLine(""panel="" + i32(panel.Bounds.Width).ToString())
    return 0
}");
            var lines = output.Split('\n');
            Assert.Equal("calls=1", lines[0]);
            // 引擎接管后不执行默认 Measure/Arrange，Panel 尺寸保持 0
            Assert.Equal("panel=0", lines[1]);
        }
    }
}
