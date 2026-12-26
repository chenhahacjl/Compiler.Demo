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

            // P1 slice-5: string(char(...))/string(bool expr)/string(s[i]) 装箱类型回归。
            var convSrc = Path.Combine(work, "strconv.co");
            File.WriteAllText(convSrc,
                "using System\n" +
                "function Main(): i32\n{\n" +
                "    let s = \"xyz\"\n" +
                "    Console.WriteLine(\"A=\" + string(char(65)))\n" +
                "    Console.WriteLine(\"B=\" + string('B'))\n" +
                "    Console.WriteLine(\"C=\" + string(s[0]))\n" +
                "    Console.WriteLine(\"D=\" + string(1 == 1))\n" +
                "    return 0\n}\n");
            var convDll = Path.Combine(work, "strconv.dll");
            var convRes = RunCli(cliDll, work, "compile", convSrc, convDll);
            Assert.True(convRes.ExitCode == 0, "strconv compile failed: " + convRes.StdOut + convRes.StdErr);
            File.WriteAllText(Path.Combine(work, "strconv.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var convRun = RunDotnet(work, convDll);
            Assert.Equal(0, convRun.ExitCode);
            Assert.Contains("A=A", convRun.StdOut);
            Assert.Contains("B=B", convRun.StdOut);
            Assert.Contains("C=x", convRun.StdOut);
            Assert.Contains("D=True", convRun.StdOut);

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

            // P1 self-host CLI build: .coproj/.cosln, SDK auto-loading, references, recursive globs, Content copy.
            var buildHelp = RunCli(cliDll, work, "build", "--help");
            Assert.Equal(0, buildHelp.ExitCode);
            Assert.Contains("usage: cocoa build", buildHelp.StdOut);
            Assert.Contains("--dotnet-runtime", buildHelp.StdOut);

            Assert.Equal(0, RunCli(cliDll, work, "new", "console", "BuildDemo", "--dotnet-runtime", "net9.0").ExitCode);
            var buildDemoDir = Path.Combine(work, "BuildDemo");
            var buildDemoProj = Path.Combine(buildDemoDir, "BuildDemo.coproj");
            var buildDemoRes = RunCli(cliDll, work, "build", buildDemoProj);
            Assert.True(buildDemoRes.ExitCode == 0, "build console failed: " + buildDemoRes.StdOut + buildDemoRes.StdErr);
            var buildDemoExe = Path.Combine(buildDemoDir, "out", "BuildDemo.exe");
            Assert.True(File.Exists(buildDemoExe), "console output missing: " + buildDemoRes.StdOut);
            Assert.Equal(buildDemoExe, buildDemoRes.StdOut.Trim());
            Assert.True(File.Exists(Path.Combine(buildDemoDir, "out", "BuildDemo.runtimeconfig.json")), "runtimeconfig missing");
            var buildDemoRun = RunDotnet(work, buildDemoExe);
            Assert.True(buildDemoRun.ExitCode == 0, "built console run failed: " + buildDemoRun.StdOut + buildDemoRun.StdErr);
            Assert.Contains("Hello from BuildDemo!", buildDemoRun.StdOut);
            Assert.Contains("5 -> 120", buildDemoRun.StdOut);

            Assert.Equal(0, RunCli(cliDll, work, "new", "library", "BuildLib").ExitCode);
            var buildLibDir = Path.Combine(work, "BuildLib");
            var buildLibRes = RunCli(cliDll, work, "build", Path.Combine(buildLibDir, "BuildLib.coproj"));
            Assert.True(buildLibRes.ExitCode == 0, "build library failed: " + buildLibRes.StdOut + buildLibRes.StdErr);
            var buildLibOut = Path.Combine(buildLibDir, "out", "BuildLib.dll");
            Assert.True(File.Exists(buildLibOut), "library output missing: " + buildLibRes.StdOut);
            Assert.Equal(buildLibOut, buildLibRes.StdOut.Trim());

            Assert.Equal(0, RunCli(cliDll, work, "new", "solution", "BuildSln").ExitCode);
            var buildSlnPath = Path.Combine(work, "BuildSln", "BuildSln.cosln");
            var buildSlnRes = RunCli(cliDll, work, "build", buildSlnPath, "--dotnet-runtime", "net9.0");
            Assert.True(buildSlnRes.ExitCode == 0, "build solution failed: " + buildSlnRes.StdOut + buildSlnRes.StdErr);
            var buildSlnExe = Path.Combine(work, "BuildSln", "BuildSln", "out", "BuildSln.exe");
            Assert.True(File.Exists(buildSlnExe), "solution output missing: " + buildSlnRes.StdOut);
            var buildSlnRun = RunDotnet(work, buildSlnExe);
            Assert.Equal(0, buildSlnRun.ExitCode);
            Assert.Contains("Hello from BuildSln!", buildSlnRun.StdOut);

            var recDir = Path.Combine(work, "BuildRec");
            Directory.CreateDirectory(Path.Combine(recDir, "sub"));
            Directory.CreateDirectory(Path.Combine(recDir, "content"));
            var sharedDir = Path.Combine(work, "shared");
            Directory.CreateDirectory(sharedDir);
            File.WriteAllText(Path.Combine(recDir, "sub", "helper.co"), "function Triple(x: i32): i32 { return x * 3 }\n");
            File.WriteAllText(Path.Combine(recDir, "content", "msg.txt"), "content-ok");
            File.WriteAllText(Path.Combine(sharedDir, "extra.txt"), "extra-ok");
            File.WriteAllText(Path.Combine(recDir, "main.co"),
                "using System\nfunction Main(): i32\n{\n    Console.WriteLine(\"triple=\" + Triple(14).ToString())\n    return 0\n}\n");
            var recProj = Path.Combine(recDir, "BuildRec.coproj");
            File.WriteAllText(recProj,
                "<Project Version=\"1\">\n" +
                "  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>BuildRec</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Target\">\n    <Platform>anycpu</Platform>\n    <TargetFramework>net9.0</TargetFramework>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Executable</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"**/*.co\" />\n  </ItemGroup>\n" +
                "  <ItemGroup>\n    <Content Include=\"content\\msg.txt\" CopyToOutput=\"true\" />\n    <Content Include=\"..\\shared\\extra.txt\" CopyToOutput=\"true\" />\n  </ItemGroup>\n" +
                "</Project>\n");
            var recRes = RunCli(cliDll, work, "build", recProj, "--release");
            Assert.True(recRes.ExitCode == 0, "build recursive failed: " + recRes.StdOut + recRes.StdErr);
            var recOutDir = Path.Combine(recDir, "bin", "Release", "managed", "net9.0");
            Assert.Equal(Path.Combine(recOutDir, "BuildRec.exe"), recRes.StdOut.Trim());
            Assert.True(File.Exists(Path.Combine(recOutDir, "BuildRec.runtimeconfig.json")), "net9 release output missing runtimeconfig");
            Assert.True(File.Exists(Path.Combine(recOutDir, "content", "msg.txt")), "content copy missing");
            Assert.Equal("extra-ok", File.ReadAllText(Path.Combine(recOutDir, "extra.txt")));
            var recRun = RunDotnet(work, Path.Combine(recOutDir, "BuildRec.exe"));
            Assert.Equal(0, recRun.ExitCode);
            Assert.Contains("triple=42", recRun.StdOut);

            var customOut = Path.Combine(work, "custom", "Custom.exe");
            var customRes = RunCli(cliDll, work, "build", "-p", recProj, "-o", customOut);
            Assert.True(customRes.ExitCode == 0, "build -o failed: " + customRes.StdOut + customRes.StdErr);
            Assert.Equal(customOut, customRes.StdOut.Trim());
            Assert.True(File.Exists(customOut), "build -o output missing");
            Assert.True(File.Exists(Path.Combine(work, "custom", "Custom.runtimeconfig.json")), "build -o runtimeconfig missing");
            var customRun = RunDotnet(work, customOut);
            Assert.Equal(0, customRun.ExitCode);
            Assert.Contains("triple=42", customRun.StdOut);

            // SDK source auto-loading + bare Reference resolution through upward lib/System.Core.coa discovery.
            var sdkRoot = Path.Combine(root!, "src", "Cocoa.SDK");
            var libsCoa = Path.Combine(root!, "src", "Cocoa.Cs", "libs", "System.Core.coa");
            var sdkCase = Path.Combine(work, "SdkCase");
            var sdkCaseApp = Path.Combine(sdkCase, "app");
            Directory.CreateDirectory(sdkCaseApp);
            Directory.CreateDirectory(Path.Combine(sdkCase, "lib"));
            File.Copy(libsCoa, Path.Combine(sdkCase, "lib", "System.Core.coa"), overwrite: true);
            File.WriteAllText(Path.Combine(sdkCaseApp, "main.co"),
                "using System\n" +
                "using System.Collections.Generic\n" +
                "function Main(): i32\n{\n" +
                "    let xs = new List<i32>()\n    xs.Add(10)\n    xs.Add(20)\n    xs.Add(12)\n" +
                "    var sum = 0\n    foreach (var x in xs) { sum = sum + x }\n" +
                "    Console.WriteLine(\"sum=\" + sum.ToString())\n    return 0\n}\n");
            var sdkProj = Path.Combine(sdkCaseApp, "SdkCase.coproj");
            File.WriteAllText(sdkProj,
                "<Project Version=\"1\">\n" +
                "  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>SdkCase</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Target\">\n    <Platform>anycpu</Platform>\n    <TargetFramework>net9.0</TargetFramework>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Executable</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n    <Reference Include=\"System.Core\" />\n  </ItemGroup>\n" +
                "</Project>\n");
            var sdkRes = RunCli(cliDll, work, "build", "-p", sdkProj, "--sdk", sdkRoot);
            Assert.True(sdkRes.ExitCode == 0, "build sdk auto-load failed: " + sdkRes.StdOut + sdkRes.StdErr);
            var sdkExe = Path.Combine(sdkCaseApp, "bin", "Debug", "managed", "net9.0", "SdkCase.exe");
            Assert.True(File.Exists(sdkExe), "sdk output missing: " + sdkRes.StdOut);
            var sdkRun = RunDotnet(work, sdkExe);
            Assert.Equal(0, sdkRun.ExitCode);
            Assert.Contains("sum=42", sdkRun.StdOut);

            var badRefDir = Path.Combine(work, "BadRef");
            Directory.CreateDirectory(badRefDir);
            File.WriteAllText(Path.Combine(badRefDir, "main.co"), "function Main(): i32 { return 0 }\n");
            var badRefProj = Path.Combine(badRefDir, "BadRef.coproj");
            File.WriteAllText(badRefProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>BadRef</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Target\">\n    <TargetFramework>net9.0</TargetFramework>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Executable</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n    <Reference Include=\"Missing.dll\" />\n  </ItemGroup>\n</Project>\n");
            var badRefRes = RunCli(cliDll, work, "build", badRefProj);
            Assert.Equal(1, badRefRes.ExitCode);
            Assert.Contains("doesn't exist", badRefRes.StdOut);
            // P1 slice-3: OutputType=Cocoa 自产 .coa（含顶层 (source ...) 负载 + checksum）。
            var cocoaOutTypeProj = Path.Combine(badRefDir, "CocoaOut.coproj");
            File.WriteAllText(cocoaOutTypeProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>CocoaOut</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Cocoa</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"main.co\" />\n  </ItemGroup>\n</Project>\n");
            var cocoaOutRes = RunCli(cliDll, work, "build", cocoaOutTypeProj);
            Assert.True(cocoaOutRes.ExitCode == 0, "build cocoa failed: " + cocoaOutRes.StdOut + cocoaOutRes.StdErr);
            var cocoaOutCoa = Path.Combine(badRefDir, "bin", "Debug", "CocoaOut.coa");
            Assert.True(File.Exists(cocoaOutCoa), "cocoa output missing: " + cocoaOutRes.StdOut);
            Assert.Equal(cocoaOutCoa, cocoaOutRes.StdOut.Trim());
            var cocoaOutText = File.ReadAllText(cocoaOutCoa);
            Assert.Contains("(source function\\sMain", cocoaOutText);
            Assert.Contains("(checksum sha256:", cocoaOutText);
            var checksumMarker = "(checksum sha256:";
            var checksumIdx = cocoaOutText.LastIndexOf(checksumMarker, StringComparison.Ordinal);
            Assert.True(checksumIdx > 0, "checksum marker missing");
            var checksumPayload = cocoaOutText.Substring(0, checksumIdx);
            var expectedChecksum = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(checksumPayload))).ToLowerInvariant();
            Assert.Equal(64, expectedChecksum.Length);
            Assert.Contains("(checksum sha256:" + expectedChecksum + ")", cocoaOutText);

            // A4: cross-library body linking — a Cocoa library .coa (payload) consumed by an executable
            // via <Reference>; the .co body source is injected into the consumer's library box.
            var libaDir = Path.Combine(work, "liba");
            Directory.CreateDirectory(libaDir);
            File.WriteAllText(Path.Combine(libaDir, "liba.co"),
                "namespace LibA\n{\n    public static class Calc\n    {\n" +
                "        public static function Add(a: i32, b: i32): i32 { return a + b }\n" +
                "        public static function Triple(a: i32): i32 { return a * 3 }\n" +
                "    }\n}\n");
            var libaProj = Path.Combine(libaDir, "liba.coproj");
            File.WriteAllText(libaProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>liba</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Cocoa</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"liba.co\" />\n  </ItemGroup>\n</Project>\n");
            var libaRes = RunCli(cliDll, work, "build", libaProj);
            Assert.True(libaRes.ExitCode == 0, "build liba failed: " + libaRes.StdOut + libaRes.StdErr);
            var libaCoa = Path.Combine(libaDir, "bin", "Debug", "liba.coa");
            Assert.True(File.Exists(libaCoa), "liba.coa missing: " + libaRes.StdOut);
            Assert.Contains("(source namespace\\sLibA", File.ReadAllText(libaCoa));

            var consumerDir = Path.Combine(work, "consumer");
            Directory.CreateDirectory(consumerDir);
            File.WriteAllText(Path.Combine(consumerDir, "main.co"),
                "using System\nusing LibA\nfunction Main(): i32\n{\n" +
                "    let r = Calc.Add(20, 22)\n" +
                "    Console.WriteLine(\"r=\" + r.ToString())\n" +
                "    return 0\n}\n");
            var consumerProj = Path.Combine(consumerDir, "consumer.coproj");
            File.WriteAllText(consumerProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>consumer</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Target\">\n    <Platform>anycpu</Platform>\n    <TargetFramework>net9.0</TargetFramework>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Executable</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n    <Reference Include=\"..\\liba\\bin\\Debug\\liba.coa\" />\n    <Reference Include=\"System.Core\" />\n  </ItemGroup>\n</Project>\n");
            var consumerRes = RunCli(cliDll, work, "build", "-p", consumerProj, "--sdk", sdkRoot);
            Assert.True(consumerRes.ExitCode == 0, "build consumer failed: " + consumerRes.StdOut + consumerRes.StdErr);
            var consumerExe = Path.Combine(consumerDir, "bin", "Debug", "managed", "net9.0", "consumer.exe");
            Assert.True(File.Exists(consumerExe), "consumer.exe missing: " + consumerRes.StdOut);
            var consumerRun = RunDotnet(work, consumerExe);
            Assert.Equal(0, consumerRun.ExitCode);
            Assert.Contains("r=42", consumerRun.StdOut);

            var noProjRes = RunCli(cliDll, work, "build");
            Assert.Equal(1, noProjRes.ExitCode);
            Assert.Contains("need a project file", noProjRes.StdOut);
            var badExtRes = RunCli(cliDll, work, "build", Path.Combine(badRefDir, "main.co"));
            Assert.Equal(1, badExtRes.ExitCode);
            Assert.Contains("is not a .coproj or .cosln file", badExtRes.StdOut);
            var nativeRes = RunCli(cliDll, work, "build", badRefProj, "-b", "native");
            Assert.Equal(1, nativeRes.ExitCode);
            Assert.Contains("native backend is not supported", nativeRes.StdOut);
            var conflictRes = RunCli(cliDll, work, "build", badRefProj, "--debug", "--release");
            Assert.Equal(1, conflictRes.ExitCode);
            Assert.Contains("cannot specify both --debug and --release", conflictRes.StdOut);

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
                "    let sub = Path.Combine(root, \"sub\")\n" +
                "    Directory.CreateDirectory(sub)\n" +
                "    let f2 = Path.Combine(sub, \"copy.txt\")\n" +
                "    File.WriteAllText(f2, \"copied\")\n" +
                "    let dirs = Directory.GetDirectories(root)\n" +
                "    if dirs.Length == 1 { Console.WriteLine(\"dirs=1\") }\n" +
                "    let dst = Path.Combine(root, \"copy.txt\")\n" +
                "    File.Copy(f2, dst)\n" +
                "    if File.Exists(dst) { Console.WriteLine(\"copy=ok\") }\n" +
                "    let raw = File.ReadAllBytes(dst)\n" +
                "    if raw.Length == 6 { Console.WriteLine(\"bytes=6\") }\n" +
                "    let envs = Environment.GetEnvironmentVariable(\"PATH\")\n" +
                "    if envs == null { Console.WriteLine(\"env=missing\") } else { if envs.Length > 0 { Console.WriteLine(\"env=ok\") } }\n" +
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
            Assert.Contains("dirs=1", bclRun.StdOut);
            Assert.Contains("copy=ok", bclRun.StdOut);
            Assert.Contains("bytes=6", bclRun.StdOut);
            Assert.Contains("env=ok", bclRun.StdOut);

            // P1 slice-4: add/remove reference (line-based .coproj edit) + inspect (.coa structure dump).
            var refHelp = RunCli(cliDll, work, "add", "reference", "--help");
            Assert.Equal(0, refHelp.ExitCode);
            Assert.Contains("usage: cocoa add reference", refHelp.StdOut);
            Assert.Contains("usage: cocoa remove reference", RunCli(cliDll, work, "remove", "reference", "--help").StdOut);
            Assert.Contains("usage: cocoa inspect <file.coa>", RunCli(cliDll, work, "inspect", "--help").StdOut);

            // refcase: app (console) + lib (library) sibling; add/remove reference with relative normalization + dedup.
            var refCase = Path.Combine(work, "refcase");
            var refCaseApp = Path.Combine(refCase, "app");
            Directory.CreateDirectory(refCaseApp);
            Directory.CreateDirectory(Path.Combine(refCase, "lib"));
            File.WriteAllText(Path.Combine(refCaseApp, "main.co"), "function Main(): i32 { return 0 }\n");
            File.WriteAllText(Path.Combine(refCase, "lib", "lib.co"), "function LibFn(): i32 { return 1 }\n");
            var refAppProj = Path.Combine(refCaseApp, "app.coproj");
            File.WriteAllText(refAppProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>app</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Executable</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n  </ItemGroup>\n</Project>\n");
            var refLibProj = Path.Combine(refCase, "lib", "lib.coproj");
            File.WriteAllText(refLibProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>lib</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Library</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n  </ItemGroup>\n</Project>\n");

            // default resolution: run in app dir (single .coproj) with a sibling-relative path.
            var addDefault = RunCli(cliDll, refCaseApp, "add", "reference", "../lib/lib.coproj");
            Assert.Equal(0, addDefault.ExitCode);
            Assert.Contains("Added reference '../lib/lib.coproj'", addDefault.StdOut);
            var refAppText = File.ReadAllText(refAppProj);
            Assert.Contains("<Reference Include=\"../lib/lib.coproj\" />", refAppText);
            Assert.Contains("<Source Include=\"*.co\" />", refAppText); // formatting preserved

            // dedup: same normalized value via absolute path.
            var addDup = RunCli(cliDll, refCase, "add", "reference", "-p", refAppProj, refLibProj);
            Assert.Equal(0, addDup.ExitCode);
            Assert.Contains("already present", addDup.StdOut);

            // bare-name add.
            var addBare = RunCli(cliDll, refCase, "add", "reference", "-p", refAppProj, "SiblingLib");
            Assert.Equal(0, addBare.ExitCode);
            Assert.Contains("Added reference 'SiblingLib'", addBare.StdOut);
            Assert.Contains("<Reference Include=\"SiblingLib\" />", File.ReadAllText(refAppProj));

            // remove the bare + the lib reference.
            var removeBare = RunCli(cliDll, refCase, "remove", "reference", "-p", refAppProj, "SiblingLib");
            Assert.Equal(0, removeBare.ExitCode);
            Assert.Contains("Removed reference 'SiblingLib'", removeBare.StdOut);
            Assert.DoesNotContain("SiblingLib", File.ReadAllText(refAppProj));
            var removeLib = RunCli(cliDll, refCase, "remove", "reference", "-p", refAppProj, refLibProj);
            Assert.Equal(0, removeLib.ExitCode);
            Assert.Contains("Removed reference '../lib/lib.coproj'", removeLib.StdOut);
            Assert.DoesNotContain("<Reference", File.ReadAllText(refAppProj));

            // error branches.
            var removeMissing = RunCli(cliDll, refCase, "remove", "reference", "-p", refAppProj, "NoSuch");
            Assert.Equal(1, removeMissing.ExitCode);
            Assert.Contains("was not found", removeMissing.StdOut);
            var refBadVerb = RunCli(cliDll, refCase, "add", "foo");
            Assert.Equal(1, refBadVerb.ExitCode);
            Assert.Contains("unknown command", refBadVerb.StdOut);
            var refMissingProj = RunCli(cliDll, refCase, "add", "reference", "-p", "NoSuch.coproj", "X");
            Assert.Equal(1, refMissingProj.ExitCode);
            Assert.Contains("doesn't exist", refMissingProj.StdOut);
            var refBadExt = RunCli(cliDll, refCase, "add", "reference", "-p", Path.Combine(refCaseApp, "main.co"), "X");
            Assert.Equal(1, refBadExt.ExitCode);
            Assert.Contains("is not a .coproj file", refBadExt.StdOut);
            var refNoProj = RunCli(cliDll, work, "add", "reference", "X");
            Assert.Equal(1, refNoProj.ExitCode);
            Assert.Contains("no project file found", refNoProj.StdOut);

            // inspect: build a cocoa .coa and dump structure.
            var inspectDir = Path.Combine(refCase, "cocoalib");
            Directory.CreateDirectory(inspectDir);
            File.WriteAllText(Path.Combine(inspectDir, "cocoalib.co"),
                "namespace CocoLib\n{\n    function Twice(x: i32): i32 { return x * 2 }\n}\n");
            var inspectProj = Path.Combine(inspectDir, "cocoalib.coproj");
            File.WriteAllText(inspectProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>cocoalib</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Cocoa</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n  </ItemGroup>\n</Project>\n");
            var inspectBuild = RunCli(cliDll, work, "build", inspectProj);
            Assert.True(inspectBuild.ExitCode == 0, "inspect build failed: " + inspectBuild.StdOut + inspectBuild.StdErr);
            var inspectCoa = Path.Combine(inspectDir, "bin", "Debug", "cocoalib.coa");
            Assert.True(File.Exists(inspectCoa), "inspect .coa missing: " + inspectBuild.StdOut);
            var inspectRes = RunCli(cliDll, work, "inspect", inspectCoa);
            Assert.Equal(0, inspectRes.ExitCode);
            Assert.Contains("// cocoa inspect", inspectRes.StdOut);
            Assert.Contains("magic     : COCOA", inspectRes.StdOut);
            Assert.Contains("symbols   : yes", inspectRes.StdOut);
            Assert.Contains("bodies    : yes", inspectRes.StdOut);
            Assert.Contains("manifest  : yes", inspectRes.StdOut);
            Assert.Contains("branding  : yes", inspectRes.StdOut);
            var inspectText = File.ReadAllText(inspectCoa);
            var inspectChecksumIdx = inspectText.LastIndexOf(checksumMarker, StringComparison.Ordinal);
            Assert.True(inspectChecksumIdx > 0, "inspect checksum marker missing");
            var inspectChecksum = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(inspectText.Substring(0, inspectChecksumIdx)))).ToLowerInvariant();
            Assert.Contains("(checksum sha256:" + inspectChecksum + ")", inspectText);
            Assert.Contains("source    : ", inspectRes.StdOut);
            Assert.Contains("checksum  : sha256:" + inspectChecksum, inspectRes.StdOut);
            Assert.Contains("== symbol signatures ==", inspectRes.StdOut);
            Assert.Contains("fn:cocoalib!Twice", inspectRes.StdOut);

            // inspect error branches.
            var inspectNoArg = RunCli(cliDll, work, "inspect");
            Assert.Equal(1, inspectNoArg.ExitCode);
            Assert.Contains("need a .coa file", inspectNoArg.StdOut);
            var inspectMissing = RunCli(cliDll, work, "inspect", "NoSuch.coa");
            Assert.Equal(1, inspectMissing.ExitCode);
            Assert.Contains("doesn't exist", inspectMissing.StdOut);
            var notCoa = Path.Combine(refCase, "notcoa.txt");
            File.WriteAllText(notCoa, "not a coa\n");
            var notCoaRes = RunCli(cliDll, work, "inspect", notCoa);
            Assert.Equal(1, notCoaRes.ExitCode);
            Assert.Contains("is not a .coa assembly", notCoaRes.StdOut);

            // P1 slice-6: timestamp incremental cache (build up-to-date / rebuild / --no-incremental / touch / delete).
            var incDir = Path.Combine(work, "incproj");
            Directory.CreateDirectory(incDir);
            File.WriteAllText(Path.Combine(incDir, "main.co"),
                "using System\nfunction Main(): i32\n{\n    let a = 1 + 1\n    Console.WriteLine(\"inc=\" + a.ToString())\n    return 0\n}\n");
            var incProj = Path.Combine(incDir, "incproj.coproj");
            File.WriteAllText(incProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>incproj</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Target\">\n    <TargetFramework>net9.0</TargetFramework>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Executable</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n  </ItemGroup>\n</Project>\n");
            var incExe = Path.Combine(incDir, "bin", "Debug", "managed", "net9.0", "incproj.exe");
            // 首次构建 → 产物出现。
            var incFirst = RunCli(cliDll, work, "build", incProj);
            Assert.True(incFirst.ExitCode == 0, "inc first build failed: " + incFirst.StdOut + incFirst.StdErr);
            Assert.True(File.Exists(incExe), "inc first build missing output: " + incFirst.StdOut);
            var incMtime0 = File.GetLastWriteTimeUtc(incExe);
            // 无改动再构建 → "is up to date" 且产物时间戳不变。
            var incNoop = RunCli(cliDll, work, "build", incProj);
            Assert.Equal(0, incNoop.ExitCode);
            Assert.Contains("is up to date", incNoop.StdOut);
            Assert.Equal(incMtime0, File.GetLastWriteTimeUtc(incExe));
            // 触摸源文件 → 重编（时间戳前进）。
            File.WriteAllText(Path.Combine(incDir, "main.co"),
                "using System\nfunction Main(): i32\n{\n    let a = 2 + 2\n    Console.WriteLine(\"inc=\" + a.ToString())\n    return 0\n}\n");
            var incRebuild = RunCli(cliDll, work, "build", incProj);
            Assert.Equal(0, incRebuild.ExitCode);
            Assert.DoesNotContain("is up to date", incRebuild.StdOut);
            Assert.Contains(incExe, incRebuild.StdOut.Trim());
            Assert.True(File.GetLastWriteTimeUtc(incExe) > incMtime0, "inc rebuild did not advance output mtime");
            // --no-incremental 强制重编（即使产物最新）。
            var incNoInc = RunCli(cliDll, work, "build", incProj, "--no-incremental");
            Assert.Equal(0, incNoInc.ExitCode);
            Assert.DoesNotContain("is up to date", incNoInc.StdOut);
            // 删除产物 → 重编。
            File.Delete(incExe);
            var incDeleted = RunCli(cliDll, work, "build", incProj);
            Assert.Equal(0, incDeleted.ExitCode);
            Assert.True(File.Exists(incExe), "inc delete did not rebuild output");
            Assert.DoesNotContain("is up to date", incDeleted.StdOut);
            // 缺失输入（源被删）→ 不短路（重编路径；无源文件则报错而非 up-to-date）。
            var incSrc = Path.Combine(incDir, "main.co");
            var incSrcBak = Path.Combine(work, "inc-main-bak.co");
            File.Move(incSrc, incSrcBak);
            var incMissingInput = RunCli(cliDll, work, "build", incProj);
            Assert.Equal(1, incMissingInput.ExitCode);
            Assert.DoesNotContain("is up to date", incMissingInput.StdOut);
            File.Move(incSrcBak, incSrc);
            // 无改动再构建 → 回到 up to date。
            Assert.Contains("is up to date", RunCli(cliDll, work, "build", incProj).StdOut);
            // 运行产物（net9 runtimeconfig 保证 dotnet 启动）。
            var incRun = RunDotnet(work, incExe);
            Assert.Equal(0, incRun.ExitCode);
            Assert.Contains("inc=4", incRun.StdOut);

            // P1 slice-6: dump（.coa 可读大纲）happy + error branches。
            var dumpBuild = RunCli(cliDll, work, "build", inspectProj);
            Assert.True(dumpBuild.ExitCode == 0, "dump build failed: " + dumpBuild.StdOut + dumpBuild.StdErr);
            var dumpRes = RunCli(cliDll, work, "dump", inspectCoa);
            Assert.Equal(0, dumpRes.ExitCode);
            Assert.Contains("// cocoa dump", dumpRes.StdOut);
            Assert.Contains("requires  : any", dumpRes.StdOut);
            Assert.Contains("namespaces: ", dumpRes.StdOut);
            Assert.Contains("== functions ==", dumpRes.StdOut);
            Assert.Contains("== bodies ==", dumpRes.StdOut);
            Assert.Contains("body block(s)", dumpRes.StdOut);
            var dumpHelp = RunCli(cliDll, work, "dump", "--help");
            Assert.Equal(0, dumpHelp.ExitCode);
            Assert.Contains("usage: cocoa dump <file.coa>", dumpHelp.StdOut);
            var dumpNoArg = RunCli(cliDll, work, "dump");
            Assert.Equal(1, dumpNoArg.ExitCode);
            Assert.Contains("need a .coa file", dumpNoArg.StdOut);
            var dumpMissing = RunCli(cliDll, work, "dump", "NoSuch.coa");
            Assert.Equal(1, dumpMissing.ExitCode);
            Assert.Contains("doesn't exist", dumpMissing.StdOut);
            var dumpNotCoa = RunCli(cliDll, work, "dump", notCoa);
            Assert.Equal(1, dumpNotCoa.ExitCode);
            Assert.Contains("is not a .coa assembly", dumpNotCoa.StdOut);
            var dumpUnknown = RunCli(cliDll, work, "dump", "--bogus");
            Assert.Equal(1, dumpUnknown.ExitCode);
            Assert.Contains("unknown option", dumpUnknown.StdOut);
            var dumpMulti = RunCli(cliDll, work, "dump", inspectCoa, notCoa);
            Assert.Equal(1, dumpMulti.ExitCode);
            Assert.Contains("need exactly one .coa file", dumpMulti.StdOut);
            // 大 `.coa`（System.Core 逾万 token）不再越界：历史 `CoaReader.Tokenize` 固定 1024 上限
            // 对 `System.Core.coa` 抛 IndexOutOfRangeException。此回归用仓库 fixture 实跑 dump。
            var bigCoa = Path.Combine(root!, "src", "Cocoa.Cs", "libs", "System.Core.coa");
            var dumpBig = RunCli(cliDll, work, "dump", bigCoa);
            Assert.Equal(0, dumpBig.ExitCode);
            Assert.Contains("// cocoa dump", dumpBig.StdOut);
            Assert.Contains("requires  : any", dumpBig.StdOut);
            Assert.Contains("== classes ==", dumpBig.StdOut);
            Assert.Contains("== functions ==", dumpBig.StdOut);
            Assert.True(dumpBig.StdOut.Length > 2000, "big dump too short: " + dumpBig.StdOut.Length);

            // P1 slice-6: run 项目模式（build-then-launch）+ 脚本模式 + 错误分支。
            var runHelp = RunCli(cliDll, work, "run", "--help");
            Assert.Equal(0, runHelp.ExitCode);
            Assert.Contains("usage: cocoa run", runHelp.StdOut);
            Assert.Contains("run <file.co>", runHelp.StdOut);

            var runProjDir = Path.Combine(work, "runproj");
            Directory.CreateDirectory(runProjDir);
            File.WriteAllText(Path.Combine(runProjDir, "main.co"),
                "using System\nfunction Main(args: string[]): i32\n{\n" +
                "    Console.WriteLine(\"args0=\" + args[0])\n" +
                "    if args.Length > 1 { Console.WriteLine(\"args1=\" + args[1]) }\n" +
                "    Console.WriteLine(\"runproj-ok\")\n" +
                "    return 7\n}\n");
            var runProj = Path.Combine(runProjDir, "runproj.coproj");
            File.WriteAllText(runProj,
                "<Project Version=\"1\">\n  <PropertyGroup Label=\"Assembly\">\n    <AssemblyName>runproj</AssemblyName>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Target\">\n    <TargetFramework>net9.0</TargetFramework>\n  </PropertyGroup>\n" +
                "  <PropertyGroup Label=\"Output\">\n    <OutputType>Executable</OutputType>\n  </PropertyGroup>\n" +
                "  <ItemGroup>\n    <Source Include=\"*.co\" />\n  </ItemGroup>\n</Project>\n");
            // 项目模式：-p + 参数（`--` 之后），子进程退出码透传。
            var runProjRes = RunCli(cliDll, runProjDir, "run", "-p", runProj, "--", "alpha", "beta");
            Assert.Equal(7, runProjRes.ExitCode);
            Assert.Contains("args0=alpha", runProjRes.StdOut);
            Assert.Contains("args1=beta", runProjRes.StdOut);
            Assert.Contains("runproj-ok", runProjRes.StdOut);

            // 默认目录解析：在项目目录直接 `run`（单 .coproj）。
            var runDefault = RunCli(cliDll, runProjDir, "run", "--", "only");
            Assert.Equal(7, runDefault.ExitCode);
            Assert.Contains("args0=only", runDefault.StdOut);

            // 脚本模式：run <file.co>（进程内解释器）。
            var scriptCo = Path.Combine(work, "script.co");
            File.WriteAllText(scriptCo, "using System\nfunction Main(): i32\n{\n    Console.WriteLine(\"script-ok\")\n    return 0\n}\n");
            var runScript = RunCli(cliDll, work, "run", scriptCo);
            Assert.Equal(0, runScript.ExitCode);
            Assert.Contains("script-ok", runScript.StdOut);

            // 错误分支：未知选项 / 缺失项目 / 非 .coproj|.cosln / 缺失项目文件。
            var runUnknown = RunCli(cliDll, runProjDir, "run", "-z");
            Assert.Equal(1, runUnknown.ExitCode);
            Assert.Contains("unknown option", runUnknown.StdOut);
            var runNoProj = RunCli(cliDll, work, "run");
            Assert.Equal(1, runNoProj.ExitCode);
            Assert.Contains("no project or solution file", runNoProj.StdOut);
            var runBadExt = RunCli(cliDll, work, "run", "-p", Path.Combine(runProjDir, "main.co"));
            Assert.Equal(1, runBadExt.ExitCode);
            Assert.Contains("is not a .coproj or .cosln file", runBadExt.StdOut);
            var runMissingProj = RunCli(cliDll, work, "run", "-p", "NoSuch.coproj");
            Assert.Equal(1, runMissingProj.ExitCode);
            Assert.Contains("doesn't exist", runMissingProj.StdOut);
            // 幂等重跑：增量 up-to-date + 再次启动，退出码仍透传。
            var runAgain = RunCli(cliDll, work, "run", "-p", Path.Combine(runProjDir, "runproj.coproj"), "--", "x");
            Assert.Equal(7, runAgain.ExitCode);
            Assert.Contains("args0=x", runAgain.StdOut);

            // P2 语言缺口回归：
            // ① 方法体内裸读/裸写实例属性（隐式 this.Prop = ... / return Prop）；
            // ② 跨类属性访问 p.Prop / 方法调用结果 Console.WriteLine(非字面量)（WriteLine 重载按实参类型选 sig）；
            // ③ 跨类静态字段访问 Person.Count（ldsfld/stsfld，无接收者）。
            var propDir = Path.Combine(work, "propreg");
            Directory.CreateDirectory(propDir);
            File.WriteAllText(Path.Combine(propDir, "main.co"),
                "using System\n" +
                "public class SizeSource { public function Get(): i32 { return 3 } }\n" +
                "public class P\n{\n" +
                "    public property Age: i32 { get set }\n" +
                "    public function Bump(): i32\n    {\n" +
                "        Age = Age + 2\n        return Age\n    }\n}\n" +
                "public class Person\n{\n" +
                "    private field _name: string\n" +
                "    public static field Count: i32 = 10\n" +
                "    public constructor(name: string, age: i32)\n    {\n" +
                "        _name = name\n        Count = Count + 1\n    }\n" +
                "    public property Name: string { get set }\n" +
                "    public function Greet(): string\n    {\n" +
                "        return \"Hello, \" + _name\n    }\n}\n" +
                "function Main(): i32\n{\n" +
                "    var p = new P()\n" +
                "    Console.WriteLine(\"Bump=\" + p.Bump().ToString())\n" +
                "    p.Age = 10\n" +
                "    Console.WriteLine(\"Age=\" + p.Age.ToString())\n" +
                "    var agePlus = p.Age + 1\n" +
                "    Console.WriteLine(\"AgePlus=\" + agePlus.ToString())\n" +
                "    Console.WriteLine(\"Paren=\" + (p.Age).ToString())\n" +
                "    Console.WriteLine(\"ParenSum=\" + (p.Age + 5).ToString())\n" +
                "    var person = new Person(\"Alice\", 30)\n" +
                "    person.Name = \"Bob\"\n" +
                "    Console.WriteLine(\"Name=\" + person.Name)\n" +
                "    Console.WriteLine(\"Greet=\" + person.Greet())\n" +
                "    Console.WriteLine(\"Count1=\" + Person.Count.ToString())\n" +
                "    var q = new Person(\"Carol\", 40)\n" +
                "    Console.WriteLine(\"Count2=\" + Person.Count.ToString())\n" +
                "    var src = new SizeSource()\n" +
                "    var arr = new i32[src.Get()]\n" +
                "    Console.WriteLine(\"ArrLen=\" + arr.Length.ToString())\n" +
                "    Console.WriteLine(\"LitLen=\" + \"abc\".Length.ToString())\n" +
                "    Console.WriteLine(\"ParenCall=\" + (src.Get()).ToString())\n" +
                "    return 0\n}\n");
            var propDll = Path.Combine(propDir, "propreg.dll");
            var propCompile = RunCli(cliDll, work, "compile", Path.Combine(propDir, "main.co"), propDll);
            Assert.Equal(0, propCompile.ExitCode);
            Assert.True(File.Exists(propDll), "propreg compile failed: " + propCompile.StdOut + propCompile.StdErr);
            File.WriteAllText(Path.Combine(propDir, "propreg.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var propRun = RunDotnet(propDir, propDll);
            Assert.Equal(0, propRun.ExitCode);
            Assert.Contains("Bump=2", propRun.StdOut);      // 方法体内裸读+裸写属性
            Assert.Contains("Age=10", propRun.StdOut);      // 跨类属性访问 p.Age（getter）
            Assert.Contains("AgePlus=11", propRun.StdOut);  // 属性访问 + 算术（WriteLine(i32) 重载）
            Assert.Contains("Paren=10", propRun.StdOut);    // 括号成员访问 (p.Age).ToString()
            Assert.Contains("ParenSum=15", propRun.StdOut); // 括号表达式成员访问 (p.Age + 5).ToString()
            Assert.Contains("Name=Bob", propRun.StdOut);    // 跨类属性写 + 读（set_Name/get_Name）
            Assert.Contains("Greet=Hello, Alice", propRun.StdOut); // 字符串拼接 + 方法返回 string
            // 静态字段 Count：初始化器在合成 .cctor 中只执行一次（类型初始化），
            // 构造器各加 1，故两次读数为 11/12（若初始化器仍在 .ctor 每实例重置则会是 1/2）。
            Assert.Contains("Count1=11", propRun.StdOut);    // 跨类静态字段读（ldsfld）
            Assert.Contains("Count2=12", propRun.StdOut);
            Assert.Contains("ArrLen=3", propRun.StdOut);     // new i32[expr] 显式长度表达式（非字面量 0）
            Assert.Contains("LitLen=3", propRun.StdOut);     // 字符串字面量后缀 .Length
            Assert.Contains("ParenCall=3", propRun.StdOut);  // 括号调用结果后缀 .ToString()

            // P2 静态成员类型表回归：整个编译单元只有静态成员（无实例方法，cmx == 0）。
            // 此前 SetClassStaticMethodTypes 被 cmx > 0 门控跳过 → Counter.Value 类型推为空 →
            // Console.WriteLine 选 void WriteLine(string) 而栈上是 i32 → InvalidProgramException；
            // 静态方法 Counter.Bump() 返回类型同样丢失。独立编译以真正覆盖 cmx == 0 分支。
            var staticPropDir = Path.Combine(work, "staticprop");
            Directory.CreateDirectory(staticPropDir);
            File.WriteAllText(Path.Combine(staticPropDir, "main.co"),
                "using System\n" +
                "public class Counter\n{\n" +
                "    public static property Value: i32 { get set } = 5\n" +
                "    public static function Bump(): i32\n    {\n" +
                "        Value = Value + 2\n        return Value\n    }\n}\n" +
                "function Main(): i32\n{\n" +
                "    Console.WriteLine(\"DirectBefore\")\n" +
                "    Console.WriteLine(Counter.Value)\n" +
                "    Console.WriteLine(\"DirectAfter\")\n" +
                "    Console.WriteLine(\"ParenStatic=\" + (Counter.Value).ToString())\n" +
                "    Counter.Value = 7\n" +
                "    Console.WriteLine(\"Value1=\" + Counter.Value.ToString())\n" +
                "    Console.WriteLine(\"Bump=\" + Counter.Bump().ToString())\n" +
                "    var twice = Counter.Bump() * 2\n" +
                "    Console.WriteLine(\"Twice=\" + twice.ToString())\n" +
                "    return 0\n}\n");
            var staticPropDll = Path.Combine(staticPropDir, "staticprop.dll");
            var staticPropCompile = RunCli(cliDll, work, "compile", Path.Combine(staticPropDir, "main.co"), staticPropDll);
            Assert.Equal(0, staticPropCompile.ExitCode);
            Assert.True(File.Exists(staticPropDll), "staticprop compile failed: " + staticPropCompile.StdOut + staticPropCompile.StdErr);
            File.WriteAllText(Path.Combine(staticPropDir, "staticprop.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var staticPropRun = RunDotnet(staticPropDir, staticPropDll);
            Assert.Equal(0, staticPropRun.ExitCode);
            var staticPropOut = staticPropRun.StdOut.Replace("\r\n", "\n");
            Assert.Contains("DirectBefore\n5\nDirectAfter", staticPropOut); // Counter.Value 直接走 WriteLine(i32)
            Assert.Contains("ParenStatic=5", staticPropRun.StdOut); // 括号包装静态属性访问
            Assert.Contains("Value1=7", staticPropRun.StdOut);  // 跨类静态属性写 + 读
            Assert.Contains("Bump=9", staticPropRun.StdOut);   // 静态方法调用 + 静态属性读写
            Assert.Contains("Twice=22", staticPropRun.StdOut); // 静态方法返回类型 i32 参与算术

            // P2 函数类型 / 方法组 / lambda 闭包回归（一次编译同时覆盖 Func`2 / Func`3 / Action`1 /
            // 捕获闭包，验证「每种 Action`N/Func`N 各占一组 TypeRef+MemberRef(.ctor/Invoke)+TypeSpec」
            // 的元数据泛化：此前只有 Func`2<i32,i32> 一种形状，多参/void 形状会挂错委托定义
            // （ilverify 报 Int32<Int32,Int32>.Invoke 等 MissingMethod）。
            var fntDir = Path.Combine(work, "fntype");
            Directory.CreateDirectory(fntDir);
            File.WriteAllText(Path.Combine(fntDir, "main.co"),
                "using System\n" +
                "function Add(a: i32, b: i32): i32 { return a + b }\n" +
                "function Double(x: i32): i32 { return x * 2 }\n" +
                "function LogIt(x: i32): void { Console.WriteLine(\"log=\" + x.ToString()) }\n" +
                "function Note(x: i32, tag: string): void { Console.WriteLine(tag + \"=\" + x.ToString()) }\n" +
                "function InvokeV(f: (i32) -> void, v: i32): void { f(v) }\n" +
                "function Apply(f: (i32) -> i32, v: i32): i32 { return f(v) }\n" +
                "function Apply2(g: (i32, i32) -> i32, v: i32, w: i32): i32 { return g(v, w) }\n" +
                "function MakeAdder(a: i32): (i32) -> i32 { let g = (k: i32) => a + k; return g }\n" +
                "class Holder\n" +
                "{\n" +
                "    public field n: i32\n" +
                "}\n" +
                "function GetN(h: Holder): i32 { return h.n }\n" +
                "class Calc\n" +
                "{\n" +
                "    public function Square(x: i32): i32 { return x * x }\n" +
                "    public function Add2(a: i32, b: i32): i32 { return a + b }\n" +
                "    public function Show(x: i32): void { Console.WriteLine(\"show=\" + x.ToString()) }\n" +
                "    public function Plus(start: i32, k: i32): i32 { let g = (x: i32) => start + x; return g(k) }\n" +
                "    public static function Cube(x: i32): i32 { return x * x * x }\n" +
                "}\n" +
                "class ThisCap\n" +
                "{\n" +
                "    public field v: i32\n" +
                "    public function GetV(): i32 { return this.v }\n" +
                "    public function Run(k: i32): i32 { let f = (x: i32) => this.v + x; return f(k) }\n" +
                "    public function RunBare(k: i32): i32 { let f = (x: i32) => v + x; return f(k) }\n" +
                "    public function RunCall(k: i32): i32 { let f = (x: i32) => this.GetV() + x; return f(k) }\n" +
                "    public function RunNest(k: i32): i32 { let f = (x: i32) => { let g = (y: i32) => this.v + x + y; return g(k) }; return f(1) }\n" +
                "}\n" +
                "class FnBox\n" +
                "{\n" +
                "    public field g: (i32) -> i32\n" +
                "    public field hv: (i32) -> void\n" +
                "    public function RunSelf(k: i32): i32 { return this.g(k) }\n" +
                "    public function RunParam(b: FnBox, k: i32): i32 { return b.g(k) }\n" +
                "    public function RunVoid(k: i32): void { this.hv(k) }\n" +
                "}\n" +
                "class Ov\n" +
                "{\n" +
                "    public function F(x: i32): i32 { return x + 1 }\n" +
                "    public function F(x: i32, y: i32): i32 { return x + y }\n" +
                "    public function RunBare(): i32 { let f: (i32) -> i32 = F; let g: (i32, i32) -> i32 = F; return f(1) + g(20, 22) }\n" +
                "}\n" +
                "class OvS\n" +
                "{\n" +
                "    public static function F(x: i32): i32 { return x + 1 }\n" +
                "    public static function F(x: i32, y: i32): i32 { return x + y }\n" +
                "}\n" +
                "class BareC\n" +
                "{\n" +
                "    public field v: i32\n" +
                "    public function GV(x: i32): i32 { return this.v + x }\n" +
                "    public static function SV(x: i32): i32 { return x + 1 }\n" +
                "    public function RunBare(k: i32): i32\n" +
                "    {\n" +
                "        // lambda 内裸调用：实例 GV → this.GV，静态 SV → BareC.SV\n" +
                "        let f: (i32) -> i32 = (x) => GV(x) + SV(x)\n" +
                "        return f(k)\n" +
                "    }\n" +
                "}\n" +
                "function On(x: i32): i32 { return x + 1 }\n" +
                "function On(x: i32, y: i32): i32 { return x + y }\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let f1 = (y: i32) => y * 2\n" +
                "    Console.WriteLine(\"lambda=\" + f1(21).ToString())\n" +
                "    let f2: (i32) -> i32 = Double\n" +
                "    Console.WriteLine(\"mg=\" + f2(20).ToString())\n" +
                "    let a1: (i32) -> void = LogIt\n" +
                "    a1(11)\n" +
                "    let g1: (i32, i32) -> i32 = Add\n" +
                "    Console.WriteLine(\"mg2=\" + g1(20, 22).ToString())\n" +
                "    let x = 41\n" +
                "    let f3: (i32) -> i32 = (y: i32) => x + y\n" +
                "    Console.WriteLine(\"cap=\" + f3(1).ToString())\n" +
                "    Console.WriteLine(\"fn1=\" + Apply((y: i32) => y + 1, 41).ToString())\n" +
                "    Console.WriteLine(\"fn2=\" + Apply2((a: i32, b: i32) => a + b, 20, 22).ToString())\n" +
                "    let vlam: (i32) -> void = (k: i32) => Note(k, \"vlam\")\n" +
                "    vlam(42)\n" +
                "    let vtag = \"vcap\"\n" +
                "    let vcap: (i32) -> void = (k: i32) => Note(k, vtag)\n" +
                "    vcap(42)\n" +
                "    let uvl = (k: i32) => Note(k, \"uvl\")\n" +
                "    uvl(42)\n" +
                "    InvokeV((k: i32) => Note(k, \"cal\"), 42)\n" +
                "    let calc = new Calc()\n" +
                "    let if1: (i32) -> i32 = calc.Square\n" +
                "    Console.WriteLine(\"img=\" + if1(6).ToString())\n" +
                "    let if2 = calc.Square\n" +
                "    Console.WriteLine(\"img2=\" + if2(7).ToString())\n" +
                "    Console.WriteLine(\"imarg=\" + Apply(calc.Square, 5).ToString())\n" +
                "    let img3: (i32, i32) -> i32 = calc.Add2\n" +
                "    Console.WriteLine(\"img3=\" + img3(20, 22).ToString())\n" +
                "    let imgv: (i32) -> void = calc.Show\n" +
                "    imgv(42)\n" +
                "    let smg: (i32) -> i32 = Calc.Cube\n" +
                "    Console.WriteLine(\"smg=\" + smg(3).ToString())\n" +
                "    let holder = new Holder()\n" +
                "    holder.n = 7\n" +
                "    let hc: (i32) -> i32 = (k: i32) => GetN(holder) + k\n" +
                "    Console.WriteLine(\"objcap=\" + hc(1).ToString())\n" +
                "    let arr = new i32[3]\n" +
                "    arr[0] = 5\n" +
                "    let ac: (i32) -> i32 = (k: i32) => arr[0] + k\n" +
                "    Console.WriteLine(\"arrcap=\" + ac(2).ToString())\n" +
                "    let fg: (i32) -> i32 = (x: i32) => x * 2\n" +
                "    let fc: (i32) -> i32 = (k: i32) => fg(k) + 1\n" +
                "    Console.WriteLine(\"fncap=\" + fc(20).ToString())\n" +
                "    let nf = (a: i32) => { let ng = (j: i32) => a + j; return ng(1) }\n" +
                "    Console.WriteLine(\"nest=\" + nf(41).ToString())\n" +
                "    let mk = MakeAdder(40)\n" +
                "    Console.WriteLine(\"mk=\" + mk(2).ToString())\n" +
                "    Console.WriteLine(\"mparam=\" + calc.Plus(40, 2).ToString())\n" +
                "    let th = new ThisCap()\n" +
                "    th.v = 40\n" +
                "    Console.WriteLine(\"thisf=\" + th.Run(2).ToString())\n" +
                "    Console.WriteLine(\"baref=\" + th.RunBare(2).ToString())\n" +
                "    Console.WriteLine(\"thiscall=\" + th.RunCall(2).ToString())\n" +
                "    Console.WriteLine(\"thisnest=\" + th.RunNest(1).ToString())\n" +
                "    let fb = new FnBox()\n" +
                "    fb.g = (x: i32) => x * 2\n" +
                "    Console.WriteLine(\"membox=\" + fb.RunSelf(21).ToString())\n" +
                "    Console.WriteLine(\"membox2=\" + fb.RunParam(fb, 21).ToString())\n" +
                "    Console.WriteLine(\"membox3=\" + fb.g(21).ToString())\n" +
                "    fb.hv = (x: i32) => Console.WriteLine(\"memboxv=\" + (x * 2).ToString())\n" +
                "    fb.RunVoid(21)\n" +
                "    let ov = new Ov()\n" +
                "    let ovf: (i32) -> i32 = ov.F\n" +
                "    let ovg: (i32, i32) -> i32 = ov.F\n" +
                "    Console.WriteLine(\"ov=\" + ovf(1).ToString() + \",\" + ovg(20, 22).ToString())\n" +
                "    let ovsf: (i32) -> i32 = OvS.F\n" +
                "    let ovsg: (i32, i32) -> i32 = OvS.F\n" +
                "    Console.WriteLine(\"ovs=\" + ovsf(1).ToString() + \",\" + ovsg(20, 22).ToString())\n" +
                "    Console.WriteLine(\"ovbare=\" + ov.RunBare().ToString())\n" +
                "    let onf: (i32) -> i32 = On\n" +
                "    let ong: (i32, i32) -> i32 = On\n" +
                "    Console.WriteLine(\"ontop=\" + onf(1).ToString() + \",\" + ong(20, 22).ToString())\n" +
                "    Console.WriteLine(\"ovarg=\" + Apply(ov.F, 41).ToString())\n" +
                "    let ob = new FnBox()\n" +
                "    ob.g = ov.F\n" +
                "    Console.WriteLine(\"ovfld=\" + ob.g(41).ToString())\n" +
                "    let uf: (i32) -> i32 = (x) => x + 41\n" +
                "    Console.WriteLine(\"untyped=\" + uf(1).ToString())\n" +
                "    let uf2: (i32, i32) -> i32 = (a, b) => a + b\n" +
                "    Console.WriteLine(\"untyped2=\" + uf2(20, 22).ToString())\n" +
                "    let uv: (i32) -> void = (k) => Note(k, \"untypedv\")\n" +
                "    uv(42)\n" +
                "    let bc = new BareC()\n" +
                "    bc.v = 40\n" +
                "    Console.WriteLine(\"bare=\" + bc.RunBare(1).ToString())\n" +
                "    return 0\n}\n");
            var fntDll = Path.Combine(fntDir, "fntype.dll");
            var fntCompile = RunCli(cliDll, work, "compile", Path.Combine(fntDir, "main.co"), fntDll);
            Assert.Equal(0, fntCompile.ExitCode);
            Assert.True(File.Exists(fntDll), "fntype compile failed: " + fntCompile.StdOut + fntCompile.StdErr);
            File.WriteAllText(Path.Combine(fntDir, "fntype.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var fntRun = RunDotnet(fntDir, fntDll);
            Assert.True(fntRun.ExitCode == 0, "fntype run: " + fntRun.StdOut + fntRun.StdErr);
            Assert.Contains("lambda=42", fntRun.StdOut);   // 非捕获 lambda → 顶层函数 + Func`2
            Assert.Contains("mg=40", fntRun.StdOut);         // 方法组（静态方法 target=null）
            Assert.Contains("log=11", fntRun.StdOut);       // Action`1（void 返回）
            Assert.Contains("mg2=42", fntRun.StdOut);       // Func`3 方法组（两参）
            Assert.Contains("cap=42", fntRun.StdOut);       // 捕获闭包（环境类 + 字段读）
            Assert.Contains("fn1=42", fntRun.StdOut);       // 函数类型参数 + 单参 lambda 实参
            Assert.Contains("fn2=42", fntRun.StdOut);       // 函数类型参数 + 多参 lambda 实参
            Assert.Contains("vlam=42", fntRun.StdOut);      // void 返回 lambda（Action`1：目标 fn: 子句注入返回类型）
            Assert.Contains("vcap=42", fntRun.StdOut);      // void 返回捕获 lambda（环境类 + Action`1）
            Assert.Contains("uvl=42", fntRun.StdOut);       // 无类型声明的 void lambda（调用返回类型预扫描 → void）
            Assert.Contains("cal=42", fntRun.StdOut);       // 调用实参处的 void lambda（Action`1 形参）
            Assert.Contains("img=36", fntRun.StdOut);       // 实例方法组（显式函数类型声明）
            Assert.Contains("img2=49", fntRun.StdOut);      // 实例方法组（无类型声明，类型推断）
            Assert.Contains("imarg=25", fntRun.StdOut);     // 实例方法组作为调用实参
            Assert.Contains("img3=42", fntRun.StdOut);      // 实例方法组两参（Func`3）
            Assert.Contains("show=42", fntRun.StdOut);      // 实例方法组 void（Action`1）
            Assert.Contains("smg=27", fntRun.StdOut);       // 跨类静态方法组（类名限定）
            Assert.Contains("objcap=8", fntRun.StdOut);     // 对象捕获（环境字段类型 = 类名）
            Assert.Contains("arrcap=7", fntRun.StdOut);     // 数组捕获（环境字段类型 = T[]）
            Assert.Contains("fncap=41", fntRun.StdOut);     // 捕获函数值并经环境字段间接调用
            Assert.Contains("nest=42", fntRun.StdOut);      // 嵌套 lambda 捕获外层参数与局部
            Assert.Contains("mk=42", fntRun.StdOut);        // 返回闭包（捕获外层函数形参）
            Assert.Contains("mparam=42", fntRun.StdOut);    // 类方法内 lambda 捕获方法形参
            Assert.Contains("thisf=42", fntRun.StdOut);     // lambda 内 this.字段（捕获 __this）
            Assert.Contains("baref=42", fntRun.StdOut);      // lambda 内裸外层字段（值快照捕获）
            Assert.Contains("thiscall=42", fntRun.StdOut);   // lambda 内 this.方法调用
            Assert.Contains("thisnest=42", fntRun.StdOut);   // 嵌套 lambda 传播 __this 捕获
            Assert.Contains("membox=42", fntRun.StdOut);     // this.g(k) 成员式函数值字段调用
            Assert.Contains("membox2=42", fntRun.StdOut);    // b.g(k) 跨对象类内调用
            Assert.Contains("membox3=42", fntRun.StdOut);    // b.g(k) 顶层跨对象调用
            Assert.Contains("memboxv=42", fntRun.StdOut);    // void 字段赋值 lambda + this.hv(k)
            Assert.Contains("ov=2,42", fntRun.StdOut);       // 重载方法组按目标 fn: 类型选重载（实例）
            Assert.Contains("ovs=2,42", fntRun.StdOut);      // 重载方法组（跨类静态）
            Assert.Contains("ovbare=44", fntRun.StdOut);     // 类内裸重载方法组
            Assert.Contains("ontop=2,42", fntRun.StdOut);    // 顶层重载函数方法组
            Assert.Contains("ovarg=42", fntRun.StdOut);      // 重载方法组作为调用实参
            Assert.Contains("ovfld=42", fntRun.StdOut);      // 重载方法组赋函数值字段 + 调用
            Assert.Contains("untyped=42", fntRun.StdOut);    // 无类型 lambda 形参按目标 fn: 回填（单参）
            Assert.Contains("untyped2=42", fntRun.StdOut);   // 无类型 lambda 形参（多参）
            Assert.Contains("untypedv=42", fntRun.StdOut);   // 无类型 lambda 形参（void 目标 Action`1）
            Assert.Contains("bare=43", fntRun.StdOut);       // lambda 内裸调用：实例 this.GV + 静态 BareC.SV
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
            // dump 大 `.coa`（System.Core 303K 字符）实测 ~52-57s，60s 余量不足
            // （曾出现 Kill 后 ExitCode=-1 的假失败）。放宽到 120s。
            if (!pr.WaitForExit(120000))
            {
                try { pr.Kill(true); } catch { }
                pr.WaitForExit(5000);
            }

            return (pr.ExitCode, ot.Result, et.Result);
        }
    }
}
