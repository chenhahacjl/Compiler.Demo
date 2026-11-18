using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.CodeAnalysis.Symbols;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.CodeAnalysis
{
    /// <summary>类型系统改造层 1：自举 TypeRules.ClassifyConversion 与 C# 轨 Conversion.Classify 差分。</summary>
    public class TypeRulesDifferentialTests
    {
        private readonly ITestOutputHelper _out;
        public TypeRulesDifferentialTests(ITestOutputHelper o) { _out = o; }

        // (from desc, to desc, C# TypeSymbol from, C# TypeSymbol to)
        private static readonly (string, string, TypeSymbol, TypeSymbol)[] Cases =
        {
            ("i32", "i32", TypeSymbol.Int32, TypeSymbol.Int32),
            ("i32", "i64", TypeSymbol.Int32, TypeSymbol.Int64),
            ("i32", "f64", TypeSymbol.Int32, TypeSymbol.Double),
            ("i32", "string", TypeSymbol.Int32, TypeSymbol.String),
            ("i32", "bool", TypeSymbol.Int32, TypeSymbol.Boolean),
            ("i64", "i32", TypeSymbol.Int64, TypeSymbol.Int32),
            ("f64", "i32", TypeSymbol.Double, TypeSymbol.Int32),
            ("char", "i32", TypeSymbol.Char, TypeSymbol.Int32),
            ("char", "string", TypeSymbol.Char, TypeSymbol.String),
            ("null", "string", TypeSymbol.Null, TypeSymbol.String),
            ("null", "i32", TypeSymbol.Null, TypeSymbol.Int32),
            ("null", "object", TypeSymbol.Null, TypeSymbol.Object),
            ("i32", "object", TypeSymbol.Int32, TypeSymbol.Object),
            ("object", "i32", TypeSymbol.Object, TypeSymbol.Int32),
            ("bool", "string", TypeSymbol.Boolean, TypeSymbol.String),
            ("u8", "i32", TypeSymbol.UInt8, TypeSymbol.Int32),
        };

        private static int Encode(Conversion c)
        {
            if (!c.Exists) return 0;
            if (c.IsIdentity) return 3;
            if (c.IsImplicit) return 1;
            return 2;
        }

        [Fact]
        public void TypeRules_Classify_Matches_CShaConversion()
        {
            var expected = Cases.Select(c => Encode(Conversion.Classify(c.Item3, c.Item4))).ToArray();

            // 构造 .co driver：编译整个编译器 + driver，调 TypeRules.ClassifyConversion
            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var trees = ImmutableArray.CreateBuilder<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
            foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));
            }

            var ds = new System.Text.StringBuilder();
            ds.Append("using Cocoa.CodeAnalysis.Binding\nusing System\nfunction Main(args: string[]): i32\n{\n");
            foreach (var (from, to, _, _) in Cases)
            {
                ds.Append($"    System.Console.WriteLine(\"{{\" + string(Cocoa.CodeAnalysis.Binding.TypeRules.ClassifyConversion(\"{from}\", \"{to}\")) + \"}}\")\n");
            }
            ds.Append("    return 0\n}\n");
            trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(ds.ToString()));

            var original = Console.Out;
            string output;
            try
            {
                using var w = new StringWriter();
                Console.SetOut(w);
                var compilation = Compilation.Create("Main",
                    new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.False(result.Diagnostics.HasErrors(), "compile: " + string.Join(" | ", result.Diagnostics.Select(d => d.Message).Take(8)));
                output = w.ToString();
            }
            finally { Console.SetOut(original); }

            var actual = output.Split('\n').Select(l => l.Trim())
                .Where(l => l.StartsWith("{") && l.EndsWith("}"))
                .Select(l => int.Parse(l.Substring(1, l.Length - 2)))
                .ToArray();
            Assert.Equal(expected.Length, actual.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    _out.WriteLine($"case {Cases[i].Item1}->{Cases[i].Item2}: C#={expected[i]} self={actual[i]}");
                }
            }
            Assert.Equal(expected, actual);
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
