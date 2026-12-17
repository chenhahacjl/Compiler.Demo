using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Serialization;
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
    /// <summary>S2/S3: .co CoaWriter 写符号表 → C# CoaSerializer.Read 读回（互操作门禁）。</summary>
    public class CoaWriterTests
    {
        private readonly ITestOutputHelper _o;
        public CoaWriterTests(ITestOutputHelper o) { _o = o; }

        private static string WithChecksum(string payload)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
            return payload + "(checksum sha256:" + hash + ")\n";
        }

        [Fact]
        public void CoWriter_Symbols_ReadableByCSharp()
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

            var source = "function Add(a: i32, b: i32): i32 { return a + b }\n" +
                         "var g: i32 = 42\n";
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

            // 提取 TEXT: 后到结尾（.coa 文本可能多行）
            var marker = "TEXT:";
            var start = output.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(start >= 0, "no TEXT: in output: " + output.Substring(0, Math.Min(300, output.Length)));
            var payload = output.Substring(start + marker.Length).TrimStart('\r', '\n');

            _o.WriteLine("COA TEXT:\n" + payload);
            Assert.Contains("(branding ", payload);

            // C# 读回（checksum 已由 .co 自产）
            var program = CoaSerializer.Read(payload, "CoComp", ImmutableArray<CoaProgram>.Empty);

            // 断言：1 个函数 Add(i32,i32)->i32，1 个全局变量 g:i32
            Assert.Single(program.Functions);
            var fn = program.Functions[0];
            Assert.Equal("Add", fn.Name);
            Assert.Equal(2, fn.Parameters.Length);
            Assert.Equal("i32", fn.ReturnType.Name);
            Assert.Single(program.Globals);
            // .coa 全局变量无独立 name 字段，C# 读端从 VarKey 解析（global:g → "global:g"）。
            Assert.Equal("global:g", program.Globals[0].Name);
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
