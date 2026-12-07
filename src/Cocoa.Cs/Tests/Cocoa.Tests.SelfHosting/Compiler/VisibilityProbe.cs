using Cocoa.CodeAnalysis;
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// B8：自举编译器默认可见性（对齐 C#）——顶层类型 internal、字段/方法/显式构造器 private、
    /// 隐式构造器 public、自动属性后备字段 private、静态属性可读写。私有成员跨类访问必须是编译错误。
    /// </summary>
    public class VisibilityProbe
    {
        [Fact]
        public void PrivateField_OutsideOwner_IsCompileError()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Box\n{\n    field x: i32\n}\n\n" +
                "function Main(): i32\n{\n    let b = new Box()\n    b.x = 5\n    return b.x\n}\n");
            Assert.StartsWith("ERR:", hex);
            Assert.Contains("private member 'x'", hex);
        }

        [Fact]
        public void PrivateMethod_OutsideOwner_IsCompileError()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Box\n{\n    function Get(): i32\n    {\n        return 42\n    }\n}\n\n" +
                "function Main(): i32\n{\n    let b = new Box()\n    return b.Get()\n}\n");
            Assert.StartsWith("ERR:", hex);
            Assert.Contains("private member 'Get'", hex);
        }

        [Fact]
        public void PrivateCtor_OutsideOwner_IsCompileError()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Box\n{\n    private constructor()\n    {\n    }\n}\n\n" +
                "function Main(): i32\n{\n    let b = new Box()\n    return 0\n}\n");
            Assert.StartsWith("ERR:", hex);
            Assert.Contains("private member 'Box'", hex);
        }

        [Fact]
        public void PrivateProperty_OutsideOwner_IsCompileError()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Box\n{\n    property P: i32 { get set }\n}\n\n" +
                "function Main(): i32\n{\n    let b = new Box()\n    b.P = 5\n    return 0\n}\n");
            Assert.StartsWith("ERR:", hex);
            Assert.Contains("private member 'P'", hex);
        }

        [Fact]
        public void Defaults_And_StaticProperty_IlFlags_MatchCSharp()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Box\n{\n" +
                "    public field PublicField: i32\n" +
                "    field PrivateField: i32\n" +
                "    public function PublicMethod(): i32\n    {\n        return 1\n    }\n" +
                "    function PrivateMethod(): i32\n    {\n        return 2\n    }\n" +
                "    public property PublicProp: i32 { get set }\n" +
                "    property PrivateProp: i32 { get set }\n" +
                "    public static property PublicStatic: i32 { get set }\n" +
                "}\n\n" +
                "abstract class Animal\n{\n}\n\n" +
                "function Main(): i32\n{\n    return 0\n}\n");
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(200, hex.Length)));

            var asm = Assembly.Load(SelfHostedEndToEndTests.HexToBytes(hex));
            var box = asm.GetType("Box", throwOnError: true)!;
            Assert.True(box.IsNotPublic, "top-level class default = internal");
            Assert.False(box.IsPublic);

            Assert.True(box.GetField("PublicField", BindingFlags.Public | BindingFlags.Instance)!.IsPublic);
            Assert.True(box.GetField("PrivateField", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate);

            Assert.True(box.GetMethod("PublicMethod", BindingFlags.Public | BindingFlags.Instance)!.IsPublic);
            Assert.True(box.GetMethod("PrivateMethod", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate);

            var publicProp = box.GetProperty("PublicProp", BindingFlags.Public | BindingFlags.Instance)!;
            Assert.True(publicProp.GetMethod!.IsPublic);
            Assert.True(publicProp.SetMethod!.IsPublic);
            var privateProp = box.GetProperty("PrivateProp", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.True(privateProp.GetMethod!.IsPrivate);
            Assert.True(privateProp.SetMethod!.IsPrivate);
            Assert.True(box.GetField("_PublicProp", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate);
            Assert.True(box.GetField("_PrivateProp", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate);

            var publicStatic = box.GetProperty("PublicStatic", BindingFlags.Public | BindingFlags.Static)!;
            Assert.True(publicStatic.GetMethod!.IsPublic);
            Assert.True(publicStatic.GetMethod.IsStatic);
            Assert.True(publicStatic.SetMethod!.IsPublic);
            Assert.True(publicStatic.SetMethod.IsStatic);
            var staticBacking = box.GetField("_PublicStatic", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.True(staticBacking.IsPrivate);
            Assert.True(staticBacking.IsStatic);

            var ctor = box.GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)!;
            Assert.True(ctor.IsPublic, "implicit ctor default = public");

            var animal = asm.GetType("Animal", throwOnError: true)!;
            var abstractCtor = animal.GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null)!;
            Assert.True(abstractCtor.IsFamily, "abstract class implicit ctor default = protected");
            Assert.False(abstractCtor.IsPublic);
        }

        [Fact]
        public void ProtectedField_And_StaticProperty_Run()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Base\n{\n" +
                "    protected field v: i32\n" +
                "    public constructor()\n    {\n        v = 40\n    }\n" +
                "    public function Get(): i32\n    {\n        return v\n    }\n" +
                "}\n\n" +
                "class Derived extends Base\n{\n" +
                "    public function Read(): i32\n    {\n        return v + 2\n    }\n" +
                "}\n\n" +
                "class State\n{\n" +
                "    public property P: i32 { get set }\n" +
                "    public static property S: i32 { get set }\n" +
                "}\n\n" +
                "function Main(): i32\n{\n" +
                "    let s = new State()\n" +
                "    s.P = 1\n" +
                "    State.S = 22\n" +
                "    let d = new Derived()\n" +
                "    return d.Read() - 22 + State.S + s.P - 1\n" +
                "}\n");
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(200, hex.Length)));
            Assert.Equal(42, RunDll(SelfHostedEndToEndTests.HexToBytes(hex)));
        }

        private static int RunDll(byte[] image)
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-vis-probe", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "C.dll");
            File.WriteAllBytes(dll, image);
            File.WriteAllText(Path.Combine(dir, "C.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = dir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(dll);
            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(60000))
            {
                proc.Kill(entireProcessTree: true);
                throw new Xunit.Sdk.XunitException("visibility probe timed out");
            }

            Task.WaitAll(stdout, stderr);
            Assert.True(string.IsNullOrEmpty(stderr.Result), "stderr: " + stderr.Result);
            return proc.ExitCode;
        }
    }
}
