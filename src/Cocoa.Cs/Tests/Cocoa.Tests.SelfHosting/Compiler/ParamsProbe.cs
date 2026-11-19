using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class ParamsProbe
    {
        private readonly ITestOutputHelper _o;
        public ParamsProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-params", Guid.NewGuid().ToString("N"));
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
        public void Params_TopLevel_ThreeArgs()
        {
            var exit = Run("function Sum(params v: i32[]): i32\n{\n    var s = 0\n    var i = 0\n    while i < v.Length { s = s + v[i] i = i + 1 }\n    return s\n}\n" +
                "function Main(): i32\n{\n    return Sum(1, 2, 3)\n}\n");
            Assert.Equal(6, exit);
        }

        [Fact]
        public void Params_MemberCall_TwoArgs()
        {
            var exit = Run("class C\n{\n    public function Sum(params v: i32[]): i32\n    {\n        var s = 0\n        var i = 0\n        while i < v.Length { s = s + v[i] i = i + 1 }\n        return s\n    }\n}\n" +
                "function Main(): i32\n{\n    let c = new C()\n    return c.Sum(20, 22)\n}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void Params_ZeroArgs()
        {
            var exit = Run("function Sum(params v: i32[]): i32\n{\n    var s = 0\n    var i = 0\n    while i < v.Length { s = s + v[i] i = i + 1 }\n    return s\n}\n" +
                "function Main(): i32\n{\n    return Sum()\n}\n");
            Assert.Equal(0, exit);
        }
    }
}
