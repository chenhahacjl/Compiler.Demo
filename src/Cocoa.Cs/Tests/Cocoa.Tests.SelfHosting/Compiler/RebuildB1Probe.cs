using System;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class RebuildB1Probe
    {
        private readonly ITestOutputHelper _o;
        public RebuildB1Probe(ITestOutputHelper o) { _o = o; }
        [Fact]
        public void Rebuild()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var files = Directory.GetFiles(Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var master = string.Join("\n", files.Select(File.ReadAllText)) + "\n" +
                "function Main(args: string[]): i32 { let h = Cocoa.CodeGen.IlDriver.BuildDllHex(args[0]) System.Console.WriteLine(\"B2:\" + h) return 0 }\n";
            var work = Path.Combine(Path.GetTempPath(), "rebuild-b1-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse("using System\nfunction Main(args: string[]): i32\n{\n    let s = System.IO.File.ReadAllText(args[0])\n    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(s)\n    System.Console.WriteLine(\"R:\" + h)\n    return 0\n}\n"));
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(5)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");
            var masterPath = Path.Combine(work, "master.co");
            File.WriteAllText(masterPath, master);
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(masterPath);
            using var pr = System.Diagnostics.Process.Start(psi)!;
            var ot = pr.StandardOutput.ReadToEndAsync(); var et = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(900000)) { try { pr.Kill(true); } catch { } pr.WaitForExit(5000); Assert.True(false, "TIMEOUT"); }
            var hex = ot.Result.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("R:"))?[2..].Trim() ?? "";
            Assert.True(hex.StartsWith("4d5a"), "no B1: " + hex.Substring(0, Math.Min(400, hex.Length))
                + " | stdout=" + ot.Result.Substring(0, Math.Min(400, ot.Result.Length))
                + " | stderr=" + et.Result.Substring(0, Math.Min(800, et.Result.Length)));
            var bytes = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
            // 固定路径（FixpointProbe 会读取）——整套测试并行/串行混跑时可能被其他用例的子进程
            // 短暂占用（IOException: 文件正由另一进程使用），故重试若干次。
            var b1Path = Path.Combine(Path.GetTempPath(), "B1.final.dll");
            IOException? locked = null;
            for (var attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    File.WriteAllBytes(b1Path, bytes);
                    locked = null;
                    break;
                }
                catch (IOException ex)
                {
                    locked = ex;
                    System.Threading.Thread.Sleep(250);
                }
            }

            Assert.True(locked == null, "cannot write B1.final.dll: " + locked?.Message);
            _o.WriteLine("saved B1.final.dll bytes=" + bytes.Length);
        }
    }
}
