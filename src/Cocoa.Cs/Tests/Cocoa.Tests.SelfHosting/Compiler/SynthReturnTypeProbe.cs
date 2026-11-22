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
    /// <summary>定位 SDK 泛型 synth 的返回类型推断错误（只打印诊断，输出小；先读后等）。</summary>
    public class SynthReturnTypeProbe
    {
        private readonly ITestOutputHelper _o;
        public SynthReturnTypeProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Diagnose()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories);
            var sdk = File.ReadAllText(Path.Combine(dir!, "src", "Cocoa.SDK", "System.Collections.Immutable", "ImmutableArray.co"));
            var src = "using System.Collections.Immutable\n" + sdk + "\n" +
                      "function Main(a: string[]): i32 { let xs = new i32[2] let x = new ImmutableArray<i32>(xs, 2) return x.Length }\n";

            // driver：只绑定 + 打印诊断（输出小），不调 BuildDllHex
            var driver =
                "using System\nusing Cocoa.CodeAnalysis.Binding\n" +
                "function Main(args: string[]): i32\n{\n" +
                "    let s = System.IO.File.ReadAllText(args[0])\n" +
                "    let b = Binder.Create(s)\n" +
                "    b.BindCompilationUnit()\n" +
                "    System.Console.WriteLine(\"DIAGCOUNT:\" + string(b.DiagnosticCount()))\n" +
                "    var d = 0\n" +
                "    while d < b.DiagnosticCount()\n" +
                "    {\n" +
                "        System.Console.WriteLine(\"DIAG:\" + b.DiagnosticAt(d))\n" +
                "        d = d + 1\n" +
                "    }\n" +
                "    System.Console.WriteLine(\"CLASSES:\" + string(b.GetClassCount()))\n" +
                "    var ci = 0\n" +
                "    while ci < b.GetClassCount()\n" +
                "    {\n" +
                "        System.Console.WriteLine(\"CLS\" + string(ci) + \":\" + b.GetClassName(ci))\n" +
                "        var cf = 0\n" +
                "        while cf < b.GetClassFieldCount(ci)\n" +
                "        {\n" +
                "            System.Console.WriteLine(\"  FLD\" + string(cf) + \":\" + b.GetClassFieldName(ci, cf) + \"=\" + b.GetClassFieldType(ci, cf))\n" +
                "            cf = cf + 1\n" +
                "        }\n" +
                "        ci = ci + 1\n" +
                "    }\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(s)\n" +
                "    System.Console.WriteLine(\"HEX:\" + h)\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-retdiag", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var trees = new System.Collections.Generic.List<SyntaxTree>();
            foreach (var f in files) trees.Add(SyntaxTree.Parse(File.ReadAllText(f)));
            trees.Add(SyntaxTree.Parse(driver));
            var dll = Path.Combine(work, "R.dll");
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("R", dll, IlTarget.Default, emitLibrary: false);
            foreach (var d in diags.Where(x => x.IsError).Take(8)) _o.WriteLine("EMITERR: " + d.Message);
            Assert.False(diags.HasErrors(), "emit failed");
            File.WriteAllText(Path.Combine(work, "R.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");
            var inPath = Path.Combine(work, "in.co");
            File.WriteAllText(inPath, src);

            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll); psi.ArgumentList.Add(inPath);
            using var pr = Process.Start(psi)!;
            var outTask = pr.StandardOutput.ReadToEndAsync();
            var errTask = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(60000))
            {
                try { pr.Kill(entireProcessTree: true); } catch { }
                pr.WaitForExit(5000);
                Assert.True(false, "超时");
            }
            var so = outTask.Result; var se = errTask.Result;
            foreach (var l in so.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0))
                _o.WriteLine(l.StartsWith("HEX:") && l.Length > 60 ? "HEX:" + l.Substring(4, 40) + "..." : l);
            if (se.Length > 0) _o.WriteLine("STDERR:" + se.Substring(0, Math.Min(300, se.Length)).Replace("\n", "\\n"));
            Assert.True(so.Contains("DIAGCOUNT:0"), "diag not zero");
            var hexLine = so.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("HEX:")) ?? "";
            Assert.True(hexLine.StartsWith("HEX:4d5a"), "no valid DLL: " + hexLine.Substring(0, Math.Min(80, hexLine.Length)));
        }
    }
}
