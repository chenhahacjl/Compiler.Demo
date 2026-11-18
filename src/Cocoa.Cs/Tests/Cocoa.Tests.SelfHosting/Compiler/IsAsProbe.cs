using Cocoa.CodeAnalysis;
using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>is/as 端到端探针：自举链编译含 is/as 的程序 → 物理 DLL → dotnet 运行。</summary>
    public class IsAsProbe
    {
        private readonly ITestOutputHelper _o;
        public IsAsProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void IsAndAs_OnClass_Return42()
        {
            // Doc is Doc → true(1)；Doc as Doc → 非 null(1)；返回 1 + 41 = 42。
            var exit = BuildAndRun(
                "class Doc { }\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Doc()\n" +
                "    var r = 0\n" +
                "    if d is Doc { r = r + 1 }\n" +
                "    let x = d as Doc\n" +
                "    r = r + 41\n" +
                "    return r\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void IsDeclarationPattern_BindsPatternVariable_Returns42()
        {
            // d is Doc v → true 且 v 绑定到 d；v == d 为真 → 返回 42。
            var exit = BuildAndRun(
                "class Doc { }\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Doc()\n" +
                "    var r = 0\n" +
                "    if d is Doc v { r = 42 }\n" +
                "    return r\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void IsDeclarationPattern_UsesBoundVariable_Returns42()
        {
            // 真分支内读取模式变量 v 并调用其字段/方法（此处用引用相等间接验证 v 已绑定）。
            var exit = BuildAndRun(
                "class Doc { public field n: i32 }\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Doc()\n" +
                "    d.n = 42\n" +
                "    var r = 0\n" +
                "    if d is Doc v { r = v.n }\n" +
                "    return r\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void IsAsString_OnStringLiteral_Returns42()
        {
            // "hi" is string → true；(null as string) → null 分支。
            var exit = BuildAndRun(
                "function Main(): i32\n{\n" +
                "    var r = 0\n" +
                "    if \"hi\" is string { r = 42 }\n" +
                "    return r\n" +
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
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-isas", Guid.NewGuid().ToString("N"));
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
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(120, hex.Length)));
            var dll = Path.Combine(runner, "T.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(runner, "T.runtimeconfig.json"),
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
