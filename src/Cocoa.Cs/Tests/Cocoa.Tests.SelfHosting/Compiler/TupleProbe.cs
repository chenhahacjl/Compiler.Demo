using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class TupleProbe
    {
        private readonly ITestOutputHelper _o;
        public TupleProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-tuple", Guid.NewGuid().ToString("N"));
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
        public void Tuple_LiteralAccess()
        {
            var exit = Run("function Main(): i32\n{\n    let t = (1, 2)\n    return t.Item1 * 10 + t.Item2\n}\n");
            Assert.Equal(12, exit);
        }

        [Fact]
        public void Tuple_Heterogeneous()
        {
            // (i32, string)：Item1 数值 + Item2 字符串长度。
            var exit = Run("using System\nfunction Main(): i32\n{\n    let t = (5, \"abc\")\n    return t.Item1 + t.Item2.Length\n}\n");
            Assert.Equal(8, exit);
        }

        [Fact]
        public void Tuple_ThreeElements()
        {
            var exit = Run("function Main(): i32\n{\n    let t = (1, 2, 3)\n    return t.Item1 + t.Item2 + t.Item3\n}\n");
            Assert.Equal(6, exit);
        }
    }
}
