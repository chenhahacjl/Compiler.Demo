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
    /// <summary>
    /// 默认可见性（B8）：无修饰符时按 C# 规则——
    /// 顶层 class/enum/delegate = internal；字段/方法/属性/显式构造器 = private；
    /// 隐式构造器 = public；自动属性后备字段恒为 private；接口成员 = public。
    /// </summary>
    public class VisibilityDefaultsTests
    {
        private static string[] References() => new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };

        [Fact]
        public void Evaluator_PrivateFieldOutsideOwner_ReportsError()
        {
            var program = @"class Box
{
    field x: i32
}

function Main(): i32
{
    let b = new Box()
    b.x = 5
    return b.x
}";
            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(program));
            var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
            Assert.True(result.Diagnostics.HasErrors(), "expected private-field access error");
            Assert.Contains(result.Diagnostics, d => d.Message.Contains("private"));
        }

        [Fact]
        public void Evaluator_PrivateMethodOutsideOwner_ReportsError()
        {
            var program = @"class Box
{
    function Get(): i32
    {
        return 5
    }
}

function Main(): i32
{
    let b = new Box()
    return b.Get()
}";
            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(program));
            var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
            Assert.True(result.Diagnostics.HasErrors(), "expected private-method access error");
        }

        [Fact]
        public void Evaluator_DefaultCtorOutsideOwner_ReportsError_ImplicitCtorAllowed()
        {
            var explicitCtor = @"class Box
{
    private constructor()
    {
    }
}

function Main(): i32
{
    let b = new Box()
    return 0
}";
            var c1 = Compilation.Create("Main", References(), SyntaxTree.Parse(explicitCtor));
            Assert.True(c1.Evaluate(new Dictionary<VariableSymbol, object>()).Diagnostics.HasErrors(), "expected private-ctor error");

            var implicitCtor = @"class Box
{
    public field Value: i32
}

function Main(): i32
{
    let b = new Box()
    b.Value = 42
    return b.Value
}";
            var c2 = Compilation.Create("Main", References(), SyntaxTree.Parse(implicitCtor));
            var r2 = c2.Evaluate(new Dictionary<VariableSymbol, object>());
            Assert.False(r2.Diagnostics.HasErrors(), string.Join("\n", r2.Diagnostics.Select(d => d.Message)));
            Assert.Equal(42, r2.Value);
        }

        [Fact]
        public void Il_ReflectionFlags_MatchCSharpDefaults()
        {
            var program = @"class Box
{
    public field PublicField: i32
    field PrivateField: i32
    public function PublicMethod(): i32
    {
        return 1
    }
    function PrivateMethod(): i32
    {
        return 2
    }
    public property PublicProp: i32 { get set }
    property PrivateProp: i32 { get set }
    public static property PublicStatic: i32 { get set }
}

enum Color
{
    Red,
    Blue
}

abstract class Animal
{
}

function Main(): i32
{
    return 0
}";
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-vis-defaults", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, "vis.exe");
            var compilation = Compilation.Create("Main", References(), SyntaxTree.Parse(program));
            var diagnostics = compilation.Emit("vis", References(), exePath, IlTarget.Parse("net9.0"));
            Assert.Empty(string.Join("\n", diagnostics));

            var asm = Assembly.Load(File.ReadAllBytes(exePath));
            var box = asm.GetType("Box", throwOnError: true)!;
            Assert.True(box.IsNotPublic, "top-level class default = internal");
            Assert.False(box.IsPublic);

            var publicField = box.GetField("PublicField", BindingFlags.Public | BindingFlags.Instance)!;
            var privateField = box.GetField("PrivateField", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.True(publicField.IsPublic);
            Assert.True(privateField.IsPrivate);

            Assert.True(box.GetMethod("PublicMethod", BindingFlags.Public | BindingFlags.Instance)!.IsPublic);
            Assert.True(box.GetMethod("PrivateMethod", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate);

            Assert.True(box.GetProperty("PublicProp")!.GetMethod!.IsPublic);
            Assert.True(box.GetProperty("PrivateProp", BindingFlags.NonPublic | BindingFlags.Instance)!.GetMethod!.IsPrivate);
            Assert.True(box.GetField("_PublicProp", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate);
            Assert.True(box.GetField("_PrivateProp", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate);

            var publicStatic = box.GetProperty("PublicStatic")!;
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

            var color = asm.GetType("Color", throwOnError: true)!;
            Assert.True(color.IsNotPublic, "top-level enum default = internal");
        }
    }
}
