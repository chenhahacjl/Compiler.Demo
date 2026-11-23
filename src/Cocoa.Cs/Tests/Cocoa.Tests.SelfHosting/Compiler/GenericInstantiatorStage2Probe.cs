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
    /// <summary>阶段 2 验证：先占槽防自引用递归（Node&lt;T&gt;{next:Node&lt;T&gt;}）+ 去重。带 30s 硬超时。</summary>
    public class GenericInstantiatorStage2Probe
    {
        private readonly ITestOutputHelper _o;
        public GenericInstantiatorStage2Probe(ITestOutputHelper o) { _o = o; }

        [Fact(Skip="符号级单态化路线已由源码注入取代；组件保留于 Cocoa.Generics")]
        public void SelfReference_NoLoop_AndDedup()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories).Concat(Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Generics"), "*.co", SearchOption.AllDirectories)).ToArray();

            var driver =
                "using System\nusing Cocoa.CodeAnalysis.Symbols\n" +
                "function Main(a: string[]): i32\n{\n" +
                "    var tps = new TypeSymbol[1]\n" +
                "    tps[0] = TypeSymbol.CreateTypeParameter(\"!T\")\n" +
                "    let def = GenericTypeDefinition.Create(\"Node\", tps)\n" +
                "    let selfType = TypeSymbol.CreateGeneric(\"Node\", tps)\n" +
                "    def.AddField(\"next\", selfType)\n" +
                "    def.AddField(\"value\", tps[0])\n" +
                "    // 方法签名替换验证（阶段 3）：At(index: i32): T → At(i32): i32\n" +
                "    var mparams = new TypeSymbol[1]\n" +
                "    mparams[0] = TypeSymbol.Int32()\n" +
                "    def.AddMethod(\"At\", tps[0], mparams)\n" +
                "    var inst = new GenericTypeInstantiator()\n" +
                "    inst.Register(def)\n" +
                "    var args = new TypeSymbol[1]\n" +
                "    args[0] = TypeSymbol.Int32()\n" +
                "    let ni = inst.Instantiate(\"Node\", args)\n" +
                "    System.Console.WriteLine(\"NAME:\" + ni.Name)\n" +
                "    System.Console.WriteLine(\"FIELDS:\" + string(ni.FieldCount))\n" +
                "    System.Console.WriteLine(\"F0:\" + ni.FieldName(0) + \"=\" + ni.FieldType(0).Name)\n" +
                "    System.Console.WriteLine(\"F1:\" + ni.FieldName(1) + \"=\" + ni.FieldType(1).Name)\n" +
                "    // 自引用：next 的实例化引用应指向自身（半成品槽），名字相同\n" +
                "    let self = ni.FieldInst(0)\n" +
                "    System.Console.WriteLine(\"SELF:\" + (self != null ? self.Name : \"NULL\"))\n" +
                "    // 去重：再实例化同一 (Node,i32) 应返回同一对象（名字相同 + 已物化）\n" +
                "    let ni2 = inst.Instantiate(\"Node\", args)\n" +
                "    System.Console.WriteLine(\"DEDUP:\" + ni2.Name + \" mat=\" + string(ni2.IsMaterialized))\n" +
                "    // 方法签名替换\n" +
                "    System.Console.WriteLine(\"MCOUNT:\" + string(ni.MethodCount))\n" +
                "    let mr = ni.MethodReturn(0)\n" +
                "    System.Console.WriteLine(\"MRET:\" + (mr != null ? mr.Name : \"NULL\"))\n" +
                "    let mp = ni.MethodParamType(0, 0)\n" +
                "    System.Console.WriteLine(\"MP0:\" + (mp != null ? mp.Name : \"NULL\"))\n" +
                "    System.Console.WriteLine(\"MNAME:\" + ni.MethodName(0))\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-gti2", Guid.NewGuid().ToString("N"));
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
                Assert.True(false, "TIMEOUT-KILLED(30s) — 自引用仍死循环");
            }
            so = pr.StandardOutput.ReadToEnd(); se = pr.StandardError.ReadToEnd();
            foreach (var l in so.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0)) _o.WriteLine(l);
            if (se.Length > 0) _o.WriteLine("ERR:" + se.Substring(0, Math.Min(200, se.Length)).Replace("\n", "\\n"));

            var lines = so.Split('\n').Select(x => x.Trim()).ToList();
            Assert.Contains("NAME:Nodei32__", lines);
            Assert.Contains("FIELDS:2", lines);
            // next 字段类型对象是泛型实例（Name=基名 Node，实参在 TypeArg），
            // 其真正的实例化符号由 FieldInst(0) 给出 = Nodei32__（SELF 行验证）。
            Assert.Contains("F0:next=Node", lines);
            Assert.Contains("F1:value=i32", lines);
            Assert.Contains("SELF:Nodei32__", lines);
            Assert.Contains("DEDUP:Nodei32__ mat=True", lines);
            Assert.Contains("MCOUNT:1", lines);
            Assert.Contains("MRET:i32", lines);
            Assert.Contains("MP0:i32", lines);
            Assert.Contains("MNAME:At", lines);
        }
    }
}
