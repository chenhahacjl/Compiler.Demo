using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cocoa.Build;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeGen.Interpreter;
using Cocoa.IDE.Services;
using Cocoa.IDE.ViewModels;
using Cocoa.Text;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.16 IDE 日常开发体验：条件断点/监视表达式、Debug/Release 配置与启动参数、
    /// 项目引用解析、全局查找替换、书签、快速打开。
    /// </summary>
    public class RetainedR916IdeTests
    {
        private static Compilation CompileScript(string text, string fileName)
        {
            var tree = SyntaxTree.Parse(SourceText.From(text, fileName));
            return Compilation.CreateScript(null, tree);
        }

        private static string CreateTempDirectory()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-r916-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void WriteProject(string path, string name, string outputType, string targetFramework = "net48")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,
                "<Project Version=\"1\">\n" +
                "  <PropertyGroup Label=\"Output\">\n" +
                $"    <OutputType>{outputType}</OutputType>\n" +
                $"    <TargetFramework>{targetFramework}</TargetFramework>\n" +
                "  </PropertyGroup>\n" +
                "  <ItemGroup>\n" +
                $"    <Source Include=\"{name}.co\" />\n" +
                "  </ItemGroup>\n" +
                "</Project>\n");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, name + ".co"), "function Main()\n{\n}\n");
        }

        [Fact]
        public void R916_DebugExpressionEvaluator_SupportsLocalsOperatorsAndErrors()
        {
            var locals = new List<LocalVariable>
            {
                new("i", "int", 3),
                new("name", "string", "cocoa"),
                new("flag", "bool", true),
                new("arr", "object[]", new object[] { 1, 2 }),
            };

            Assert.True(DebugExpressionEvaluator.TryEvaluate("i > 2 && flag", locals, out var value, out var error));
            Assert.Null(error);
            Assert.Equal(true, value);

            Assert.True(DebugExpressionEvaluator.TryEvaluate("name.Length == 5", locals, out value, out error));
            Assert.Equal(true, value);

            Assert.True(DebugExpressionEvaluator.TryEvaluate("i * 2 + 1 == 7", locals, out value, out error));
            Assert.Equal(true, value);

            Assert.True(DebugExpressionEvaluator.TryEvaluate("\"a\" + \"b\" == \"ab\"", locals, out value, out error));
            Assert.Equal(true, value);

            Assert.True(DebugExpressionEvaluator.TryEvaluate("arr.Length", locals, out value, out error));
            Assert.Equal(2, value);

            Assert.False(DebugExpressionEvaluator.TryEvaluate("missing == 1", locals, out _, out error));
            Assert.False(string.IsNullOrEmpty(error));

            Assert.False(DebugExpressionEvaluator.TryEvaluate("i / 0", locals, out _, out error));
            Assert.False(string.IsNullOrEmpty(error));

            Assert.Equal("[1, 2]", DebugExpressionEvaluator.FormatValue(new object[] { 1, 2 }));
            Assert.Equal("\"a\\\"b\"", DebugExpressionEvaluator.FormatValue("a\"b"));
            Assert.Equal("null", DebugExpressionEvaluator.FormatValue(null));
        }

        [Fact]
        public void R916_DebuggerSession_ConditionalBreakpointEvaluatesAndPauses()
        {
            var compilation = CompileScript("var a = 1\na = 2\na = 3\nreturn a", "cond.co");

            // 条件为 false：不断点暂停，直接运行结束。
            var skipSession = DebuggerSession.Create(compilation);
            skipSession.SetBreakpoint("cond.co", 2, "a == 99");
            var skipPauses = 0;
            skipSession.Paused += _ => skipPauses++;
            skipSession.Start();
            Assert.True(skipSession.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(0, skipPauses);
            Assert.Equal(3, skipSession.ReturnValue);

            // 条件为 true：在第 2 行暂停。
            var trueSession = DebuggerSession.Create(compilation);
            trueSession.SetBreakpoint("cond.co", 2, "a == 1");
            var hits = new List<int>();
            trueSession.Paused += _ => hits.Add(trueSession.CallStack[0].Line);
            trueSession.Start();
            Assert.True(trueSession.WaitForPause(TimeSpan.FromSeconds(10)));
            Assert.Equal(DebugPauseReason.Breakpoint, trueSession.PauseReason);
            Assert.Equal(2, trueSession.CallStack[0].Line);
            trueSession.Continue();
            Assert.True(trueSession.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(3, trueSession.ReturnValue);
            Assert.Equal(new[] { 2 }, hits);

            // 在第 3 行条件 a == 2（执行第 3 行前 a 已为 2）暂停。
            var thirdSession = DebuggerSession.Create(compilation);
            thirdSession.SetBreakpoint("cond.co", 3, "a == 2");
            var thirdHits = 0;
            thirdSession.Paused += _ => thirdHits++;
            thirdSession.Start();
            Assert.True(thirdSession.WaitForPause(TimeSpan.FromSeconds(10)));
            Assert.Equal(3, thirdSession.CallStack[0].Line);
            thirdSession.Continue();
            Assert.True(thirdSession.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(1, thirdHits);
        }

        [Fact]
        public void R916_DebuggerService_BreakpointStateConditionsAndWatchErrors()
        {
            var service = new DebuggerService();
            var changedFiles = new List<string>();
            service.BreakpointsChanged += file => changedFiles.Add(file);

            service.ToggleBreakpoint("a.co", 2);
            service.SetBreakpointCondition("a.co", 2, "i > 1");
            service.SetBreakpoint("a.co", 5, "name.Length == 3", enabled: false);

            var infos = service.AllBreakpointInfos;
            Assert.Equal(2, infos.Count);
            Assert.Equal(2, infos[0].Line);
            Assert.Equal("i > 1", infos[0].Condition);
            Assert.True(infos[0].IsEnabled);
            Assert.Equal(5, infos[1].Line);
            Assert.False(infos[1].IsEnabled);
            Assert.Contains("a.co", changedFiles);

            Assert.True(service.HasBreakpoint("a.co", 2));
            Assert.False(service.RemoveBreakpoint("a.co", 99));

            Assert.True(service.SetBreakpointEnabled("a.co", 5, true));
            Assert.True(service.AllBreakpointInfos.Single(b => b.Line == 5).IsEnabled);

            service.ToggleBreakpoint("a.co", 2);
            Assert.False(service.HasBreakpoint("a.co", 2));

            // 调试器未启动时监视表达式返回错误而不是抛异常。
            Assert.False(service.TryEvaluateWatch("i > 1", out _, out var error));
            Assert.False(string.IsNullOrEmpty(error));

            service.ClearBreakpoints();
            Assert.Empty(service.AllBreakpointInfos);
        }

        [Fact]
        public void R916_GlobalSearchService_SearchReplaceAndErrors()
        {
            const string text = "var foo = 1\nvar food = 2\nvar Foo = 3\n";

            var ignoreCase = GlobalSearchService.SearchInText("a.co", text, "foo", new SearchOptions());
            Assert.Null(ignoreCase.Error);
            Assert.Equal(3, ignoreCase.Matches.Count);
            Assert.Equal((1, 5), (ignoreCase.Matches[0].Line, ignoreCase.Matches[0].Column));
            Assert.Equal("var foo = 1", ignoreCase.Matches[0].LineText);

            var matchCase = GlobalSearchService.SearchInText("a.co", text, "foo", new SearchOptions { MatchCase = true });
            Assert.Equal(2, matchCase.Matches.Count);
            Assert.All(matchCase.Matches, m => Assert.DoesNotContain("Foo", m.MatchedText));

            var wholeWord = GlobalSearchService.SearchInText("a.co", text, "foo",
                new SearchOptions { WholeWord = true, MatchCase = true });
            Assert.Single(wholeWord.Matches);
            Assert.Equal(1, wholeWord.Matches[0].Line);

            var regex = GlobalSearchService.SearchInText("a.co", text, @"F\w+", new SearchOptions { UseRegex = true, MatchCase = true });
            Assert.Single(regex.Matches);
            Assert.Equal("Foo", regex.Matches[0].MatchedText);

            var invalid = GlobalSearchService.SearchInText("a.co", text, "[", new SearchOptions { UseRegex = true });
            Assert.NotNull(invalid.Error);
            Assert.Empty(invalid.Matches);

            var literalReplace = GlobalSearchService.ReplaceInText("foo = foo + 1", "foo", "$1", new SearchOptions());
            Assert.Null(literalReplace.Error);
            Assert.Equal(2, literalReplace.Count);
            Assert.Equal("$1 = $1 + 1", literalReplace.Text);

            var regexReplace = GlobalSearchService.ReplaceInText("a1 b22", @"(\w)(\d+)", "$2$1", new SearchOptions { UseRegex = true });
            Assert.Null(regexReplace.Error);
            Assert.Equal(2, regexReplace.Count);
            Assert.Equal("1a 22b", regexReplace.Text);

            var failedReplace = GlobalSearchService.ReplaceInText("abc", "[", "x", new SearchOptions { UseRegex = true });
            Assert.NotNull(failedReplace.Error);
            Assert.Equal("abc", failedReplace.Text);
            Assert.Equal(0, failedReplace.Count);
        }

        [Fact]
        public void R916_CommandLineArguments_ParseQuotesAndJoin()
        {
            Assert.Equal(new[] { "a", "b", "c d", "", "e\"f" },
                CommandLineArguments.Split("a b \"c d\" \"\" e\\\"f"));
            Assert.Empty(CommandLineArguments.Split("   "));
            Assert.Equal("one \"two three\"", CommandLineArguments.Join(new[] { "one", "two three" }));
            Assert.Equal(new[] { "one", "two three" },
                CommandLineArguments.Split(CommandLineArguments.Join(new[] { "one", "two three" })));
        }

        [Fact]
        public void R916_BookmarkService_ToggleAdjacentAndRename()
        {
            var bookmarks = new BookmarkService();
            Assert.True(bookmarks.Toggle("a.co", 10));
            Assert.True(bookmarks.Toggle("a.co", 3));
            Assert.True(bookmarks.Toggle("b.co", 5));
            Assert.Equal(new[] { 3, 10 }, bookmarks.GetLines("a.co"));

            var next = bookmarks.FindAdjacent("a.co", 3, 1);
            Assert.Equal(new BookmarkEntry("a.co", 10), next);
            var wrap = bookmarks.FindAdjacent("a.co", 10, 1);
            Assert.Equal(new BookmarkEntry("b.co", 5), wrap);
            var previous = bookmarks.FindAdjacent("b.co", 5, -1);
            Assert.Equal(new BookmarkEntry("a.co", 10), previous);
            var noCurrent = bookmarks.FindAdjacent("a.co", 1, 1);
            Assert.Equal(new BookmarkEntry("a.co", 3), noCurrent);

            Assert.False(bookmarks.Toggle("a.co", 3));
            Assert.Equal(new[] { 10 }, bookmarks.GetLines("a.co"));

            bookmarks.RenameFile("b.co", "c.co");
            Assert.Empty(bookmarks.GetLines("b.co"));
            Assert.Equal(new[] { 5 }, bookmarks.GetLines("c.co"));

            bookmarks.ClearAll();
            Assert.Empty(bookmarks.All);
            Assert.Null(bookmarks.FindAdjacent(null, 0, 1));
        }

        [Fact]
        public void R916_QuickOpenService_RanksAndFiltersFuzzyPaths()
        {
            var root = Path.Combine(Path.GetTempPath(), "proj");
            var files = new[]
            {
                Path.Combine(root, "src", "Form1.co"),
                Path.Combine(root, "src", "Program.co"),
                Path.Combine(root, "src", "Platform", "FormHelper.co"),
                Path.Combine(root, "docs", "readme.txt"),
            };

            Assert.Equal(4, QuickOpenService.Filter(files, "", root).Count);
            var form1 = QuickOpenService.Filter(files, "form1", root);
            Assert.Equal(files[0], form1[0].FilePath);
            Assert.Equal("src/Form1.co", form1[0].DisplayPath);

            var helper = QuickOpenService.Filter(files, "fh", root);
            Assert.NotEmpty(helper);
            Assert.Equal(files[2], helper[0].FilePath);

            var program = QuickOpenService.Filter(files, "prog", root);
            Assert.Equal(files[1], program[0].FilePath);

            Assert.Empty(QuickOpenService.Filter(files, "zzzz", root));
        }

        [Fact]
        public void R916_ProjectFileService_StartArgumentsReferencesAndCycles()
        {
            var dir = CreateTempDirectory();
            try
            {
                var appDir = Path.Combine(dir, "App");
                var libDir = Path.Combine(dir, "Lib");
                var appPath = Path.Combine(appDir, "App.coproj");
                var libPath = Path.Combine(libDir, "Lib.coproj");
                WriteProject(appPath, "App", "Executable");
                WriteProject(libPath, "Lib", "Library");

                // 启动参数读写 .coproj.user，保留既有用户覆盖字段。
                var userPath = appPath + ".user";
                File.WriteAllText(userPath,
                    "<Project>\n  <PropertyGroup>\n    <Configuration>Release</Configuration>\n  </PropertyGroup>\n</Project>\n");
                Assert.True(ProjectFileService.SetStartArguments(appPath, "--name \"Cocoa Demo\" -v", out var error), error);
                Assert.Equal("--name \"Cocoa Demo\" -v", ProjectFileService.GetStartArguments(appPath));
                var overrides = ProjectFileParser.ParseUserOverrides(File.ReadAllText(userPath), userPath);
                Assert.Equal(ProjectConfiguration.Release, overrides.Configuration);

                Assert.True(ProjectFileService.SetStartArguments(appPath, "", out error), error);
                Assert.Equal("", ProjectFileService.GetStartArguments(appPath));
                Assert.Equal(ProjectConfiguration.Release,
                    ProjectFileParser.ParseUserOverrides(File.ReadAllText(userPath), userPath).Configuration);

                // 项目引用以 .coproj 相对路径写入，IDE 按当前配置解析为产物路径。
                Assert.True(ProjectFileService.AddReference(appPath, libPath, out error), error);
                var app = CocoaProjectFile.Load(appPath);
                Assert.Single(app.References);
                Assert.EndsWith("Lib.coproj", app.References[0], StringComparison.OrdinalIgnoreCase);

                var resolved = ProjectReferenceResolver.ResolveReferences(app, ProjectConfiguration.Release, existingOnly: false);
                var expectedLib = ProjectLaunchHelper.GetExecutablePath(
                    CocoaProjectFile.Load(libPath), ProjectConfiguration.Release);
                Assert.Equal(new[] { expectedLib }, resolved);
                Assert.Contains(Path.Combine("bin", "Release"), resolved[0], StringComparison.OrdinalIgnoreCase);
                Assert.EndsWith("Lib.dll", resolved[0], StringComparison.OrdinalIgnoreCase);

                var lib = CocoaProjectFile.Load(libPath);
                var appExe = ProjectLaunchHelper.GetExecutablePath(app, ProjectConfiguration.Debug);
                Assert.Contains(Path.Combine("bin", "Debug"), appExe, StringComparison.OrdinalIgnoreCase);
                Assert.EndsWith("App.exe", appExe, StringComparison.OrdinalIgnoreCase);

                Assert.True(ProjectReferenceResolver.WouldCreateCycle(libPath, appPath));
                Assert.False(ProjectReferenceResolver.WouldCreateCycle(appPath, libPath));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public void R916_StartupProjectSelector_ExplicitActiveAndErrors()
        {
            var dir = CreateTempDirectory();
            try
            {
                var app1Path = Path.Combine(dir, "App1", "App1.coproj");
                var app2Path = Path.Combine(dir, "App2", "App2.coproj");
                var libPath = Path.Combine(dir, "Lib", "Lib.coproj");
                WriteProject(app1Path, "App1", "Executable");
                WriteProject(app2Path, "App2", "Executable");
                WriteProject(libPath, "Lib", "Library");

                var projects = new[] { app1Path, app2Path, libPath }
                    .Select(CocoaProjectFile.Load)
                    .ToList();

                var explicitPick = StartupProjectSelector.Select(
                    projects, app2Path, null, out var info, out var error);
                Assert.NotNull(explicitPick);
                Assert.Equal(app2Path, explicitPick!.FilePath);
                Assert.Null(info);
                Assert.Null(error);

                var activeFile = Path.Combine(dir, "App2", "App2.co");
                var activePick = StartupProjectSelector.Select(
                    projects, null, activeFile, out info, out error);
                Assert.NotNull(activePick);
                Assert.Equal(app2Path, activePick!.FilePath);
                Assert.Contains("按当前文档启动", info);
                Assert.Null(error);

                var ambiguous = StartupProjectSelector.Select(projects, null, null, out info, out error);
                Assert.Null(ambiguous);
                Assert.Contains("多个可执行项目", error);

                var libOnly = StartupProjectSelector.Select(
                    new[] { CocoaProjectFile.Load(libPath) }, null, null, out info, out error);
                Assert.Null(libOnly);
                Assert.Contains("没有可执行项目", error);

                var single = StartupProjectSelector.Select(
                    new[] { CocoaProjectFile.Load(app1Path) }, null, null, out info, out error);
                Assert.NotNull(single);
                Assert.Equal(app1Path, single!.FilePath);
                Assert.Null(error);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
