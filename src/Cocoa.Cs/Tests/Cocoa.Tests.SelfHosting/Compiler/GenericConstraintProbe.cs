using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class GenericConstraintProbe
    {
        private readonly ITestOutputHelper _o;
        public GenericConstraintProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void StructConstraint_AcceptsValueType()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "function Id<T>(v: T): T where T: struct { return v }\n" +
                "function Main(): i32\n{\n    return Id<i32>(42)\n}\n");
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            Assert.False(hex.StartsWith("ERR:"), "编译失败: " + hex.Substring(0, Math.Min(200, hex.Length)));
            Assert.Equal(42, RunExit(hex));
        }

        [Fact]
        public void StructConstraint_RejectsReferenceType()
        {
            // 用 string 实参触发 struct 约束违约
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "function Id<T>(v: T): T where T: struct { return v }\n" +
                "function Main(): i32\n{\n    let s = Id<string>(\"x\")\n    return 0\n}\n");
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(120, hex.Length)));
            Assert.Contains("struct", hex);
        }

        [Fact]
        public void ClassConstraint_RejectsValueType()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "function Id<T>(v: T): T where T: class { return v }\n" +
                "function Main(): i32\n{\n    let x = Id<i32>(42)\n    return 0\n}\n");
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(120, hex.Length)));
            Assert.Contains("class", hex);
        }

        private int RunExit(string hex)
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-gcon", Guid.NewGuid().ToString("N"));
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
            return proc.ExitCode;
        }
    }
}
