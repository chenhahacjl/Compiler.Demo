using Cocoa.CodeAnalysis;
using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>集合表达式探针：[a,b,c] 由 Binder 降级为数组创建；元素类型优先跟随目标类型（B6），否则按首个元素推断。</summary>
    public class CollectionProbe
    {
        private readonly ITestOutputHelper _o;
        public CollectionProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void CollectionExpression_ArrayLiteral_ReturnsElements()
        {
            var exit = BuildAndRun(
                "function Main(): i32\n{\n" +
                "    var a = [10, 20, 30]\n" +
                "    if a.Length == 3 && a[0] == 10 && a[1] == 20 && a[2] == 30 { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void CollectionExpression_StringArray_ReturnsElements()
        {
            var exit = BuildAndRun(
                "function Main(): i32\n{\n" +
                "    var a = [\"ab\", \"cd\"]\n" +
                "    if a.Length == 2 && a[0] == \"ab\" && a[1] == \"cd\" { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void CollectionExpression_BoolCharArray_ReturnsElements()
        {
            var exit = BuildAndRun(
                "function Main(): i32\n{\n" +
                "    var b = [true, false]\n" +
                "    var c = ['a', 'b']\n" +
                "    if b.Length == 2 && b[0] && !b[1] && c[0] == 'a' { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void CollectionExpression_TargetTyped_I64Array_ReturnsElements()
        {
            var exit = BuildAndRun(
                "function Main(): i32\n{\n" +
                "    let xs: i64[] = [1, 2, 3]\n" +
                "    if xs.Length == 3 && (i32)xs[0] == 1 && (i32)xs[2] == 3 { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void CollectionExpression_TargetTyped_EmptyAssignAndInferred()
        {
            var exit = BuildAndRun(
                "function Main(): i32\n{\n" +
                "    var xs: i64[] = [1]\n" +
                "    xs = [4, 5]\n" +
                "    let e: string[] = []\n" +
                "    let auto = [10, 20, 30]\n" +
                "    if xs.Length == 2 && (i32)xs[1] == 5 && e.Length == 0 && auto[2] == 30 { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void CollectionExpression_TargetTyped_ReturnFromFunction()
        {
            var exit = BuildAndRun(
                "function Make(): i64[]\n{\n" +
                "    return [7, 8]\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let ys = Make()\n" +
                "    if ys.Length == 2 && (i32)ys[0] + (i32)ys[1] == 15 { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        private int BuildAndRun(string srcText)
        {
            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var trees = new System.Collections.Generic.List<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
            foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories))
                trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));
            trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(
                "using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let src = System.IO.File.ReadAllText(args[0])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(src)\n" +
                "    System.Console.WriteLine(\"HEX:\" + h)\n" +
                "    return 0\n}\n"));
            var compilation = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-coll-expr", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runner);
            var runnerDll = Path.Combine(runner, "Runner.dll");
            var diags = compilation.Emit("Runner", runnerDll, Cocoa.Targeting.IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(diags, 8), d => d.Message)));
            File.WriteAllText(Path.Combine(runner, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var srcPath = Path.Combine(runner, "src.co");
            File.WriteAllText(srcPath, srcText);
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(srcPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd(); var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(60000);
            var hexLine = System.Linq.Enumerable.FirstOrDefault(
                System.Linq.Enumerable.Where(System.Linq.Enumerable.Select(stdout.Split('\n'), l => l.Trim()), l => l.StartsWith("HEX:")));
            _o.WriteLine("stderr=" + stderr.Trim());
            Assert.True(hexLine != null, "no HEX: " + stdout.Substring(0, Math.Min(300, stdout.Length)));
            var hex = hexLine!.Substring(4).Trim();
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(160, hex.Length)));
            var dll = Path.Combine(runner, "E.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(runner, "E.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi2 = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var proc2 = System.Diagnostics.Process.Start(psi2)!;
            var e2 = proc2.StandardError.ReadToEnd(); proc2.StandardOutput.ReadToEnd();
            proc2.WaitForExit(60000);
            _o.WriteLine("exit=" + proc2.ExitCode + " stderr=" + e2.Trim().Substring(0, Math.Min(300, e2.Trim().Length)));
            return proc2.ExitCode;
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
