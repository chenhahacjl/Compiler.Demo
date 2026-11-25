using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// 诊断用（临时）：量化 self-host 编译器 PE 管线的**托管分配量**随产物规模的增长曲线。
    /// 目的：验证「hex 字符串管线累计分配 ≈ O(n²)」这一假设（native 无 GC 时即表现为内存爆炸）。
    /// 做法：把 .co 编译器用 Cs 前端编成 Runner.dll，进程内反射调用 IlDriver.BuildDllHex，
    /// 用 GC.GetTotalAllocatedBytes(precise) 测每次调用的总分配字节。
    /// </summary>
    public class AllocProbe
    {
        private readonly ITestOutputHelper _o;
        public AllocProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Measure()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var work = Path.Combine(Path.GetTempPath(), "allocprobe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse("using System\nfunction Main(args: string[]): i32\n{\n    return 0\n}\n"));
            var comp = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(4)));

            var asm = TestAssemblyLoader.Load(runnerDll);
            var driverType = asm.GetType("Cocoa.CodeGen.IlDriver", true)!;
            var build = driverType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == "BuildDllHex" && m.GetParameters().Length == 1);

            _o.WriteLine("shape\tfuncs\tstmts\tsrcKB\tdllKB\tallocMB\ttimeMs");
            var allOk = true;
            var narrowAllocMb = 0.0;
            foreach (var shape in new[] { (name: "narrow", funcs: 2400, stmts: 1), (name: "wide", funcs: 40, stmts: 60), (name: "mid", funcs: 200, stmts: 12) })
            {
                var src = GenerateProgram(shape.funcs, shape.stmts);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var before = GC.GetTotalAllocatedBytes(precise: true);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var hex = (string)build.Invoke(null, new object[] { src })!;
                sw.Stop();
                var after = GC.GetTotalAllocatedBytes(precise: true);
                var ok = hex.StartsWith("4d5a", StringComparison.OrdinalIgnoreCase);
                var dllBytes = ok ? hex.Length / 2 : 0;
                var allocMb = (after - before) / (1024.0 * 1024.0);
                if (!ok) { allOk = false; }
                if (shape.name == "narrow") { narrowAllocMb = allocMb; }
                _o.WriteLine($"{shape.name}\t{shape.funcs}\t{shape.stmts}\t{src.Length / 1024}\t{dllBytes / 1024}\t{allocMb:F1}\t{sw.ElapsedMilliseconds}");
                if (!ok)
                {
                    _o.WriteLine("  ERR: " + hex.Substring(0, Math.Min(160, hex.Length)));
                }
            }

            Assert.True(allOk, "AllocProbe: 某个形状编译失败（见上表 ERR）");
            // 回归护栏：修复前 narrow(2400×1) 约 50 000 MB（逐字节 hex 拼接 O(n²)）。
            // 阈值留 4× 余量，防止把 O(n²) 写法重新引回来。
            _o.WriteLine("narrow allocMB=" + narrowAllocMb.ToString("F1"));
            Assert.True(narrowAllocMb < 20000,
                $"PE 管线分配量回退（narrow={narrowAllocMb:F0} MB，修复后基线 ≈3800 MB）——检查是否又用逐字节字符串拼接构造 hex。");
        }

        private static string GenerateProgram(int functions, int statementsPerFunction)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < functions; i++)
            {
                sb.Append("function G" + i + "(a: i32): i32\n{\n    var t = a\n");
                for (var s = 0; s < statementsPerFunction; s++)
                {
                    sb.Append("    t = t + " + (i + s) + "\n");
                }

                sb.Append("    return t\n}\n");
            }

            sb.Append("function Main(): i32\n{\n    var r = 0\n");
            for (var i = 0; i < functions; i++)
            {
                sb.Append("    r = G" + i + "(r)\n");
            }

            sb.Append("    return r\n}\n");
            return sb.ToString();
        }
    }
}
