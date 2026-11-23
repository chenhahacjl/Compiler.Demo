using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>验证构造器重载决议：4 参调用必须绑定 4 参 ctor（修复前绑 3 参 → 栈残留/错值）。</summary>
    public class OverloadCtorProbe
    {
        private readonly ITestOutputHelper _o;
        public OverloadCtorProbe(ITestOutputHelper o) { _o = o; }

        private const string Src =
            "class Lit {\n" +
            "    private field _t: string\n" +
            "    public constructor(v: object, text: string, kind: string) { _t = \"3:\" + text }\n" +
            "    public constructor(v: object, text: string, kind: string, type: string) { _t = \"4:\" + type }\n" +
            "    public function T(): string { return _t }\n" +
            "}\n" +
            "class B {\n" +
            "    public function F(sz: i32): string {\n" +
            "        let l = new Lit(null, string(sz), \"NumberToken\", \"i32\")\n" +
            "        return l.T()\n" +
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
            var work = Path.Combine(Path.GetTempPath(), "ovctor-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(5)));
            Assembly asm; Type[] allTypes;
            try { asm = Assembly.LoadFile(runnerDll); allTypes = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { asm = ex.Types.First(t => t != null)!.Assembly; allTypes = ex.Types.Where(t => t != null).ToArray()!; }
            var build = allTypes.First(t => t.Name == "IlDriver").GetMethod("BuildDllHex", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)!;
            var hex = (string)build.Invoke(null, new object[] { Src })!;
            Assert.True(hex.StartsWith("4d5a"), "build failed: " + hex.Substring(0, Math.Min(80, hex.Length)));
            var bytes = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
            var outDll = Path.Combine(work, "Ov.dll");
            File.WriteAllBytes(outDll, bytes);
            var outAsm = Assembly.LoadFile(outDll);
            var b = outAsm.GetTypes().First(t => t.Name == "B");
            var inst = Activator.CreateInstance(b);
            var r = (string)b.GetMethod("F")!.Invoke(inst, new object[] { 7 })!;
            _o.WriteLine($"F(7)='{r}' (期望 4:i32)");
            Assert.Equal("4:i32", r);
        }
    }
}
