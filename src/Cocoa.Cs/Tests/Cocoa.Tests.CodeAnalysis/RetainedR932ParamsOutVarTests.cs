using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Cocoa.Text;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.32 语言后置件：`params` 可变参数（元素展开/直接数组/零实参/命名实参/重载择优/类方法/
    /// 跨 .coa 库保留）与 `out var` 内联声明（推断局部类型、条件/成员调用/字符串等、非法修饰符诊断）。
    /// </summary>
    public class RetainedR932ParamsOutVarTests
    {
        private static string[] Bcl() => new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };

        private const string Program = @"using System

function Sum(prefix: i32, params values: i32[]): i32
{
    var total = prefix
    var i = 0
    while i < values.Length
    {
        total = total + values[i]
        i = i + 1
    }
    return total
}

function Count(params xs: i32[]): i32
{
    return xs.Length
}

function Join(sep: string, params parts: string[]): string
{
    var result = """"
    for var i = 0 to parts.Length - 1
    {
        if i > 0
        {
            result = result + sep
        }
        result = result + parts[i]
    }
    return result
}

function Pick(x: i32): i32
{
    return x
}

function Pick(params xs: i32[]): i32
{
    return xs.Length + 100
}

function TryDouble(x: i32, out result: i32): bool
{
    if x > 0
    {
        result = x * 2
        return true
    }
    result = 0
    return false
}

function MakeText(out text: string): bool
{
    text = ""hi""
    return true
}

public class Calc
{
    public function Add(start: i32, params xs: i32[]): i32
    {
        var total = start
        for var i = 0 to xs.Length - 1
        {
            total = total + xs[i]
        }
        return total
    }

    public function GetValue(out value: i32): bool
    {
        value = 7
        return true
    }
}

function Main(): void
{
    Console.WriteLine(Sum(10, 1, 2, 3))
    Console.WriteLine(Sum(10))
    var arr = new i32[3]
    arr[0] = 4
    arr[1] = 5
    arr[2] = 6
    Console.WriteLine(Sum(0, arr))
    Console.WriteLine(Sum(prefix: 5))
    Console.WriteLine(Count())
    Console.WriteLine(Count(9, 8))
    Console.WriteLine(Join(""-"", ""a"", ""b"", ""c""))
    Console.WriteLine(Pick(5))
    Console.WriteLine(Pick(5, 6))
    var c = new Calc()
    Console.WriteLine(c.Add(1, 2, 3))

    var ok = TryDouble(21, out var doubled)
    Console.WriteLine(ok)
    Console.WriteLine(doubled)
    if TryDouble(0, out var zero)
    {
        Console.WriteLine(999)
    }
    else
    {
        Console.WriteLine(zero)
    }
    Console.WriteLine(TryDouble(-1, out var neg))
    Console.WriteLine(neg)

    var box = new Calc()
    var got = box.GetValue(out var seven)
    Console.WriteLine(got)
    Console.WriteLine(seven)

    Console.WriteLine(MakeText(out var text))
    Console.WriteLine(text.Length)
}";

        private const string Expected =
            "16\n" +       // Sum(10, 1, 2, 3)
            "10\n" +       // Sum(10) 零 params 实参
            "15\n" +       // Sum(0, arr) 直接数组正规形式
            "5\n" +        // Sum(prefix: 5) 命名实参 + 零 params
            "0\n" +        // Count()
            "2\n" +        // Count(9, 8)
            "a-b-c\n" +    // Join("-", "a", "b", "c")
            "5\n" +        // Pick(5) 非 params 优先
            "102\n" +      // Pick(5, 6) params 展开
            "6\n" +        // c.Add(1, 2, 3)
            "True\n" +     // TryDouble(21, out var doubled)
            "42\n" +
            "0\n" +        // TryDouble(0, out var zero) 失败分支
            "False\n" +    // TryDouble(-1, out var neg)
            "0\n" +
            "True\n" +     // box.GetValue(out var seven)
            "7\n" +
            "True\n" +     // MakeText(out var text)
            "2\n";         // text.Length

        private static EvaluationResult EvaluateProgram(string source = Program)
        {
            var compilation = Compilation.Create("Main", Bcl(), SyntaxTree.Parse(source));
            return compilation.Evaluate(new Dictionary<VariableSymbol, object>());
        }

        [Fact]
        public void R932_Evaluator_ParamsAndOutVar()
        {
            var original = Console.Out;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);
                var result = EvaluateProgram();
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal(Expected, writer.ToString().Replace("\r\n", "\n"));
            }
            finally
            {
                Console.SetOut(original);
            }
        }

        [Fact]
        public void R932_Binder_DiagnosticsForInvalidParamsAndOutVar()
        {
            // params 非末位
            var notLast = Compilation.CreateScript(null, SyntaxTree.Parse(SourceText.From(
                "function Bad(params xs: i32[], y: i32): i32 { return 0 }\nreturn Bad(1)\n", "bad1.co")));
            Assert.True(notLast.GetDiagnostics().HasErrors(), "params 非末位应报错");

            // params 元素类型非数组
            var notArray = Compilation.CreateScript(null, SyntaxTree.Parse(SourceText.From(
                "function Bad(params x: i32): i32 { return x }\nreturn Bad(1)\n", "bad2.co")));
            Assert.True(notArray.GetDiagnostics().HasErrors(), "params 非数组类型应报错");

            // out var 传给 ref 形参：修饰符不匹配
            var outVarToRef = Compilation.CreateScript(null, SyntaxTree.Parse(SourceText.From(
                "function Inc(ref x: i32): void { x = x + 1 }\nInc(out var y)\nreturn 0\n", "bad3.co")));
            Assert.True(outVarToRef.GetDiagnostics().HasErrors(), "out var 传给 ref 形参应报错");
            Assert.Contains(outVarToRef.GetDiagnostics(), d => d.Message.Contains("修饰符") || d.Message.Contains("ref"));
        }

        [Fact]
        public void R932_Evaluator_CtorParamsAndNamedNormalForm()
        {
            const string source = @"using System

public class Box
{
    private field _total: i32

    public constructor(start: i32, params xs: i32[])
    {
        _total = start
        for var i = 0 to xs.Length - 1
        {
            _total = _total + xs[i]
        }
    }

    public function Value(): i32
    {
        return _total
    }
}

function Join(sep: string, params parts: string[]): string
{
    var result = """"
    for var i = 0 to parts.Length - 1
    {
        if i > 0
        {
            result = result + sep
        }
        result = result + parts[i]
    }
    return result
}

function Main(): void
{
    var b = new Box(1, 2, 3)
    Console.WriteLine(b.Value())
    var b2 = new Box(10)
    Console.WriteLine(b2.Value())
    var b3 = new Box(0, new i32[0])
    Console.WriteLine(b3.Value())
    Console.WriteLine(Join(""-"", parts: ""x""))
}";

            const string expected = "6\n10\n0\nx\n";
            var original = Console.Out;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);
                var compilation = Compilation.Create("Main", Bcl(), SyntaxTree.Parse(source));
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal(expected, writer.ToString().Replace("\r\n", "\n"));
            }
            finally
            {
                Console.SetOut(original);
            }
        }

        [Fact]
        public void R932_IlE2e_ParamsAndOutVar()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-r932-il-e2e", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, "t.exe");
            var compilation = Compilation.Create("Main", Bcl(), SyntaxTree.Parse(Program));
            var diagnostics = compilation.Emit("t", Bcl(), exePath, IlTarget.Parse("net9.0"));
            Assert.True(!diagnostics.HasErrors(), string.Join("\n", diagnostics.Select(d => d.Message)));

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
        public void R932_NativeE2e_ParamsAndOutVar(string target)
        {
            TargetPlatform.TryParse(target, out var platform);
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-r932-native-e2e", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, "t-" + target + ".exe");
            var compilation = Compilation.Create("Main", Bcl(), SyntaxTree.Parse(Program));
            var diagnostics = compilation.EmitNative("t", exePath, platform);
            Assert.True(!diagnostics.HasErrors(), string.Join("\n", diagnostics.Select(d => d.Message)));

            var psi = new ProcessStartInfo(exePath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var process = Process.Start(psi)!;
            using var output = new MemoryStream();
            var outputTask = process.StandardOutput.BaseStream.CopyToAsync(output);
            using var errReader = process.StandardError;
            var errTask = errReader.ReadToEndAsync();
            Assert.True(process.WaitForExit(20000));
            outputTask.Wait();
            var stdout = Encoding.Unicode.GetString(output.ToArray()).Replace("\r\n", "\n").Replace("\r", "\n");
            Assert.True(process.ExitCode == 0, "exit=" + process.ExitCode + " stderr=" + errTask.Result.Replace("\n", " | "));
            Assert.Equal(Expected, stdout);
        }

        [Fact]
        public void R932_EmitCoa_ParamsFlagRoundTripsAcrossLibrary()
        {
            const string librarySource = @"using System

namespace P
{
    public class Acc
    {
        public function Sum(start: i32, params xs: i32[]): i32
        {
            var total = start
            for var i = 0 to xs.Length - 1
            {
                total = total + xs[i]
            }
            return total
        }
    }
}

namespace P
{
    public function Total(params xs: i32[]): i32
    {
        var total = 0
        for var i = 0 to xs.Length - 1
        {
            total = total + xs[i]
        }
        return total
    }
}";

            const string consumerSource = @"using System
using P

function Main(): void
{
    var acc = new Acc()
    Console.WriteLine(acc.Sum(1, 2, 3))
    Console.WriteLine(Total(4, 5))
    var arr = new i32[2]
    arr[0] = 7
    arr[1] = 8
    Console.WriteLine(Total(arr))
    Console.WriteLine(Total())
}";

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-r932-coa", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var libPath = Path.Combine(dir, "ParamsLib.coa");
            var libCompilation = Compilation.Create(SyntaxTree.Parse(librarySource));
            var libDiagnostics = libCompilation.EmitCoa("ParamsLib", libPath);
            Assert.True(libDiagnostics.IsEmpty, string.Join("\n", libDiagnostics));

            var references = new[] { libPath }.Concat(Bcl()).ToArray();
            var consumerCompilation = Compilation.Create("Main", references, SyntaxTree.Parse(consumerSource));

            var original = Console.Out;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);
                var result = consumerCompilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal("6\n9\n15\n0\n", writer.ToString().Replace("\r\n", "\n"));
            }
            finally
            {
                Console.SetOut(original);
            }
        }
    }
}
