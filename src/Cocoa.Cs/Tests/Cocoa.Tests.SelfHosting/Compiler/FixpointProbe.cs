using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>杩涚▼鍐呰皟鐢?B1.final锛氱紪璇戠畝鍗曟簮 + 鍏ㄩ噺璇枡 fixpoint锛圔2==B1锛夈€?/summary>
    public class FixpointProbe
    {
        private readonly ITestOutputHelper _o;
        public FixpointProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Run()
        {
            var b1 = Path.Combine(Path.GetTempPath(), "B1.final.dll");
            var b1Hex = Convert.ToHexString(File.ReadAllBytes(b1)).ToLowerInvariant();
            var asm = TestAssemblyLoader.Load(b1);
            var entry = asm.EntryPoint!;
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var compilerDirectory = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            // B1.final.dll 由 RebuildB1Probe 产出；若它比编译器源码旧，说明本轮没重跑 RebuildB1
            // （xUnit 内 FixpointProbe 排在 RebuildB1Probe 之前），直接比对会出现
            // “字节不同但长度相同”的迷惑失败 → 先给出可操作的诊断。
            var newestSource = Directory.GetFiles(compilerDirectory, "*.co", SearchOption.AllDirectories)
                .Select(File.GetLastWriteTimeUtc).Max();
            Assert.True(File.GetLastWriteTimeUtc(b1) >= newestSource,
                "B1.final.dll is older than the compiler sources — run RebuildB1Probe first (gate order: RebuildB1 → Fixpoint).");
            var files = Directory.GetFiles(compilerDirectory, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var corpus = string.Join("\n", files.Select(File.ReadAllText)) + "\n" +
                "function Main(args: string[]): i32 { let h = Cocoa.CodeGen.IlDriver.BuildDllHex(args[0]) System.Console.WriteLine(\"B2:\" + h) return 0 }\n";

            // 1) 绠€鍗曟簮
            var so = Capture(() => entry.Invoke(null, new object[] { new[] { "function Main(): i32 { let x = 1 return x }" } }));
            _o.WriteLine("simple out head=" + so.Substring(0, Math.Min(60, so.Length)).Replace("\n", "\\n"));
            Assert.Contains("B2:4d5a", so);

            // 2) 鍏ㄩ噺 fixpoint
            var so2 = Capture(() => entry.Invoke(null, new object[] { new[] { corpus } }));
            var b2 = so2.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("B2:"))?[3..].Trim() ?? "";
            _o.WriteLine("B2 content head=" + b2.Substring(0, Math.Min(120, b2.Length)));
            _o.WriteLine("B2 bytes=" + b2.Length / 2 + " B1 bytes=" + b1Hex.Length / 2);
            Assert.True(b2.Length > 1000, "no B2");
            Assert.Equal(b1Hex, b2.ToLowerInvariant());
            _o.WriteLine("FIXPOINT OK: B2 == B1");
        }

        private static string Capture(Func<object?> f)
        {
            var old = Console.Out;
            using var w = new StringWriter();
            Console.SetOut(w);
            try { f(); }
            finally { Console.SetOut(old); }
            return w.ToString();
        }
    }
}
