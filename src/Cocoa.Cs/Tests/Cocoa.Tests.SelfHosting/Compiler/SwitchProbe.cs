using Cocoa.CodeAnalysis;
using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>switch 语句探针：解析期降级为 let + if-else 链 + label/goto。</summary>
    public class SwitchProbe
    {
        private readonly ITestOutputHelper _o;
        public SwitchProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void SwitchExpression_ConstantArms_ReturnCorrectValue()
        {
            // x switch { 1 => 10, 2 => 20, _ => 99 }
            var exit = BuildAndRun(
                "function F(x: i32): i32\n" +
                "{\n" +
                "    return x switch { 1 => 10, 2 => 20, _ => 99 }\n" +
                "}\n" +
                "function Main(): i32 { return F(2) + F(7) }\n");
            Assert.Equal(119, exit); // 20 + 99
        }

        [Fact]
        public void SwitchExpression_OrPatternArm_ReturnsCorrectValue()
        {
            // is Doc or Other → 对 Doc 实例为真 → 42。
            var exit = BuildAndRun(
                "class Doc { }\n" +
                "class Other { }\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Doc()\n" +
                "    return d switch { is Doc or Other => 42, _ => 0 }\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void SwitchExpression_NotPatternArm_ReturnsCorrectValue()
        {
            // class Doc；obj is not Doc → 对 i32 数值不适用（is 仅引用类型），
            // 此处用一个非 Doc 对象测试 not 分支：x switch { is not Doc => 1, _ => 0 }
            var exit = BuildAndRun(
                "class Doc { }\n" +
                "class Other { }\n" +
                "function Main(): i32\n{\n" +
                "    let o = new Other()\n" +
                "    return o switch { is not Doc => 42, _ => 0 }\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void SwitchExpression_RelationalPatternArm_ReturnsCorrectValue()
        {
            // x switch { is > 10 => 1, is > 5 => 2, _ => 0 }；x=7 → 2。
            var exit = BuildAndRun(
                "function F(x: i32): i32\n" +
                "{\n" +
                "    return x switch { is > 10 => 1, is > 5 => 2, _ => 0 }\n" +
                "}\n" +
                "function Main(): i32 { return F(7) }\n");
            Assert.Equal(2, exit);
        }

        [Fact]
        public void SwitchExpression_IsPatternArm_BindsAndReturns()
        {
            // d switch { is Doc v => v.n, _ => 0 }；d.n=42 → 返回 42。
            var exit = BuildAndRun(
                "class Doc { public field n: i32 }\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Doc()\n" +
                "    d.n = 42\n" +
                "    return d switch { is Doc v => v.n, _ => 0 }\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void SwitchExpression_InAssignment_ReturnCorrectValue()
        {
            var exit = BuildAndRun(
                "function F(x: i32): i32\n" +
                "{\n" +
                "    var r = x switch { 1 => 10, _ => 99 }\n" +
                "    return r\n" +
                "}\n" +
                "function Main(): i32 { return F(1) }\n");
            Assert.Equal(10, exit);
        }

        [Fact]
        public void Switch_BasicCases_ReturnCorrectValue()
        {
            var exit = BuildAndRun(
                "function F(x: i32): i32\n" +
                "{\n" +
                "    switch (x)\n" +
                "    {\n" +
                "        case 1: return 10\n" +
                "        case 2: return 20\n" +
                "        default: return 99\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32 { return F(2) }\n");
            Assert.Equal(20, exit);
        }

        [Fact]
        public void Switch_DefaultBranch_ReturnCorrectValue()
        {
            var exit = BuildAndRun(
                "function F(x: i32): i32\n" +
                "{\n" +
                "    switch (x)\n" +
                "    {\n" +
                "        case 1: return 10\n" +
                "        case 2: return 20\n" +
                "        default: return 99\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32 { return F(7) }\n");
            Assert.Equal(99, exit);
        }

        [Fact]
        public void Switch_Break_ExitsSwitch()
        {
            var exit = BuildAndRun(
                "function F(x: i32): i32\n" +
                "{\n" +
                "    var r = 0\n" +
                "    switch (x)\n" +
                "    {\n" +
                "        case 1: r = 11 break\n" +
                "        case 2: r = 22 break\n" +
                "        default: r = 99\n" +
                "    }\n" +
                "    return r + 1\n" +
                "}\n" +
                "function Main(): i32 { return F(1) }\n");
            Assert.Equal(12, exit);
        }

        [Fact]
        public void Switch_MultipleCaseValues_AllMatch()
        {
            var exit = BuildAndRun(
                "function F(x: i32): i32\n" +
                "{\n" +
                "    switch (x)\n" +
                "    {\n" +
                "        case 1, 2, 3: return 10\n" +
                "        default: return 99\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32 { return F(2) }\n");
            Assert.Equal(10, exit);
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
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-switch", Guid.NewGuid().ToString("N"));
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
            _o.WriteLine("hex head=" + hex.Substring(0, Math.Min(40, hex.Length)));
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(160, hex.Length)));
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
