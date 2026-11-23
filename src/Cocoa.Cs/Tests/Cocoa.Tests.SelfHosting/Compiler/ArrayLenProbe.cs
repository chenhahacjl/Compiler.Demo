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
    public class ArrayLenProbe
    {
        private readonly ITestOutputHelper _o;
        public ArrayLenProbe(ITestOutputHelper o) { _o = o; }
        private const string Src =
            "class C {\n" +
            "  private field _src: i32\n" +
            "  public function FnRegCount(): i32 { return 4 }\n" +
            "  public function F(): i32 { let xs = new i32[_src.FnRegCount()] return xs.Length }\n" +
            "  public function G(n: i32): i32 { let flags = new bool[n] flags[0] = true return 1 }\n" +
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
            var work = Path.Combine(Path.GetTempPath(), "arrlen-" + Guid.NewGuid().ToString("N"));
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
            _o.WriteLine("result=" + hex.Substring(0, Math.Min(100, hex.Length)));
        }
    }
}
