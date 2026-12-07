using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// B3：facade 类成员在 **Co 自举编译器** 里重定向到 BCL 的发射闸。
    /// 覆盖：静态 facade 调用（System.Console.WriteLine）、facade 类方法体不再发射（其内 syscall 不再解析）、
    /// 非 facade 代码调用 facade 静态成员（String.IsNullOrEmpty）。
    /// </summary>
    public class FacadeEmitProbe
    {
        private readonly ITestOutputHelper _o;
        public FacadeEmitProbe(ITestOutputHelper o) { _o = o; }

        private void AssertRuns(string source, string name, int expectedExit, string? expectedStdout = null)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(source);
            Assert.False(hex.StartsWith("ERR:", StringComparison.Ordinal), name + " emit failed: " + hex.Substring(0, Math.Min(500, hex.Length)));

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-facade-co", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, name + ".dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, name + ".runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = dir,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var errTask = proc.StandardError.ReadToEndAsync();
            var outTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(60000))
            {
                try { proc.Kill(true); } catch { }
                proc.WaitForExit(5000);
            }

            var err = errTask.Result;
            var stdout = outTask.Result;
            if (err.Length > 0)
            {
                _o.WriteLine(name + " stderr=" + err.Substring(0, Math.Min(400, err.Length)));
            }

            _o.WriteLine(name + " exit=" + proc.ExitCode + " stdout=" + stdout.Replace("\r", "").Replace("\n", "\\n"));
            Assert.True(err.Length == 0, name + " runtime stderr: " + err.Substring(0, Math.Min(400, err.Length)));
            Assert.Equal(expectedExit, proc.ExitCode);
            if (expectedStdout != null)
            {
                Assert.Contains(expectedStdout, stdout);
            }
        }

        // 最小 SDK 形态：facade 类 + syscall 前口。
        private const string MiniLib =
            "namespace System.Syscall\n" +
            "{\n" +
            "    class ConsoleSyscall\n" +
            "    {\n" +
            "        syscall function WriteLine(text: object): void\n" +
            "    }\n" +
            "}\n" +
            "namespace System\n" +
            "{\n" +
            "    [Facade(\"System.Console\")]\n" +
            "    class Console\n" +
            "    {\n" +
            "        public static function WriteLine(text: string): void\n" +
            "        {\n" +
            "            ConsoleSyscall.WriteLine(text)\n" +
            "        }\n" +
            "    }\n" +
            "}\n";

        [Fact]
        public void StaticFacade_ConsoleWriteLine_Redirects_To_Bcl()
        {
            var src = MiniLib +
                "using System\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    System.Console.WriteLine(\"facade-ok\")\n" +
                "    return 0\n" +
                "}\n";
            AssertRuns(src, "FacadeConsole", 0, "facade-ok");
        }

        [Fact]
        public void NonFacade_Calls_Facade_Static_StringIsNullOrEmpty()
        {
            var lib =
                "namespace System\n" +
                "{\n" +
                "    [Facade(\"System.String\")]\n" +
                "    class String\n" +
                "    {\n" +
                "        public static function IsNullOrEmpty(s: string): bool { return false }\n" +
                "    }\n" +
                "}\n" +
                "class Checker\n" +
                "{\n" +
                "    public static function Empty(s: string): bool\n" +
                "    {\n" +
                "        return String.IsNullOrEmpty(s)\n" +
                "    }\n" +
                "}\n";
            var src = lib +
                "using System\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    var ok = 0\n" +
                "    if Checker.Empty(\"\") { ok = ok + 1 }\n" +
                "    if !Checker.Empty(\"x\") { ok = ok + 2 }\n" +
                "    return ok\n" +
                "}\n";
            AssertRuns(src, "FacadeStringStatic", 3);
        }

        /// <summary>
        /// facade interface（IDisposable）不发射 TypeDef；实现类的 InterfaceImpl 应指向
        /// BCL TypeRef（tag 1）而不是本地 TypeDef 行。类型可加载 + Dispose 可调用即通过。
        /// </summary>
        [Fact]
        public void FacadeInterface_Implements_Bcl_TypeRef()
        {
            var src =
                "namespace System\n" +
                "{\n" +
                "    [Facade(\"System.IDisposable\")]\n" +
                "    interface IDisposable\n" +
                "    {\n" +
                "        function Dispose(): void\n" +
                "    }\n" +
                "}\n" +
                "class Res extends IDisposable\n" +
                "{\n" +
                "    public function Dispose(): void { }\n" +
                "}\n" +
                // facade 类型作为字段：字段签名必须指向 BCL TypeRef（若仍指本地 TypeDef 行会被 CLR 拒绝）。
                "class Holder\n" +
                "{\n" +
                "    private field _d: IDisposable\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let r = new Res()\n" +
                "    r.Dispose()\n" +
                "    let h = new Holder()\n" +
                "    return 42\n" +
                "}\n";
            AssertRuns(src, "FacadeIface", 42);
        }

        /// <summary>所有类都是 facade → TypeDef 表只剩 &lt;Module&gt;/&lt;CocoaTopLevel&gt;，不能出空/越界行。</summary>
        [Fact]
        public void AllFacadeClasses_NoUserTypeDefs()
        {
            var src =
                "namespace System\n" +
                "{\n" +
                "    [Facade(\"System.Math\")]\n" +
                "    class Math\n" +
                "    {\n" +
                "        public static function Abs(x: i32): i32 { return x }\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    return System.Math.Abs(-7)\n" +
                "}\n";
            AssertRuns(src, "AllFacade", 7);
        }

        /// <summary>
        /// facade 实例路径：`new FileInfo(path)` → BCL ctor；`.Exists` → get_Exists（返回值）；
        /// `Refresh()` → void 实例方法（栈增量必须为 0-1）。用测试程序集自身路径保证文件存在。
        /// </summary>
        [Fact]
        public void FacadeInstance_CtorPropertyMethod()
        {
            // facade 声明（只用于绑定；方法体不发射，重定向到 BCL）。
            var lib =
                "namespace System.IO\n" +
                "{\n" +
                "    [Facade(\"System.IO.DirectoryInfo\")]\n" +
                "    class DirectoryInfo\n" +
                "    {\n" +
                "        public constructor(path: string) { }\n" +
                "        public property Exists: bool { get { return false } }\n" +
                "    }\n" +
                "    [Facade(\"System.IO.FileInfo\")]\n" +
                "    class FileInfo\n" +
                "    {\n" +
                "        public constructor(path: string) { }\n" +
                "        public property Exists: bool { get { return false } }\n" +
                "        public property Length: i64 { get { return 0 } }\n" +
                "        public function Refresh(): void { }\n" +
                "    }\n" +
                "}\n";
            var filePath = typeof(FacadeEmitProbe).Assembly.Location.Replace("\\", "/");
            var src = lib +
                "using System\n" +
                "using System.IO\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let d = new DirectoryInfo(\"C:/Windows\")\n" +
                "    if !d.Exists { return 1 }\n" +
                "    let f = new FileInfo(\"" + filePath + "\")\n" +
                "    if !f.Exists { return 2 }\n" +
                "    if i32(f.Length) < 1 { return 3 }\n" +
                "    f.Refresh()\n" +
                "    return 42\n" +
                "}\n";
            AssertRuns(src, "FacadeInstance", 42);
        }
    }
}
