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
    /// <summary>验证正式 API BuildDllHexWithLibrary：库源码单独注入，消费方源码干净。60s 硬超时。</summary>
    public class BuildWithLibraryProbe
    {
        private readonly ITestOutputHelper _o;
        public BuildWithLibraryProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Build_With_Sdk_Library()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories);
            var sdk = File.ReadAllText(Path.Combine(dir!, "src", "Cocoa.SDK", "System.Collections.Immutable", "ImmutableArray.co"));
            // 消费方源码干净：不拼 SDK 源码，只用 using + new
            var src = "using System.Collections.Immutable\n" +
                      "function Main(a: string[]): i32 { let xs = new i32[2] let x = new ImmutableArray<i32>(xs, 2) return x.Length }\n";

            var driver =
                "using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let s = System.IO.File.ReadAllText(args[0])\n" +
                "    let lib = System.IO.File.ReadAllText(args[1])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHexWithLibrary(s, lib)\n" +
                "    System.Console.WriteLine(\"HEX:\" + h)\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-withlib", Guid.NewGuid().ToString("N"));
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
            var srcPath = Path.Combine(work, "in.co"); File.WriteAllText(srcPath, src);
            var libPath = Path.Combine(work, "lib.co"); File.WriteAllText(libPath, sdk);

            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll); psi.ArgumentList.Add(srcPath); psi.ArgumentList.Add(libPath);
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
            var hexLine = so.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("HEX:")) ?? "";
            _o.WriteLine(hexLine.Length > 60 ? "HEX:" + hexLine.Substring(4, 40) + "..." : hexLine);
            if (se.Length > 0) _o.WriteLine("STDERR:" + se.Substring(0, Math.Min(200, se.Length)).Replace("\n", "\\n"));
            Assert.True(hexLine.StartsWith("HEX:4d5a"), "no valid DLL: " + hexLine.Substring(0, Math.Min(80, hexLine.Length)));
        }
    }
}
