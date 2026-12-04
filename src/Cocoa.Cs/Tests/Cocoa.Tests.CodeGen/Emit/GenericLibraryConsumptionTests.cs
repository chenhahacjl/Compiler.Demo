using System.Diagnostics;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Xunit;

namespace Cocoa.Tests.CodeGen.Emit
{
    /// <summary>
    /// 外部泛型类消费（源码注入）：库 = 真实 SDK ImmutableArray.co，
    /// 消费方用显式泛型实参调用静态方法 `ImmutableArray.Create&lt;i32&gt;(xs)`。
    /// 与 Co 侧 LibraryGenericConsumptionProbe 对齐。
    /// </summary>
    public class GenericLibraryConsumptionTests
    {
        private static int _seq;

        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "Exception.co")))
                dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return dir!;
        }

        [Fact]
        public void ImmutableArray_StaticGenericCreate()
        {
            var root = RepoRoot();
            var lib = File.ReadAllText(Path.Combine(root, "src", "Cocoa.SDK", "System.Collections.Immutable", "ImmutableArray.co"));
            var source = @"
using System.Collections.Immutable

function Main(): i32
{
    let xs = new i32[3]
    xs[0] = 7
    xs[1] = 8
    xs[2] = 9
    let a = ImmutableArray<i32>.Create(xs)
    if a.Length != 3 { return 1 }
    if a.IsEmpty { return 2 }
    if a.At(2) != 9 { return 3 }
    let b = a.Add(4)
    if b.Length != 4 { return 4 }
    if b[3] != 4 { return 5 }
    return 42
}";
            var refs = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var comp = Compilation.Create("Main", refs, new[]
            {
                SyntaxTree.Parse(lib),
                SyntaxTree.Parse(source),
            });
            var exePath = Path.Combine(Path.GetTempPath(), "cocoa-generic-lib", $"{Environment.ProcessId:x}-{Interlocked.Increment(ref _seq):x3}.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(exePath)!);
            var diags = comp.Emit("Main", refs, exePath, IlTarget.Parse("net9.0"));
            var diagText = string.Join("\n", diags);
            Assert.True(diagText.Length == 0, "Emit diagnostics:\n" + diagText);
            File.WriteAllText(Path.ChangeExtension(exePath, ".runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(exePath)!,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(exePath);
            using var proc = Process.Start(psi)!;
            var errTask = proc.StandardError.ReadToEndAsync();
            proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(60000))
            {
                try { proc.Kill(true); } catch { }
                Assert.True(false, "run timeout");
            }
            var err = errTask.Result;
            Assert.True(proc.ExitCode == 42, "exit=" + proc.ExitCode + " stderr=" + err);
        }
    }
}
