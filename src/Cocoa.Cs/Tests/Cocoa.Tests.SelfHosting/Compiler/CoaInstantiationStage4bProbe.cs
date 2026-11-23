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
    /// <summary>
    /// 阶段 4b（接线前置，安全切片）：coa 读出的泛型定义 → 注册进 GenericTypeInstantiator
    /// → 实例化 ImmutableArray&lt;i32&gt;，验证字段 T[] → i32[] 替换。纯对象操作，不碰 Binder/emitter。
    /// </summary>
    public class CoaInstantiationStage4bProbe
    {
        private readonly ITestOutputHelper _o;
        public CoaInstantiationStage4bProbe(ITestOutputHelper o) { _o = o; }

        [Fact(Skip="符号级单态化路线已由源码注入取代；组件保留于 Cocoa.Generics")]
        public void CoaDefinition_Instantiates_WithSubstitution()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var coa = Path.Combine(dir!, "src", "Cocoa.Cs", "libs", "System.Collections.Immutable.coa");
            Assert.True(File.Exists(coa));
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories).Concat(Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Generics"), "*.co", SearchOption.AllDirectories)).ToArray();

            var driver =
                "using System\n" +
                "using Cocoa.CoaFormat\n" +
                "using Cocoa.CodeAnalysis.Symbols\n" +
                "function Main(args: string[]): i32\n{\n" +
                "    let text = System.IO.File.ReadAllText(args[0])\n" +
                "    let reader = new CoaGenericReader(text)\n" +
                "    let defs = reader.ReadGenericDefinitions()\n" +
                "    var inst = new GenericTypeInstantiator()\n" +
                "    var i = 0\n" +
                "    while i < defs.Length\n" +
                "    {\n" +
                "        inst.Register(defs[i])\n" +
                "        i = i + 1\n" +
                "    }\n" +
                "    let def = defs[0]\n" +
                "    var targs = new TypeSymbol[1]\n" +
                "    targs[0] = TypeSymbol.Int32()\n" +
                "    let ii = inst.Instantiate(def.Name, targs)\n" +
                "    System.Console.WriteLine(\"INAME:\" + ii.Name)\n" +
                "    System.Console.WriteLine(\"IFIELDS:\" + string(ii.FieldCount))\n" +
                "    var f = 0\n" +
                "    while f < ii.FieldCount\n" +
                "    {\n" +
                "        System.Console.WriteLine(\"IFLD:\" + ii.FieldName(f) + \"=\" + ii.FieldType(f).Name + \" arr=\" + string(ii.FieldType(f).IsArray))\n" +
                "        f = f + 1\n" +
                "    }\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-coagr4b", Guid.NewGuid().ToString("N"));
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
            Assert.True(lines.Any(l => l.StartsWith("INAME:") && l.Contains("ImmutableArray") && l.Contains("i32")), "INAME " + string.Join("|", lines));
            Assert.True(lines.Contains("IFIELDS:2"), "IFIELDS " + string.Join("|", lines));
            Assert.True(lines.Any(l => l.StartsWith("IFLD:_items=") && l.Contains("i32[]") && l.Contains("arr=True")), "items " + string.Join("|", lines));
            Assert.True(lines.Any(l => l.StartsWith("IFLD:_count=i32")), "count " + string.Join("|", lines));
        }
    }
}
