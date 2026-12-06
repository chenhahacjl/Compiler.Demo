using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Cocoa.Tests.CodeGen.Emit.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Cocoa.Tests.CodeGen.ThreeBackend
{
    /// <summary>
    /// 集合表达式目标类型推断（B6）：`let xs: i64[] = [1, 2, 3]` / `let s: string[] = []`
    /// 按目标元素类型绑定，而不是先按首个元素（i32）推断。覆盖声明 / 赋值 / return / 字段初始化四种上下文。
    /// </summary>
    public class CollectionExpressionTargetTypeTests
    {
        private static string[] References() => new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };

        private const string Template = @"using System

class Box
{
    public field xs: i64[] = [1, 2, 3]
    public field empty: string[] = []
}

function Make(): i64[]
{
    return [7, 8]
}

function Main(): i32
{
    var xs: i64[] = [1, 2, 3]
    System.Console.WriteLine(xs.Length)
    System.Console.WriteLine(xs[0] + xs[2])
    let empty: string[] = []
    System.Console.WriteLine(empty.Length)
    xs = [4, 5]
    System.Console.WriteLine(xs[1])
    let ys = Make()
    System.Console.WriteLine(ys[0] + ys[1])
    let b = new Box()
    System.Console.WriteLine(b.xs[0] + b.xs[2])
    System.Console.WriteLine(b.empty.Length)
    return 0
}";

        private const string Expected = "3\n4\n0\n5\n15\n4\n0\n";

        [Fact]
        public void Evaluator_TargetTypedCollection()
        {
            var original = Console.Out;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);
                var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(Template));
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal(Expected, writer.ToString().Replace("\r\n", "\n"));
            }
            finally
            {
                Console.SetOut(original);
            }
        }

        [Fact]
        public void IlE2e_TargetTypedCollection()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-collection", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, "collection-target.exe");
            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(Template));
            var diagnostics = compilation.Emit("colltarget", References(), exePath, IlTarget.Parse("net9.0"));
            Assert.Empty(string.Join("\n", diagnostics));
            var psi = new ProcessStartInfo("dotnet", $"\"{exePath}\"") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var process = Process.Start(psi)!;
            using var output = new MemoryStream();
            var outputTask = process.StandardOutput.BaseStream.CopyToAsync(output);
            using var errReader = process.StandardError;
            var errTask = errReader.ReadToEndAsync();
            Assert.True(process.WaitForExit(20000));
            outputTask.Wait();
            var stdout = Encoding.UTF8.GetString(output.ToArray()).Replace("\r\n", "\n").Replace("\r", "\n");
            Assert.True(process.ExitCode == 0, "exit=" + process.ExitCode + " stderr=" + errTask.Result.Replace("\n", " | "));
            Assert.Equal(Expected, stdout);
        }

        [Theory]
        [InlineData("windows-x64")]
        [InlineData("windows-x86")]
        public void NativeE2e_TargetTypedCollection(string target)
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-collection", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, "collection-target-" + target + ".exe");
            TargetPlatform.TryParse(target, out var platform);
            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(Template));
            var diagnostics = compilation.EmitNative("colltarget", exePath, platform);
            Assert.Empty(string.Join("\n", diagnostics));
            var stdout = NativeEmitTests.Run(exePath);
            Assert.Equal(Expected, stdout.Replace("\r\n", "\n").Replace("\r", "\n"));
        }
    }
}
