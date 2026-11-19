using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class LockProbe
    {
        private readonly ITestOutputHelper _o;
        public LockProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-lock", Guid.NewGuid().ToString("N"));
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
        public void Lock_Basic()
        {
            // lock 体内不 return（return-in-try 需 Leave 降级，暂不支持）；结果在 lock 后返回。
            var exit = Run("class Gate { }\nfunction Main(): i32\n{\n    let gate = new Gate()\n    var result = 0\n    lock (gate)\n    {\n        result = 42\n    }\n    return result\n}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void Lock_NestedAndLoop()
        {
            var exit = Run("class Gate { }\nfunction Main(): i32\n{\n    let gate = new Gate()\n    var sum = 0\n    var i = 0\n    while i < 3\n    {\n        i = i + 1\n        lock (gate)\n        {\n            sum = sum + i\n        }\n    }\n    return sum\n}\n");
            Assert.Equal(6, exit);
        }
    }
}
