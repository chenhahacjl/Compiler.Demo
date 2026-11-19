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
    /// <summary>.co 侧 SHA256 已知向量测试（空串 / abc / CoaFormat payload）。</summary>
    public class CoaSha256Tests
    {
        private readonly ITestOutputHelper _o;
        public CoaSha256Tests(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Sha256_KnownVectors()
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
                "    System.Console.WriteLine(\"H:\" + Sha256.Hash(\"\"))\n" +
                "    System.Console.WriteLine(\"H:\" + Sha256.Hash(\"abc\"))\n" +
                "    System.Console.WriteLine(\"H:\" + Sha256.Hash(\"CoaFormat\"))\n" +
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

            var hashes = output.Replace("\r\n", "\n").Split('\n')
                .Select(l => l.Trim()).Where(l => l.StartsWith("H:"))
                .Select(l => l.Substring(2)).ToList();
            Assert.Equal(3, hashes.Count);
            _o.WriteLine("hashes=" + string.Join(",", hashes));

            Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", hashes[0]);
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hashes[1]);
            // "CoaFormat" 的 SHA256 用 C# 对照
            var expected = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("CoaFormat"));
            Assert.Equal(Convert.ToHexString(expected).ToLowerInvariant(), hashes[2]);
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
