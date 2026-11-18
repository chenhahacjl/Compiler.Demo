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
    /// <summary>S4: .co CoaWriter→CoaReader 自产自销闭环。</summary>
    public class CoaReaderTests
    {
        private readonly ITestOutputHelper _o;
        public CoaReaderTests(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void CoWriter_CoReader_RoundTrip()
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

            var source = "function Add(a: i32, b: i32): i32 { return a + b }\n";
            var esc = source.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
            trees.Add(SyntaxTree.Parse(
                "using Cocoa.CodeAnalysis.Binding\nusing Cocoa.CoaFormat\nusing System\n" +
                "function Main(): i32\n{\n" +
                "    let b = Binder.Create(\"" + esc + "\")\n" +
                "    b.BindCompilationUnit()\n" +
                "    let text = CoaWriter.WriteSymbols(b, \"CoComp\")\n" +
                "    System.Console.WriteLine(\"DUMP:\" + CoaReader.CanonicalDump(text))\n" +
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

            var line = output.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith("DUMP:"));
            Assert.True(line != null, "no DUMP: " + output.Substring(0, Math.Min(300, output.Length)));
            _o.WriteLine(line);
            // 自洽：读到 fn 名字 Add、key CoComp!Add[-@i32,-@i32]、ret @i32
            Assert.Contains("fn:CoComp!Add[-@i32,-@i32]", line);
            Assert.Contains("name:Add", line);
            Assert.Contains("ret:@i32", line);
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
