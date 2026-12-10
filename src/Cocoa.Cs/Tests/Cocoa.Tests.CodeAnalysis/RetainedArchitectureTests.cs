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
    /// P1 WinForms 架构对齐：ScrollableControl/ContainerControl → Window、
    /// ActiveControl 焦点链、Point 与 CreateParams/FormBorderStyle/FormWindowState。
    /// </summary>
    public class RetainedArchitectureTests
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
    public field B: Button
    public field Inner: ContainerControl

    public constructor()
    {
        W = new Window()
        W.Title = ""P1""
        W.Width = f32(700.0)
        W.Height = f32(500.0)

        var panel = new StackPanel()
        B = new Button()
        B.Content = ""focus me""
        panel.Children.Add(B)
        W.Content = panel
        W.SetClientSize(700, 500)
    }
}

function Main(): i32
{
    var s = new Scene()
    Console.WriteLine(""form:"" + (s.B.FindForm() == s.W).ToString())
    Console.WriteLine(""container:"" + (s.B.FindContainerControl() == s.W).ToString())
    Console.WriteLine(""windowIsContainer:"" + (s.W is ContainerControl).ToString())
    Console.WriteLine(""windowIsScrollable:"" + (s.W is ScrollableControl).ToString())

    s.B.Focus()
    Console.WriteLine(""focus:"" + (s.W.ActiveControl == s.B).ToString())
    Console.WriteLine(""states:"" + s.B.IsFocused.ToString() + "","" + (s.W.Focused == s.B).ToString())

    s.W.ClearFocus()
    Console.WriteLine(""clear:"" + s.B.IsFocused.ToString())
    s.W.ActiveControl = s.B
    Console.WriteLine(""reactivate:"" + (s.W.ActiveControl == s.B).ToString() + "","" + s.B.IsFocused.ToString())
    s.W.SetFocused(s.B)
    Console.WriteLine(""compat:"" + (s.W.Focused == s.B).ToString())

    s.W.FormBorderStyle = FormBorderStyle.FixedDialog
    s.W.FormWindowState = FormWindowState.Maximized
    let cp = s.W.CreateParams
    Console.WriteLine(""create:"" + cp.Caption + "","" + cp.Width.ToString() + ""x"" + cp.Height.ToString())
    Console.WriteLine(""dialog:"" + cp.Style.ToString() + "","" + cp.ExStyle.ToString() + "","" + cp.ShowCmd.ToString())

    s.W.FormBorderStyle = FormBorderStyle.Fixed3D
    let cp3d = s.W.CreateParams
    Console.WriteLine(""fixed3d:"" + cp3d.Style.ToString() + "","" + cp3d.ExStyle.ToString())

    s.W.FormBorderStyle = FormBorderStyle.SizableToolWindow
    let cptool = s.W.CreateParams
    Console.WriteLine(""tool:"" + cptool.Style.ToString() + "","" + cptool.ExStyle.ToString())

    var sc = new ContainerControl()
    sc.AutoScroll = true
    sc.AutoScrollMinSize = new Size(f32(640.0), f32(480.0))
    sc.AutoScrollPosition = new Point(f32(10.0), f32(20.0))
    Console.WriteLine(""scroll:"" + sc.AutoScroll.ToString() + "","" + sc.AutoScrollMinSize.Width.ToString() + ""x"" + sc.AutoScrollMinSize.Height.ToString())
    Console.WriteLine(""point:"" + sc.AutoScrollPosition.X.ToString() + "","" + sc.AutoScrollPosition.Y.ToString())
    Console.WriteLine(""ok"")
    return 0
}";

        private const string Expected =
            "form:True\ncontainer:True\nwindowIsContainer:True\nwindowIsScrollable:True\n" +
            "focus:True\nstates:True,True\nclear:False\nreactivate:True,True\ncompat:True\n" +
            "create:P1,700x500\ndialog:13107200,0,3\n" +
            "fixed3d:13238272,512\ntool:13565952,128\n" +
            "scroll:True,640x480\npoint:10,20\nok\n";

        [Fact]
        public void Retained_Architecture_ActiveControlCreateParams_Evaluator()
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
