using System;
using System.Collections.Generic;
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
    /// <summary>
    /// 接口语义差分探针（IL 轨）：同一份源码分别由 self-host 编译器（C# Emit 编译 .co 源码得的
    /// 发射器）与 Cs 参考发射器编译 → 各自落盘 → `dotnet x.dll` 运行 → 比对 exit code / stdout。
    /// 覆盖：接口局部变量/参数分派（隐式 class→interface 转换）、多实现、以及接口 is/as 的
    /// 拒绝诊断（三后端一致先拒，消息逐字对齐 Cs ReportIsAsUnsupportedTarget）。
    /// </summary>
    public class InterfaceDifferentialProbe
    {
        private readonly ITestOutputHelper _o;
        public InterfaceDifferentialProbe(ITestOutputHelper o) { _o = o; }

        private static readonly (string Name, string Source, bool ExpectDiagnostic)[] Cases =
        {
            ("ctrl-plain-main", "function Main(): i32 { return 4 }\n", false),
            ("ctrl-class-call", "class C { public function Get(): i32 { return 7 } }\nfunction Main(): i32 { let c = new C() return c.Get() }\n", false),
            ("unbox-i32", "function Main(): i32 { let o: object = 41 let x: i32 = (i32)o return x + 1 }\n", false),
            ("unbox-bool", "function Main(): i32 { let o: object = true let b: bool = (bool)o if b { return 42 } return 1 }\n", false),
            ("unbox-struct", "struct P { public field v: i32 public constructor(x: i32) { v = x } }\nfunction Main(): i32 { let o: object = new P(41) let p: P = (P)o return p.v + 1 }\n", false),
            ("unbox-iface", "[Facade(\"System.IComparable\")]\ninterface IBoxed { function CompareTo(o: object): i32 }\nfunction Main(): i32 { let o: object = 41 let c: IBoxed = (IBoxed)o let x: i32 = (i32)c return x + 1 }\n", false),
            ("iface-direct-call", "interface I { function Get(): i32 }\nclass C extends I { public function Get(): i32 { return 7 } }\nfunction Main(): i32 { let c = new C() return c.Get() }\n", false),
            ("iface-local-dispatch", "interface I { function Get(): i32 }\nclass C extends I { public function Get(): i32 { return 7 } }\nfunction Main(): i32 { let c = new C() let i: I = c return i.Get() }\n", false),
            ("iface-param", "interface I { function Get(): i32 }\nclass C extends I { public function Get(): i32 { return 5 } }\nfunction UseI(x: I): i32 { return x.Get() }\nfunction Main(): i32 { let c = new C() return UseI(c) }\n", false),
            ("two-impls", "interface I { function Get(): i32 }\nclass A extends I { public function Get(): i32 { return 1 } }\nclass B extends I { public function Get(): i32 { return 2 } }\nfunction Main(): i32 { let a = new A() let b = new B() let ai: I = a let bi: I = b return ai.Get() * 10 + bi.Get() }\n", false),
            ("iface-explicit-impl", "interface I { function Get(): i32 }\nclass C extends I { public function I.Get(): i32 { return 7 } }\nfunction Main(): i32 { let c = new C() let i: I = c return i.Get() }\n", false),
            ("iface-explicit-two", "interface I { function A(): i32 function B(): i32 }\nclass C extends I { public function I.A(): i32 { return 3 } public function I.B(): i32 { return 4 } }\nfunction Main(): i32 { let c = new C() let i: I = c return i.A() * 10 + i.B() }\n", false),
            ("iface-inherited-member", "interface IBase { function Count(): i32 }\ninterface IDerived extends IBase { function Name(): i32 }\nclass C extends IDerived { public function Count(): i32 { return 3 } public function Name(): i32 { return 4 } }\nfunction Use(d: IDerived): i32 { return d.Count() + d.Name() }\nfunction Main(): i32 { let c = new C() return Use(c) }\n", false),
            ("iface-inherited-property", "interface IBase { property Count: i32 { get; } }\ninterface IDerived extends IBase { function Name(): i32 }\nclass C extends IDerived { public property Count: i32 { get { return 5 } } public function Name(): i32 { return 2 } }\nfunction Use(d: IDerived): i32 { return d.Count + d.Name() }\nfunction Main(): i32 { let c = new C() return Use(c) }\n", false),
            ("iface-is-rejected", "interface I { function Get(): i32 }\nclass C extends I { public function Get(): i32 { return 7 } }\nfunction Main(): i32 { let c = new C() let b = c is I return 0 }\n", true),
            ("iface-as-rejected", "interface I { function Get(): i32 }\nclass C extends I { public function Get(): i32 { return 7 } }\nfunction Main(): i32 { let c = new C() let i = c as I return 0 }\n", true),
        };

        [Fact]
        public void Interface_Semantics_Match_CScharp()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var work = Path.Combine(Path.GetTempPath(), "ifdiff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse("using System\nfunction Main(args: string[]): i32\n{\n" +
                "    let s = System.IO.File.ReadAllText(args[0])\n" +
                "    let h = Cocoa.CodeGen.IlDriver.BuildDllHex(s)\n" +
                "    System.Console.WriteLine(\"R:\" + h)\n    return 0\n}\n"));
            var runnerComp = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var runnerDiags = runnerComp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(runnerDiags.HasErrors(), "runner emit: " + string.Join(" | ", runnerDiags.Where(d => d.IsError).Select(d => d.Message).Take(4)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + Environment.Version + "\"}}}");
            var asm = Assembly.LoadFile(runnerDll);
            var driverType = asm.GetType("Cocoa.CodeGen.IlDriver", true)!;
            var build = driverType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == "BuildDllHex" && m.GetParameters().Length == 1);

            var failures = new List<string>();
            foreach (var c in Cases)
            {
                string selfHost;
                try
                {
                    var hex = (string)build.Invoke(null, new object[] { c.Source })!;
                    selfHost = RunHex(work, c.Name + ".sh", hex);
                }
                catch (TargetInvocationException ex)
                {
                    selfHost = "SELFHOST EX " + ex.InnerException!.GetType().Name + ": " + ex.InnerException.Message;
                }

                var csDll = Path.Combine(work, c.Name + ".cs.dll");
                var csDiags = Compilation.Create(
                        new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location },
                        SyntaxTree.Parse(c.Source))
                    .Emit("Prog", csDll, IlTarget.Default, emitLibrary: false);
                var csharp = csDiags.HasErrors()
                    ? "COMPILE-ERR: " + string.Join(" | ", csDiags.Where(d => d.IsError).Select(d => d.Message).Take(3))
                    : RunDll(work, c.Name + ".cs", csDll);

                var selfNorm = Normalize(selfHost);
                var csNorm = Normalize(csharp);
                var matched = selfNorm == csNorm;
                if (!matched || c.ExpectDiagnostic != selfHost.Contains("COMPILE-ERR:"))
                {
                    failures.Add($"{c.Name}: self=[{selfHost}] cs=[{csharp}] expectDiagnostic={c.ExpectDiagnostic}");
                }

                _o.WriteLine(c.Name + ": " + (matched ? "MATCH" : "DIFF") + " | selfhost=[" + selfHost + "] cs=[" + csharp + "]");
            }

            Assert.True(failures.Count == 0, "\n" + string.Join("\n", failures));
        }

        /// <summary>错误路径归一：self-host "COMPILE-ERR: ERR:error: MSG" 与 Cs "COMPILE-ERR: MSG" 取 MSG。</summary>
        private static string Normalize(string result)
        {
            const string prefix = "COMPILE-ERR: ";
            if (!result.StartsWith(prefix, StringComparison.Ordinal))
                return result;
            var msg = result.Substring(prefix.Length);
            if (msg.StartsWith("ERR:", StringComparison.Ordinal))
                msg = msg.Substring(4);
            if (msg.StartsWith("error: ", StringComparison.Ordinal))
                msg = msg.Substring(7);
            return "COMPILE-ERR: " + msg.Trim();
        }

        private static string RunHex(string work, string name, string hex)
        {
            if (!hex.StartsWith("4d5a", StringComparison.OrdinalIgnoreCase))
                return "COMPILE-ERR: " + hex;
            var dll = Path.Combine(work, name + ".dll");
            File.WriteAllBytes(dll, Convert.FromHexString(hex));
            return RunDll(work, name, dll);
        }

        private static string RunDll(string work, string name, string dll)
        {
            File.WriteAllText(Path.Combine(work, name + ".runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = work,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(dll);
            using var p = System.Diagnostics.Process.Start(psi)!;
            var ot = p.StandardOutput.ReadToEndAsync();
            var et = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120000)) { try { p.Kill(true); } catch { } p.WaitForExit(5000); }
            var outText = ot.Result.Replace("\r", "").Replace("\n", "|");
            var errText = et.Result.Replace("\r", "").Replace("\n", "|");
            var err = errText.Length > 160 ? errText.Substring(0, 160) : errText;
            return "exit=" + p.ExitCode + " out=[" + outText + "]" + (err.Length > 0 ? " err=[" + err + "]" : "");
        }
    }
}
