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
    /// <summary>阶段 4 第一步：从真实 .coa 读 gcls → GenericTypeDefinition（纯读取，30s 硬超时）。</summary>
    public class CoaGenericReaderStage4Probe
    {
        private readonly ITestOutputHelper _o;
        public CoaGenericReaderStage4Probe(ITestOutputHelper o) { _o = o; }

        [Fact(Skip="符号级单态化路线已由源码注入取代；组件保留于 Cocoa.Generics")]
        public void ReadGenericDefFromCoa()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var coa = Path.Combine(dir!, "src", "Cocoa.Cs", "libs", "System.Collections.Immutable.coa");
            Assert.True(File.Exists(coa), "coa missing");
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories).Concat(Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Generics"), "*.co", SearchOption.AllDirectories)).ToArray();

            // driver：在 .co 里读 coa 文本 → CoaGenericReader → 打印定义
            var driver =
                "using System\nusing Cocoa.CoaFormat\n" +
                "function Main(args: string[]): i32\n{\n" +
                "    let text = System.IO.File.ReadAllText(args[0])\n" +
                "    let reader = new CoaGenericReader(text)\n" +
                "    let defs = reader.ReadGenericDefinitions()\n" +
                "    System.Console.WriteLine(\"DEFCOUNT:\" + string(defs.Length))\n" +
                "    var i = 0\n" +
                "    while i < defs.Length\n" +
                "    {\n" +
                "        let d = defs[i]\n" +
                "        System.Console.WriteLine(\"DEF:\" + d.Name + \" tp=\" + string(d.TypeParamCount) + \" fields=\" + string(d.FieldCount))\n" +
                "        var f = 0\n" +
                "        while f < d.FieldCount\n" +
                "        {\n" +
                "            System.Console.WriteLine(\"  FLD:\" + d.FieldName(f) + \"=\" + d.FieldType(f).Name + \" arr=\" + string(d.FieldType(f).IsArray) + \" tp=\" + string(d.FieldType(f).IsTypeParameter))\n" +
                "            f = f + 1\n" +
                "        }\n" +
                "        i = i + 1\n" +
                "    }\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-coagr4", Guid.NewGuid().ToString("N"));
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
            psi.ArgumentList.Add(dll); psi.ArgumentList.Add(coa);
            using var pr = Process.Start(psi)!;
            string so = "", se = "";
            if (!pr.WaitForExit(30000))
            {
                try { pr.Kill(entireProcessTree: true); } catch { }
                pr.WaitForExit(5000);
                Assert.True(false, "TIMEOUT-KILLED(30s)");
            }
            so = pr.StandardOutput.ReadToEnd(); se = pr.StandardError.ReadToEnd();
            foreach (var l in so.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0)) _o.WriteLine(l);
            if (se.Length > 0) _o.WriteLine("ERR:" + se.Substring(0, Math.Min(200, se.Length)).Replace("\n", "\\n"));

            var lines = so.Split('\n').Select(x => x.Trim()).ToList();
            Assert.True(lines.Contains("DEFCOUNT:1"), "DEFCOUNT: " + string.Join("|", lines));
            var defLine = lines.FirstOrDefault(l => l.Contains("ImmutableArray") && l.Contains("tp=1"));
            Assert.True(defLine != null && defLine.Contains("fields=2"), "DEF: " + string.Join("|", lines));
            // _items 是数组 !T[]（arr=True），其元素才是类型参数；数组符号本身 tp=False。
            Assert.True(lines.Any(l => l.Contains("FLD:_items=") && l.Contains("arr=True")), "items");
            Assert.True(lines.Any(l => l.Contains("FLD:_count=i32") && l.Contains("arr=False")), "count");
        }
    }
}
