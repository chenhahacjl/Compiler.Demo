using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class OutVarProbe
    {
        private readonly ITestOutputHelper _o;
        public OutVarProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-outvar", Guid.NewGuid().ToString("N"));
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
        public void OutVar_TopLevel()
        {
            var exit = Run("function TryGet(v: i32, out o: i32): bool { o = v * 2 return true }\n" +
                "function Main(): i32\n{\n    if TryGet(21, out var r) { return r }\n    return -1\n}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void OutVar_WithPrecedingLocals()
        {
            // 局部槽序：前面的 let a/b 占槽 0/1，out var r 应占槽 2；读回 r 正确。
            var exit = Run("function TryGet(v: i32, out o: i32): bool { o = v * 2 return true }\n" +
                "function Main(): i32\n{\n    let a = 100\n    let b = 200\n    if TryGet(21, out var r) { return a + b + r }\n    return -1\n}\n");
            Assert.Equal(342, exit);
        }

        [Fact]
        public void OutVar_MemberCall()
        {
            var exit = Run("class C\n{\n    public function TryGet(v: i32, out o: i32): bool { o = v * 2 return true }\n}\n" +
                "function Main(): i32\n{\n    let c = new C()\n    if c.TryGet(21, out var r) { return r }\n    return -1\n}\n");
            Assert.Equal(42, exit);
        }
    }
}
