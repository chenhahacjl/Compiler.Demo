using System;
using System.Reflection;
using Xunit;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// B9：Co 自举编译器嵌套类型——类/接口体内的类型声明、`Outer.Inner` 限定名、
    /// TypeDef 简单名 + NestedClass 表 + Nested* 可见性位、嵌套私有互访。
    /// </summary>
    public class NestedTypeProbe
    {
        [Fact]
        public void NestedClass_QualifiedName_Runs()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Outer\n{\n" +
                "    public field Tag: i32\n" +
                "    public class Inner\n    {\n        public field V: i32\n    }\n" +
                "    public function Make(v: i32): Outer.Inner\n    {\n" +
                "        let i = new Outer.Inner()\n        i.V = v\n        return i\n    }\n" +
                "}\n\n" +
                "function Main(): i32\n{\n" +
                "    let o = new Outer()\n" +
                "    let i = o.Make(42)\n" +
                "    return i.V\n" +
                "}\n");
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(200, hex.Length)));
            var asm = Assembly.Load(SelfHostedEndToEndTests.HexToBytes(hex));
            var result = asm.EntryPoint!.Invoke(null, null);
            Assert.Equal(42, result);
        }

        [Fact]
        public void NestedClass_Reflection_ReportsNestingAndVisibility()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Outer\n{\n" +
                "    public class PublicInner\n    {\n        public field V: i32\n    }\n" +
                "    class PrivateInner\n    {\n        public field V: i32\n    }\n" +
                "    class Middle\n    {\n        public class Deep\n        {\n            public field D: i32\n        }\n    }\n" +
                "}\n\n" +
                "function Main(): i32\n{\n    return 0\n}\n");
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(200, hex.Length)));
            var asm = Assembly.Load(SelfHostedEndToEndTests.HexToBytes(hex));

            var outer = asm.GetType("Outer", throwOnError: true)!;
            var publicInner = asm.GetType("Outer+PublicInner", throwOnError: true)!;
            Assert.True(publicInner.IsNested);
            Assert.True(publicInner.IsNestedPublic);
            Assert.False(publicInner.IsNestedPrivate);
            Assert.Same(outer, publicInner.DeclaringType);
            Assert.Same(publicInner, outer.GetNestedType("PublicInner", BindingFlags.Public));

            var privateInner = asm.GetType("Outer+PrivateInner", throwOnError: true)!;
            Assert.True(privateInner.IsNestedPrivate);
            Assert.Same(privateInner, outer.GetNestedType("PrivateInner", BindingFlags.NonPublic));

            var middle = asm.GetType("Outer+Middle", throwOnError: true)!;
            var deep = asm.GetType("Outer+Middle+Deep", throwOnError: true)!;
            Assert.True(deep.IsNestedPublic);
            Assert.Same(middle, deep.DeclaringType);
            Assert.Same(outer, middle.DeclaringType);
            Assert.Same(deep, middle.GetNestedType("Deep", BindingFlags.Public));
        }

        [Fact]
        public void NestedPrivateMembers_AccessibleAcrossNesting()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Outer\n{\n" +
                "    private field Secret: i32\n" +
                "    public class Inner\n    {\n" +
                "        private field Value: i32\n" +
                "        public constructor(v: i32)\n        {\n            Value = v\n        }\n" +
                "        public function SecretFrom(o: Outer): i32\n        {\n            return o.Secret\n        }\n" +
                "    }\n" +
                "    public function Make(v: i32): Outer.Inner\n    {\n" +
                "        Secret = v + 1\n" +
                "        return new Outer.Inner(Secret)\n" +
                "    }\n" +
                "}\n\n" +
                "function Main(): i32\n{\n" +
                "    let o = new Outer()\n" +
                "    let i = o.Make(41)\n" +
                "    return i.SecretFrom(o)\n" +
                "}\n");
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(200, hex.Length)));
            var asm = Assembly.Load(SelfHostedEndToEndTests.HexToBytes(hex));
            Assert.Equal(42, asm.EntryPoint!.Invoke(null, null));
        }

        [Fact]
        public void NestedInterface_ImplementedAndDispatched()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Outer\n{\n" +
                "    public interface I\n    {\n        function F(): i32\n    }\n" +
                "    public class Impl extends Outer.I\n    {\n" +
                "        public function F(): i32\n        {\n            return 7\n        }\n    }\n" +
                "}\n\n" +
                "function Main(): i32\n{\n" +
                "    let x: Outer.I = new Outer.Impl()\n" +
                "    return x.F()\n}\n");
            Assert.False(hex.StartsWith("ERR:"), "BuildDllHex: " + hex.Substring(0, Math.Min(200, hex.Length)));
            var asm = Assembly.Load(SelfHostedEndToEndTests.HexToBytes(hex));
            Assert.Equal(7, asm.EntryPoint!.Invoke(null, null));
        }

        [Fact]
        public void NestedPrivateMember_OutsideOwner_IsCompileError()
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(
                "class Outer\n{\n" +
                "    public class Inner\n    {\n        private field Value: i32\n    }\n" +
                "}\n\n" +
                "function Main(): i32\n{\n" +
                "    let i = new Outer.Inner()\n" +
                "    i.Value = 5\n" +
                "    return 0\n}\n");
            Assert.StartsWith("ERR:", hex);
            Assert.Contains("private member 'Value'", hex);
        }
    }
}
