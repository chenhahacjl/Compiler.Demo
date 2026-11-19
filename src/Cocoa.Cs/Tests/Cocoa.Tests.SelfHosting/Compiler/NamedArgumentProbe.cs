using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class NamedArgumentProbe
    {
        private readonly ITestOutputHelper _o;
        public NamedArgumentProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(200, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-narg", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "D.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, "D.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var err = proc.StandardError.ReadToEnd(); proc.WaitForExit(60000);
            _o.WriteLine("exit=" + proc.ExitCode + " err=" + err.Trim().Substring(0, Math.Min(200, err.Trim().Length)));
            return proc.ExitCode;
        }

        [Fact]
        public void NamedArg_TopLevel_Reordered()
        {
            // F(a,b) = a*10+b; F(b:5, a:3) = 35
            var exit = Run("function F(a: i32, b: i32): i32 { return a * 10 + b }\n" +
                "function Main(): i32\n{\n    return F(b: 5, a: 3)\n}\n");
            Assert.Equal(35, exit);
        }

        [Fact]
        public void NamedArg_MemberCall_Reordered()
        {
            var exit = Run("class C\n{\n    public function G(a: i32, b: i32): i32 { return a * 10 + b }\n}\n" +
                "function Main(): i32\n{\n    let c = new C()\n    return c.G(b: 5, a: 3)\n}\n");
            Assert.Equal(35, exit);
        }
    }
}
