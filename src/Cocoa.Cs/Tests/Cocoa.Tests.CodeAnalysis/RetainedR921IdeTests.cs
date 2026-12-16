using System;
using System.Linq;
using Cocoa.IDE.LanguageServices;
using Cocoa.IDE.Services;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.21 编辑器效率包：自研代码格式化、Tab 代码片段展开、TODO 任务列表扫描、
    /// 导航栏（类型/成员下拉）数据构建。
    /// </summary>
    public class RetainedR921IdeTests
    {
        [Fact]
        public void R921_CodeFormatter_ReindentsTrimsAndCollapsesBlankLines()
        {
            const string input =
                "namespace Demo\n" +
                "{\n" +
                "  // comment   \n" +
                "    public class Helper\n" +
                "  {\n" +
                "\n" +
                "\n" +
                "      public function Add(x: i32): i32\n" +
                "     {\n" +
                "     let y = x + 1\n" +
                "         return y\n" +
                "      }\n" +
                "    }\n" +
                "}\n" +
                "\n" +
                "\n";

            const string expected =
                "namespace Demo\n" +
                "{\n" +
                "    // comment\n" +
                "    public class Helper\n" +
                "    {\n" +
                "\n" +
                "        public function Add(x: i32): i32\n" +
                "        {\n" +
                "            let y = x + 1\n" +
                "            return y\n" +
                "        }\n" +
                "    }\n" +
                "}\n";

            Assert.Equal(expected, CodeFormatter.Format(input));

            // 已格式化文本保持不变（幂等）。
            Assert.Equal(expected, CodeFormatter.Format(expected));

            // 保留 CRLF 行尾。
            var crlf = CodeFormatter.Format("function Main()\r\n{\r\nreturn 0\r\n}\r\n");
            Assert.Equal("function Main()\r\n{\r\n    return 0\r\n}\r\n", crlf);

            // 多行注释内部行保持原样，不重排内容。
            var comment = CodeFormatter.Format("function Main()\n{\n/*\n   keep me\n*/\nreturn 0\n}");
            Assert.Contains("   keep me", comment);
            Assert.Equal("", CodeFormatter.Format(""));
        }

        [Fact]
        public void R921_SnippetService_ExpandsShortcutsWithIndentAndCaret()
        {
            Assert.True(SnippetService.TryExpand("if", 2, out var expansion));
            Assert.NotNull(expansion);
            Assert.Equal("if", expansion!.Shortcut);
            Assert.Equal(0, expansion.StartOffset);
            Assert.Equal(2, expansion.Length);
            Assert.StartsWith("if ()\n{", expansion.Replacement);
            Assert.Equal(expansion.StartOffset + "if (".Length, expansion.CaretOffset);

            // 行首缩进应用到片段后续行，光标偏移同步换算。
            const string indented = "    if";
            Assert.True(SnippetService.TryExpand(indented, indented.Length, out var indentedExp));
            Assert.Equal(4, indentedExp!.StartOffset);
            Assert.Equal(2, indentedExp.Length);
            Assert.StartsWith("if ()\n    {\n        \n    }", indentedExp.Replacement);
            Assert.Equal(4 + "if (".Length, indentedExp.CaretOffset);

            // 已有同一行前缀代码时不套用缩进，但仍可替换缩写。
            Assert.True(SnippetService.TryExpand("x = func", 8, out var inlineExp));
            Assert.StartsWith("function ()", inlineExp!.Replacement);
            Assert.Equal(4, inlineExp.StartOffset);

            // 非片段/光标后紧跟标识符字符不展开。
            Assert.False(SnippetService.TryExpand("ifx", 3, out _));
            Assert.False(SnippetService.TryExpand("ifx", 2, out _));
            Assert.False(SnippetService.TryExpand("if (a)", 6, out _));
            Assert.False(SnippetService.TryExpand("missing", 7, out _));
            Assert.False(SnippetService.TryExpand("", 0, out _));

            foreach (var shortcut in SnippetService.Shortcuts)
            {
                Assert.True(SnippetService.TryExpand(shortcut, shortcut.Length, out var exp), shortcut);
                Assert.NotNull(exp);
                Assert.DoesNotContain("$0", exp!.Replacement);
            }
        }

        [Fact]
        public void R921_TodoScanner_FindsCommentTasksOnly()
        {
            const string line4 = "function Main() { return 0 } // hack: lower";
            var text =
                "// TODO: first\n" +
                "var s = \"// TODO not comment\"\n" +
                "/* FIXME block */\n" +
                line4 + "\n" +
                "// TODO2 not a marker and XXXX also not\n" +
                "// no marker here\n";

            var items = TodoScanner.ScanText("A.co", text);
            Assert.Equal(3, items.Count);

            Assert.Equal((1, "TODO", 4), (items[0].Line, items[0].Marker, items[0].Column));
            Assert.Equal("TODO: first", items[0].Text);

            Assert.Equal(3, items[1].Line);
            Assert.Equal("FIXME", items[1].Marker);
            Assert.Equal("FIXME block", items[1].Text);

            Assert.Equal(4, items[2].Line);
            Assert.Equal("HACK", items[2].Marker);
            Assert.Equal(line4.IndexOf("hack", StringComparison.OrdinalIgnoreCase) + 1, items[2].Column);
            Assert.Contains("hack: lower", items[2].Text);

            var files = new[]
            {
                ("B.co", "// TODO: second\n"),
                ("A.co", "// TODO: first\n"),
            };
            var all = TodoScanner.ScanFiles(files);
            Assert.Equal(new[] { "A.co", "B.co" }, all.Select(i => i.FilePath).ToArray());
        }

        [Fact]
        public void R921_NavigationBarService_BuildsTypesMembersAndGlobalFunctions()
        {
            const string source =
                "namespace Demo\n" +
                "{\n" +
                "    public class Helper\n" +
                "    {\n" +
                "        public field value: i32\n" +
                "        public function Add(x: i32): i32\n" +
                "        {\n" +
                "            return x\n" +
                "        }\n" +
                "    }\n" +
                "\n" +
                "    public enum Color\n" +
                "    {\n" +
                "        Red,\n" +
                "        Blue\n" +
                "    }\n" +
                "\n" +
                "    function helperAdd(x: i32): i32\n" +
                "    {\n" +
                "        return x\n" +
                "    }\n" +
                "}\n";

            static int LineOf(string text, string needle)
            {
                var index = text.IndexOf(needle, StringComparison.Ordinal);
                Assert.True(index >= 0);
                return text[..index].Count(c => c == '\n') + 1;
            }

            var types = NavigationBarService.Build(source, "Demo.co");
            Assert.Equal(3, types.Count);

            var helper = types.Single(t => t.Name == "Helper");
            Assert.Equal("Demo.Helper", helper.DisplayName);
            Assert.Equal(OutlineKind.Class, helper.Kind);
            Assert.Equal(LineOf(source, "public class Helper"), helper.Line);
            Assert.Equal(new[] { "value", "Add" }, helper.Members.Select(m => m.Name).ToArray());
            var add = helper.Members.Single(m => m.Name == "Add");
            Assert.Equal(LineOf(source, "public function Add"), add.Line);

            var color = types.Single(t => t.Name == "Color");
            Assert.Equal("Demo.Color", color.DisplayName);
            Assert.Equal(new[] { "Red", "Blue" }, color.Members.Select(m => m.Name).ToArray());

            var global = types.Single(t => t.DisplayName == NavigationBarService.GlobalDisplayName);
            Assert.Contains(global.Members, m => m.Name == "helperAdd" && m.Line == LineOf(source, "function helperAdd"));

            var activeAddLine = add.Line;
            Assert.Same(helper, NavigationBarService.FindActiveType(types, activeAddLine));
            Assert.Same(add, NavigationBarService.FindActiveMember(helper, activeAddLine));

            var helperLine = LineOf(source, "function helperAdd");
            Assert.Same(global, NavigationBarService.FindActiveType(types, helperLine));
            Assert.Equal("helperAdd", NavigationBarService.FindActiveMember(global, helperLine)!.Name);

            Assert.Empty(NavigationBarService.Build(""));
            Assert.Null(NavigationBarService.FindActiveType(Array.Empty<NavigationTypeItem>(), 1));
            Assert.Null(NavigationBarService.FindActiveMember(null, 1));
        }
    }
}
