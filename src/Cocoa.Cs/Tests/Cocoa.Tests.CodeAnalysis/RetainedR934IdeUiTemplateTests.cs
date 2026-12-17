using System;
using System.IO;
using System.Linq;
using Cocoa.Build;
using Cocoa.CodeAnalysis;
using Cocoa.IDE.Services;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>R9.34 IDE 新建项目新增界面（UI Cocoa）模板：MainWindow + 设计器文件 + System.UI 引用。</summary>
    public class RetainedR934IdeUiTemplateTests
    {
        private static string CreateTempDirectory()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-r934-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void R934_NewProjectService_OffersUiTemplate()
        {
            var options = NewProjectService.TemplateOptions;
            var ui = options.FirstOrDefault(o => o.Key == "ui");
            Assert.NotNull(ui);
            Assert.Equal("UI", ui!.Category);
            Assert.False(ui.IsSolution);
            Assert.Contains("ui", NewProjectService.Templates);
            Assert.Contains("UI", NewProjectService.Describe("ui"));
        }

        [Fact]
        public void R934_CreateWithSolution_UiTemplate_CreatesWindowDesignerProject()
        {
            var root = CreateTempDirectory();
            try
            {
                var result = NewProjectService.CreateWithSolution(
                    "ui", "my ui app", "MyUiSolution", root, sameDirectory: false,
                    dotnetRuntime: "net48", backend: "Managed");

                Assert.True(File.Exists(result.SolutionPath));
                Assert.NotNull(result.ProjectPath);
                Assert.Contains("MyUiApp/MyUiApp.coproj", File.ReadAllText(result.SolutionPath));

                var projectPath = result.ProjectPath!;
                var projectDir = Path.GetDirectoryName(projectPath)!;
                foreach (var name in new[] { "Program.co", "MainWindow.co", "MainWindow.Design.co", "libCocoaUISkia.dll", "libSkiaSharp.dll" })
                    Assert.True(File.Exists(Path.Combine(projectDir, name)), "missing " + name);

                var program = File.ReadAllText(Path.Combine(projectDir, "Program.co"));
                Assert.StartsWith(CocoaBranding.CommentBlock, program);
                Assert.Contains("using System.UI.Skia", program);
                Assert.Contains("RetainedSkiaHost.Run(new MainWindow())", program);

                var window = File.ReadAllText(Path.Combine(projectDir, "MainWindow.co"));
                Assert.StartsWith(CocoaBranding.CommentBlock, window);
                Assert.Contains("public partial class MainWindow extends Window", window);
                Assert.Contains("InitializeComponent()", window);

                var design = File.ReadAllText(Path.Combine(projectDir, "MainWindow.Design.co"));
                Assert.StartsWith(CocoaBranding.CommentBlock, design);
                Assert.Contains("public partial class MainWindow", design);
                Assert.Contains("Title = \"MyUiApp\"", design);
                Assert.Contains("Hello from MyUiApp!", design);
                Assert.Contains("ResumeLayout()", design);

                var projectText = File.ReadAllText(projectPath);
                Assert.Contains("<AssemblyName>MyUiApp</AssemblyName>", projectText);
                Assert.Contains("<Platform>anycpu</Platform>", projectText);
                Assert.Contains("<TargetFramework>net48</TargetFramework>", projectText);
                Assert.Contains("<OutputType>Executable</OutputType>", projectText);
                Assert.Contains("<Subsystem>Windows</Subsystem>", projectText);
                Assert.Contains("<Reference Include=\"System.UI\" />", projectText);
                Assert.Contains("<Reference Include=\"System.UI.Skia\" />", projectText);
                Assert.Contains("<Content Include=\"libCocoaUISkia.dll\"", projectText);
                Assert.Contains("<Content Include=\"libSkiaSharp.dll\"", projectText);
                Assert.DoesNotContain("<Backend>", projectText);

                var loaded = CocoaProjectFile.Load(projectPath);
                Assert.Equal(ProjectOutputFormat.Executable, loaded.Output);
                Assert.Equal("MyUiApp", loaded.AssemblyName);
            }
            finally
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
            }
        }
    }
}
