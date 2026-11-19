using Cocoa.CodeAnalysis;
using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class ComputedPropertyProbe
    {
        private readonly ITestOutputHelper _o;
        public ComputedPropertyProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void AutoPropertyInitializer_WithExplicitCtor_Returns42()
        {
            // 回归：自动属性 backing field 初始化 + 显式 ctor 曾因 PE 元数据覆盖高 RVA
            // 的 ctor 方法体而 InvalidProgram（见 ManagedPeWriter maxBodyEnd 修复）。
            var exit = BuildAndRun(
                "class Box\n" +
                "{\n" +
                "    public field v: i32 = 5\n" +
                "    public property p: i32 { get set } = 10\n" +
                "    public constructor() { }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let b = new Box()\n" +
                "    if b.v != 5 { return 0 }\n" +
                "    if b.p != 10 { return 0 }\n" +
                "    return 42\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void FieldInitializer_TwoFields_Returns42()
        {
            var exit = BuildAndRun(
                "class Box\n" +
                "{\n" +
                "    public field v: i32 = 5\n" +
                "    public field w: i32 = 10\n" +
                "    public constructor() { }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let b = new Box()\n" +
                "    if b.v != 5 { return 0 }\n" +
                "    if b.w != 10 { return 0 }\n" +
                "    return 42\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void ComputedProperty_CalculatedExpression_Returns42()
        {
            var exit = BuildAndRun(
                "class Rect\n" +
                "{\n" +
                "    public field w: i32\n" +
                "    public field h: i32\n" +
                "    public property area: i32 { get { return this.w * this.h } }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let r = new Rect()\n" +
                "    r.w = 6\n" +
                "    r.h = 7\n" +
                "    if r.area == 42 { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void ComputedProperty_SetterBody_Assigns42()
        {
            var exit = BuildAndRun(
                "class Box\n" +
                "{\n" +
                "    public field v: i32\n" +
                "    public property p: i32 { get { return this.v } set { this.v = value } }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let b = new Box()\n" +
                "    b.p = 42\n" +
                "    if b.p == 42 { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void ComputedProperty_GetterBody_Returns42()
        {
            var exit = BuildAndRun(
                "class Rect\n" +
                "{\n" +
                "    public field v: i32\n" +
                "    public property area: i32 { get { return this.v } }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let r = new Rect()\n" +
                "    r.v = 42\n" +
                "    if r.area == 42 { return 42 }\n" +
                "    return 0\n" +
                "}\n");
            Assert.Equal(42, exit);
        }

        private int BuildAndRun(string srcText)
        {
            var root = FindRoot();
            var compilerDir = Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler");
            var trees = new System.Collections.Generic.List<Cocoa.CodeAnalysis.Syntax.SyntaxTree>();
            foreach (var f in Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories))
                trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(f)));
            trees.Add(Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(
                "using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let src = System.IO.File.ReadAllText(args[0])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(src)\n" +
                "    System.Console.WriteLine(\"HEX:\" + h)\n" +
                "    return 0\n}\n"));
            var compilation = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location }, trees.ToArray());
            var runner = Path.Combine(Path.GetTempPath(), "cocoa-compprop2", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runner);
            var runnerDll = Path.Combine(runner, "Runner.dll");
            var diags = compilation.Emit("Runner", runnerDll, Cocoa.Targeting.IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(diags, 8), d => d.Message)));
            File.WriteAllText(Path.Combine(runner, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var srcPath = Path.Combine(runner, "src.co");
            File.WriteAllText(srcPath, srcText);
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(runnerDll); psi.ArgumentList.Add(srcPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd(); var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(60000);
            var hexLine = System.Linq.Enumerable.FirstOrDefault(
                System.Linq.Enumerable.Where(System.Linq.Enumerable.Select(stdout.Split('\n'), l => l.Trim()), l => l.StartsWith("HEX:")));
            _o.WriteLine("stderr=" + stderr.Trim());
            Assert.True(hexLine != null, "no HEX: " + stdout.Substring(0, Math.Min(300, stdout.Length)));
            var hex = hexLine!.Substring(4).Trim();
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(160, hex.Length)));
            var dll = Path.Combine(runner, "E.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(runner, "E.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi2 = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = runner, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi2.ArgumentList.Add(dll);
            using var proc2 = System.Diagnostics.Process.Start(psi2)!;
            var e2 = proc2.StandardError.ReadToEnd(); proc2.StandardOutput.ReadToEnd();
            proc2.WaitForExit(60000);
            _o.WriteLine("exit=" + proc2.ExitCode + " stderr=" + e2.Trim().Substring(0, Math.Min(300, e2.Trim().Length)));
            return proc2.ExitCode;
        }

        private static string FindRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return dir!;
        }
    }
}
