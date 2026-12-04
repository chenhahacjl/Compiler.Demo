using System;
using System.IO;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;
using Cocoa.Tests.CodeGen.Emit.Native;
using Xunit;

namespace Cocoa.Tests.CodeGen.Emit
{
    /// <summary>
    /// native 后端用户 struct（对齐 Cs StructValueTypeTests 的 IL-first 场景）：
    /// 创建/字段读写、按值传参、返回、默认零值、数组元素（含默认元素）、
    /// 元素/字段赋值复制、rvalue 链式、嵌套字段、装箱复制。
    /// native 表示 = 带 vtable 头的堆对象；值语义靠赋值/传参/存字段/存元素时深拷贝。
    /// </summary>
    public class StructNativeTests
    {
        public static IEnumerable<object[]> Platforms()
        {
            yield return new object[] { "windows-x64" };
            yield return new object[] { "windows-x86" };
        }

        private static string EmitAndRun(string source, string name, string platform)
        {
            TargetPlatform.TryParse(platform, out var target);
            var compilation = Compilation.Create(SyntaxTree.Parse(source));
            var exePath = Path.Combine(Path.GetTempPath(), "cocoa-struct-native", name + "-" + platform + ".exe");
            Directory.CreateDirectory(Path.GetDirectoryName(exePath)!);
            var diagnostics = compilation.EmitNative(name, exePath, target);
            Assert.Empty(System.Linq.Enumerable.Select(diagnostics, d => d.Message));
            return NativeEmitTests.Run(exePath).Replace("\r\n", "\n").Replace("\r", "\n");
        }

        private const string PointDef = @"using System

struct Point
{
    public field x: i32
    public field y: i32
    public constructor(x: i32, y: i32)
    {
        this.x = x
        this.y = y
    }
    public function Add(o: Point): Point
    {
        return new Point(this.x + o.x, this.y + o.y)
    }
    public function Sum(): i32
    {
        return this.x + this.y
    }
}
";

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_Create_Method_FieldWrite(string platform)
        {
            var src = PointDef + @"
function Main(): i32
{
    let p = new Point(40, 2)
    p.x = 41
    Console.WriteLine(p.x * 10 + p.y)
    return 0
}";
            Assert.Equal("412\n", EmitAndRun(src, "StructNativeBasic", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_PassByValue(string platform)
        {
            var src = PointDef + @"
function AddOne(p: Point)
{
    p.x = p.x + 1
}

function Main(): i32
{
    var p = new Point(3, 4)
    AddOne(p)
    Console.WriteLine(p.x)
    return 0
}";
            Assert.Equal("3\n", EmitAndRun(src, "StructNativeByVal", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_ReturnValue(string platform)
        {
            var src = PointDef + @"
function Make(a: i32, b: i32): Point
{
    return new Point(a, b)
}

function Main(): i32
{
    var p = Make(7, 8)
    Console.WriteLine(p.x)
    Console.WriteLine(p.y)
    return 0
}";
            Assert.Equal("7\n8\n", EmitAndRun(src, "StructNativeReturn", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_DefaultZero(string platform)
        {
            var src = PointDef + @"
function Main(): i32
{
    var p: Point
    Console.WriteLine(p.x)
    Console.WriteLine(p.y)
    return 0
}";
            Assert.Equal("0\n0\n", EmitAndRun(src, "StructNativeDefault", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_Array_StoreAndLoad(string platform)
        {
            var src = PointDef + @"
function Main(): i32
{
    var a = new Point[2]
    a[0] = new Point(1, 2)
    a[1] = new Point(3, 4)
    var p = a[0]
    var q = a[1]
    Console.WriteLine(p.x * 10 + q.y)
    return 0
}";
            Assert.Equal("14\n", EmitAndRun(src, "StructNativeArray", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_Array_ElementFieldAccess(string platform)
        {
            var src = PointDef + @"
function Main(): i32
{
    var a = new Point[2]
    a[0] = new Point(1, 2)
    a[0].x = 40
    a[0].y = 2
    Console.WriteLine(a[0].x * 10 + a[0].y)
    return 0
}";
            Assert.Equal("402\n", EmitAndRun(src, "StructNativeArrayField", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_Array_DefaultElements(string platform)
        {
            var src = PointDef + @"
function Main(): i32
{
    var a = new Point[2]
    a[0].x = 5
    Console.WriteLine(a[0].x + a[0].y)
    Console.WriteLine(a[1].x + a[1].y)
    return 0
}";
            Assert.Equal("5\n0\n", EmitAndRun(src, "StructNativeArrayDefault", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_Array_ElementStoreCopiesValue(string platform)
        {
            var src = PointDef + @"
function Main(): i32
{
    var a = new Point[1]
    var p = new Point(1, 2)
    a[0] = p
    p.x = 9
    Console.WriteLine(a[0].x)
    return 0
}";
            Assert.Equal("1\n", EmitAndRun(src, "StructNativeArrayStoreCopy", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_FieldStoreCopiesValue(string platform)
        {
            var src = PointDef + @"
class Holder
{
    public field p: Point
    public constructor(p: Point)
    {
        this.p = p
    }
}

function Main(): i32
{
    var q = new Point(1, 2)
    var h = new Holder(q)
    q.x = 9
    Console.WriteLine(h.p.x)
    return 0
}";
            Assert.Equal("1\n", EmitAndRun(src, "StructNativeFieldStoreCopy", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_Rvalue_Receiver_Chain(string platform)
        {
            var src = PointDef + @"
function Make(a: i32, b: i32): Point
{
    return new Point(a, b)
}

function Main(): i32
{
    Console.WriteLine(Make(1, 2).Add(Make(3, 4)).Sum())
    return 0
}";
            Assert.Equal("10\n", EmitAndRun(src, "StructNativeRvalueChain", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_NestedField(string platform)
        {
            var src = PointDef + @"
struct Line
{
    public field a: Point
    public field b: Point
    public constructor(a: Point, b: Point)
    {
        this.a = a
        this.b = b
    }
}

function Main(): i32
{
    var l = new Line(new Point(1, 2), new Point(3, 4))
    l.a.x = 5
    Console.WriteLine(l.a.x + l.b.y)
    return 0
}";
            Assert.Equal("9\n", EmitAndRun(src, "StructNativeNested", platform));
        }

        [Theory]
        [MemberData(nameof(Platforms))]
        public void Struct_BoxToObject_CopiesValue(string platform)
        {
            var src = PointDef + @"
function Main(): i32
{
    var p = new Point(40, 2)
    var o: object = p
    p.x = 1
    var q = (Point)o
    Console.WriteLine(q.x)
    return 0
}";
            Assert.Equal("40\n", EmitAndRun(src, "StructNativeBox", platform));
        }
    }
}
