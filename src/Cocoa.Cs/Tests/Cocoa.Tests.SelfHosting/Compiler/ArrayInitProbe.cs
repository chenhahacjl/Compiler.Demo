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
    /// <summary>验证空括号数组初始化列表长度=元素个数（修复前用第一个元素作长度）。</summary>
    public class ArrayInitProbe
    {
        private readonly ITestOutputHelper _o;
        public ArrayInitProbe(ITestOutputHelper o) { _o = o; }
        private const string Src =
            "class C {\n" +
            "  public static function F(): i32 { let xs = new i32[] { 10, 20, 30 } return xs[1] }\n" +
            "  public static function G(): i32 { let xs = new i32[4] xs[2] = 99 return xs[2] }\n" +
            "  public static function H(): i32 { let xs = new i32[2] { 7, 8 } return xs[1] }\n" +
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
            var work = Path.Combine(Path.GetTempPath(), "arrinit-" + Guid.NewGuid().ToString("N"));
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
            var outDll = Path.Combine(work, "Out.dll");
            File.WriteAllBytes(outDll, bytes);
            var outAsm = Assembly.LoadFile(outDll);
            var c = outAsm.GetTypes().First(t => t.Name == "C");
            var r = (int)c.GetMethod("F")!.Invoke(null, null)!;
            var r2 = (int)c.GetMethod("G")!.Invoke(null, null)!;
            var r3 = (int)c.GetMethod("H")!.Invoke(null, null)!;
            _o.WriteLine($"F()={r} (期望 20) G()={r2} (期望 99) H()={r3} (期望 8)");
            Assert.Equal(20, r);
            Assert.Equal(99, r2);
            Assert.Equal(8, r3);
        }
    }
}
