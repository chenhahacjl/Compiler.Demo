using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// 独立自测主路径：用固化的 self-host 编译器（tools/cocoa-co/bootstrap/Cocoa.Cli.dll，
    /// 不含 Cs 前端）编译「全量 Co 编译器源码 + Co 测试套件」并运行，要求 exit=0 且 FAIL: 0。
    /// 全程不依赖 Cs 源码/dotnet build，只依赖 .NET 运行时。
    /// </summary>
    public class SelfHostSelfTestProbe
    {
        private readonly ITestOutputHelper _o;
        public SelfHostSelfTestProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void Check()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);

            var bootstrap = Path.Combine(root!, "tools", "cocoa-co", "bootstrap", "Cocoa.Cli.dll");
            Assert.True(File.Exists(bootstrap), "缺少 self-host bootstrap: " + bootstrap);

            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var testsDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Tests");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(testsDir, "*.co", SearchOption.AllDirectories))
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToArray();

            var work = Path.Combine(Path.GetTempPath(), "shtest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var master = Path.Combine(work, "master.co");
            var sb = new StringBuilder();
            foreach (var f in files)
            {
                sb.Append(File.ReadAllText(f));
                sb.Append('\n');
            }
            File.WriteAllText(master, sb.ToString());
            _o.WriteLine("master: " + files.Length + " files, " + new FileInfo(master).Length + " bytes");

            var testsDll = Path.Combine(work, "tests.dll");
            var compileOut = Run("dotnet", work, 900000, bootstrap, "compile", master, testsDll);
            _o.WriteLine("compile exit=" + compileOut.code + " out=" + Trim(compileOut.ou) + " err=" + Trim(compileOut.er));
            Assert.True(File.Exists(testsDll) && new FileInfo(testsDll).Length > 1000,
                "self-host 编译测试套件未产出有效 dll: " + Trim(compileOut.er));

            File.WriteAllText(Path.Combine(work, "tests.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var runOut = Run("dotnet", work, 600000, testsDll);
            var stdout = runOut.ou.Replace("\r", "");
            _o.WriteLine("run exit=" + runOut.code + " err=" + Trim(runOut.er));
            _o.WriteLine("summary: " + (stdout.Split('\n').FirstOrDefault(l => l.StartsWith("PASS:")) ?? "<none>"));
            if (runOut.code != 0)
            {
                foreach (var l in stdout.Split('\n').Where(l => l.StartsWith("FAIL ")).Take(20))
                    _o.WriteLine(l);
            }

            Assert.True(runOut.code == 0, "self-host 测试套件退出码非 0: " + runOut.code);
            Assert.True(stdout.Contains("FAIL: 0"), "self-host 测试套件存在失败断言");
        }

        private static (int code, string ou, string er) Run(string exe, string cwd, int timeoutMs, params string[] args)
        {
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            // 先读后等：避免大输出撑满管道造成假死锁
            var ot = p.StandardOutput.ReadToEndAsync();
            var et = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                p.WaitForExit(5000);
                throw new TimeoutException(exe + " 超时 " + timeoutMs + "ms");
            }
            return (p.ExitCode, ot.Result, et.Result);
        }

        private static string Trim(string s) => s.Length <= 200 ? s.Replace("\n", "\\n") : s.Substring(0, 200).Replace("\n", "\\n");
    }
}
