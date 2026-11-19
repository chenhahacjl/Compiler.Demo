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
    /// <summary>库消费：外部函数符号注入 → .co 调用点能解析（不再报 Function doesn't exist）。</summary>
    public class GenericLibraryProbe
    {
        private readonly ITestOutputHelper _o;
        public GenericLibraryProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void ExternalFunctionInjection_CallResolves()
        {
            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var trees = ImmutableArray.CreateBuilder<SyntaxTree>();
            foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.Ordinal))
                trees.Add(SyntaxTree.Parse(File.ReadAllText(f)));

            // .co 程序调用外部库函数 LibAdd(i32,i32):i32（无本地定义）
            var source = "function Main(): i32 { return LibAdd(40, 2) }\n";
            var esc = source.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
            trees.Add(SyntaxTree.Parse(
                "using Cocoa.CodeAnalysis.Binding\nusing System\n" +
                "function Main(): i32\n{\n" +
                "    let b = Binder.Create(\"" + esc + "\")\n" +
                "    // 注入库函数签名（模拟从 .coa 读取的 LibAdd(i32,i32):i32）\n" +
                "    b.AddExternalFunction(\"LibAdd\", \"i32\", \"i32|i32\")\n" +
                "    b.BindCompilationUnit()\n" +
                "    System.Console.WriteLine(\"DIAG:\" + string(b.DiagnosticCount()))\n" +
                "    var d = 0\n    while d < b.DiagnosticCount()\n    {\n" +
                "        System.Console.WriteLine(\"D:\" + b.DiagnosticAt(d))\n" +
                "        d = d + 1\n    }\n" +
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
            _o.WriteLine(string.Join("\n", lines));
            // 注入后 LibAdd 调用应解析：无 "Function 'LibAdd' doesn't exist" 诊断
            Assert.DoesNotContain("doesn't exist", string.Join("\n", lines));
            Assert.Contains("DIAG:0", lines);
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
