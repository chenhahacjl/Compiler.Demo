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
    /// <summary>阶段 3 第 1 步：.coa bound body S-expression 解析验证（30s 硬超时）。</summary>
    public class CoaBodyParserProbe
    {
        private readonly ITestOutputHelper _o;
        public CoaBodyParserProbe(ITestOutputHelper o) { _o = o; }

        [Fact(Skip="符号级单态化路线已由源码注入取代；组件保留于 Cocoa.Generics")]
        public void ParseAtBody()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            var coa = Path.Combine(dir!, "src", "Cocoa.Cs", "libs", "System.Collections.Immutable.coa");
            Assert.True(File.Exists(coa));
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories).Concat(Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Generics"), "*.co", SearchOption.AllDirectories)).ToArray();

            // 只把 At 方法的 body 段（S-expression）作为输入喂给解析器
            var all = File.ReadAllText(coa);
            var bodyText = ExtractBody(all, ".At[-@i32]");
            Assert.True(bodyText.Length > 20, "body not found");

            var driver =
                "using System\nusing Cocoa.CodeAnalysis.Binding\n" +
                "function Main(args: string[]): i32\n{\n" +
                "    let s = System.IO.File.ReadAllText(args[0])\n" +
                "    let p = new CoaBodyParser(s)\n" +
                "    let node = p.ParseAt(0)\n" +
                "    if node == null { System.Console.WriteLine(\"NULL\") return 1 }\n" +
                "    System.Console.WriteLine(\"ROOT:\" + node.Name + \" atoms=\" + string(node.AtomCount) + \" kids=\" + string(node.ChildCount))\n" +
                "    var i = 0\n" +
                "    while i < node.ChildCount\n" +
                "    {\n" +
                "        let c = node.Child(i)\n" +
                "        System.Console.WriteLine(\"C\" + string(i) + \":\" + c.Name)\n" +
                "        i = i + 1\n" +
                "    }\n" +
                "    // 类型参数替换：!Owner.T → i32\n" +
                "    let sub = new CoaBodySubstituter(\"System.Collections.Immutable.ImmutableArray\", \"i32\")\n" +
                "    let after = sub.Substitute(node)\n" +
                "    System.Console.WriteLine(\"SUB:\" + after.Dump())\n" +
                "    // 转成 emitter Node 树并打印结构\n" +
                "    let en = CoaBodyToNode.Convert(after)\n" +
                "    System.Console.WriteLine(\"ENODE:\" + en.Kind())\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-bodyparse", Guid.NewGuid().ToString("N"));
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
            var inPath = Path.Combine(work, "body.txt");
            File.WriteAllText(inPath, bodyText);

            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll); psi.ArgumentList.Add(inPath);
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
            // 根是 (body ...) 包裹，其子节点是 (block ...)，block 的子节点才是 (return ...)
            Assert.True(so.Contains("ROOT:body"), "ROOT " + so.Replace("\n", "\\n"));
            Assert.True(so.Contains("C0:block"), "C0 " + so.Replace("\n", "\\n"));
            // 替换后不应再有 !System...ImmutableArray.T，且出现 i32
            var subLine = so.Split('\n').FirstOrDefault(l => l.Trim().StartsWith("SUB:")) ?? "";
            Assert.True(subLine.Length > 10 && !subLine.Contains("ImmutableArray.T"), "SUB " + subLine.Substring(0, Math.Min(200, subLine.Length)));
            Assert.True(subLine.Contains("i32"), "SUB-i32 " + subLine.Substring(0, Math.Min(200, subLine.Length)));
            _o.WriteLine("SUBLINE=" + subLine.Substring(0, Math.Min(300, subLine.Length)));
            Assert.True(so.Contains("ENODE:BlockStatement"), "ENODE " + so.Replace("\n", "\\n").Substring(0, Math.Min(300, so.Length)));
        }

        // 从 .coa 抽 .At[-@i32] 的 (body ...) 段（含嵌套括号，用括号平衡）
        private static string ExtractBody(string all, string marker)
        {
            int idx = all.IndexOf("(body ");
            while (idx >= 0)
            {
                int eol = all.IndexOf('\n', idx);
                string head = all.Substring(idx, eol - idx);
                if (head.Contains(marker))
                {
                    int depth = 0, j = idx;
                    while (j < all.Length)
                    {
                        if (all[j] == '(') depth++;
                        else if (all[j] == ')') { depth--; if (depth == 0) return all.Substring(idx, j - idx + 1); }
                        j++;
                    }
                }
                idx = all.IndexOf("(body ", idx + 1);
            }
            return "";
        }
    }
}
