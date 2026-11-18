using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Symbols;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>S1: .co CoaText 纯函数差分（Escape/Str/TypeRef 对齐 C# 轨）。</summary>
    public class CoaTextTests
    {
        private readonly ITestOutputHelper _o;
        public CoaTextTests(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void CoaText_EscapeStrTypeRef_MatchesExpected()
        {
            var root = FindRoot();
            var trees = ImmutableArray.CreateBuilder<SyntaxTree>();
            foreach (var dir in new[] { "Cocoa.Compiler", "Cocoa.CoaFormat" })
            {
                var full = Path.Combine(root, "src", "Cocoa.Co", dir);
                foreach (var f in Directory.GetFiles(full, "*.co", SearchOption.AllDirectories)
                             .OrderBy(f => f, StringComparer.Ordinal))
                    trees.Add(SyntaxTree.Parse(File.ReadAllText(f)));
            }

            trees.Add(SyntaxTree.Parse(
                "using Cocoa.CoaFormat\nusing System\n" +
                "function Main(): i32\n{\n" +
                "    System.Console.WriteLine(\"E:\" + CoaText.Escape(\"a b(c)\"))\n" +
                "    System.Console.WriteLine(\"S:\" + CoaText.Str(\"hi\"))\n" +
                "    System.Console.WriteLine(\"T:\" + CoaText.TypeRef(\"i32\"))\n" +
                "    System.Console.WriteLine(\"A:\" + CoaText.TypeRef(\"string[]\"))\n" +
                "    System.Console.WriteLine(\"B:\" + CoaText.BoolWord(true))\n" +
                "    return 0\n}\n"));

            var original = Console.Out;
            string output;
            try
            {
                using var w = new StringWriter();
                Console.SetOut(w);
                var compilation = Compilation.Create("Main",
                    new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.False(result.Diagnostics.HasErrors(),
                    "compile: " + string.Join(" | ", result.Diagnostics.Select(d => d.Message).Take(8)));
                output = w.ToString();
            }
            finally { Console.SetOut(original); }

            var lines = output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).ToList();
            Assert.Equal("E:a\\sb\\(c\\)", lines[0]);
            Assert.Equal("S:\"hi\"", lines[1]);
            Assert.Equal("T:@i32", lines[2]);
            Assert.Equal("A:@string[]", lines[3]);
            Assert.Equal("B:true", lines[4]);
        }

        private static string FindRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return dir!;
        }
    }
}
