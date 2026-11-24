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
    /// 诊断用（临时）：验证 self-host 编译器的 System.Text.StringBuilder BCL facade
    /// （new / Append(string) / ToString()）。
    /// </summary>
    public class StringBuilderProbe
    {
        private readonly ITestOutputHelper _o;
        public StringBuilderProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Check()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var work = Path.Combine(Path.GetTempPath(), "sbprobe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse("using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let s = System.IO.File.ReadAllText(args[0])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(s)\n" +
                "    System.Console.WriteLine(\"R:\" + h)\n    return 0\n}\n"));
            var comp = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(4)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");

            var src = Path.Combine(work, "t.co");
            File.WriteAllText(src,
                "using System\n" +
                "function Main(): i32\n{\n" +
                "    let sb = new System.Text.StringBuilder()\n" +
                "    sb.Append(\"ab\")\n" +
                "    sb.Append(\"cd\")\n" +
                "    System.Console.WriteLine(\"sb=\" + sb.ToString())\n" +
                "    return 0\n}\n");
            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(src);
            using var pr = Process.Start(psi)!;
            var ot = pr.StandardOutput.ReadToEndAsync(); var et = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(600000)) { try { pr.Kill(true); } catch { } pr.WaitForExit(5000); }
            var hex = ot.Result.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("R:"))?[2..].Trim() ?? "";
            if (!hex.StartsWith("4d5a")) { _o.WriteLine("COMPILE ERR: " + hex.Substring(0, Math.Min(240, hex.Length)) + " | " + et.Result.Substring(0, Math.Min(200, et.Result.Length))); Assert.True(false, "compile failed"); }
            var dll = Path.Combine(work, "t.dll");
            File.WriteAllBytes(dll, Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray());
            File.WriteAllText(Path.Combine(work, "t.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi2 = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var pr2 = Process.Start(psi2)!;
            var ot2 = pr2.StandardOutput.ReadToEndAsync(); var et2 = pr2.StandardError.ReadToEndAsync();
            if (!pr2.WaitForExit(120000)) { try { pr2.Kill(true); } catch { } pr2.WaitForExit(5000); }
            var outTxt = ot2.Result.Replace("\r", "").Replace("\n", "|");
            _o.WriteLine("RUN exit=" + pr2.ExitCode + " out=[" + outTxt + "] err=[" + et2.Result.Replace("\r", "").Replace("\n", "|") + "]");
            Assert.True(outTxt.Contains("sb=abcd"), "StringBuilder facade 结果不对");
        }
    }
}
