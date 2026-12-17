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
    public class SelfHostCliProbe
    {
        private readonly ITestOutputHelper _o;
        public SelfHostCliProbe(ITestOutputHelper o) { _o = o; }
        [Fact]
        public void Check()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var cliFile = Path.Combine(root!, "src", "Cocoa.Co", "Cli", "Main.co");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var fullSrc = string.Join("\n", files.Select(File.ReadAllText)) + "\n" + File.ReadAllText(cliFile) + "\n";
            var work = Path.Combine(Path.GetTempPath(), "shcli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse("using System\nfunction Main(args: string[]): i32\n{\n    let s = System.IO.File.ReadAllText(args[0])\n    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(s)\n    System.Console.WriteLine(\"R:\" + h)\n    return 0\n}\n"));
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(4)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");
            var mp = Path.Combine(work, "master.co"); File.WriteAllText(mp, fullSrc);
            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(mp);
            using var pr = Process.Start(psi)!;
            var ot = pr.StandardOutput.ReadToEndAsync(); var et = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(600000)) { try { pr.Kill(true); } catch { } pr.WaitForExit(5000); }
            var hex = ot.Result.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("R:"))?[2..].Trim() ?? "";
            if (!hex.StartsWith("4d5a")) { _o.WriteLine("CLI ERR: " + hex.Substring(0, Math.Min(150, hex.Length)) + " | stderr=" + et.Result.Substring(0, Math.Min(100, et.Result.Length))); Assert.True(false, "self-host CLI 编译失败"); }
            _o.WriteLine("CLI OK bytes=" + hex.Length / 2);

            // 落盘 cli.dll + runtimeconfig，独立运行其 compile 子命令编译一个简单源
            var cliDll = Path.Combine(work, "cli.dll");
            File.WriteAllBytes(cliDll, Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray());
            File.WriteAllText(Path.Combine(work, "cli.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var verPsi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            verPsi.ArgumentList.Add(cliDll); verPsi.ArgumentList.Add("--version");
            using var verPr = Process.Start(verPsi)!;
            var verOt = verPr.StandardOutput.ReadToEndAsync(); var verEt = verPr.StandardError.ReadToEndAsync();
            if (!verPr.WaitForExit(30000)) { try { verPr.Kill(true); } catch { } verPr.WaitForExit(5000); }
            Assert.Equal(0, verPr.ExitCode);
            var verOut = verOt.Result;
            Assert.Contains("_______", verOut);
            Assert.Contains("|_______|", verOut);
            Assert.Contains("Cocoa " + CocoaBranding.Version, verOut);

            var simple = Path.Combine(work, "simple.co"); File.WriteAllText(simple, "function Main(): i32 { let x = 1 return x }\n");
            var outDll = Path.Combine(work, "out.dll");
            var psi2 = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(cliDll); psi2.ArgumentList.Add("compile"); psi2.ArgumentList.Add(simple); psi2.ArgumentList.Add(outDll);
            using var pr2 = Process.Start(psi2)!;
            var ot2 = pr2.StandardOutput.ReadToEndAsync(); var et2 = pr2.StandardError.ReadToEndAsync();
            if (!pr2.WaitForExit(180000)) { try { pr2.Kill(true); } catch { } pr2.WaitForExit(5000); }
            var so2 = ot2.Result; var se2 = et2.Result;
            _o.WriteLine("cli compile exit=" + pr2.ExitCode + " out=" + so2.Substring(0, Math.Min(120, so2.Length)).Replace("\n", "\\n") + " err=" + se2.Substring(0, Math.Min(200, se2.Length)).Replace("\n", "\\n"));
            Assert.True(File.Exists(outDll) && new FileInfo(outDll).Length > 100, "cli compile 未产出有效 out.dll");

            // 3) 彻底脱离 Cs 前端的 fixpoint：cli.dll（self-host 编译器）compile 全量语料 master.co
            //    → cli2.dll，验证 cli2 字节 == cli（自举闭环，无需任何 Cs 前端参与）
            var cli2Dll = Path.Combine(work, "cli2.dll");
            var psi3 = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi3.ArgumentList.Add(cliDll); psi3.ArgumentList.Add("compile"); psi3.ArgumentList.Add(mp); psi3.ArgumentList.Add(cli2Dll);
            using var pr3 = Process.Start(psi3)!;
            var ot3 = pr3.StandardOutput.ReadToEndAsync(); var et3 = pr3.StandardError.ReadToEndAsync();
            if (!pr3.WaitForExit(600000)) { try { pr3.Kill(true); } catch { } pr3.WaitForExit(5000); }
            var so3 = ot3.Result; var se3 = et3.Result;
            _o.WriteLine("cli bootstrap exit=" + pr3.ExitCode + " out=" + so3.Substring(0, Math.Min(100, so3.Length)).Replace("\n", "\\n") + " err=" + se3.Substring(0, Math.Min(200, se3.Length)).Replace("\n", "\\n"));
            Assert.True(File.Exists(cli2Dll), "CLI 自举未产出 cli2.dll: " + se3.Substring(0, Math.Min(200, se3.Length)));
            var b1b = File.ReadAllBytes(cliDll); var b2b = File.ReadAllBytes(cli2Dll);
            _o.WriteLine("CLI BOOTSTRAP FIXPOINT: cli=" + b1b.Length + " cli2=" + b2b.Length + " equal=" + b1b.SequenceEqual(b2b));
            Assert.True(b1b.SequenceEqual(b2b), "CLI 自举字节不一致（cli != cli2）");
        }
    }
}
