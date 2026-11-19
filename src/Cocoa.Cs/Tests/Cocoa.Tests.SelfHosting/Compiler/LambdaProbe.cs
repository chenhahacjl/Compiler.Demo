using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class LambdaProbe
    {
        private readonly ITestOutputHelper _o;
        public LambdaProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-lambda", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "D.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, "D.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var err = proc.StandardError.ReadToEnd(); proc.WaitForExit(60000);
            _o.WriteLine("exit=" + proc.ExitCode + " err=" + err.Trim().Substring(0, Math.Min(240, err.Trim().Length)));
            return proc.ExitCode;
        }

        [Fact]
        public void Lambda_CapturesLocal()
        {
            var exit = Run("function Main(): i32\n{\n    let k = 2\n    let f = (x: i32) => x * k\n    return f(21)\n}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void Lambda_CapturesTwo()
        {
            // 捕获两个变量 k、m：env 类有两个字段。
            var exit = Run("function Main(): i32\n{\n    let k = 6\n    let m = 7\n    let f = (x: i32) => x + k * m\n    return f(0)\n}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void Lambda_ExprBody()
        {
            var exit = Run("function Main(): i32\n{\n    let f = (x: i32) => x + 1\n    return f(41)\n}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void Lambda_BlockBody()
        {
            var exit = Run("function Main(): i32\n{\n    let f = (x: i32) => { return x * 2 }\n    return f(21)\n}\n");
            Assert.Equal(42, exit);
        }
    }
}
