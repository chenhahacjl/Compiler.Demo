using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// B1：Co Binder 的 `[Facade("System.X")]` 类级标记。
    /// 用 Cs 前端把「Co 编译器源码 + ProbeMain」编成 Runner，再由 Runner 绑定一段含
    /// `[Facade("System.Console")] class FancyConsole` 的源码，断言：
    ///   ① `IsFacadeClass` 命中、`GetClassFacadeTarget` == "System.Console"（去引号）；
    ///   ② 普通类 `IsFacadeClass == false`、目标为 ""；
    ///   ③ 绑定 0 诊断。
    /// B1 只建立单一数据源（不改发射行为）；B3 再让 IL 后端按此标志重定向到 BCL。
    /// </summary>
    public class FacadeBindingProbe
    {
        private readonly ITestOutputHelper _o;
        public FacadeBindingProbe(ITestOutputHelper o) { _o = o; }

        private const string FacadeSource = @"using System

namespace MyTest
{
    [Facade(""System.Console"")]
    class FancyConsole
    {
    }

    [Facade(""System.IDisposable"")]
    interface FancyDisposable
    {
        function Dispose(): void
    }

    class Plain
    {
    }
}
";

        [Fact]
        public void FacadeAttribute_Binds_Target_And_PlainClass_StaysNonFacade()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            Assert.NotNull(root);

            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();

            var work = Path.Combine(Path.GetTempPath(), "facadeprobe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var sourcePath = Path.Combine(work, "facade.co");
            File.WriteAllText(sourcePath, FacadeSource);

            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse(ProbeMain));
            var comp = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(),
                "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(4)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = work,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(runnerDll);
            psi.ArgumentList.Add(sourcePath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var so = proc.StandardOutput.ReadToEndAsync();
            var se = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(300000))
            {
                try { proc.Kill(true); } catch { }
                proc.WaitForExit(5000);
            }

            var stdout = so.Result;
            var stderr = se.Result;
            _o.WriteLine("stdout: " + stdout.Replace("\r", "").Replace("\n", " | "));
            if (stderr.Length > 0)
            {
                _o.WriteLine("stderr: " + stderr.Substring(0, Math.Min(400, stderr.Length)));
            }

            Assert.True(proc.ExitCode == 42,
                $"expected exit 42, got {proc.ExitCode}; stdout=[{stdout}] stderr=[{stderr}]");
            Assert.Contains("#FACADE console=System.Console iface=System.IDisposable plain=", stdout);
        }

        private const string ProbeMain =
            "using Cocoa.CodeAnalysis.Binding\n" +
            "using System\n" +
            "\n" +
            "function Main(args: string[]): i32\n" +
            "{\n" +
            "    let src = File.ReadAllText(args[0])\n" +
            "    let b = Binder.Create(src)\n" +
            "    b.BindCompilationUnit()\n" +
            "    if b.DiagnosticCount() > 0\n" +
            "    {\n" +
            "        Console.WriteLine(\"#DIAGS=\" + string(b.DiagnosticCount()))\n" +
            "        var d = 0\n" +
            "        while d < b.DiagnosticCount()\n" +
            "        {\n" +
            "            Console.WriteLine(\"#D \" + b.DiagnosticAt(d))\n" +
            "            d = d + 1\n" +
            "        }\n" +
            "        return 3\n" +
            "    }\n" +
            "    var consoleTarget = \"<none>\"\n" +
            "    var ifaceTarget = \"<none>\"\n" +
            "    var plainTarget = \"<none>\"\n" +
            "    var foundConsole = false\n" +
            "    var foundIface = false\n" +
            "    var foundPlain = false\n" +
            "    var i = 0\n" +
            "    while i < b.GetClassCount()\n" +
            "    {\n" +
            "        Console.WriteLine(\"#CLASS \" + string(i) + \" \" + b.GetClassName(i) + \" iface=\" + string(b.IsFacadeClass(i)) + \" target=\" + b.GetClassFacadeTarget(i))\n" +
            "        let n = b.GetClassName(i)\n" +
            "        if n == \"FancyConsole\"\n" +
            "        {\n" +
            "            foundConsole = true\n" +
            "            if b.IsFacadeClass(i) { consoleTarget = b.GetClassFacadeTarget(i) }\n" +
            "        }\n" +
            "        if n == \"FancyDisposable\"\n" +
            "        {\n" +
            "            foundIface = true\n" +
            "            if b.IsFacadeClass(i) { ifaceTarget = b.GetClassFacadeTarget(i) }\n" +
            "        }\n" +
            "        if n == \"Plain\"\n" +
            "        {\n" +
            "            foundPlain = true\n" +
            "            if b.IsFacadeClass(i) { plainTarget = \"!FACADE\" }\n" +
            "            else { plainTarget = b.GetClassFacadeTarget(i) }\n" +
            "        }\n" +
            "        i = i + 1\n" +
            "    }\n" +
            "    Console.WriteLine(\"#FACADE console=\" + consoleTarget + \" iface=\" + ifaceTarget + \" plain=\" + plainTarget)\n" +
            "    if !foundConsole || consoleTarget != \"System.Console\" { return 1 }\n" +
            "    if !foundIface || ifaceTarget != \"System.IDisposable\" { return 4 }\n" +
            "    if !foundPlain || plainTarget != \"\" { return 2 }\n" +
            "    return 42\n" +
            "}\n";
    }
}
