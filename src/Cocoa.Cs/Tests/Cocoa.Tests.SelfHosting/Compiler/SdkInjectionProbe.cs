using System;
using System.Collections.Generic;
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
    /// SDK 源码注入的**绑定阶段**回归闸：把用户程序 + 63 个 SDK 文件（暂排除含泛型接口声明的
    /// Enumerable.co）注入 self-host Binder，要求 0 诊断。
    /// 这条闸门锁住两个已修的 1:1 缺口：
    ///   1) 派生类方法体内裸用继承字段（FileHandle/ProcessHandle 的 `Raw`）——字段查找沿 BaseType 链；
    ///   2) 同名重载的裸调用按 arity 选版本（Lock.TryEnter(i32) 里调 TryEnter()）。
    /// 发射阶段：TypeRef 已按需注册，B3 起 facade 类不再发射方法体、静态成员直链 BCL。
    /// 全 SDK 同注时剩余阻塞是非 facade 体里的 syscall 内建（EnvironmentSyscall / StringFromChars），
    /// 故另设 `SdkFacadeSlice_CompilesAndRuns` 用 Math/Convert/String + Syscall 声明切片做「编译 + 实跑」断言。
    /// </summary>
    public class SdkInjectionProbe
    {
        private readonly ITestOutputHelper _o;
        public SdkInjectionProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void BinderAcceptsSdkCorpus()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var work = Path.Combine(Path.GetTempPath(), "sdkprobe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse(ProbeMain));
            var comp = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(4)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            // SDK 库源码：排除含泛型接口声明的 Enumerable.co（Co 暂不支持泛型接口定义体）。
            var genericIface = new System.Text.RegularExpressions.Regex(@"^\s*(public\s+)?interface\s+\w+\s*<",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            var sdkFiles = Directory.GetFiles(Path.Combine(root!, "src", "Cocoa.SDK"), "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var kept = new List<string>();
            var skipped = new List<string>();
            foreach (var f in sdkFiles)
            {
                var text = File.ReadAllText(f);
                if (genericIface.IsMatch(text)) skipped.Add(Path.GetFileName(f));
                else kept.Add(text);
            }

            _o.WriteLine("sdk kept=" + kept.Count + " skipped=" + string.Join(",", skipped));
            var libPath = Path.Combine(work, "lib.co");
            File.WriteAllText(libPath, string.Join("\n", kept));

            var programs = new (string Name, string Src)[]
            {
                ("math-abs", "using System\nfunction Main(): i32\n{\n    return System.Math.Abs(-7)\n}\n"),
                ("string-len", "using System\nfunction Main(): i32\n{\n    let s = \"Hello\"\n    return s.Length\n}\n"),
                ("convert-hex", "using System\nfunction Main(): i32\n{\n    let b = new u8[2]\n    b[0] = 171\n    b[1] = 205\n    let h = Convert.ToHexString(b)\n    return h.Length\n}\n"),
            };

            var allZero = true;
            foreach (var p in programs)
            {
                var programPath = Path.Combine(work, p.Name + ".co");
                File.WriteAllText(programPath, p.Src);
                var (outText, errText, exit) = Run(work, runnerDll, programPath, libPath);
                var diagLine = outText.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("#DIAGS=", StringComparison.Ordinal));
                var emitLine = outText.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("#EMIT ", StringComparison.Ordinal));
                _o.WriteLine(p.Name + ": exit=" + exit + " " + diagLine + " " + emitLine);
                if (diagLine != "#DIAGS=0")
                {
                    allZero = false;
                    _o.WriteLine("  diag dump: " + outText.Replace("\r", "").Replace("\n", " | "));
                }

                if (errText.Length > 0)
                {
                    _o.WriteLine("  stderr=" + errText.Substring(0, Math.Min(300, errText.Length)));
                }
            }

            Assert.True(allZero, "SDK 注入后 Binder 出现诊断（见上方 #DIAGS / diag dump）");
        }

        /// <summary>
        /// B3 验收：facade 静态重定向在 **Co 自举编译器** 上编译并实跑。
        /// 用最小 facade 切片（Math/Convert/String 三个 facade + Syscall 声明）而不是整个 SDK：
        /// 全 SDK 的非 facade 体还依赖 Environment/StringFromChars 等 syscall 内建（独立后续切片），
        /// 与 facade 重定向本身无关。三程序分别覆盖 Math.Abs / string.Length / Convert.ToHexString。
        /// </summary>
        [Fact]
        public void SdkFacadeSlice_CompilesAndRuns()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var core = Path.Combine(root!, "src", "Cocoa.SDK", "System.Core");
            var lib = "";
            foreach (var f in new[] { "Math.co", "Convert.co", "String.co", "IO/Enums.co", "IO/DirectoryInfo.co", "IO/Path.co", "IO/FileStream.co" })
                lib += File.ReadAllText(Path.Combine(core, f)) + "\n";
            foreach (var f in Directory.GetFiles(Path.Combine(core, "Syscall"), "*.co").OrderBy(f => f, StringComparer.Ordinal))
                lib += File.ReadAllText(f) + "\n";

            var dataFile = Path.Combine(Path.GetTempPath(), "sdk-facade-fs-probe.txt");
            File.WriteAllText(dataFile, "COCOA");
            var dataPath = dataFile.Replace('\\', '/');

            var programs = new (string Name, string Src, int Exit)[]
            {
                ("math-abs", "using System\nfunction Main(): i32\n{\n    return System.Math.Abs(-7)\n}\n", 7),
                ("string-len", "using System\nfunction Main(): i32\n{\n    let s = \"Hello\"\n    return s.Length\n}\n", 5),
                ("convert-hex", "using System\nfunction Main(): i32\n{\n    let b = new u8[2]\n    b[0] = 171\n    b[1] = 205\n    let h = Convert.ToHexString(b)\n    return h.Length\n}\n", 4),
                ("dirinfo-exists", "using System\nusing System.IO\nfunction Main(): i32\n{\n    let d = new DirectoryInfo(\"C:/Windows\")\n    if !d.Exists { return 1 }\n    return 42\n}\n", 42),
                ("filestream-read", "using System\nusing System.IO\nfunction Main(): i32\n{\n    let f = new FileStream(\"" + dataPath + "\", FileMode.Open, FileAccess.Read, FileShare.Read)\n    let b = new u8[8]\n    let n = f.Read(b, 0, 5)\n    f.Position = 0\n    let n2 = f.Read(b, 0, 1)\n    f.Close()\n    if n != 5 { return 1 }\n    if n2 != 1 { return 2 }\n    if b[0] != 67 { return 3 }\n    return 42\n}\n", 42),
            };

            foreach (var p in programs)
            {
                var hex = SelfHostedEndToEndTests.RunSelfDriver(lib + p.Src);
                if (hex.StartsWith("ERR:", StringComparison.Ordinal))
                {
                    Assert.True(false, p.Name + " 自举发射失败: " + hex.Substring(0, Math.Min(600, hex.Length)));
                }

                var dir = Path.Combine(Path.GetTempPath(), "sdk-facade-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var dll = Path.Combine(dir, p.Name + ".dll");
                File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
                File.WriteAllText(Path.Combine(dir, p.Name + ".runtimeconfig.json"),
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
                _o.WriteLine(p.Name + ": exit=" + proc.ExitCode + " stderr=" + err.Replace("\r", "").Replace("\n", " | "));
                Assert.True(err.Length == 0, p.Name + " 运行异常: " + err.Substring(0, Math.Min(400, err.Length)));
                Assert.Equal(p.Exit, proc.ExitCode);
            }
        }

        private static (string Out, string Err, int Exit) Run(string work, string runnerDll, string programPath, string libPath)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = work,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(runnerDll);
            psi.ArgumentList.Add(programPath);
            psi.ArgumentList.Add(libPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var so = proc.StandardOutput.ReadToEndAsync();
            var se = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(300000)) { try { proc.Kill(true); } catch { } proc.WaitForExit(5000); }
            return (so.Result, se.Result, proc.ExitCode);
        }

        // Runner：args[0]=用户程序, args[1]=库源码。
        // 先只做「绑定」并打印诊断数（闸门），再尝试发射并打印首错（信息性，不影响断言）。
        private const string ProbeMain =
            "using Cocoa.CodeAnalysis.Binding\n" +
            "using Cocoa.CodeGen\n" +
            "using System\n" +
            "\n" +
            "function Main(args: string[]): i32\n" +
            "{\n" +
            "    let src = File.ReadAllText(args[0])\n" +
            "    let lib = File.ReadAllText(args[1])\n" +
            "    let b = Binder.Create(src)\n" +
            "    b.IncludeLibrarySource(lib)\n" +
            "    b.BindCompilationUnit()\n" +
            "    Console.WriteLine(\"#DIAGS=\" + string(b.DiagnosticCount()))\n" +
            "    var d = 0\n" +
            "    while d < b.DiagnosticCount()\n" +
            "    {\n" +
            "        Console.WriteLine(\"#D \" + b.DiagnosticAt(d))\n" +
            "        d = d + 1\n" +
            "    }\n" +
            "    let hex = IlDriver.BuildDllHexWithLibrary(src, lib)\n" +
            "    var head = hex\n" +
            "    if head.Length > 90 { head = head.substring(0, 90) }\n" +
            "    Console.WriteLine(\"#EMIT \" + head)\n" +
            "    return 0\n" +
            "}\n";
    }
}
