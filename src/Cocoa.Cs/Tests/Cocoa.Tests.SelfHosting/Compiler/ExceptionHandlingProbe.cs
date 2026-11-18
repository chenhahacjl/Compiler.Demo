using Cocoa.CodeAnalysis;
using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>异常处理自举探针（IL 轨）：编译含 try/finally 的程序 → 物理 DLL → 运行断言输出。</summary>
    public class ExceptionHandlingProbe
    {
        private readonly ITestOutputHelper _out;
        public ExceptionHandlingProbe(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void TryFinally_RunsFinally_AndReturns()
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
                new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location },
                trees.ToArray());
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-eh-il", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runner);
            var runnerDll = Path.Combine(runner, "Runner.dll");
            var diags = compilation.Emit("Runner", runnerDll, Cocoa.Targeting.IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(diags, 8), d => d.Message)));
            File.WriteAllText(Path.Combine(runner, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var srcPath = Path.Combine(runner, "try.co");
            var srcText = "function Main(): i32\n{\n" +
                          "    var x = 0\n" +
                          "    try\n" +
                          "    {\n" +
                          "        x = 1\n" +
                          "    }\n" +
                          "    finally\n" +
                          "    {\n" +
                          "        x = x + 10\n" +
                          "    }\n" +
                          "    return x\n" +
                          "}\n";
            File.WriteAllText(srcPath, srcText);

            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(srcPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd(); var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(60000);
            _out.WriteLine("runner exit=" + proc.ExitCode + " stderr=" + stderr.Trim());
            var hexLine = System.Linq.Enumerable.FirstOrDefault(
                System.Linq.Enumerable.Where(System.Linq.Enumerable.Select(stdout.Split('\n'), l => l.Trim()), l => l.StartsWith("HEX:")));
            Assert.True(hexLine != null, "no HEX: stdout=" + stdout.Substring(0, Math.Min(400, stdout.Length)) + " stderr=" + stderr);
            var hex = hexLine!.Substring(4).Trim();
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex);
            var dll = Path.Combine(runner, "Try.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(runner, "Try.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi2 = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var proc2 = System.Diagnostics.Process.Start(psi2)!;
            var o2 = proc2.StandardOutput.ReadToEnd(); var e2 = proc2.StandardError.ReadToEnd();
            proc2.WaitForExit(60000);
            _out.WriteLine("try exit=" + proc2.ExitCode + " stderr=" + e2.Trim().Substring(0, Math.Min(400, e2.Trim().Length)));
            Assert.Equal(11, proc2.ExitCode);
        }

        [Fact]
        public void TryCatch_CatchesDivideByZero_Returns42()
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
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-eh-catch", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runner);
            var runnerDll = Path.Combine(runner, "Runner.dll");
            var diags = compilation.Emit("Runner", runnerDll, Cocoa.Targeting.IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(diags, 8), d => d.Message)));
            File.WriteAllText(Path.Combine(runner, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var srcPath = Path.Combine(runner, "catch.co");
            var srcText = "function Main(): i32\n{\n" +
                          "    var z = 0\n" +
                          "    var r = 99\n" +
                          "    try\n" +
                          "    {\n" +
                          "        r = 1 / z\n" +
                          "    }\n" +
                          "    catch e\n" +
                          "    {\n" +
                          "        r = 42\n" +
                          "    }\n" +
                          "    return r\n" +
                          "}\n";
            File.WriteAllText(srcPath, srcText);
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(srcPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd(); var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(60000);
            var hexLine = System.Linq.Enumerable.FirstOrDefault(
                System.Linq.Enumerable.Where(System.Linq.Enumerable.Select(stdout.Split('\n'), l => l.Trim()), l => l.StartsWith("HEX:")));
            Assert.True(hexLine != null, "no HEX: stdout=" + stdout.Substring(0, Math.Min(400, stdout.Length)) + " stderr=" + stderr);
            var hex = hexLine!.Substring(4).Trim();
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex);
            var dll = Path.Combine(runner, "Catch.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(runner, "Catch.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi2 = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var proc2 = System.Diagnostics.Process.Start(psi2)!;
            var e2 = proc2.StandardError.ReadToEnd(); proc2.StandardOutput.ReadToEnd();
            proc2.WaitForExit(60000);
            _out.WriteLine("catch exit=" + proc2.ExitCode + " stderr=" + e2.Trim().Substring(0, Math.Min(400, e2.Trim().Length)));
            Assert.Equal(42, proc2.ExitCode);
        }

        [Fact]
        public void Throw_CaughtByCatch_Returns42()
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
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-throw", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runner);
            var runnerDll = Path.Combine(runner, "Runner.dll");
            var diags = compilation.Emit("Runner", runnerDll, Cocoa.Targeting.IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(diags, 8), d => d.Message)));
            File.WriteAllText(Path.Combine(runner, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var srcPath = Path.Combine(runner, "throw.co");
            var srcText = "function Main(): i32\n{\n" +
                          "    var r = 0\n" +
                          "    try\n" +
                          "    {\n" +
                          "        throw null\n" +
                          "        r = 1\n" +
                          "    }\n" +
                          "    catch e\n" +
                          "    {\n" +
                          "        r = 42\n" +
                          "    }\n" +
                          "    return r\n" +
                          "}\n";
            File.WriteAllText(srcPath, srcText);
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(srcPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd(); var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(60000);
            var hexLine = System.Linq.Enumerable.FirstOrDefault(
                System.Linq.Enumerable.Where(System.Linq.Enumerable.Select(stdout.Split('\n'), l => l.Trim()), l => l.StartsWith("HEX:")));
            Assert.True(hexLine != null, "no HEX: stdout=" + stdout.Substring(0, Math.Min(400, stdout.Length)) + " stderr=" + stderr);
            var hex = hexLine!.Substring(4).Trim();
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex);
            var dll = Path.Combine(runner, "Throw.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(runner, "Throw.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi2 = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var proc2 = System.Diagnostics.Process.Start(psi2)!;
            var e2 = proc2.StandardError.ReadToEnd(); proc2.StandardOutput.ReadToEnd();
            proc2.WaitForExit(60000);
            _out.WriteLine("throw exit=" + proc2.ExitCode + " stderr=" + e2.Trim().Substring(0, Math.Min(400, e2.Trim().Length)));
            Assert.Equal(42, proc2.ExitCode);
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
