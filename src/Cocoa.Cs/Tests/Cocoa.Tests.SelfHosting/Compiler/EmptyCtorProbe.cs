using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class EmptyCtorProbe
    {
        private readonly ITestOutputHelper _o;
        public EmptyCtorProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void EmptyCtor_CompilesAndRuns()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Box\n{\n    public field v: i32\n    public constructor() { }\n}\n" +
                "function Main(): i32\n{\n    let b = new Box()\n    return 42\n}\n");
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            Assert.False(hex.StartsWith("ERR:"), "编译失败: " + hex.Substring(0, Math.Min(200, hex.Length)));
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-emptyctor", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "D.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, "D.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stderr = proc.StandardError.ReadToEnd(); proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(60000);
            _o.WriteLine("exit=" + proc.ExitCode + " stderr=" + stderr.Trim().Substring(0, Math.Min(200, stderr.Trim().Length)));
            Assert.Equal(42, proc.ExitCode);
        }
    }
}
