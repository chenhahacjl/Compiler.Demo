using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class GenericClassProbe
    {
        private readonly ITestOutputHelper _o;
        public GenericClassProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("hex=" + hex.Substring(0, Math.Min(40, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(300, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-gclass", Guid.NewGuid().ToString("N"));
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
        public void GenericClass_IntValue()
        {
            var exit = Run("class Box<T>\n{\n    public field value: T\n    public constructor(v: T) { this.value = v }\n}\n" +
                "function Main(): i32\n{\n    let b = new Box<i32>(42)\n    return b.value\n}\n");
            Assert.Equal(42, exit);
        }

        [Fact]
        public void GenericClass_TwoInstantiations()
        {
            // 两个不同实参类型 → 合成两个具体类，互不干扰。
            var exit = Run("class Box<T>\n{\n    public field value: T\n    public constructor(v: T) { this.value = v }\n}\n" +
                "function Main(): i32\n{\n    let a = new Box<i32>(40)\n    let b = new Box<string>(\"xy\")\n    return a.value + b.value.Length\n}\n");
            Assert.Equal(42, exit);
        }
    }
}
