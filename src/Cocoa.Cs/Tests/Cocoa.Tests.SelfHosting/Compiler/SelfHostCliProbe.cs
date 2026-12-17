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
            // P1 self-host CLI: --help / list / new / list projects|references / clean
            var helpRes = RunCli(cliDll, work, "--help");
            Assert.Equal(0, helpRes.ExitCode);
            Assert.Contains("usage: cocoa <command> [options]", helpRes.StdOut);
            Assert.Contains("new [<template>]", helpRes.StdOut);
            Assert.Contains("list <templates|projects|references>", helpRes.StdOut);
            Assert.Contains("clean", helpRes.StdOut);

            var templatesRes = RunCli(cliDll, work, "list", "templates");
            Assert.Equal(0, templatesRes.ExitCode);
            Assert.Contains("Available templates:", templatesRes.StdOut);
            Assert.Contains("console", templatesRes.StdOut);
            Assert.Contains("library", templatesRes.StdOut);
            Assert.Contains("cocoa", templatesRes.StdOut);
            Assert.Contains("solution", templatesRes.StdOut);

            var newRes = RunCli(cliDll, work, "new", "console", "CliDemo");
            Assert.Equal(0, newRes.ExitCode);
            var demoDir = Path.Combine(work, "CliDemo");
            var demoProj = Path.Combine(demoDir, "CliDemo.coproj");
            var demoMain = Path.Combine(demoDir, "main.co");
            Assert.True(File.Exists(demoProj), "new console missing project file");
            Assert.True(File.Exists(demoMain), "new console missing main.co");
            var projText = File.ReadAllText(demoProj);
            Assert.Contains("<AssemblyName>CliDemo</AssemblyName>", projText);
            Assert.Contains("<TargetFramework>net48</TargetFramework>", projText);
            Assert.Contains("<OutputType>Executable</OutputType>", projText);
            Assert.Contains("<OutputPath>out</OutputPath>", projText);
            var mainText = File.ReadAllText(demoMain);
            Assert.Contains("//  _______", mainText);
            Assert.Contains("Hello from CliDemo!", mainText);
            Assert.Contains("Factorial", mainText);

            var libOut = Path.Combine(work, "LibOut");
            Assert.Equal(0, RunCli(cliDll, work, "new", "library", "-n", "LibDemo", "-o", libOut).ExitCode);
            var libProjText = File.ReadAllText(Path.Combine(libOut, "LibDemo.coproj"));
            Assert.Contains("<OutputType>Library</OutputType>", libProjText);
            Assert.DoesNotContain("<TargetFramework>", libProjText);
            Assert.Contains("class Greeter", File.ReadAllText(Path.Combine(libOut, "LibDemo.co")));

            var cocoaOut = Path.Combine(work, "CocoaOut");
            Assert.Equal(0, RunCli(cliDll, work, "new", "-t", "cocoa", "-n", "CocoaDemo", "-o", cocoaOut, "--dotnet-runtime", "net9.0").ExitCode);
            Assert.Contains("<OutputType>Cocoa</OutputType>", File.ReadAllText(Path.Combine(cocoaOut, "CocoaDemo.coproj")));
            Assert.Contains("function Add(", File.ReadAllText(Path.Combine(cocoaOut, "CocoaDemo.co")));

            var net9Out = Path.Combine(work, "Net9Demo");
            Assert.Equal(0, RunCli(cliDll, work, "new", "console", "Net9Demo", "-o", net9Out, "--dotnet-runtime", "net9.0").ExitCode);
            Assert.Contains("<TargetFramework>net9.0</TargetFramework>", File.ReadAllText(Path.Combine(net9Out, "Net9Demo.coproj")));

            Assert.Equal(0, RunCli(cliDll, work, "new", "solution", "SlnDemo").ExitCode);
            var slnDir = Path.Combine(work, "SlnDemo");
            var slnPath = Path.Combine(slnDir, "SlnDemo.cosln");
            var slnChildDir = Path.Combine(slnDir, "SlnDemo");
            var slnChildProj = Path.Combine(slnChildDir, "SlnDemo.coproj");
            Assert.True(File.Exists(slnPath), "new solution missing .cosln");
            Assert.True(File.Exists(Path.Combine(slnChildDir, "main.co")), "new solution missing project main.co");
            Assert.True(File.Exists(slnChildProj), "new solution missing nested project");
            Assert.Contains("SlnDemo/SlnDemo.coproj", File.ReadAllText(slnPath));
            Assert.Contains("<TargetFramework>net48</TargetFramework>", File.ReadAllText(slnChildProj));

            var slnProjList = RunCli(cliDll, work, "list", "projects", "-p", slnPath);
            Assert.Equal(0, slnProjList.ExitCode);
            Assert.Contains("SlnDemo/SlnDemo.coproj", slnProjList.StdOut);
            var dirProjList = RunCli(cliDll, work, "list", "projects", "-p", demoDir);
            Assert.Equal(0, dirProjList.ExitCode);
            Assert.Contains("CliDemo.coproj", dirProjList.StdOut);

            var refsNone = RunCli(cliDll, work, "list", "references", "-p", demoProj);
            Assert.Equal(0, refsNone.ExitCode);
            Assert.Contains("Project \"CliDemo\" references:", refsNone.StdOut);
            Assert.Contains("(none)", refsNone.StdOut);
            File.WriteAllText(demoProj, projText.Replace("</Project>", "  <Reference Include=\"MyLib\" />\n</Project>"));
            var refsOne = RunCli(cliDll, work, "list", "references", "-p", demoProj);
            Assert.Equal(0, refsOne.ExitCode);
            Assert.Contains("  MyLib", refsOne.StdOut);
            var slnRefs = RunCli(cliDll, work, "list", "references", "-p", slnPath);
            Assert.Equal(0, slnRefs.ExitCode);
            Assert.Contains("Project \"SlnDemo\" references:", slnRefs.StdOut);

            var badTemplate = RunCli(cliDll, work, "new", "-t", "unknown", "-n", "BadDemo");
            Assert.Equal(1, badTemplate.ExitCode);
            Assert.Contains("unknown template", badTemplate.StdOut);
            var dupNew = RunCli(cliDll, work, "new", "console", "CliDemo");
            Assert.Equal(1, dupNew.ExitCode);
            Assert.Contains("already exists", dupNew.StdOut);

            foreach (var sub in new[] { "obj", "out", "bin" })
            {
                Directory.CreateDirectory(Path.Combine(demoDir, sub));
                File.WriteAllText(Path.Combine(demoDir, sub, "marker.tmp"), "x");
            }

            var cleanRes = RunCli(cliDll, work, "clean", "-p", demoProj);
            Assert.Equal(0, cleanRes.ExitCode);
            Assert.False(Directory.Exists(Path.Combine(demoDir, "obj")), "clean left obj directory");
            Assert.False(Directory.Exists(Path.Combine(demoDir, "out")), "clean left output directory");
            Assert.False(Directory.Exists(Path.Combine(demoDir, "bin")), "clean left bin directory");
            Assert.True(File.Exists(demoProj), "clean deleted project file");

            foreach (var sub in new[] { "obj", "out", "bin" })
            {
                Directory.CreateDirectory(Path.Combine(slnChildDir, sub));
            }

            var cleanSln = RunCli(cliDll, work, "clean", "-p", slnPath);
            Assert.Equal(0, cleanSln.ExitCode);
            Assert.False(Directory.Exists(Path.Combine(slnChildDir, "obj")), "solution clean left obj directory");
            Assert.False(Directory.Exists(Path.Combine(slnChildDir, "out")), "solution clean left output directory");
            Assert.False(Directory.Exists(Path.Combine(slnChildDir, "bin")), "solution clean left bin directory");

            Directory.CreateDirectory(Path.Combine(demoDir, "bin"));
            var cleanDefault = RunCli(cliDll, demoDir, "clean");
            Assert.Equal(0, cleanDefault.ExitCode);
            Assert.False(Directory.Exists(Path.Combine(demoDir, "bin")), "default clean left bin directory");

            // P1 self-host BCL IO/path proof: compile and execute a snippet using the new File/Directory/Path facade calls.
            var bclProbeDir = Path.Combine(work, "bclprobe");
            Directory.CreateDirectory(bclProbeDir);
            var bclSrc = Path.Combine(bclProbeDir, "probe.co");
            File.WriteAllText(bclSrc,
                "using System\n" +
                "function Main(): void\n" +
                "{\n" +
                "    let root = Path.Combine(Directory.GetCurrentDirectory(), \"bcl_tmp\")\n" +
                "    Directory.CreateDirectory(root)\n" +
                "    let f = Path.Combine(root, \"sample.txt\")\n" +
                "    File.WriteAllText(f, \"hello\")\n" +
                "    if File.Exists(f) { Console.WriteLine(\"fileExists=ok\") }\n" +
                "    if Directory.Exists(root) { Console.WriteLine(\"dirExists=ok\") }\n" +
                "    let full = Path.GetFullPath(f)\n" +
                "    let dir = Path.GetDirectoryName(f)\n" +
                "    let name = Path.GetFileName(f)\n" +
                "    let stem = Path.GetFileNameWithoutExtension(f)\n" +
                "    let ext = Path.GetExtension(f)\n" +
                "    let files = Directory.GetFiles(root, \"*.txt\")\n" +
                "    Console.WriteLine(\"name=\" + name)\n" +
                "    Console.WriteLine(\"stem=\" + stem)\n" +
                "    Console.WriteLine(\"ext=\" + ext)\n" +
                "    if files.Length == 1 { Console.WriteLine(\"files=1\") }\n" +
                "    if full.Length > dir.Length { Console.WriteLine(\"fullPrefix=ok\") }\n" +
                "    if Directory.GetCurrentDirectory().Length > 0 { Console.WriteLine(\"cwd=ok\") }\n" +
                "    File.Delete(f)\n" +
                "    if !File.Exists(f) { Console.WriteLine(\"fileDeleted=ok\") }\n" +
                "    Directory.Delete(root, true)\n" +
                "    if !Directory.Exists(root) { Console.WriteLine(\"dirDeleted=ok\") }\n" +
                "}\n");
            var bclDll = Path.Combine(bclProbeDir, "probe.dll");
            var bclCompile = RunCli(cliDll, bclProbeDir, "compile", bclSrc, bclDll);
            Assert.Equal(0, bclCompile.ExitCode);
            Assert.True(File.Exists(bclDll), "BCL probe compile failed: " + bclCompile.StdOut + bclCompile.StdErr);
            Assert.True(File.Exists(Path.Combine(bclProbeDir, "probe.runtimeconfig.json")), "BCL probe runtimeconfig missing");
            var bclRun = RunDotnet(bclProbeDir, bclDll);
            Assert.Equal(0, bclRun.ExitCode);
            Assert.Contains("fileExists=ok", bclRun.StdOut);
            Assert.Contains("dirExists=ok", bclRun.StdOut);
            Assert.Contains("name=sample.txt", bclRun.StdOut);
            Assert.Contains("stem=sample", bclRun.StdOut);
            Assert.Contains("ext=.txt", bclRun.StdOut);
            Assert.Contains("files=1", bclRun.StdOut);
            Assert.Contains("fullPrefix=ok", bclRun.StdOut);
            Assert.Contains("cwd=ok", bclRun.StdOut);
            Assert.Contains("fileDeleted=ok", bclRun.StdOut);
            Assert.Contains("dirDeleted=ok", bclRun.StdOut);
        }

        private static (int ExitCode, string StdOut, string StdErr) RunCli(string cliDll, string workDir, params string[] args)
        {
            var all = new string[args.Length + 1];
            all[0] = cliDll;
            Array.Copy(args, 0, all, 1, args.Length);
            return RunDotnet(workDir, all);
        }

        private static (int ExitCode, string StdOut, string StdErr) RunDotnet(string workDir, params string[] args)
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using var pr = Process.Start(psi)!;
            var ot = pr.StandardOutput.ReadToEndAsync();
            var et = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(60000))
            {
                try { pr.Kill(true); } catch { }
                pr.WaitForExit(5000);
            }

            return (pr.ExitCode, ot.Result, et.Result);
        }
    }
}
