using Cocoa.CodeAnalysis;
using System;
using System.IO;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>接口分派全链探针（IL 轨）：C# Emit 编译 .co 编译器为 IL → dotnet 运行 →
    /// 自举 IlDriver.BuildDllHex 编译接口程序 → 物理 DLL → 反射调用，验证接口分派正确。</summary>
    public class InterfaceDispatchProbe
    {
        private readonly ITestOutputHelper _out;
        public InterfaceDispatchProbe(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void InterfaceDispatch_ImplicitImpl_ReturnsValue()
        {
            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var trees = new System.Collections.Generic.List<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
            foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories))
                trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));

            // driver：从文件读接口源 → BuildDllHex → 输出 HEX:
            trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(
                "using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let src = System.IO.File.ReadAllText(args[0])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(src)\n" +
                "    System.Console.WriteLine(\"HEX:\" + h)\n" +
                "    return 0\n}\n"));

            var compilation = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location },
                trees.ToArray());
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-iface-il", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runner);
            var runnerDll = Path.Combine(runner, "Runner.dll");
            var diags = compilation.Emit("Runner", runnerDll, Cocoa.Targeting.IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(diags, 8), d => d.Message)));
            File.WriteAllText(Path.Combine(runner, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var srcPath = Path.Combine(runner, "iface.co");
            var srcText = "interface IReader { function Read(): i32 }\n" +
                          "class Doc extends IReader { public function Read(): i32 { return 42 } }\n" +
                          "function Main(): i32 { let d = new Doc() return d.Read() }\n";
            File.WriteAllText(srcPath, srcText);

            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            psi.ArgumentList.Add(runnerDll);
            psi.ArgumentList.Add(srcPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(60000);
            _out.WriteLine("runner exit=" + proc.ExitCode + " stderr=" + stderr.Trim());
            var hexLine = System.Linq.Enumerable.FirstOrDefault(
                System.Linq.Enumerable.Where(System.Linq.Enumerable.Select(stdout.Split('\n'), l => l.Trim()), l => l.StartsWith("HEX:")));
            Assert.True(hexLine != null, "no HEX: stdout=" + stdout.Substring(0, Math.Min(400, stdout.Length)) + " stderr=" + stderr);

            var hex = hexLine!.Substring(4).Trim();
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex);
            var dll = Path.Combine(runner, "Iface.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            _out.WriteLine("iface dll bytes=" + new FileInfo(dll).Length);

            // 用独立 dotnet 进程运行接口 DLL（避免测试进程 Debug.Assert 干扰）
            File.WriteAllText(Path.Combine(runner, "Iface.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi2 = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var proc2 = System.Diagnostics.Process.Start(psi2)!;
            var o2 = proc2.StandardOutput.ReadToEnd();
            var e2 = proc2.StandardError.ReadToEnd();
            proc2.WaitForExit(60000);
            _out.WriteLine("iface exit=" + proc2.ExitCode + " stdout=" + o2.Trim() + " stderr=" + e2.Trim().Substring(0, Math.Min(400, e2.Trim().Length)));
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
