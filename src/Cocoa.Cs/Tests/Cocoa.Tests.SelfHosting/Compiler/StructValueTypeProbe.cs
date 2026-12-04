using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// struct 值类型（对齐 Cs StructValueTypeTests / 6e-M26）：
    /// 创建 + 字段读写、按值传参不改变调用方、作为返回值、默认零值。
    /// 之前自举 Parser 把 struct 归到 ClassDeclaration 但 Binder 未标值类型，
    /// 发射成引用类型 class（能跑但语义错：按值传参、默认值、ILDASM 上都是 class）。
    /// </summary>
    public class StructValueTypeProbe
    {
        private readonly ITestOutputHelper _o;
        public StructValueTypeProbe(ITestOutputHelper o) { _o = o; }

        private int RunCo(string source, string name)
        {
            var dll = EmitCo(source, name);

            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(dll)!,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var errTask = proc.StandardError.ReadToEndAsync();
            var outTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(60000))
            {
                try { proc.Kill(true); } catch { }
                proc.WaitForExit(5000);
            }

            var err = errTask.Result;
            if (err.Length > 0)
            {
                _o.WriteLine(name + " stderr=" + err.Substring(0, Math.Min(400, err.Length)));
            }

            return proc.ExitCode;
        }

        private string EmitCo(string source, string name)
        {
            var hex = SelfHostedEndToEndTests.RunSelfDriver(source);
            if (hex.StartsWith("ERR:", StringComparison.Ordinal))
            {
                Assert.True(false, "自编失败: " + hex.Substring(0, Math.Min(400, hex.Length)));
            }

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-struct-co", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, name + ".dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, name + ".runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            return dll;
        }

        [Fact]
        public void BareFieldNames_MatchSdkStyle()
        {
            var src =
                "struct P\n" +
                "{\n" +
                "    public field _x: i32\n" +
                "    public constructor(v: i32)\n" +
                "    {\n" +
                "        _x = v\n" +
                "    }\n" +
                "    public function Get(): i32\n" +
                "    {\n" +
                "        return _x\n" +
                "    }\n" +
                "    public property Value: i32\n" +
                "    {\n" +
                "        get { return _x }\n" +
                "        set { _x = value }\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p = new P(40)\n" +
                "    p.Value = p.Value + 2\n" +
                "    return p.Get()\n" +
                "}\n";
            Assert.Equal(42, RunCo(src, "StructBareFields"));
        }

        [Fact]
        public void NestedStructField_InClass()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public field y: i32\n" +
                "    public constructor(x: i32, y: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "        this.y = y\n" +
                "    }\n" +
                "    public function Sum(): i32\n" +
                "    {\n" +
                "        return this.x + this.y\n" +
                "    }\n" +
                "}\n" +
                "class Holder\n" +
                "{\n" +
                "    public field p: Point\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let h = new Holder()\n" +
                "    h.p = new Point(1, 1)\n" +
                "    h.p.x = 40\n" +
                "    h.p.y = 2\n" +
                "    let q = h.p\n" +
                "    q.x = 100\n" +
                "    return h.p.Sum()\n" +
                "}\n";
            Assert.Equal(42, RunCo(src, "StructNestedField"));
        }

        [Fact]
        public void EmittedType_IsValueTypeMetadata()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public constructor(x: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p = new Point(1)\n" +
                "    return p.x\n" +
                "}\n";
            var dll = EmitCo(src, "StructMeta");
            var asm = System.Reflection.Assembly.LoadFrom(dll);
            var ty = asm.GetType("Point");
            Assert.NotNull(ty);
            Assert.True(ty!.IsValueType, "struct 必须发射为值类型（IsValueType）");
            Assert.True(ty.IsSealed, "struct 必须 Sealed");
            Assert.Equal("System.ValueType", ty.BaseType?.FullName);
        }

        [Fact]
        public void Create_And_FieldAccess()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public field y: i32\n" +
                "    public constructor(x: i32, y: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "        this.y = y\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p = new Point(30, 12)\n" +
                "    return p.x + p.y\n" +
                "}\n";
            Assert.Equal(42, RunCo(src, "StructCreate"));
        }

        [Fact]
        public void PassByValue_DoesNotMutateCaller()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public constructor(x: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "    }\n" +
                "}\n" +
                "function AddOne(p: Point)\n" +
                "{\n" +
                "    p.x = p.x + 1\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p = new Point(41)\n" +
                "    AddOne(p)\n" +
                "    return p.x\n" +
                "}\n";
            Assert.Equal(41, RunCo(src, "StructByValue"));
        }

        [Fact]
        public void ReturnValue()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public field y: i32\n" +
                "    public constructor(x: i32, y: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "        this.y = y\n" +
                "    }\n" +
                "}\n" +
                "function Make(a: i32, b: i32): Point\n" +
                "{\n" +
                "    return new Point(a, b)\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p = Make(7, 8)\n" +
                "    return p.x * 10 + p.y\n" +
                "}\n";
            Assert.Equal(78, RunCo(src, "StructReturn"));
        }

        [Fact]
        public void Copy_IsIndependent()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public constructor(x: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p = new Point(40)\n" +
                "    let q = p\n" +
                "    q.x = 100\n" +
                "    return p.x\n" +
                "}\n";
            Assert.Equal(40, RunCo(src, "StructCopy"));
        }

        [Fact]
        public void Method_Call_And_Property_MutateThis()
        {
            var src =
                "struct Counter\n" +
                "{\n" +
                "    public field v: i32\n" +
                "    public constructor(v: i32)\n" +
                "    {\n" +
                "        this.v = v\n" +
                "    }\n" +
                "    public function Bump(n: i32)\n" +
                "    {\n" +
                "        this.v = this.v + n\n" +
                "    }\n" +
                "    public property Value: i32\n" +
                "    {\n" +
                "        get { return this.v }\n" +
                "        set { this.v = value }\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let c = new Counter(10)\n" +
                "    c.Bump(5)\n" +
                "    c.Value = c.Value + 2\n" +
                "    return c.Value\n" +
                "}\n";
            Assert.Equal(17, RunCo(src, "StructMethods"));
        }

        [Fact]
        public void DefaultZero()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public field y: i32\n" +
                "    public constructor(x: i32, y: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "        this.y = y\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let p: Point\n" +
                "    return p.x + p.y + 42\n" +
                "}\n";
            Assert.Equal(42, RunCo(src, "StructDefault"));
        }

        [Fact]
        public void StructArray_StoreAndLoad()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public field y: i32\n" +
                "    public constructor(x: i32, y: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "        this.y = y\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let a = new Point[2]\n" +
                "    a[0] = new Point(1, 2)\n" +
                "    a[1] = new Point(3, 4)\n" +
                "    let p = a[0]\n" +
                "    let q = a[1]\n" +
                "    return p.x * 10 + q.y\n" +
                "}\n";
            Assert.Equal(14, RunCo(src, "StructArray"));
        }

        [Fact]
        public void StructArray_ElementFieldAccess()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public field y: i32\n" +
                "    public constructor(x: i32, y: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "        this.y = y\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let a = new Point[2]\n" +
                "    a[0] = new Point(1, 2)\n" +
                "    a[0].x = 40\n" +
                "    a[0].y = 2\n" +
                "    return a[0].x * 10 + a[0].y\n" +
                "}\n";
            Assert.Equal(402, RunCo(src, "StructArrayField"));
        }

        [Fact]
        public void Struct_Rvalue_Receiver_Chain()
        {
            var src =
                "struct Point\n" +
                "{\n" +
                "    public field x: i32\n" +
                "    public field y: i32\n" +
                "    public constructor(x: i32, y: i32)\n" +
                "    {\n" +
                "        this.x = x\n" +
                "        this.y = y\n" +
                "    }\n" +
                "    public function Add(o: Point): Point\n" +
                "    {\n" +
                "        return new Point(this.x + o.x, this.y + o.y)\n" +
                "    }\n" +
                "    public function Sum(): i32\n" +
                "    {\n" +
                "        return this.x + this.y\n" +
                "    }\n" +
                "}\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    let a = new Point(1, 2)\n" +
                "    let b = new Point(3, 4)\n" +
                "    let s = a.Add(b).Sum()\n" +
                "    return s + a.Add(b).x * 10 + a.Add(b).y - 36\n" +
                "}\n";
            Assert.Equal(20, RunCo(src, "StructRvalueChain"));
        }
    }
}
