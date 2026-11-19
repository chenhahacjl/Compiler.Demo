using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class YieldProbe
    {
        private readonly ITestOutputHelper _o;
        public YieldProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-yield", Guid.NewGuid().ToString("N"));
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
        public void Yield_CollectsValues()
        {
            // yield 函数返回数组；Main 读数组长度与元素求和。
            var exit = Run("function GetNums(): i32[]\n{\n    yield return 6\n    yield return 7\n    yield break\n}\n" +
                "function Main(): i32\n{\n    let xs = GetNums()\n    return xs[0] + xs[1]\n}\n");
            Assert.Equal(13, exit);
        }

        [Fact]
        public void Yield_LengthAndBreak()
        {
            var exit = Run("function GetNums(): i32[]\n{\n    yield return 10\n    yield return 20\n    yield return 30\n    yield break\n}\n" +
                "function Main(): i32\n{\n    let xs = GetNums()\n    if xs.Length != 3 { return 0 }\n    return xs[2]\n}\n");
            Assert.Equal(30, exit);
        }
    }
}
