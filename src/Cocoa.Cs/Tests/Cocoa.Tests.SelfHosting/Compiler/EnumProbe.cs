using Cocoa.CodeAnalysis;
using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>枚举探针：enum 成员编译期折叠为 i32 常量，可用于比较/switch case。</summary>
    public class EnumProbe
    {
        private readonly ITestOutputHelper _o;
        public EnumProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void EnumMember_AsComparison_ReturnsCorrectValue()
        {
            // enum Color { Red, Green, Blue=5 }；Color.Blue == 5 → 返回 1
            var exit = BuildAndRun(
                "enum Color { Red, Green, Blue = 5 }\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    if Color.Blue == 5 { return 1 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(1, exit);
        }

        [Fact]
        public void EnumMember_ImplicitValues_AutoIncrement()
        {
            // Red=0, Green=1；比较 Green==1 → 1
            var exit = BuildAndRun(
                "enum Color { Red, Green, Blue }\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    if Color.Green == 1 { return 1 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(1, exit);
        }

        [Fact]
        public void EnumMember_InSwitchCase_ReturnsCorrectValue()
        {
            var exit = BuildAndRun(
                "enum Color { Red, Green, Blue = 7 }\n" +
                "function F(x: i32): i32\n" +
                "{\n" +
                "    switch (x)\n" +
                "    {\n" +
                "        case Color.Red: return 10\n" +
                "        case Color.Blue: return 20\n" +
                "        default: return 99\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32 { return F(7) }\n");
            Assert.Equal(20, exit);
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
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-enum", Guid.NewGuid().ToString("N"));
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
