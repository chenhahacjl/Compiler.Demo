using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Extensions;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Text;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// 诊断打印健壮性回归：跨行 span（整声明节点/文档注释块）不得让命令行打印器抛异常；
    /// 多行位置的结束列必须按结束行计算。
    /// </summary>
    public class DiagnosticPrintingTests
    {
        [Fact]
        public void WriteDiagnostics_MultiLineSpan_DoesNotThrow()
        {
            var text = SourceText.From("line1\nline2\nline3\n", "multi.co");
            var span = TextSpan.FromBounds(0, text.Length - 1);
            var diagnostic = Diagnostic.Warning(new TextLocation(text, span), "multi-line span", "COC2005");

            using var writer = new StringWriter();
            writer.WriteDiagnostics(new[] { diagnostic });

            var output = writer.ToString();
            Assert.Contains("warning", output);
            Assert.Contains("multi-line span", output);
        }

        [Fact]
        public void WriteDiagnostics_DocCommentWarning_IsPrintable()
        {
            var tree = SyntaxTree.Parse(SourceText.From(@"namespace N
{
    /// <summary>broken
    public class C
    {
        public function M(): i32
        {
            return 0
        }
    }
}
", "doc.co"));

            var diagnostics = Compilation.Create(tree).GetDiagnostics();
            Assert.Contains(diagnostics, d => d.IsWarning);

            using var writer = new StringWriter();
            writer.WriteDiagnostics(diagnostics);

            Assert.Contains("warning", writer.ToString());
        }

        [Fact]
        public void TextLocation_EndCharacter_UsesEndLine()
        {
            var text = SourceText.From("abc\ndefgh\n");
            var location = new TextLocation(text, TextSpan.FromBounds(0, 9));

            Assert.Equal(1, location.EndLine);
            Assert.Equal(5, location.EndCharacter);
        }
    }
}
