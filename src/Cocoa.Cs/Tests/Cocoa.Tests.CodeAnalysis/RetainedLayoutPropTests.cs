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
    /// R9.10 布局属性：Canvas 的 Margin / MinWidth / MaxWidth / MinHeight / MaxHeight 与窗体 Padding。
    /// </summary>
    public class RetainedLayoutPropTests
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

function Main(): i32
{
    var w = new Window()
    w.Padding = f32(10.0)
    var canvas = new Canvas()
    w.Content = canvas

    var margin = new Button()
    margin.Left = f32(0.0)
    margin.Top = f32(0.0)
    margin.Width = f32(100.0)
    margin.Height = f32(40.0)
    margin.Margin = new Thickness(f32(5.0), f32(6.0), f32(7.0), f32(8.0))
    canvas.Children.Add(margin)

    var minsize = new Button()
    minsize.Left = f32(200.0)
    minsize.Top = f32(0.0)
    minsize.Width = f32(50.0)
    minsize.Height = f32(20.0)
    minsize.MinWidth = f32(80.0)
    minsize.MinHeight = f32(30.0)
    canvas.Children.Add(minsize)

    var maxsize = new Button()
    maxsize.Left = f32(300.0)
    maxsize.Top = f32(0.0)
    maxsize.Width = f32(100.0)
    maxsize.Height = f32(40.0)
    maxsize.MaxWidth = f32(60.0)
    maxsize.MaxHeight = f32(25.0)
    canvas.Children.Add(maxsize)

    var combo = new Button()
    combo.Left = f32(0.0)
    combo.Top = f32(100.0)
    combo.Width = f32(50.0)
    combo.Height = f32(20.0)
    combo.MinWidth = f32(80.0)
    combo.Margin = new Thickness(f32(4.0), f32(3.0), f32(4.0), f32(5.0))
    canvas.Children.Add(combo)

    w.SetClientSize(500, 360)
    var dl = new ImGuiDrawList(4096)
    w.RenderTo(dl)

    Console.WriteLine(""margin="" + i32(margin.Bounds.X).ToString() + "","" + i32(margin.Bounds.Y).ToString() + "","" + i32(margin.Bounds.Width).ToString() + "","" + i32(margin.Bounds.Height).ToString())
    Console.WriteLine(""min="" + i32(minsize.Bounds.X).ToString() + "","" + i32(minsize.Bounds.Y).ToString() + "","" + i32(minsize.Bounds.Width).ToString() + "","" + i32(minsize.Bounds.Height).ToString())
    Console.WriteLine(""max="" + i32(maxsize.Bounds.X).ToString() + "","" + i32(maxsize.Bounds.Width).ToString() + "","" + i32(maxsize.Bounds.Height).ToString())
    Console.WriteLine(""combo="" + i32(combo.Bounds.X).ToString() + "","" + i32(combo.Bounds.Y).ToString() + "","" + i32(combo.Bounds.Width).ToString() + "","" + i32(combo.Bounds.Height).ToString())
    return 0
}";

        private const string Expected =
            "margin=15,16,100,40\n" +
            "min=210,10,80,30\n" +
            "max=310,60,25\n" +
            "combo=14,113,80,20\n";

        [Fact]
        public void Retained_LayoutProps_Canvas_Evaluator()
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
