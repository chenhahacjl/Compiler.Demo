using System;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class GenericConstraintProbe2
    {
        private readonly ITestOutputHelper _o;
        public GenericConstraintProbe2(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void InterfaceConstraint_AcceptsImplementingType()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "interface IReader { function Read(): i32 }\n" +
                "class Doc extends IReader { public function Read(): i32 { return 42 } }\n" +
                "function ReadIt<T>(v: T): i32 where T: IReader { return v.Read() }\n" +
                "function Main(): i32\n{\n    let d = new Doc()\n    return ReadIt<Doc>(d)\n}\n");
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            Assert.False(hex.StartsWith("ERR:"), "编译失败: " + hex.Substring(0, Math.Min(200, hex.Length)));
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cocoa-gcon2", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            var dll = System.IO.Path.Combine(dir, "D.dll");
            System.IO.File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "D.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            proc.StandardError.ReadToEnd();
            proc.WaitForExit(60000);
            _o.WriteLine("exit=" + proc.ExitCode);
            Assert.Equal(42, proc.ExitCode);
        }

        [Fact]
        public void InterfaceConstraint_RejectsNonImplementingType()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "interface IReader { function Read(): i32 }\n" +
                "function ReadIt<T>(v: T): i32 where T: IReader { return 42 }\n" +
                "function Main(): i32\n{\n    return ReadIt<i32>(42)\n}\n");
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(160, hex.Length)));
            Assert.Contains("IReader", hex);
        }

        [Fact]
        public void MultipleConstraints_ParsesAndAccepts()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "function Id<T>(v: T): T where T: struct, new() { return v }\n" +
                "function Main(): i32\n{\n    return Id<i32>(42)\n}\n");
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            Assert.False(hex.StartsWith("ERR:"), "编译失败: " + hex.Substring(0, Math.Min(200, hex.Length)));
        }
    }
}
