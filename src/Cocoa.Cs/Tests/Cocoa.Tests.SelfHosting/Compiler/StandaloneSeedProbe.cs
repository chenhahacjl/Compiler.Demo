using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// 独立项目最后一环验证：快路径重生成 B1'（Emit runner 编译全量语料），
    /// 然后 in-process LoadFile(B1') + EntryPoint.Invoke 编译简单源码 → 证明脱离 Cs 可运行。
    /// </summary>
    public class StandaloneSeedProbe
    {
        private readonly ITestOutputHelper _o;
        public StandaloneSeedProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void RegenerateSeed_AndInvoke()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();

            var work = Path.Combine(Path.GetTempPath(), "cocoa-standalone", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);

            // 1) Emit runner（内含修复后的编译器），driver 编译 args[0] 源码
            var trees = new System.Collections.Generic.List<SyntaxTree>();
            foreach (var f in files) trees.Add(SyntaxTree.Parse(File.ReadAllText(f)));
            trees.Add(SyntaxTree.Parse(
                "using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let src = System.IO.File.ReadAllText(args[0])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(src)\n" +
                "    System.Console.WriteLine(\"R:\" + h)\n" +
                "    return 0\n}\n"));
            var runnerDll = Path.Combine(work, "Runner.dll");
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var sw = Stopwatch.StartNew();
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            sw.Stop();
            foreach (var d in diags.Where(x => x.IsError).Take(8)) _o.WriteLine("EMITERR: " + d.Message);
            Assert.False(diags.HasErrors(), "runner emit failed");
            _o.WriteLine("RUNNER_EMIT_MS=" + sw.ElapsedMilliseconds);
            WriteRuntimeConfig(work, "Runner");

            // 2) runner 编译全量语料 → B1' hex
            var corpusPath = Path.Combine(work, "corpus.co");
            var corpus = string.Join(Environment.NewLine, files.Select(f => File.ReadAllText(f))) + Environment.NewLine +
                "function Main(args: string[]): i32 { let h = Cocoa.CodeGen.IlDriver.BuildDllHex(args[0]) System.Console.WriteLine(\"B:\" + h) return 0 }\n";
            File.WriteAllText(corpusPath, corpus);
            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(corpusPath);
            using var pr = Process.Start(psi)!;
            var outTask = pr.StandardOutput.ReadToEndAsync();
            var errTask = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(900000))
            {
                try { pr.Kill(entireProcessTree: true); } catch { }
                pr.WaitForExit(5000);
                Assert.True(false, "runner 超时");
            }
            var so = outTask.Result; var se = errTask.Result;
            var rHex = so.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("R:"))?.Substring(2).Trim() ?? "";
            Assert.True(rHex.Length > 1000 && !rHex.StartsWith("ERR:"), "B1' hex: " + rHex.Substring(0, Math.Min(100, rHex.Length)));
            _o.WriteLine("B1_HEX_LEN=" + rHex.Length / 2);

            // 3) B1' 写盘 → in-process LoadFile + Invoke 编译简单源码
            var b1Path = Path.Combine(work, "B1.new.dll");
            File.WriteAllBytes(b1Path, SelfHostedEndToEndTests.HexToBytes(rHex));
            var b1Asm = TestAssemblyLoader.Load(b1Path);
            Assert.NotNull(b1Asm.EntryPoint);
            _o.WriteLine("B1_ENTRY=" + b1Asm.EntryPoint!.Name);

            var simpleSrc = "function Main(a: string[]): i32 { return 42 }\n";
            var orig = Console.Out;
            string invokedOut = "";
            try
            {
                using var w = new StringWriter();
                Console.SetOut(w);
                sw.Restart();
                var ret = b1Asm.EntryPoint!.Invoke(null, new object[] { new[] { simpleSrc } });
                sw.Stop();
                invokedOut = w.ToString();
                _o.WriteLine("INVOKE_MS=" + sw.ElapsedMilliseconds + " ret=" + ret);
            }
            finally { Console.SetOut(orig); }
            var bLine = invokedOut.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("B:")) ?? "";
            Assert.True(bLine.Length > 100 && !bLine.Substring(2).StartsWith("ERR:"),
                "invoke 编译失败: " + bLine.Substring(0, Math.Min(100, bLine.Length)));
            _o.WriteLine("STANDALONE OK: B1' 能 in-process 编译源码并产出 DLL");
        }

        private static void WriteRuntimeConfig(string dir, string name)
        {
            File.WriteAllText(Path.Combine(dir, name + ".runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");
        }
    }
}
