using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// SDK `System.Core/DateTime.co`（纯 Cocoa struct，无 facade）在 **Co 自举编译器**
    /// 下编译并运行：公历换算（Year/Month/Day/DayOfWeek/DayOfYear）、时分秒/毫秒、
    /// AddDays/AddHours、Date/TimeOfDay、IsLeapYear/DaysInMonth、Compare/CompareTo、值拷贝。
    /// 与 `DateTimeSdkTests`（Cs 前端 + IL 后端）成对，证明两端 1:1。
    /// </summary>
    public class DateTimeProbe
    {
        private readonly ITestOutputHelper _o;
        public DateTimeProbe(ITestOutputHelper o) { _o = o; }

        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "DateTime.co")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return dir!;
        }

        private int RunSdkCo(string userSource, string name)
        {
            var core = Path.Combine(RepoRoot(), "src", "Cocoa.SDK", "System.Core");
            var sdk = File.ReadAllText(Path.Combine(core, "Syscall", "ClockSyscall.co")) + "\n" +
                      File.ReadAllText(Path.Combine(core, "TimeSpan.co")) + "\n" +
                      File.ReadAllText(Path.Combine(core, "DateTime.co"));
            var hex = SelfHostedEndToEndTests.RunSelfDriver(sdk + "\n" + userSource);
            if (hex.StartsWith("ERR:", StringComparison.Ordinal))
            {
                Assert.True(false, "编译失败: " + hex.Substring(0, Math.Min(500, hex.Length)));
            }

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-datetime-co", Guid.NewGuid().ToString("N"));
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
        public void Calendar_Time_Arithmetic_Compare()
        {
            var program =
                "using System\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let dt = new DateTime(2024, 2, 29, 13, 45, 30)\n" +
                "    if dt.Year != 2024 { return 1 }\n" +
                "    if dt.Month != 2 { return 2 }\n" +
                "    if dt.Day != 29 { return 3 }\n" +
                "    if dt.Hour != 13 { return 4 }\n" +
                "    if dt.Minute != 45 { return 5 }\n" +
                "    if dt.Second != 30 { return 6 }\n" +
                "    if dt.Millisecond != 0 { return 7 }\n" +
                "    if dt.DayOfWeek != 4 { return 8 }\n" +
                "    if dt.DayOfYear != 60 { return 9 }\n" +
                "    let jan1 = new DateTime(2024, 1, 1)\n" +
                "    let feb1 = jan1.AddDays(31)\n" +
                "    if feb1.Month != 2 { return 10 }\n" +
                "    if feb1.Day != 1 { return 11 }\n" +
                "    if DateTime.DaysInMonth(2024, 2) != 29 { return 12 }\n" +
                "    if DateTime.DaysInMonth(2023, 2) != 28 { return 13 }\n" +
                "    if DateTime.DaysInMonth(2024, 4) != 30 { return 14 }\n" +
                "    if !DateTime.IsLeapYear(2024) { return 15 }\n" +
                "    if DateTime.IsLeapYear(2023) { return 16 }\n" +
                "    if DateTime.IsLeapYear(1900) { return 17 }\n" +
                "    let dateOnly = dt.Date\n" +
                "    if dateOnly.Hour != 0 { return 18 }\n" +
                "    let midnight = new DateTime(2024, 2, 29)\n" +
                "    if dateOnly.Ticks != midnight.Ticks { return 19 }\n" +
                "    let tod = dt.TimeOfDay\n" +
                "    if tod.Ticks != 495300000000 { return 20 }\n" +
                "    let same = new DateTime(2024, 2, 29, 13, 45, 30)\n" +
                "    if dt.CompareTo(same) != 0 { return 21 }\n" +
                "    if DateTime.Compare(jan1, feb1) != -1 { return 22 }\n" +
                "    let later = dt.AddHours(11)\n" +
                "    if later.Day != 1 { return 23 }\n" +
                "    if later.Month != 3 { return 24 }\n" +
                "    let fromTicks = DateTime.FromTicks(dt.Ticks)\n" +
                "    if fromTicks.Ticks != dt.Ticks { return 25 }\n" +
                "    let now = DateTime.UtcNow()\n" +
                "    if now.Year < 2024 { return 26 }\n" +
                "    if DateTime.Compare(now, midnight) != 1 { return 27 }\n" +
                "    return 42\n" +
                "}\n";
            Assert.Equal(42, RunSdkCo(program, "DateTimeBasic"));
        }

        [Fact]
        public void CopySemantics_And_Equals()
        {
            var program =
                "using System\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let a = new DateTime(2024, 6, 15)\n" +
                "    var z = a\n" +
                "    z._ticks = 0\n" +
                "    if a.Year != 2024 { return 91 }\n" +
                "    if !a.Equals(new DateTime(2024, 6, 15)) { return 92 }\n" +
                "    if a.DayOfWeek != 6 { return 93 }\n" +
                "    return 42\n" +
                "}\n";
            Assert.Equal(42, RunSdkCo(program, "DateTimeCopy"));
        }
    }
}
