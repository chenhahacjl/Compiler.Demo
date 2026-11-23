using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>验证修复：同名 let 变量的 stloc/ldloc 槽号配对。</summary>
    public class SameNameLocalProbe
    {
        private readonly ITestOutputHelper _o;
        public SameNameLocalProbe(ITestOutputHelper o) { _o = o; }

        private const string Src =
            "class C {\n" +
            "    public static function F(c: i32): string {\n" +
            "        if c == 1 { let text = \"a\" return text }\n" +
            "        if c == 2 { let text = \"b\" return text }\n" +
            "        let text = \"c\"\n" +
            "        return text\n" +
            "    }\n" +
            "}\n" +
            "function Main(): i32 { return 0 }\n";

        [Fact]
        public void Check()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var files = Directory.GetFiles(Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var work = Path.Combine(Path.GetTempPath(), "samename-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(5)));

            Assembly asm;
            Type[] allTypes;
            try { asm = Assembly.LoadFile(runnerDll); allTypes = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { asm = ex.Types.First(t => t != null)!.Assembly; allTypes = ex.Types.Where(t => t != null).ToArray()!; }
            var driverType = allTypes.First(t => t.Name == "IlDriver");
            var build = driverType.GetMethod("BuildDllHex", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)!;
            var hex = (string)build.Invoke(null, new object[] { Src })!;
            Assert.True(hex.StartsWith("4d5a"), "build failed: " + hex.Substring(0, Math.Min(100, hex.Length)));
            var bytes = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
            using var ms = new MemoryStream(bytes);
            using var pe = new PEReader(ms);
            var md = pe.GetMetadataReader();
            foreach (var h in md.MethodDefinitions)
            {
                var m = md.GetMethodDefinition(h);
                if (md.GetString(m.Name) != "F") continue;
                var il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes()!;
                _o.WriteLine("F IL: " + Convert.ToHexString(il));
                // 检查：每处 ldstr + stloc X 后，紧随的 ldloc 应为同一 X
                // 简单检查：统计 stloc 槽号集合 与 ldloc 槽号集合
                var stlocs = new List<int>(); var ldlocs = new List<int>();
                for (int i = 0; i < il.Length; i++)
                {
                    if (il[i] == 0xFE && i + 3 < il.Length)
                    {
                        if (il[i+1] == 0x0E) stlocs.Add(il[i+2] | (il[i+3]<<8)); // stloc.s
                        else if (il[i+1] == 0x0C) ldlocs.Add(il[i+2] | (il[i+3]<<8)); // ldloc.s
                    }
                }
                _o.WriteLine("stloc slots: " + string.Join(",", stlocs) + " | ldloc slots: " + string.Join(",", ldlocs));
                // 运行验证：加载 DLL 调 F(1)/F(2)/F(0) 应返回 a/b/c
                var outDll = Path.Combine(work, "Out.dll");
                File.WriteAllBytes(outDll, bytes);
                var outAsm = Assembly.LoadFile(outDll);
                var cType = outAsm.GetTypes().First(t => t.Name == "C");
                var fMethod = cType.GetMethod("F")!;
                var r1 = (string)fMethod.Invoke(null, new object[] { 1 })!;
                var r2 = (string)fMethod.Invoke(null, new object[] { 2 })!;
                var r0 = (string)fMethod.Invoke(null, new object[] { 0 })!;
                _o.WriteLine($"F(1)={r1} F(2)={r2} F(0)={r0} (期望 a/b/c)");
                // 回归断言：同名 let 变量的多次声明必须各自绑定正确的槽（修复前会撞槽0 → a//）
                Assert.Equal("a", r1);
                Assert.Equal("b", r2);
                Assert.Equal("c", r0);
                break;
            }
        }
    }
}
