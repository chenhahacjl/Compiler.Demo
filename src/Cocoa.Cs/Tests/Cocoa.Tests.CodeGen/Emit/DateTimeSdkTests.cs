using System;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Cocoa.Tests.CodeGen.Emit
{
    /// <summary>
    /// SDK `System.Core/DateTime.co`（纯 Cocoa struct，无 facade）在 **Cs 前端 + IL 后端** 下
    /// 编译运行：公历换算（Year/Month/Day/DayOfWeek/DayOfYear）、时分秒/毫秒、
    /// AddDays/AddHours、Date/TimeOfDay、IsLeapYear/DaysInMonth、Compare/CompareTo、值拷贝。
    /// 与 `DateTimeProbe`（Co 自举编译器）成对，证明两端 1:1。
    /// </summary>
    public class DateTimeSdkTests
    {
        private static int _exeSeq;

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

        private static int EmitAndRun(string userSource, string name)
        {
            var core = Path.Combine(RepoRoot(), "src", "Cocoa.SDK", "System.Core");
            var syntaxTrees = new[]
            {
                Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(Path.Combine(core, "Syscall", "ClockSyscall.co"))),
                Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(Path.Combine(core, "TimeSpan.co"))),
                Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(File.ReadAllText(Path.Combine(core, "DateTime.co"))),
                Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(userSource),
            };

            var compilation = Cocoa.CodeAnalysis.Compilation.Create(
                "Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location },
                syntaxTrees);

            var exePath = Path.Combine(Path.GetTempPath(), "cocoa-datetime-sdk", $"{Environment.ProcessId:x}{Interlocked.Increment(ref _exeSeq):x3}-{name}.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(exePath)!);

            var diagnostics = compilation.Emit(
                name,
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location },
                exePath,
                Cocoa.Targeting.IlTarget.Parse("net9.0"));

            var diagText = string.Join("\n", diagnostics);
            if (diagText.Length > 0)
            {
                Assert.True(false, "Diagnostics:\n" + diagText);
            }

            Assert.True(File.Exists(exePath));

            var psi = new ProcessStartInfo("dotnet", $"\"{exePath}\"")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var process = Process.Start(psi)!;
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(15000);
            if (stderr.Length > 0)
            {
                Assert.True(false, $"exit={process.ExitCode}\n[stderr]\n{stderr}");
            }

            return process.ExitCode;
        }

        [Fact]
        public void DateTime_Calendar_Time_Arithmetic_Compare()
        {
            var source = @"
using System

function Main(): i32
{
    let dt = new DateTime(2024, 2, 29, 13, 45, 30)
    if dt.Year != 2024 { return 1 }
    if dt.Month != 2 { return 2 }
    if dt.Day != 29 { return 3 }
    if dt.Hour != 13 { return 4 }
    if dt.Minute != 45 { return 5 }
    if dt.Second != 30 { return 6 }
    if dt.Millisecond != 0 { return 7 }
    if dt.DayOfWeek != 4 { return 8 }
    if dt.DayOfYear != 60 { return 9 }

    let jan1 = new DateTime(2024, 1, 1)
    let feb1 = jan1.AddDays(31)
    if feb1.Month != 2 { return 10 }
    if feb1.Day != 1 { return 11 }

    if DateTime.DaysInMonth(2024, 2) != 29 { return 12 }
    if DateTime.DaysInMonth(2023, 2) != 28 { return 13 }
    if DateTime.DaysInMonth(2024, 4) != 30 { return 14 }
    if !DateTime.IsLeapYear(2024) { return 15 }
    if DateTime.IsLeapYear(2023) { return 16 }
    if DateTime.IsLeapYear(1900) { return 17 }

    let dateOnly = dt.Date
    if dateOnly.Hour != 0 { return 18 }
    let midnight = new DateTime(2024, 2, 29)
    if dateOnly.Ticks != midnight.Ticks { return 19 }

    let tod = dt.TimeOfDay
    if tod.Ticks != 495300000000 { return 20 }

    let same = new DateTime(2024, 2, 29, 13, 45, 30)
    if dt.CompareTo(same) != 0 { return 21 }
    if DateTime.Compare(jan1, feb1) != -1 { return 22 }

    let later = dt.AddHours(11)
    if later.Day != 1 { return 23 }
    if later.Month != 3 { return 24 }

    var copy = dt
    copy._ticks = 0
    if dt.Year != 2024 { return 25 }

    let fromTicks = DateTime.FromTicks(dt.Ticks)
    if fromTicks.Ticks != dt.Ticks { return 26 }

    let now = DateTime.UtcNow()
    if now.Year < 2024 { return 27 }
    if DateTime.Compare(now, midnight) != 1 { return 28 }

    let local = DateTime.Now()
    if local.Year < 2024 { return 29 }
    let offset = local.Ticks - now.Ticks
    if offset < i64(-864000000000) || offset > i64(864000000000) { return 30 }
    let today = DateTime.Today()
    if today.Hour != 0 { return 31 }

    return 42
}";
            Assert.Equal(42, EmitAndRun(source, "DateTimeBasic"));
        }
    }
}
