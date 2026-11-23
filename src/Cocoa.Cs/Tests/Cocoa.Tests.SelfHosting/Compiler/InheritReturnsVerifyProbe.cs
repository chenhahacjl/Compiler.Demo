using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>从当前 Co 源码现编译 runner，验证继承别名 void 方法不再多 emit pop。</summary>
    public class InheritReturnsVerifyProbe
    {
        private readonly ITestOutputHelper _o;
        public InheritReturnsVerifyProbe(ITestOutputHelper o) { _o = o; }

        // 派生类 Block 继承 Node；BlockStmt 返回 Block；block.Add(ret) 应无 pop
        private const string Src =
            "class Node {\n" +
            "    public function Add(child: Node): void { }\n" +
            "}\n" +
            "abstract class BoundNode extends Node { }\n" +
            "class Block extends BoundNode { }\n" +
            "class Factory {\n" +
            "    public static function BlockStmt(): Block { return new Block() }\n" +
            "}\n" +
            "class C {\n" +
            "    public function Make(ret: Node): Node {\n" +
            "        let block = Factory.BlockStmt()\n" +
            "        block.Add(ret)\n" +
            "        return block\n" +
            "    }\n" +
            "}\n" +
            "function Main(): i32 { let c = new C() let r = new Node() let n = c.Make(r) return 0 }\n";

        [Fact]
        public void Verify()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var files = Directory.GetFiles(Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var trees = new List<SyntaxTree>();
            foreach (var f in files) trees.Add(SyntaxTree.Parse(File.ReadAllText(f)));
            var work = Path.Combine(Path.GetTempPath(), "inherit-ret-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit failed: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(5)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");

            Assembly asm;
            Type[] allTypes;
            try { asm = System.Reflection.Assembly.LoadFile(runnerDll); allTypes = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { asm = ex.Types.First(t => t != null)!.Assembly; allTypes = ex.Types.Where(t => t != null).ToArray()!; }
            var driverType = allTypes.FirstOrDefault(t => t.Name == "IlDriver")!;
            var build = driverType.GetMethod("BuildDllHex", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)!;
            var hex = (string)build.Invoke(null, new object[] { Src })!;
            Assert.True(hex.StartsWith("4d5a"), "BuildDllHex failed: " + hex.Substring(0, Math.Min(120, hex.Length)));
            var bytes = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
            using var ms = new MemoryStream(bytes);
            using var pe = new System.Reflection.PortableExecutable.PEReader(ms);
            var md = pe.GetMetadataReader();
            foreach (var h in md.MethodDefinitions)
            {
                var m = md.GetMethodDefinition(h);
                if (md.GetString(m.Name) != "Make") continue;
                var b = pe.GetMethodBody(m.RelativeVirtualAddress);
                var il = Convert.ToHexString(b.GetILBytes()!);
                _o.WriteLine("Make IL: " + il);
                // 回归断言：继承链的 void 方法 Node::Add 调用后不得有 pop（否则栈下溢）。
                // 修复前：IlDriver 继承别名硬编码 returns=true → ProducesValue 判 Add 产生值 → 多 emit pop。
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(il, "6F[0-9A-F]{8}26"),
                    "inherited void Add followed by pop (StackUnderflow regression): " + il);
                return;
            }
            Assert.True(false, "Make method not found");
        }
    }
}
