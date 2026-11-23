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
    /// <summary>阶段 1 轻量验证：TypeParameterSymbol + TypeSubstituter（named/array/typeParameter）。带 30s 硬超时。</summary>
    public class TypeSubstStage1Probe
    {
        private readonly ITestOutputHelper _o;
        public TypeSubstStage1Probe(ITestOutputHelper o) { _o = o; }

        [Fact(Skip="符号级单态化路线已由源码注入取代；组件保留于 Cocoa.Generics")]
        public void Substitute_Works()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories).Concat(Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Generics"), "*.co", SearchOption.AllDirectories)).ToArray();

            // driver：直接在 .co 里构造 TypeSymbol/T 并替换，打印结果
            var driver =
                "using System\nusing Cocoa.CodeAnalysis.Symbols\n" +
                "function Main(a: string[]): i32\n{\n" +
                "    var tps = new TypeSymbol[1]\n" +
                "    tps[0] = TypeSymbol.CreateTypeParameter(\"!T\")\n" +
                "    var args = new TypeSymbol[1]\n" +
                "    args[0] = TypeSymbol.Int32()\n" +
                "    let map = TypeSubstituter.BuildMap(tps, args)\n" +
                "    let r1 = TypeSubstituter.Substitute(tps[0], map)\n" +
                "    System.Console.WriteLine(\"R1:\" + r1.Name)\n" +
                "    let arrT = TypeSymbol.ArrayOf(tps[0])\n" +
                "    let r2 = TypeSubstituter.Substitute(arrT, map)\n" +
                "    System.Console.WriteLine(\"R2:\" + r2.Name + \" isarr=\" + string(r2.IsArray))\n" +
                "    var gargs = new TypeSymbol[1]\n" +
                "    gargs[0] = tps[0]\n" +
                "    let boxT = TypeSymbol.CreateGeneric(\"Box\", gargs)\n" +
                "    let r3 = TypeSubstituter.Substitute(boxT, map)\n" +
                "    System.Console.WriteLine(\"R3:\" + r3.Name + \" argc=\" + string(r3.TypeArgCount) + \" arg0=\" + r3.TypeArg(0).Name)\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-typesubst1", Guid.NewGuid().ToString("N"));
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

            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var pr = Process.Start(psi)!;
            string so = "", se = "";
            if (!pr.WaitForExit(30000))
            {
                try { pr.Kill(entireProcessTree: true); } catch { }
                pr.WaitForExit(5000);
                Assert.True(false, "TIMEOUT-KILLED(30s)");
            }
            so = pr.StandardOutput.ReadToEnd(); se = pr.StandardError.ReadToEnd();
            _o.WriteLine("exit=" + pr.ExitCode);
            foreach (var l in so.Split('\n').Select(x => x.Trim()).Where(x => x.StartsWith("R"))) _o.WriteLine(l);
            if (se.Length > 0) _o.WriteLine("ERR:" + se.Substring(0, Math.Min(200, se.Length)).Replace("\n", "\\n"));

            var outLines = so.Split('\n').Select(x => x.Trim()).ToList();
            Assert.Contains("R1:i32", outLines);
            Assert.Contains("R2:i32[] isarr=True", outLines);
            Assert.Contains("R3:Box argc=1 arg0=i32", outLines);
        }
    }
}
