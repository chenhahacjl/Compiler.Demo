using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class UnsignedShiftProbe
    {
        private readonly ITestOutputHelper _o;
        public UnsignedShiftProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-ushr", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "U.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, "U.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var err = proc.StandardError.ReadToEnd(); proc.WaitForExit(60000);
            _o.WriteLine("exit=" + proc.ExitCode + " err=" + err.Trim().Substring(0, Math.Min(200, err.Trim().Length)));
            return proc.ExitCode;
        }

        [Fact]
        public void UnsignedShift_NegativeHighBitCleared()
        {
            // -1 >>> 31 = 1（逻辑）；-1 >> 31 = -1（算术）。返回 1。
            var exit = Run("function Main(): i32\n{\n    return (-1 >>> 31)\n}\n");
            Assert.Equal(1, exit);
        }

        [Fact]
        public void UnsignedShift_ArithmeticContrast()
        {
            // (-8 >>> 1) & 15 = 12（若 >> 算术则 -4 & 15 = 12 也相同，换用 -1 >>> 31 区分）；
            // 用 -16 >>> 28 = 15（逻辑）；算术 -16 >> 28 = -1，&15=15 也同，故主测 -1>>>31。
            var exit = Run("function Main(): i32\n{\n    return ((0 - 16) >>> 28)\n}\n");
            Assert.Equal(15, exit);
        }
    }
}
