using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Cocoa.Tests.CodeGen.ThreeBackend
{
    /// <summary>B9：嵌套类型完整对齐——TypeDef 简单名 + 真实命名空间 + NestedClass 表 + Nested* 可见性位。</summary>
    public class NestedTypeTests
    {
        private static string[] References() => new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };

        [Fact]
        public void Il_Reflection_ReportsNestingAndVisibility()
        {
            var program = @"namespace Ns
{
    public class Outer
    {
        private field Secret: i32

        public class PublicInner
        {
            public field V: i32
        }

        class PrivateInner
        {
            public field V: i32
        }

        class Middle
        {
            public class Deep
            {
                public field D: i32
            }
        }

        public function ReadSecret(): i32
        {
            return Secret
        }
    }
}

function Main(): i32
{
    return 0
}";

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-nested", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, "nested.exe");
            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(program));
            var diagnostics = compilation.Emit("nested", References(), exePath, IlTarget.Parse("net9.0"));
            Assert.Empty(string.Join("\n", diagnostics));

            var asm = Assembly.Load(File.ReadAllBytes(exePath));
            var outer = asm.GetType("Ns.Outer", throwOnError: true)!;

            var publicInner = asm.GetType("Ns.Outer+PublicInner", throwOnError: true)!;
            Assert.True(publicInner.IsNested, "PublicInner 必须是嵌套类型");
            Assert.True(publicInner.IsNestedPublic, "public class 嵌套默认位 = NestedPublic");
            Assert.False(publicInner.IsNestedPrivate);
            Assert.Equal(outer, publicInner.DeclaringType);
            Assert.Equal("Ns", publicInner.Namespace);
            Assert.Same(publicInner, outer.GetNestedType("PublicInner", BindingFlags.Public));
            Assert.True(publicInner.GetField("V")!.IsPublic);

            var privateInner = asm.GetType("Ns.Outer+PrivateInner", throwOnError: true)!;
            Assert.True(privateInner.IsNestedPrivate, "无修饰符嵌套类默认 = NestedPrivate");
            Assert.False(privateInner.IsNestedPublic);
            Assert.Same(privateInner, outer.GetNestedType("PrivateInner", BindingFlags.NonPublic));

            var middle = asm.GetType("Ns.Outer+Middle", throwOnError: true)!;
            var deep = asm.GetType("Ns.Outer+Middle+Deep", throwOnError: true)!;
            Assert.True(deep.IsNestedPublic);
            Assert.Same(middle, deep.DeclaringType);
            Assert.Equal(outer, middle.DeclaringType);
            Assert.Equal("Ns", deep.Namespace);
            Assert.Equal("Ns.Outer+Middle+Deep", deep.FullName);
            Assert.Same(deep, middle.GetNestedType("Deep", BindingFlags.Public));
        }

        [Fact]
        public void Evaluator_NestedPrivateMembers_AccessibleFromEnclosingType()
        {
            var program = @"class Outer
{
    private field Secret: i32

    public class Inner
    {
        private field Value: i32

        public constructor(v: i32)
        {
            Value = v
        }

        public function Get(): i32
        {
            return Value
        }

        public function SecretFrom(o: Outer): i32
        {
            return o.Secret
        }
    }

    public function Make(v: i32): Outer.Inner
    {
        Secret = v + 1
        return new Outer.Inner(Secret)
    }
}

function Main(): i32
{
    let o = new Outer()
    let i = o.Make(41)
    return i.SecretFrom(o)
}";

            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(program));
            var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
            Assert.False(result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            Assert.Equal(42, result.Value);
        }

        [Fact]
        public void Il_CrossAssembly_NestedTypeReference()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-nested-xasm", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var libDll = Path.Combine(dir, "NestedLib.dll");
            var appDll = Path.Combine(dir, "NestedApp.dll");

            var libProgram = @"namespace Lib
{
    public class Outer
    {
        public class Inner
        {
            public field V: i32
        }
    }
}";
            var libCompilation = Compilation.Create("Main", References(), SyntaxTree.Parse(libProgram));
            var libDiagnostics = libCompilation.Emit("NestedLib", References(), libDll, IlTarget.Parse("net9.0"));
            Assert.Empty(string.Join("\n", libDiagnostics));

            var appProgram = @"using Lib

function Main(): i32
{
    let i = new Outer.Inner()
    i.V = 42
    return i.V
}";
            var appReferences = References().Append(libDll).ToArray();
            var appCompilation = Compilation.Create("Main", appReferences, SyntaxTree.Parse(appProgram));
            var appDiagnostics = appCompilation.Emit("NestedApp", appReferences, appDll, IlTarget.Parse("net9.0"));
            Assert.Empty(string.Join("\n", appDiagnostics));

            File.WriteAllText(Path.ChangeExtension(appDll, ".runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = dir,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(appDll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var errTask = proc.StandardError.ReadToEndAsync();
            proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(60000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                Assert.True(false, "nested cross-assembly run timeout");
            }

            Assert.True(proc.ExitCode == 42, "exit=" + proc.ExitCode + " stderr=" + errTask.Result);
        }

        [Fact]
        public void Evaluator_NestedPrivateMember_OutsideOwner_ReportsError()
        {
            var program = @"class Outer
{
    public class Inner
    {
        private field Value: i32
    }
}

function Main(): i32
{
    let i = new Outer.Inner()
    i.Value = 5
    return 0
}";

            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(program));
            var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
            Assert.True(result.Diagnostics.HasErrors(), "expected private nested-member access error");
        }
    }
}
