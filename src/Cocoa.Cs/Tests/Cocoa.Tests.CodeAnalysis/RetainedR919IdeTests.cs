using System;
using System.Collections.Generic;
using System.Linq;
using Cocoa.IDE.LanguageServices;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.19 代码导航与重构增强：语义查找所有引用、符号重命名校验与跨文件编辑规划、
    /// Peek 定义片段生成。
    /// </summary>
    public class RetainedR919IdeTests
    {
        private const string FileA = @"namespace Demo
{
    public class Helper
    {
        public field value: i32

        public function Add(x: i32): i32
        {
            let total = x + this.value
            return total
        }
    }

    function helperAdd(x: i32): i32
    {
        let total = x + 1
        return total
    }

    function Main(): i32
    {
        let a = helperAdd(1)
        let b = helperAdd(2)
        let total = 3
        var h = new Helper()
        let c = h.Add(total)
        return a + b + c
    }
}";

        private const string FileB = @"namespace Demo
{
    function Test(): i32
    {
        // helperAdd in comment
        let s = ""helperAdd""
        let x = 1
        return helperAdd(x)
    }
}";

        private static int OffsetOf(string text, string needle, int occurrence = 1, int within = 1)
        {
            var index = -1;
            for (var i = 0; i < occurrence; i++)
            {
                index = text.IndexOf(needle, index + 1, StringComparison.Ordinal);
                Assert.True(index >= 0, $"needle not found: {needle}");
            }
            return index + within; // 指向标识符内部，避免落在边界
        }

        private static ReferenceSearchResult Find(
            string activePath, string activeText, int offset,
            params (string Path, string Text)[] files)
        {
            var list = new List<(string FilePath, string Content)>(files);
            return ReferenceSearchService.FindReferences(activePath, activeText, offset, list, null);
        }

        [Fact]
        public void R919_FindReferences_SemanticAcrossFiles()
        {
            var files = new[] { ("A.co", FileA), ("B.co", FileB) };
            var result = Find("A.co", FileA, OffsetOf(FileA, "helperAdd(1)"), files);
            Assert.Null(result.Error);
            Assert.Equal("helperAdd", result.SymbolName);
            Assert.Equal(4, result.Locations.Count); // 声明 + Main 两处调用 + B 一处调用
            Assert.Contains(result.Locations, l => l.FilePath == "A.co" && l.Line == 14); // 声明行
            Assert.Equal(2, result.Locations.Count(l => l.FilePath == "A.co" && l.Line is 22 or 23));
            Assert.Single(result.Locations, l => l.FilePath == "B.co" && l.Line == 8);
            Assert.DoesNotContain(result.Locations, l => l.LineText.Contains("comment") || l.LineText.Contains("\"helperAdd\""));

            // 同名局部变量按词法作用域区分：Main 的 total 不应命中 Helper.Add 的 total。
            var totals = Find("A.co", FileA, OffsetOf(FileA, "let total = 3", within: 5), files);
            Assert.Null(totals.Error);
            Assert.True(totals.SymbolName == "total" && totals.Locations.Count == 2,
                $"symbol={totals.SymbolName} display={totals.SymbolDisplay} locs={string.Join("; ", totals.Locations.Select(l => $"{l.Line}:{l.Column}:{l.LineText.Trim()}"))} err={totals.Error}");
            Assert.All(totals.Locations, l => Assert.Equal("A.co", l.FilePath));
            Assert.Equal(new[] { 24, 26 }, totals.Locations.Select(l => l.Line).OrderBy(l => l).ToArray());

            // 从声明处（函数名/字段名）也能解析符号并查找引用。
            var fromDecl = Find("A.co", FileA, OffsetOf(FileA, "function helperAdd", within: "function ".Length + 1), files);
            Assert.Null(fromDecl.Error);
            Assert.Equal("helperAdd", fromDecl.SymbolName);
            Assert.Equal(4, fromDecl.Locations.Count);

            var field = Find("A.co", FileA, OffsetOf(FileA, "this.value", within: "this.".Length + 1), files);
            Assert.Null(field.Error);
            Assert.Equal("value", field.SymbolName);
            Assert.Equal(2, field.Locations.Count); // 字段声明 + this.value
        }

        [Fact]
        public void R919_FindReferences_ResolvesParameterAndMethodDeclarations()
        {
            var files = new[] { ("A.co", FileA), ("B.co", FileB) };
            var method = Find("A.co", FileA, OffsetOf(FileA, "function Add", within: "function ".Length + 1), files);
            Assert.Null(method.Error);
            Assert.Equal("Add", method.SymbolName);
            Assert.Contains(method.Locations, l => l.Line == 7);  // 声明
            Assert.Contains(method.Locations, l => l.Line == 26); // h.Add(total)

            var parameter = Find("A.co", FileA, OffsetOf(FileA, "= x + 1", within: 2), files);
            Assert.Null(parameter.Error);
            Assert.True(parameter.SymbolName == "x" && parameter.Locations.Any(l => l.Line == 14) && parameter.Locations.Any(l => l.Line == 16),
                $"symbol={parameter.SymbolName} display={parameter.SymbolDisplay} locs={string.Join("; ", parameter.Locations.Select(l => $"{l.Line}:{l.Column}:{l.LineText.Trim()}"))} err={parameter.Error}");
        }

        [Fact]
        public void R919_FindReferences_ReportsErrors()
        {
            var files = new[] { ("A.co", FileA) };
            var blank = Find("A.co", FileA, 0, files);
            Assert.NotNull(blank.Error);

            var missing = ReferenceSearchService.FindReferences(
                "X.co", "function Main(): i32 { return 0 }", 0, files, null);
            Assert.NotNull(missing.Error);
        }

        [Fact]
        public void R919_Rename_ValidatesNamesAndBuildsCrossFilePlan()
        {
            Assert.True(RenameService.ValidateNewName("newName_1", "oldName", out var error));
            Assert.Null(error);
            Assert.False(RenameService.ValidateNewName("", "old", out _));
            Assert.False(RenameService.ValidateNewName("1abc", "old", out _));
            Assert.False(RenameService.ValidateNewName("a b", "old", out _));
            Assert.False(RenameService.ValidateNewName("class", "old", out _));
            Assert.False(RenameService.ValidateNewName("i32", "old", out _));
            Assert.False(RenameService.ValidateNewName("same", "same", out _));

            var files = new[] { ("A.co", FileA), ("B.co", FileB) };
            var refs = Find("A.co", FileA, OffsetOf(FileA, "helperAdd(1)"), files);
            var plan = RenameService.BuildPlan(files, refs.Locations, "helperAdd", "sumHelper");
            Assert.Null(plan.Error);
            Assert.Equal(4, plan.TotalOccurrences);
            Assert.Equal(2, plan.Files.Count);
            var a = plan.Files.Single(f => f.FilePath == "A.co");
            var b = plan.Files.Single(f => f.FilePath == "B.co");
            Assert.Contains("sumHelper(1)", a.NewText);
            Assert.Contains("function sumHelper(x: i32)", a.NewText);
            Assert.Contains("// helperAdd in comment", b.NewText);
            Assert.Contains("\"helperAdd\"", b.NewText);
            Assert.Contains("return sumHelper(x)", b.NewText);
            Assert.DoesNotContain("sumHelper(x)", a.NewText); // A 中只有顶层函数定义与 Main 调用

            // 新名称非法、引用失配都应拒绝且不生成半成品。
            var invalid = RenameService.BuildPlan(files, refs.Locations, "helperAdd", "class");
            Assert.NotNull(invalid.Error);
            Assert.Empty(invalid.Files);

            var stalePlan = RenameService.BuildPlan(
                new[] { ("A.co", FileA.Replace("helperAdd(1)", "helperAdd( 1)")) },
                refs.Locations, "helperAdd", "sumHelper");
            Assert.NotNull(stalePlan.Error);
        }

        [Fact]
        public void R919_PeekDefinition_FormatsSnippetWithMarkerAndContext()
        {
            var text = "line1\nline2\nline3\nline4\nline5\nline6\nline7\nline8\nline9\n";
            var snippet = PeekDefinitionProvider.Build(@"C:\proj\Form1.co", text, 3, 5, contextLines: 2);
            Assert.NotNull(snippet);
            Assert.Equal("Form1.co(3,5)", snippet!.Title);
            Assert.Contains("> 3 | line3", snippet.Text);
            Assert.Contains("  1 | line1", snippet.Text);
            Assert.Contains("  5 | line5", snippet.Text);
            Assert.DoesNotContain("line6", snippet.Text);

            // 边界钳制到首/尾行，不越界。
            var top = PeekDefinitionProvider.Build("X.co", text, 1, 1, contextLines: 4);
            Assert.NotNull(top);
            Assert.StartsWith("> 1 | line1", top!.Text);
            Assert.Null(PeekDefinitionProvider.Build("X.co", "", 1, 1));
            Assert.Null(PeekDefinitionProvider.Build("X.co", text, 99, 1));
        }
    }
}
