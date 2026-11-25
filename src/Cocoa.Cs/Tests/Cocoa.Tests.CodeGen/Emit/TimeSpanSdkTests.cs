using System;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Cocoa.Tests.CodeGen.Emit
{
    /// <summary>
    /// SDK `System.Core/TimeSpan.co`（纯 Cocoa struct，无 facade）在 **Cs 前端 + IL 后端**
    /// 下同样可编译运行：构造/工厂/属性/加法/比较/Duration/值拷贝。
    /// 与 `TimeSpanProbe`（Co 自举编译器）成对，证明两端 1:1。
    /// </summary>
    public class TimeSpanSdkTests
    {
        private static int _exeSeq;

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

        private static int EmitAndRun(string userSource, string name)
        {
            var timeSpan = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Cocoa.SDK", "System.Core", "TimeSpan.co"));
            var syntaxTrees = new[]
            {
                Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(timeSpan),
                Cocoa.CodeAnalysis.Syntax.SyntaxTree.Parse(userSource),
            };

            var compilation = Cocoa.CodeAnalysis.Compilation.Create(
                "Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location },
                syntaxTrees);

            var exePath = Path.Combine(Path.GetTempPath(), "cocoa-timespan-sdk", $"{Environment.ProcessId:x}{Interlocked.Increment(ref _exeSeq):x3}-{name}.exe");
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
        public void TimeSpan_Factories_Properties_Arithmetic_Compare()
        {
            var source = @"
using System

function Main(): i32
{
    let a = TimeSpan.FromMilliseconds(1500)
    let b = TimeSpan.FromSeconds(2)
    let c = a.Add(b)
    let ms = i32(c.TotalMilliseconds)
    let day = TimeSpan.FromDays(1)
    let hours = i32(day.TotalHours)
    let minute = TimeSpan.FromMinutes(1)
    let seconds = i32(minute.TotalSeconds)
    let cmp = c.CompareTo(b)
    let cmp2 = TimeSpan.Compare(a, b)
    let diff = b.Subtract(c)
    let dur = diff.Duration()
    let durMs = i32(dur.Ticks / 10000)
    return (ms - 3500) + (hours - 24) + (seconds - 60) + (cmp - 1) + (cmp2 + 1) +
        (durMs - 1500) + 42
}";
            Assert.Equal(42, EmitAndRun(source, "TimeSpanBasic"));
        }

        [Fact]
        public void TimeSpan_CopySemantics_And_Equals()
        {
            var source = @"
using System

function Main(): i32
{
    let a = TimeSpan.FromMilliseconds(1500)
    var z = a
    z._ticks = 1
    if a.Ticks == z.Ticks
    {
        return 98
    }

    let same = a.Equals(TimeSpan.FromMilliseconds(1500))
    if !same
    {
        return 97
    }

    return 42
}";
            Assert.Equal(42, EmitAndRun(source, "TimeSpanCopy"));
        }
    }
}
