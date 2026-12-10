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
    /// P6 M1：平台中立建窗选项 WindowOptions（不暴露 Win32 Style/ExStyle/ShowCmd）。
    /// </summary>
    public class RetainedPlatformApiTests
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
using System.UI.Platform

function Main(): i32
{
    var w = new Window()
    w.Title = ""Opt""
    w.Width = f32(800.0)
    w.Height = f32(600.0)
    w.FormBorderStyle = FormBorderStyle.None
    let a = w.CreateWindowOptions()
    Console.WriteLine(""opt="" + a.Title + ""|"" + a.Width.ToString() + ""|"" + a.Height.ToString() + ""|"" + a.Decorations.ToString() + ""|"" + a.Resizable.ToString() + ""|"" + a.Dialog.ToString() + ""|"" + a.ToolWindow.ToString() + ""|"" + a.ClientEdge.ToString())

    w.FormBorderStyle = FormBorderStyle.Fixed3D
    w.FormWindowState = FormWindowState.Maximized
    let b = w.CreateWindowOptions()
    Console.WriteLine(""edge="" + b.Decorations.ToString() + ""|"" + b.Resizable.ToString() + ""|"" + b.ClientEdge.ToString() + ""|"" + b.ToolWindow.ToString() + ""|"" + b.InitiallyMaximized.ToString())

    let def = new WindowOptions()
    Console.WriteLine(""def="" + def.Title + ""|"" + def.Width.ToString() + ""|"" + def.Height.ToString() + ""|"" + def.Decorations.ToString() + ""|"" + def.Resizable.ToString())

    var clamped = new WindowOptions()
    clamped.Width = 0
    clamped.Height = -5
    clamped.Normalize()
    Console.WriteLine(""norm="" + clamped.Width.ToString() + ""|"" + clamped.Height.ToString())
    return 0
}";

        private const string Expected =
            "opt=Opt|800|600|False|False|False|False|False\n" +
            "edge=True|False|True|False|True\n" +
            "def=Window|640|420|True|True\n" +
            "norm=640|420\n";

        [Fact]
        public void Platform_WindowOptions_Maps_FormBorderStyle_Evaluator()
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
