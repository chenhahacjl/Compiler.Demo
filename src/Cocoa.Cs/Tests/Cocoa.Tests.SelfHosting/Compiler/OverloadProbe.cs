using Cocoa.CodeAnalysis;
using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>重载决议探针：按实参类型选择同名函数的最佳版本。</summary>
    public class OverloadProbe
    {
        private readonly ITestOutputHelper _o;
        public OverloadProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Overload_ByType_SelectsBestVersion()
        {
            // G(i32)=10 / G(f64)=20；G(42) 选 i32 版→10，G(1.5) 选 f64 版→20，合计 30。
            var exit = BuildAndRun(
                "function G(x: i32): i32 { return 10 }\n" +
                "function G(x: f64): i32 { return 20 }\n" +
                "function Main(): i32 { return G(42) + G(1.5) }\n");
            Assert.Equal(30, exit);
        }

        [Fact]
        public void Overload_ByArity_ReturnsCorrectValue()
        {
            // F(i32)=10 / F(i32,i32)=20；分别调用应得 10+20=30。
            var exit = BuildAndRun(
                "function F(x: i32): i32 { return 10 }\n" +
                "function F(a: i32, b: i32): i32 { return 20 }\n" +
                "function Main(): i32 { return F(1) + F(1, 2) }\n");
            Assert.Equal(30, exit);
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
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-overload", Guid.NewGuid().ToString("N"));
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
