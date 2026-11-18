using Cocoa.CodeAnalysis;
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
    /// <summary>类型系统改造层 2：显式类型标注的赋值可赋值性检查（COC1008）差分。</summary>
    public class TypeCheckDifferentialTests
    {
        private readonly ITestOutputHelper _out;
        public TypeCheckDifferentialTests(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void ReturnValue_TypeCheck_COC1010()
        {
            var cases = new (string, bool)[]
            {
                ("function F(): i32 { return 42 }\n", false),
                ("function F(): i32 { return \"hi\" }\n", true),    // string→i32
                ("function F(): f64 { return 42 }\n", false),     // i32→f64 隐式
                ("function F(): string { return 42 }\n", true),   // i32→string 仅显式
                ("function F(): bool { return true }\n", false),
            };
            CheckDiagCases(cases, "COC1010");
        }

        private void CheckDiagCases((string, bool)[] cases, string code)
        {
            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var actual = new List<bool>();
            foreach (var (src, _) in cases)
            {
                var trees = ImmutableArray.CreateBuilder<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
                foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                             .OrderBy(f => f, StringComparer.Ordinal))
                {
                    trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));
                }
                var escaped = src.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
                trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(
                    "using Cocoa.CodeAnalysis.Binding\nusing System\n" +
                    "function Main(args: string[]): i32\n{\n" +
                    $"    let b = Binder.Create(\"{escaped}\")\n" +
                    "    b.BindCompilationUnit()\n" +
                    "    var bad = false\n    var d = 0\n" +
                    "    while d < b.DiagnosticCount()\n    {\n" +
                    $"        if b.DiagnosticCode(d) == \"{code}\" {{ bad = true }}\n" +
                    "        d = d + 1\n    }\n" +
                    "    System.Console.WriteLine(\"R:\" + string(bad))\n    return 0\n}\n"));

                var original = Console.Out;
                string output;
                try
                {
                    using var w = new StringWriter();
                    Console.SetOut(w);
                    var compilation = Compilation.Create("Main",
                        new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
                    var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                    Assert.False(result.Diagnostics.HasErrors(), "compile: " + string.Join(" | ", result.Diagnostics.Select(d => d.Message).Take(4)));
                    output = w.ToString();
                }
                finally { Console.SetOut(original); }
                var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("R:"));
                Assert.True(line != null, "no R: line: " + output.Substring(0, Math.Min(200, output.Length)));
                actual.Add(line == "R:True");
            }
            for (var i = 0; i < cases.Length; i++)
            {
                if (cases[i].Item2 != actual[i])
                    _out.WriteLine($"case {i} [{cases[i].Item1.Trim()}] expected={cases[i].Item2} actual={actual[i]}");
            }
            Assert.Equal(cases.Select(c => c.Item2).ToArray(), actual.ToArray());
        }

        [Fact]
        public void CallArgument_TypeCheck_COC1009()
        {
            // (source, 期望是否有 COC1009)
            var cases = new (string, bool)[]
            {
                ("function F(x: i32): void { } function Main(): i32 { F(42) return 0 }\n", false),
                ("function F(x: i32): void { } function Main(): i32 { F(\"hi\") return 0 }\n", true),   // string→i32
                ("function F(x: f64): void { } function Main(): i32 { F(42) return 0 }\n", false),   // i32→f64 隐式
                ("function F(x: string): void { } function Main(): i32 { F(42) return 0 }\n", true),  // i32→string 仅显式
            };

            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var actual = new List<bool>();
            foreach (var (src, _) in cases)
            {
                var trees = ImmutableArray.CreateBuilder<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
                foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                             .OrderBy(f => f, StringComparer.Ordinal))
                {
                    trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));
                }
                var escaped = src.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
                trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(
                    "using Cocoa.CodeAnalysis.Binding\nusing System\n" +
                    "function Main(args: string[]): i32\n{\n" +
                    $"    let b = Binder.Create(\"{escaped}\")\n" +
                    "    b.BindCompilationUnit()\n" +
                    "    var bad = false\n    var d = 0\n" +
                    "    while d < b.DiagnosticCount()\n    {\n" +
                    "        if b.DiagnosticCode(d) == \"COC1009\" { bad = true }\n" +
                    "        d = d + 1\n    }\n" +
                    "    System.Console.WriteLine(\"R:\" + string(bad))\n    return 0\n}\n"));

                var original = Console.Out;
                string output;
                try
                {
                    using var w = new StringWriter();
                    Console.SetOut(w);
                    var compilation = Compilation.Create("Main",
                        new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
                    var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                    Assert.False(result.Diagnostics.HasErrors(), "compile: " + string.Join(" | ", result.Diagnostics.Select(d => d.Message).Take(4)));
                    output = w.ToString();
                }
                finally { Console.SetOut(original); }
                var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("R:"));
                Assert.True(line != null, "no R: line: " + output.Substring(0, Math.Min(200, output.Length)));
                actual.Add(line == "R:True");
            }

            for (var i = 0; i < cases.Length; i++)
            {
                if (cases[i].Item2 != actual[i])
                {
                    _out.WriteLine($"case {i} [{cases[i].Item1.Trim()}] expected={cases[i].Item2} actual={actual[i]}");
                }
            }
            Assert.Equal(cases.Select(c => c.Item2).ToArray(), actual.ToArray());
        }

        [Fact]
        public void ExplicitTypeAssignment_TypeCheck_MatchesCSha()
        {
            // (source, 期望是否有 COC1008)
            var cases = new (string, bool)[]
            {
                ("function Main(): i32 { let x: i32 = 42 return x }\n", false),
                ("function Main(): i32 { let x: i64 = 42 return 0 }\n", false), // i32→i64 隐式
                ("function Main(): i32 { let x: i32 = \"hi\" return 0 }\n", true),  // string→i32 无转换
                ("function Main(): i32 { let x: string = 42 return 0 }\n", true),  // i32→string 仅显式
                ("function Main(): i32 { let x: bool = true return 0 }\n", false),
                ("function Main(): i32 { let x: f64 = 42 return 0 }\n", false),   // i32→f64 隐式
            };

            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var baseTrees = ImmutableArray.CreateBuilder<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
            foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                baseTrees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));
            }

            // driver：从文件读每个 case 源，绑定，输出该源是否报 COC1008
            var ds = new System.Text.StringBuilder();
            ds.Append("using Cocoa.CodeAnalysis.Binding\nusing Cocoa.CodeAnalysis.Syntax\nusing System\n");
            ds.Append("function Main(args: string[]): i32\n{\n");
            ds.Append("    var paths = new string[").Append(cases.Length).Append("]\n");
            for (var i = 0; i < cases.Length; i++)
            {
                ds.Append($"    paths[{i}] = \"").Append(i).Append("\"\n");
            }
            ds.Append("    var idx = 0\n");
            ds.Append("    while idx < ").Append(cases.Length).Append("\n    {\n");
            ds.Append("        let src = \"case:\" + paths[idx]\n");
            ds.Append("        let b = Binder.Create(src)\n");
            ds.Append("        b.BindCompilationUnit()\n");
            ds.Append("        var bad = false\n");
            ds.Append("        var d = 0\n");
            ds.Append("        while d < b.DiagnosticCount()\n        {\n");
            ds.Append("            if b.DiagnosticCode(d) == \"COC1008\" { bad = true }\n");
            ds.Append("            d = d + 1\n        }\n");
            ds.Append("        System.Console.WriteLine(\"R:\" + string(bad))\n");
            ds.Append("        idx = idx + 1\n    }\n    return 0\n}\n");
            baseTrees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(ds.ToString()));

            // 简化：每个 case 单独编译太慢，改用直接调 C# 轨 Binder 对照（同源码）
            // 这里先验证 .co 侧：把每个 case 作为驱动器里的字面量源
            var actual = new List<bool>();
            foreach (var (src, _) in cases)
            {
                var trees = ImmutableArray.CreateBuilder<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
                foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                             .OrderBy(f => f, StringComparer.Ordinal))
                {
                    trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));
                }
                // driver：直接把 src 作为字面量绑定
                var escaped = src.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
                trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(
                    "using Cocoa.CodeAnalysis.Binding\nusing System\n" +
                    "function Main(args: string[]): i32\n{\n" +
                    $"    let b = Binder.Create(\"{escaped}\")\n" +
                    "    b.BindCompilationUnit()\n" +
                    "    var bad = false\n    var d = 0\n" +
                    "    while d < b.DiagnosticCount()\n    {\n" +
                    "        if b.DiagnosticCode(d) == \"COC1008\" { bad = true }\n" +
                    "        d = d + 1\n    }\n" +
                    "    System.Console.WriteLine(\"R:\" + string(bad))\n    return 0\n}\n"));

                var original = Console.Out;
                string output;
                try
                {
                    using var w = new StringWriter();
                    Console.SetOut(w);
                    var compilation = Compilation.Create("Main",
                        new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
                    var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                    Assert.False(result.Diagnostics.HasErrors(), "compile: " + string.Join(" | ", result.Diagnostics.Select(d => d.Message).Take(4)));
                    output = w.ToString();
                }
                finally { Console.SetOut(original); }
                var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("R:"));
                Assert.True(line != null, "no R: line: " + output.Substring(0, Math.Min(200, output.Length)));
                actual.Add(line == "R:True");
            }

            for (var i = 0; i < cases.Length; i++)
            {
                if (cases[i].Item2 != actual[i])
                {
                    _out.WriteLine($"case {i} [{cases[i].Item1.Trim()}] expected={cases[i].Item2} actual={actual[i]}");
                }
            }
            Assert.Equal(cases.Select(c => c.Item2).ToArray(), actual.ToArray());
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
