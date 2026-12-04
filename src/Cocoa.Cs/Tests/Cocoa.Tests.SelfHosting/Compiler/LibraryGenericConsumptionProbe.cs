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
    /// 外部库泛型消费（源码注入路线 BuildDllHexWithLibrary）：
    /// 库 = 真实 SDK `ImmutableArray.co`（class ImmutableArray&lt;T&gt;），消费方源码干净。
    /// 覆盖构造 + 实例泛型方法 Add（体内递归 `new ImmutableArray&lt;T&gt;`）+ 索引器 + Length。
    /// </summary>
    public class LibraryGenericConsumptionProbe
    {
        private readonly ITestOutputHelper _o;
        public LibraryGenericConsumptionProbe(ITestOutputHelper o) { _o = o; }

        private void CompileAndRun(string src, string name, out int exitCode, out string stdout, out string stderr, string? libOverride = null)
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var files = Directory.GetFiles(Path.Combine(dir!, "src", "Cocoa.Co", "Cocoa.Compiler"), "*.co", SearchOption.AllDirectories);
            var lib = libOverride ?? File.ReadAllText(Path.Combine(dir!, "src", "Cocoa.SDK", "System.Collections.Immutable", "ImmutableArray.co"));

            var driver =
                "using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let s = System.IO.File.ReadAllText(args[0])\n" +
                "    let l = System.IO.File.ReadAllText(args[1])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHexWithLibrary(s, l)\n" +
                "    System.Console.WriteLine(\"HEX:\" + h)\n" +
                "    return 0\n}\n";

            var work = Path.Combine(Path.GetTempPath(), "cocoa-libgen", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var trees = new System.Collections.Generic.List<SyntaxTree>();
            foreach (var f in files) trees.Add(SyntaxTree.Parse(File.ReadAllText(f)));
            trees.Add(SyntaxTree.Parse(driver));
            var runner = Path.Combine(work, "R.dll");
            var comp = Compilation.Create("Main", new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("R", runner, IlTarget.Default, emitLibrary: false);
            foreach (var d in diags.Where(x => x.IsError).Take(8)) _o.WriteLine("RUNNER-ERR: " + d.Message);
            Assert.False(diags.HasErrors(), "runner emit failed");
            File.WriteAllText(Path.Combine(work, "R.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");

            var srcPath = Path.Combine(work, "in.co");
            var libPath = Path.Combine(work, "lib.co");
            File.WriteAllText(srcPath, src);
            File.WriteAllText(libPath, lib);

            var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runner); psi.ArgumentList.Add(srcPath); psi.ArgumentList.Add(libPath);
            using var pr = Process.Start(psi)!;
            var outTask = pr.StandardOutput.ReadToEndAsync();
            var errTask = pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(120000))
            {
                try { pr.Kill(entireProcessTree: true); } catch { }
                pr.WaitForExit(5000);
                Assert.True(false, name + ": BuildDllHexWithLibrary 超时");
            }
            var so = outTask.Result;
            var se = errTask.Result;
            if (se.Length > 0) _o.WriteLine(name + " STDERR:" + se.Substring(0, Math.Min(300, se.Length)).Replace("\n", "\\n"));
            var hexLine = so.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("HEX:")) ?? "";
            _o.WriteLine(name + " HEX:" + (hexLine.Length > 44 ? hexLine.Substring(4, 40) + "..." : hexLine));
            Assert.True(hexLine.StartsWith("HEX:"), name + ": no HEX output: " + so.Substring(0, Math.Min(300, so.Length)));

            var hex = hexLine.Substring(4).Trim();
            Assert.False(hex.StartsWith("ERR:"), name + " BuildDllHexWithLibrary: " + hex.Substring(0, Math.Min(300, hex.Length)));
            var dll = Path.Combine(work, "E.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(work, "E.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");
            var psi2 = new ProcessStartInfo("dotnet") { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var pr2 = Process.Start(psi2)!;
            var o2 = pr2.StandardOutput.ReadToEndAsync();
            var e2 = pr2.StandardError.ReadToEndAsync();
            if (!pr2.WaitForExit(60000))
            {
                try { pr2.Kill(entireProcessTree: true); } catch { }
                pr2.WaitForExit(5000);
                Assert.True(false, name + ": 产物运行超时");
            }
            exitCode = pr2.ExitCode;
            stdout = o2.Result;
            stderr = e2.Result;
            if (stderr.Length > 0) _o.WriteLine(name + " RUN-STDERR:" + stderr.Substring(0, Math.Min(400, stderr.Length)).Replace("\n", "\\n"));
        }

        [Fact]
        public void ImmutableArray_Add_RecursiveSelfReference()
        {
            var src =
                "using System.Collections.Immutable\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let xs = new i32[2]\n" +
                "    xs[0] = 1\n" +
                "    xs[1] = 2\n" +
                "    let a = new ImmutableArray<i32>(xs, 2)\n" +
                "    let b = a.Add(3)\n" +
                "    if b.Length != 3 { return 1 }\n" +
                "    if b[0] != 1 { return 2 }\n" +
                "    if b[1] != 2 { return 3 }\n" +
                "    if b[2] != 3 { return 4 }\n" +
                "    return 42\n" +
                "}\n";
            CompileAndRun(src, "ImmutableArrayAdd", out var exit, out var so, out var se);
            Assert.Equal(42, exit);
        }

        [Fact]
        public void ImmutableArray_StaticGenericCreate()
        {
            var src =
                "using System.Collections.Immutable\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let xs = new i32[3]\n" +
                "    xs[0] = 7\n" +
                "    xs[1] = 8\n" +
                "    xs[2] = 9\n" +
                "    let a = ImmutableArray<i32>.Create(xs)\n" +
                "    if a.Length != 3 { return 1 }\n" +
                "    if a.IsEmpty { return 2 }\n" +
                "    if a.At(2) != 9 { return 3 }\n" +
                "    if a.Count != 3 { return 4 }\n" +
                "    return 42\n" +
                "}\n";
            CompileAndRun(src, "ImmutableArrayCreate", out var exit, out var so, out var se);
            Assert.Equal(42, exit);
        }

        [Fact]
        public void MultiParameterGeneric_CrossInstantiation()
        {
            var lib =
                "namespace Demo\n" +
                "{\n" +
                "    public class Pair<K, V>\n" +
                "    {\n" +
                "        private field _first: K\n" +
                "        private field _second: V\n" +
                "        public constructor(a: K, b: V)\n" +
                "        {\n" +
                "            _first = a\n" +
                "            _second = b\n" +
                "        }\n" +
                "        public property First: K\n" +
                "        {\n" +
                "            get { return _first }\n" +
                "        }\n" +
                "        public property Second: V\n" +
                "        {\n" +
                "            get { return _second }\n" +
                "        }\n" +
                "        public function Swap(): Pair<V, K>\n" +
                "        {\n" +
                "            return new Pair<V, K>(_second, _first)\n" +
                "        }\n" +
                "        public static function Make(a: K, b: V): Pair<K, V>\n" +
                "        {\n" +
                "            return new Pair<K, V>(a, b)\n" +
                "        }\n" +
                "    }\n" +
                "}\n";
            var src =
                "using Demo\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p = new Pair<i32, string>(7, \"xy\")\n" +
                "    let q = p.Swap()\n" +
                "    if q.First != \"xy\" { return 1 }\n" +
                "    if q.Second != 7 { return 2 }\n" +
                "    let r = Pair<i32, string>.Make(3, \"z\")\n" +
                "    if r.First != 3 { return 3 }\n" +
                "    if r.Second != \"z\" { return 4 }\n" +
                "    return 42\n" +
                "}\n";
            CompileAndRun(src, "PairMulti", out var exit, out var so, out var se, lib);
            Assert.Equal(42, exit);
        }
    }
}
