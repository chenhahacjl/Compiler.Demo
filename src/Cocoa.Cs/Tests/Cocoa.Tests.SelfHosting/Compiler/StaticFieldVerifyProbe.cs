using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>验证 static 字段 emit 修复：用当前源码 Emit runner，编译 static 源，验证 AV 消失。</summary>
    public class StaticFieldVerifyProbe
    {
        private readonly ITestOutputHelper _o;
        public StaticFieldVerifyProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void StaticField_NoAV()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories);
            var work = Path.Combine(Path.GetTempPath(), "cocoa-sfv", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);

            // Emit runner（当前源码，含 static 字段修复）
            var trees = new System.Collections.Generic.List<SyntaxTree>();
            foreach (var f in files) trees.Add(SyntaxTree.Parse(File.ReadAllText(f)));
            trees.Add(SyntaxTree.Parse("using System\nfunction Main(args: string[]): i32\n{\n    let src = System.IO.File.ReadAllText(args[0])\n    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(src)\n    System.Console.WriteLine(\"R:\" + h)\n    return 0\n}\n"));
            var runner = Path.Combine(work, "Runner.dll");
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runner, IlTarget.Default, emitLibrary: false);
            foreach (var d in diags.Where(x => x.IsError).Take(6)) _o.WriteLine("EMITERR: " + d.Message);
            Assert.False(diags.HasErrors(), "runner emit");
            WriteRc(work, "Runner");

            var srcPath = Path.Combine(work, "sfv.co");
            File.WriteAllText(srcPath, "class C { private static field x: i32 public static function Set(v: i32): void { x = v } public static function Get(): i32 { return x } } function Main(a: string[]): i32 { C.Set(7) return C.Get() }");
            var raw = RunProc(work, runner, new[] { srcPath }, 60000);
            var hex = raw.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("R:"))?.Substring(2).Trim() ?? "";
            Assert.True(hex.Length > 100 && !hex.StartsWith("ERR:"), "emit: " + hex.Substring(0, Math.Min(80, hex.Length)));
            var dll = Path.Combine(work, "sfv.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            WriteRc(work, "sfv");
            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var pr = Process.Start(psi)!;
            var ot = pr.StandardOutput.ReadToEndAsync(); var et = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(15000)) { try { pr.Kill(entireProcessTree: true); } catch { } pr.WaitForExit(3000); Assert.True(false, "超时"); }
            var se = et.Result;
            _o.WriteLine("EXIT=" + pr.ExitCode + (se.Length > 0 ? " ERR=" + se.Substring(0, Math.Min(100, se.Length)).Replace("\n", "\\n") : ""));
            Assert.False(se.Contains("AccessViolation"), "仍 AV");
            Assert.Equal(7, pr.ExitCode);
            _o.WriteLine("PASS: static 字段读写正确（exit=7），AV 消失");
        }

        private string RunProc(string work, string dll, string[] args, int ms)
        {
            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll); foreach (var a in args) psi.ArgumentList.Add(a);
            using var pr = Process.Start(psi)!;
            var ot = pr.StandardOutput.ReadToEndAsync(); var et = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(ms)) { try { pr.Kill(entireProcessTree: true); } catch { } pr.WaitForExit(5000); return "ERR:TIMEOUT"; }
            return ot.Result + "\n" + et.Result;
        }
        private static void WriteRc(string dir, string name) =>
            File.WriteAllText(Path.Combine(dir, name + ".runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
    }
}
