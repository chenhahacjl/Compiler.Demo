using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.CodeAnalysis.Bound;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>S5: .co 写 bodies 段 → C# CoaSerializer.Read 读回方法体。</summary>
    public class CoaBodiesTests
    {
        private readonly ITestOutputHelper _o;
        public CoaBodiesTests(ITestOutputHelper o) { _o = o; }

        private static string WithChecksum(string payload)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
            return payload + "(checksum sha256:" + hash + ")\n";
        }

        [Fact]
        public void CoWriter_Bodies_ReadableByCSharp()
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

            var source = "function Get(): i32 { return 42 }\n";
            var esc = source.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
            trees.Add(SyntaxTree.Parse(
                "using Cocoa.CodeAnalysis.Binding\nusing Cocoa.CoaFormat\nusing System\n" +
                "function Main(): i32\n{\n" +
                "    let b = Binder.Create(\"" + esc + "\")\n" +
                "    b.BindCompilationUnit()\n" +
                "    System.Console.WriteLine(\"TEXT:\" + CoaWriter.WriteSymbols(b, \"CoComp\"))\n" +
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

            var marker = "TEXT:";
            var start = output.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(start >= 0, "no TEXT: " + output.Substring(0, Math.Min(300, output.Length)));
            var payload = output.Substring(start + marker.Length).TrimStart('\r', '\n');
            _o.WriteLine("COA:\n" + payload);

            var text = WithChecksum(payload);
            var program = CoaSerializer.Read(text, "CoComp", ImmutableArray<CoaProgram>.Empty);

            Assert.Single(program.Functions);
            // bodies 段被读回：至少一个 body
            Assert.True(program.Bodies.Count >= 1, "no bodies read back, count=" + program.Bodies.Count);
            var body = program.Bodies.First().Value;
            Assert.Equal(BoundNodeKind.BlockStatement, body.Kind);
            Assert.True(body.Statements.Length >= 1);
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
