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
    /// 发射阶段现状（未过闸，仅记录）：SDK 用到 i16/u16/u32/u64/f32/f64/nint 等元素类型，
    /// self-host IlDriver 的 TypeRef 行号仍是手写布局，只注册了 i32/i64/char/double/bool/string/object，
    /// 因此首个发射错误是 `Unresolved array element type: f64`（Math/Array 的 f64[]）。
    /// 下一步（独立的类型注册重构）完成后，这里再升级为「编译 + 运行」断言。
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
