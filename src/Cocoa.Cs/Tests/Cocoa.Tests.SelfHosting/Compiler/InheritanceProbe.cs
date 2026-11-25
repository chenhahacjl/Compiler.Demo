using System;
using System.IO;
using Cocoa.CodeAnalysis;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    // 探针：.co 继承 + virtual/override 是否是 typed bound tree（照搬 Cs）的地基。
    public class InheritanceProbe
    {
        private readonly ITestOutputHelper _o;
        public InheritanceProbe(ITestOutputHelper o) { _o = o; }

        private int Run(string src, string name)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("[" + name + "] hex=" + hex.Substring(0, Math.Min(30, hex.Length)));
            if (hex.StartsWith("ERR:"))
            {
                _o.WriteLine("[" + name + "] COMPILE ERR: " + hex.Substring(0, Math.Min(400, hex.Length)));
                return -999;
            }

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-inherit", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "T.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, "T.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false
            };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var err = proc.StandardError.ReadToEnd();
            var @out = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(60000);
            _o.WriteLine("[" + name + "] exit=" + proc.ExitCode + " err=" + err.Trim().Substring(0, Math.Min(300, err.Trim().Length)));
            return proc.ExitCode;
        }

        [Fact]
        public void BaseFieldInheritance()
        {
            var src =
                "class Base\n{\n" +
                "    public field a: i32\n" +
                "    public constructor() { a = 10 }\n" +
                "}\n" +
                "class Derived extends Base\n{\n" +
                "    public field b: i32\n" +
                "    public constructor() { b = 32 }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Derived()\n" +
                "    return d.a\n" +
                "}\n";
            Assert.Equal(10, Run(src, "field"));
        }

        [Fact]
        public void UnqualifiedInheritedField_InDerivedMethod()
        {
            // SDK 暴露的缺口：派生类方法体内裸用基类字段（FileHandle/ProcessHandle 的 `Raw`）。
            // Cs 的字段解析沿 BaseType 链，Co 之前只查当前类。
            var src =
                "class Base\n{\n" +
                "    public field a: i32\n" +
                "    public constructor() { a = 10 }\n" +
                "}\n" +
                "class Derived extends Base\n{\n" +
                "    public field b: i32\n" +
                "    public constructor() { b = 32 }\n" +
                "    public function Read(): i32 { return a + b }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Derived()\n" +
                "    return d.Read()\n" +
                "}\n";
            Assert.Equal(42, Run(src, "unqfield"));
        }

        [Fact]
        public void UnqualifiedInheritedMethod()
        {
            // 补功能：派生类方法体内裸调用基类继承方法（无 this. 前缀）。
            var src =
                "class Base\n{\n" +
                "    public function Help(): i32 { return 42 }\n" +
                "}\n" +
                "class Derived extends Base\n{\n" +
                "    public function Run(): i32 { return Help() }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let d = new Derived()\n" +
                "    return d.Run()\n" +
                "}\n";
            Assert.Equal(42, Run(src, "unqual"));
        }

        [Fact]
        public void AbstractMethodDispatch()
        {
            var src =
                "abstract class Shape\n{\n" +
                "    public abstract function Area(): i32\n" +
                "    public function Twice(): i32 { return this.Area() * 2 }\n" +
                "}\n" +
                "class Sq extends Shape\n{\n" +
                "    private field s: i32\n" +
                "    public constructor(v: i32) { s = v }\n" +
                "    public override function Area(): i32 { return s * s }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let x: Shape = new Sq(4)\n" +
                "    return x.Twice()\n" +
                "}\n";
            Assert.Equal(32, Run(src, "abstract"));
        }

        [Fact]
        public void AsDowncast()
        {
            // 照搬 Cs 的 case BoundXxx b：Node as BoundXxx 下转型。
            var src =
                "class B\n{\n public function Tag(): i32 { return 1 }\n}\n" +
                "class D extends B\n{\n public override function Tag(): i32 { return 42 }\n}\n" +
                "function Main(): i32\n{\n" +
                "    let n: B = new D()\n" +
                "    let d = n as D\n" +
                "    if d == null { return 0 }\n" +
                "    return d.Tag()\n" +
                "}\n";
            Assert.Equal(42, Run(src, "asdown"));
        }

        [Fact]
        public void VirtualPropertyOverride()
        {
            // 一对一照搬 Cs 的前提：virtual/override property 必须能分派。
            var src =
                "class Base\n{\n" +
                "    public virtual property Value: i32 { get { return 10 } }\n" +
                "    public function Twice(): i32 { return this.Value * 2 }\n" +
                "}\n" +
                "class Derived extends Base\n{\n" +
                "    public override property Value: i32 { get { return 16 } }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let x: Base = new Derived()\n" +
                "    return x.Twice()\n" +
                "}\n";
            Assert.Equal(32, Run(src, "vprop"));
        }

        [Fact]
        public void VirtualOverrideDispatch()
        {
            var src =
                "class Base\n{\n" +
                "    public field a: i32\n" +
                "    public constructor() { a = 10 }\n" +
                "    public virtual function Get(): i32 { return a }\n" +
                "}\n" +
                "class Derived extends Base\n{\n" +
                "    public field b: i32\n" +
                "    public constructor() { b = 32 }\n" +
                "    public override function Get(): i32 { return b }\n" +
                "}\n" +
                "function Main(): i32\n{\n" +
                "    let x: Base = new Derived()\n" +
                "    return x.Get()\n" +
                "}\n";
            Assert.Equal(32, Run(src, "virtual"));
        }
    }
}
