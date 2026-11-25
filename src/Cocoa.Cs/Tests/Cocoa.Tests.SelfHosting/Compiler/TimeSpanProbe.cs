using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// SDK `System.Core/TimeSpan.co` 是纯 Cocoa struct（i64 ticks，无 facade）。
    /// 本探针把该 SDK 源文件与用户程序拼接后交给自举 Co 编译器，编译并运行，
    /// 断言构造/工厂/属性/加法/比较/取负/Duration/值拷贝语义全部正确（exit 42）。
    /// </summary>
    public class TimeSpanProbe
    {
        private readonly ITestOutputHelper _o;
        public TimeSpanProbe(ITestOutputHelper o) { _o = o; }

        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "TimeSpan.co")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return dir!;
        }

        private int RunSdkCo(string userSource, string name)
        {
            var sdk = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Cocoa.SDK", "System.Core", "TimeSpan.co"));
            var hex = SelfHostedEndToEndTests.RunSelfDriver(sdk + "\n" + userSource);
            if (hex.StartsWith("ERR:", StringComparison.Ordinal))
            {
                Assert.True(false, "自编失败: " + hex.Substring(0, Math.Min(500, hex.Length)));
            }

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-timespan-co", Guid.NewGuid().ToString("N"));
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
            if (err.Length > 0)
            {
                _o.WriteLine(name + " stderr=" + err.Substring(0, Math.Min(400, err.Length)));
            }

            return proc.ExitCode;
        }

        [Fact]
        public void Factories_Properties_Arithmetic_Compare()
        {
            var program =
                "using System\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let a = TimeSpan.FromMilliseconds(1500)\n" +
                "    let b = TimeSpan.FromSeconds(2)\n" +
                "    let c = a.Add(b)\n" +
                "    let ms = i32(c.TotalMilliseconds)\n" +
                "    let day = TimeSpan.FromDays(1)\n" +
                "    let hours = i32(day.TotalHours)\n" +
                "    let minute = TimeSpan.FromMinutes(1)\n" +
                "    let seconds = i32(minute.TotalSeconds)\n" +
                "    let cmp = c.CompareTo(b)\n" +
                "    let cmp2 = TimeSpan.Compare(a, b)\n" +
                "    let diff = b.Subtract(c)\n" +
                "    let dur = diff.Duration()\n" +
                "    let durMs = i32(dur.Ticks / 10000)\n" +
                "    return (ms - 3500) + (hours - 24) + (seconds - 60) + (cmp - 1) + (cmp2 + 1) +\n" +
                "        (durMs - 1500) + 42\n" +
                "}\n";
            Assert.Equal(42, RunSdkCo(program, "TimeSpanBasic"));
        }

        [Fact]
        public void CopySemantics_And_Equals()
        {
            var program =
                "using System\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let a = TimeSpan.FromMilliseconds(1500)\n" +
                "    var z = a\n" +
                "    z._ticks = 1\n" +
                "    if a.Ticks == z.Ticks\n" +
                "    {\n" +
                "        return 98\n" +
                "    }\n" +
                "    let same = a.Equals(TimeSpan.FromMilliseconds(1500))\n" +
                "    if !same\n" +
                "    {\n" +
                "        return 97\n" +
                "    }\n" +
                "    return 42\n" +
                "}\n";
            Assert.Equal(42, RunSdkCo(program, "TimeSpanCopy"));
        }
    }
}
