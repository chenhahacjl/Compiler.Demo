using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Xunit;
using Xunit.Abstractions;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Targeting;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// SDK 源码注入的**端到端闸门**：把用户程序 + **全部** SDK 文件（含泛型接口 Enumerable.co）
    /// 注入 self-host Binder，要求 0 诊断，再走完整发射并把产物写成 dll **实跑**。
    /// 这条闸门锁住：继承字段裸访问、同名重载按 arity、facade 静态/实例重定向、
    /// syscall 内建（EnvironmentSyscall / StringFromChars）、C 风格数值转换、
    /// `import`（P/Invoke）块（ModuleRef + ImplMap + PInvokeImpl/PreserveSig），
    /// 以及泛型接口/多类型参数/嵌套泛型（`>>` 拆分）与接口 `get;`/索引器解析。
    /// 另设 `SdkFacadeSlice_CompilesAndRuns` 用最小切片做更快的内层回归。
    /// </summary>
    public class SdkInjectionProbe
    {
        private readonly ITestOutputHelper _o;
        public SdkInjectionProbe(ITestOutputHelper o) { _o = o; }

        [Fact]
        public void SdkFullCorpus_CompilesAndRuns()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var compilerDir = Path.Combine(root!, "src", "Cocoa.Co", "Cocoa.Compiler");
            var files = Directory.GetFiles(compilerDir, "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var work = Path.Combine(Path.GetTempPath(), "sdkprobe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var runnerDll = Path.Combine(work, "Runner.dll");
            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse(ProbeMain));
            var comp = Compilation.Create("Main",
                new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location }, trees.ToArray());
            var diags = comp.Emit("Runner", runnerDll, IlTarget.Default, emitLibrary: false);
            Assert.False(diags.HasErrors(), "runner emit: " + string.Join(" | ", diags.Where(d => d.IsError).Select(d => d.Message).Take(4)));
            File.WriteAllText(Path.Combine(work, "Runner.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

            // SDK 库源码：全量注入（含泛型接口声明 Enumerable.co）。
            var sdkFiles = Directory.GetFiles(Path.Combine(root!, "src", "Cocoa.SDK"), "*.co", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var kept = new List<string>();
            foreach (var f in sdkFiles)
            {
                kept.Add(File.ReadAllText(f));
            }

            _o.WriteLine("sdk kept=" + kept.Count);
            var libPath = Path.Combine(work, "lib.co");
            File.WriteAllText(libPath, string.Join("\n", kept));

            var programs = new (string Name, string Src, int Exit)[]
            {
                ("math-abs", "using System\nfunction Main(): i32\n{\n    return System.Math.Abs(-7)\n}\n", 7),
                ("string-len", "using System\nfunction Main(): i32\n{\n    let s = \"Hello\"\n    return s.Length\n}\n", 5),
                ("convert-hex", "using System\nfunction Main(): i32\n{\n    let b = new u8[2]\n    b[0] = 171\n    b[1] = 205\n    let h = Convert.ToHexString(b)\n    return h.Length\n}\n", 4),
                ("env-path", "using System\nfunction Main(): i32\n{\n    let s = Environment.GetEnvironmentVariable(\"PATH\")\n    if s.Length > 0 { return 42 }\n    return 1\n}\n", 42),
                ("env-cwd", "using System\nfunction Main(): i32\n{\n    let d = Environment.GetCurrentDirectory()\n    if d.Length > 0 { return 42 }\n    return 1\n}\n", 42),
                ("env-exe", "using System\nfunction Main(): i32\n{\n    let p = Environment.GetExecutablePath()\n    if p.Length > 0 { return 42 }\n    return 1\n}\n", 42),
                ("string-fromchars", "using System\nusing System.Syscall\nfunction Main(): i32\n{\n    let b = new u8[2]\n    b[0] = 72\n    b[1] = 105\n    let s = StringSyscall.StringFromBytes(b)\n    if s.Length == 2 { return 42 }\n    return 1\n}\n", 42),
                ("list-indexof", "using System\nusing System.Collections.Generic\nfunction Main(): i32\n{\n    let list = new List<i32>()\n    list.Add(10)\n    list.Add(20)\n    list.Add(30)\n    if list.IndexOf(20) != 1 { return 1 }\n    if !list.Contains(30) { return 2 }\n    if list.IndexOf(99) != -1 { return 3 }\n    return 42\n}\n", 42),
                ("list-foreach", "using System\nusing System.Collections.Generic\nfunction Main(): i32\n{\n    let list = new List<i32>()\n    list.Add(10)\n    list.Add(20)\n    list.Add(30)\n    var sum = 0\n    foreach (var x in list) { sum = sum + x }\n    if sum != 60 { return 1 }\n    if list.Count != 3 { return 2 }\n    return 42\n}\n", 42),
                ("list-indexer", "using System\nusing System.Collections.Generic\nfunction Main(): i32\n{\n    let list = new List<i32>()\n    list.Add(10)\n    list.Add(20)\n    list.Add(30)\n    list[0] = 99\n    if list[0] != 99 { return 1 }\n    if list[2] != 30 { return 2 }\n    if list.Count != 3 { return 3 }\n    return 42\n}\n", 42),
                ("dict-index", "using System\nusing System.Collections.Generic\nfunction Main(): i32\n{\n    let d = new Dictionary<string, i32>()\n    d[\"a\"] = 1\n    d[\"b\"] = 2\n    if d[\"a\"] + d[\"b\"] != 3 { return 1 }\n    if d.Count != 2 { return 2 }\n    return 42\n}\n", 42),
                ("foreach-array", "using System\nfunction Get(): i32[]\n{\n    let r = new i32[2]\n    r[0] = 7\n    r[1] = 8\n    return r\n}\nfunction Main(): i32\n{\n    let a = new i32[3]\n    a[0] = 10\n    a[1] = 20\n    a[2] = 30\n    var sum = 0\n    foreach (var x in a) { sum = sum + x }\n    if sum != 60 { return 1 }\n    let b = Get()\n    var sum2 = 0\n    foreach (var y in b) { sum2 = sum2 + y }\n    if sum2 != 15 { return 2 }\n    return 42\n}\n", 42),
                ("foreach-array-continue", "using System\nfunction Main(): i32\n{\n    let a = new i32[4]\n    a[0] = 1\n    a[1] = 2\n    a[2] = 3\n    a[3] = 4\n    var sum = 0\n    foreach (var x in a) { if x == 2 { continue } sum = sum + x }\n    if sum != 8 { return 1 }\n    return 42\n}\n", 42),
                ("foreach-string", "using System\nfunction Main(): i32\n{\n    let s = \"aXbXc\"\n    var n = 0\n    foreach (var c in s) { if c == 'X' { n = n + 1 } }\n    if n != 2 { return 1 }\n    return 42\n}\n", 42),
                ("directory-create", "using System\nusing System.IO\nfunction Main(): i32\n{\n    let d = Environment.GetEnvironmentVariable(\"TEMP\") + \"\\\\cocoa-b3l-dir\"\n    Directory.CreateDirectory(d)\n    if Directory.Exists(d) { return 42 }\n    return 1\n}\n", 42),
                ("object-box-primitives", "function Main(): i32\n{\n    let a: object = 42\n    if !a.Equals(42) { return 1 }\n    let b: object = true\n    if !b.Equals(true) { return 2 }\n    let c: object = 'Z'\n    if !c.Equals('Z') { return 3 }\n    let d: object = 2.5\n    if !d.Equals(2.5) { return 4 }\n    let e: i64 = 9000000000\n    let f: object = e\n    if !f.Equals(e) { return 5 }\n    let g: u8 = u8(200)\n    let h: object = g\n    if !h.Equals(g) { return 6 }\n    return 42\n}\n", 42),
                ("object-box-struct", "struct Point\n{\n    public field x: i32\n    public field y: i32\n    public constructor(a: object) { if a.Equals(4) { x = 4 } }\n    public function Sum(): i32 { return x + y }\n}\nfunction Main(): i32\n{\n    let p = new Point(4)\n    p.y = 9\n    if p.Sum() != 13 { return 1 }\n    let o: object = p\n    if !o.Equals(p) { return 2 }\n    let q = new Point(4)\n    q.y = 9\n    if !o.Equals(q) { return 3 }\n    q.y = 8\n    if o.Equals(q) { return 4 }\n    return 42\n}\n", 42),
                ("object-box-calls", "class Base\n{\n    public function Set(x: object): i32 { if x.Equals(3) { return 1 } return 0 }\n}\nclass Derived extends Base\n{\n    public field y: i32\n    public constructor(a: object) { if a.Equals(5) { y = 1 } }\n    public static function Stat(x: object): i32 { if x.Equals(7) { return 1 } return 0 }\n}\nstruct Wrap\n{\n    public field v: i32\n    public constructor(x: object) { if x.Equals(9) { v = 1 } }\n    public function Get(): i32 { return v }\n}\nfunction Main(): i32\n{\n    let d = new Derived(5)\n    if d.y != 1 { return 1 }\n    if d.Set(3) != 1 { return 2 }\n    if Derived.Stat(7) != 1 { return 3 }\n    let w = new Wrap(9)\n    if w.Get() != 1 { return 4 }\n    return 42\n}\n", 42),
                ("enum-box", "enum Color\n{\n    Red,\n    Green\n}\nfunction Pick(c: Color): Color\n{\n    if c == Color.Green { return Color.Red }\n    return Color.Green\n}\nfunction Main(): i32\n{\n    let c: Color = Color.Green\n    let o: object = c\n    if !o.Equals(c) { return 1 }\n    if o.GetHashCode() == 0 { return 2 }\n    let o2: object = Color.Green\n    if !o2.Equals(Color.Green) { return 3 }\n    if Pick(c) != Color.Red { return 4 }\n    if Pick(Color.Red) != Color.Green { return 5 }\n    return 42\n}\n", 42),
                ("struct-unbox", "struct Boxed\n{\n    public field Value: i32\n    public constructor(v: i32) { Value = v }\n}\nfunction Main(): i32\n{\n    let o: object = new Boxed(41)\n    let b: Boxed = (Boxed)o\n    if b.Value + 1 != 42 { return 1 }\n    let p = new Boxed(40)\n    let o2: object = p\n    let q: Boxed = (Boxed)o2\n    if q.Value != 40 { return 2 }\n    return 42\n}\n", 42),
                ("struct-unbox-timespan", "using System\nfunction Main(): i32\n{\n    let ts = TimeSpan.FromSeconds(2)\n    let o: object = ts\n    let back: TimeSpan = (TimeSpan)o\n    if (i32)back.TotalSeconds != 2 { return 1 }\n    let ts2 = TimeSpan.FromMilliseconds(1500)\n    let o2: object = ts2\n    let back2: TimeSpan = (TimeSpan)o2\n    if (i64)back2.Ticks != 15000000 { return 2 }\n    return 42\n}\n", 42),
                ("enum-unbox", "enum Color\n{\n    Red,\n    Green\n}\nfunction Main(): i32\n{\n    let o: object = Color.Green\n    let c: Color = (Color)o\n    if (i32)c != 1 { return 1 }\n    let n: object = 42\n    let d: Color = (Color)n\n    if (i32)d != 42 { return 2 }\n    let e = (Color)1\n    if (i32)e != 1 { return 3 }\n    return 42\n}\n", 42),
                ("local-type-infer", "function Sum(a: i32[]): i32\n{\n    var n = a.Length\n    var t = 0\n    var i = 0\n    while i < n\n    {\n        t = t + a[i]\n        i = i + 1\n    }\n    return t\n}\nfunction Main(): i32\n{\n    let a = new i32[3]\n    a[0] = 1\n    a[1] = 2\n    a[2] = 3\n    if Sum(a) != 6 { return 1 }\n    let o: object = 7\n    var h = o.GetHashCode()\n    if h != 7 { return 2 }\n    var s = \"hello\"\n    var sl = s.Length\n    if sl != 5 { return 3 }\n    return 42\n}\n", 42),
                ("file-readalltext-infer", "using System\nusing System.IO\nfunction Main(): i32\n{\n    File.WriteAllText(\"cocoa-readalltext.tmp\", \"hello\")\n    let s = File.ReadAllText(\"cocoa-readalltext.tmp\")\n    if s.Length == 5 { return 42 }\n    return 1\n}\n", 42),
                ("overload-methods", "class Calc\n{\n    public static function Twice(x: i32): i32 { return x * 2 }\n    public static function Twice(x: i64): i64 { return x * 3 }\n    public function Pick(x: i32): i32 { return 1 }\n    public function Pick(x: i64): i32 { return 2 }\n    public field tag: string\n    public function Join(x: string): string { return tag + x }\n}\nfunction Main(): i32\n{\n    if Calc.Twice(21) != 42 { return 1 }\n    let big: i64 = 5\n    if Calc.Twice(big) != 15 { return 2 }\n    let c = new Calc()\n    if c.Pick(5) != 1 { return 3 }\n    if c.Pick(big) != 2 { return 4 }\n    c.tag = \"t:\"\n    if c.Join(\"v\") != \"t:v\" { return 5 }\n    return 42\n}\n", 42),
                ("array-overloads", "using System\nfunction Main(): i32\n{\n    let a = new f64[2]\n    a[0] = 1.5\n    a[1] = 2.5\n    if Array.Sum(a) != 4.0 { return 1 }\n    if Array.Average(a) != 2.0 { return 2 }\n    let b = new i32[3]\n    b[0] = 1\n    b[1] = 2\n    b[2] = 3\n    if Array.Sum(b) != 6 { return 3 }\n    if Array.Average(b) != 2 { return 4 }\n    if Array.Reverse(b)[0] != 3 { return 5 }\n    return 42\n}\n", 42),
                ("ctor-overloads", "class CtorProbe\n{\n    public field kind: i32\n    public field tag: string\n    public constructor(a: i32)\n    {\n        kind = 1\n        tag = \"int\"\n    }\n    public constructor(a: string)\n    {\n        kind = 2\n        tag = a\n    }\n    public constructor(a: i32, b: string)\n    {\n        kind = 3\n        tag = b\n    }\n}\nfunction Main(): i32\n{\n    let a = new CtorProbe(5)\n    if a.kind != 1 { return 1 }\n    if a.tag != \"int\" { return 2 }\n    let b = new CtorProbe(\"str\")\n    if b.kind != 2 { return 3 }\n    if b.tag != \"str\" { return 4 }\n    let c = new CtorProbe(7, \"two\")\n    if c.kind != 3 { return 5 }\n    if c.tag != \"two\" { return 6 }\n    return 42\n}\n", 42),
                ("semicolon-statements", "class Semi\n{\n    public field a: i32\n    public field b: i32\n    public function Set()\n    {\n        a = 1; b = 2\n    }\n}\nfunction Main(): i32\n{\n    let s = new Semi()\n    s.Set()\n    if s.a != 1 { return 1 }\n    if s.b != 2 { return 2 }\n    return 42;\n}\n", 42),
                ("generic-interface-dispatch", "using System\nusing System.Collections.Generic\nfunction SumAll(items: IEnumerable<i32>): i32\n{\n    var total = 0\n    foreach (var x in items) { total = total + x }\n    return total\n}\nfunction FirstOf(items: IList<i32>): i32\n{\n    return items[0]\n}\nfunction CountOf(items: ICollection<i32>): i32\n{\n    return items.Count\n}\nfunction Main(): i32\n{\n    let list = new List<i32>()\n    list.Add(10)\n    list.Add(20)\n    list.Add(30)\n    if SumAll(list) != 60 { return 1 }\n    if FirstOf(list) != 10 { return 2 }\n    if CountOf(list) != 3 { return 3 }\n    let col: ICollection<i32> = list\n    if !col.Contains(20) { return 4 }\n    return 42\n}\n", 42),
                ("facade-object-arg", "using System\n[Facade(\"System.String\")]\npublic class StringFacade\n{\n    public static function Format(format: string, arg: object): string\n    {\n        return \"\"\n    }\n}\nfunction Main(): i32\n{\n    let s = StringFacade.Format(\"{0}\", 42)\n    if s != \"42\" { return 1 }\n    let t = StringFacade.Format(\"{0}\", true)\n    if t != \"True\" { return 2 }\n    return 42\n}\n", 42),
                ("explicit-interface-impl", "using System\npublic interface IShape\n{\n    function Area(): i32\n    function Perimeter(): i32\n}\npublic class Rect extends IShape\n{\n    private field _w: i32\n    private field _h: i32\n    public constructor(w: i32, h: i32)\n    {\n        _w = w\n        _h = h\n    }\n    public function IShape.Area(): i32\n    {\n        return _w * _h\n    }\n    public function IShape.Perimeter(): i32\n    {\n        return 2 * (_w + _h)\n    }\n}\nfunction ShapeArea(s: IShape): i32\n{\n    return s.Area()\n}\nfunction Main(): i32\n{\n    var s: IShape = new Rect(3, 4)\n    if s.Area() != 12 { return 1 }\n    if s.Perimeter() != 14 { return 2 }\n    if ShapeArea(s) != 12 { return 3 }\n    var t: IShape = new Rect(5, 6)\n    if t.Area() != 30 { return 4 }\n    return 42\n}\n", 42),
                ("facade-interface-impl", "using System\npublic class Resource extends IDisposable\n{\n    private field _used: bool\n    public function IDisposable.Dispose(): void\n    {\n        _used = true\n    }\n    public function WasUsed(): bool\n    {\n        return _used\n    }\n}\nfunction Main(): i32\n{\n    var r = new Resource()\n    var d: IDisposable = r\n    d.Dispose()\n    if !r.WasUsed() { return 1 }\n    return 42\n}\n", 42),
                ("dictionary-interface", "using System\nusing System.Collections.Generic\nfunction DictCount(d: IDictionary<i32, i32>): i32\n{\n    return d.Count\n}\nfunction ReadCount(d: IReadOnlyDictionary<i32, i32>): i32\n{\n    return d.Count\n}\nfunction Main(): i32\n{\n    let d = new Dictionary<i32, i32>()\n    d[1] = 10\n    d[2] = 20\n    let i: IDictionary<i32, i32> = d\n    if i.Count != 2 { return 1 }\n    if i[2] != 20 { return 2 }\n    if !i.ContainsKey(1) { return 3 }\n    if i.IsReadOnly { return 4 }\n    if !i.Contains(new KeyValuePair<i32, i32>(1, 10)) { return 5 }\n    let keys = i.Keys\n    if keys.Length != 2 { return 6 }\n    var sum = 0\n    foreach (var kv in i) { sum = sum + kv.Value }\n    if sum != 30 { return 7 }\n    let r: IReadOnlyDictionary<i32, i32> = d\n    if r.Count != 2 { return 8 }\n    if DictCount(d) != 2 { return 9 }\n    if ReadCount(d) != 2 { return 10 }\n    return 42\n}\n", 42),
                ("arraylist-non-generic", "using System\nusing System.Collections\nfunction Main(): i32\n{\n    let list = new ArrayList()\n    list.Add(\"alpha\")\n    list.Add(\"beta\")\n    list.Add(\"gamma\")\n    if list.Count != 3 { return 1 }\n    if !list.Contains(\"beta\") { return 2 }\n    if list.IndexOf(\"gamma\") != 2 { return 3 }\n    list[1] = \"delta\"\n    if list.Contains(\"beta\") { return 4 }\n    if !list.Contains(\"delta\") { return 5 }\n    list.Insert(0, \"zero\")\n    if list.IndexOf(\"alpha\") != 1 { return 6 }\n    list.RemoveAt(0)\n    if list.Count != 3 { return 7 }\n    list.Remove(\"delta\")\n    if list.Count != 2 { return 8 }\n    var seen = 0\n    foreach (var item in list) { if item != null { seen = seen + 1 } }\n    if seen != 2 { return 9 }\n    let copy = new object[4]\n    list.CopyTo(copy, 1)\n    if copy[1] == null { return 10 }\n    return 42\n}\n", 42),
                ("hashtable-non-generic", "using System\nusing System.Collections\nfunction Main(): i32\n{\n    let table = new Hashtable()\n    table.Add(\"a\", \"one\")\n    table.Add(\"b\", \"two\")\n    table.Add(\"c\", \"three\")\n    if table.Count != 3 { return 1 }\n    if !table.Contains(\"b\") { return 2 }\n    if table[\"a\"] == null { return 3 }\n    table[\"b\"] = \"TWO\"\n    if table[\"b\"] == null { return 4 }\n    table.Remove(\"c\")\n    if table.Contains(\"c\") { return 5 }\n    if table.Count != 2 { return 6 }\n    var seen = 0\n    foreach (var entry in table) { if entry != null { seen = seen + 1 } }\n    if seen != 2 { return 7 }\n    let e = table.GetEnumerator()\n    var n = 0\n    while e.MoveNext() { if e.Key != null { n = n + 1 } }\n    if n != 2 { return 8 }\n    let keys = table.Keys\n    if keys.Length != 2 { return 9 }\n    let values = table.Values\n    if values.Length != 2 { return 10 }\n    let entries = new object[2]\n    table.CopyTo(entries, 0)\n    if entries[0] == null { return 11 }\n    return 42\n}\n", 42),
                ("non-generic-collection-interfaces", "using System\nusing System.Collections\nfunction Main(): i32\n{\n    let list = new ArrayList()\n    list.Add(\"alpha\")\n    list.Add(\"beta\")\n    var il: IList = list\n    if il.Count != 2 { return 1 }\n    il.Add(\"gamma\")\n    if il.IndexOf(\"gamma\") != 2 { return 2 }\n    if il[0] == null { return 3 }\n    il[1] = \"BETA\"\n    if !il.Contains(\"BETA\") { return 4 }\n    il.RemoveAt(0)\n    if il.Count != 2 { return 5 }\n    let e: IEnumerator = il.GetEnumerator()\n    var n = 0\n    while e.MoveNext() { n = n + 1 }\n    if n != 2 { return 6 }\n    let table = new Hashtable()\n    table.Add(\"a\", \"one\")\n    table.Add(\"b\", \"two\")\n    var id: IDictionary = table\n    if id.Count != 2 { return 7 }\n    if id[\"a\"] == null { return 8 }\n    id[\"c\"] = \"three\"\n    if id.Count != 3 { return 9 }\n    let ex: IEnumerator = id.GetEnumerator()\n    if !ex.MoveNext() { return 10 }\n    return 42\n}\n", 42),
                ("object-unbox", "using System\nusing System.Collections\nfunction Main(): i32\n{\n    let list = new ArrayList()\n    list.Add(41)\n    list.Add(1)\n    var il: IList = list\n    let x: i32 = (i32)il[0]\n    let y: i32 = (i32)il[1]\n    if x + y != 42 { return 1 }\n    let o: object = 40\n    let z: i32 = (i32)o\n    if z + 2 != 42 { return 2 }\n    let big: i64 = 1000000\n    let bigObj: object = big\n    let b: i64 = (i64)bigObj\n    if b != 1000000 { return 3 }\n    let flag: object = true\n    if !(bool)flag { return 4 }\n    return 42\n}\n", 42),
            };

            var allZero = true;
            foreach (var p in programs)
            {
                var programPath = Path.Combine(work, p.Name + ".co");
                File.WriteAllText(programPath, p.Src);
                var (outText, errText, exit) = Run(work, runnerDll, programPath, libPath);
                var lines = outText.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
                var diagLine = lines.Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("#DIAGS=", StringComparison.Ordinal));
                var emitLine = lines.Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("#EMIT ", StringComparison.Ordinal));
                _o.WriteLine(p.Name + ": exit=" + exit + " " + diagLine + " " + emitLine);
                if (diagLine != "#DIAGS=0")
                {
                    allZero = false;
                    _o.WriteLine("  diag dump: " + outText.Replace("\r", "").Replace("\n", " | "));
                }

                if (errText.Length > 0)
                {
                    _o.WriteLine("  stderr=" + errText.Substring(0, Math.Min(300, errText.Length)));
                }

                var hexLine = lines.FirstOrDefault(l => l.StartsWith("#HEX ", StringComparison.Ordinal));
                Assert.NotNull(hexLine);
                var hex = hexLine!.Substring("#HEX ".Length);
                Assert.False(hex.StartsWith("ERR:", StringComparison.Ordinal),
                    p.Name + " 全 SDK 发射失败: " + hex.Substring(0, Math.Min(500, hex.Length)));

                var dll = Path.Combine(work, p.Name + ".dll");
                File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
                File.WriteAllText(Path.Combine(work, p.Name + ".runtimeconfig.json"),
                    "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

                var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
                {
                    WorkingDirectory = work,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add(dll);
                using var proc = System.Diagnostics.Process.Start(psi)!;
                var runErrTask = proc.StandardError.ReadToEndAsync();
                var runOutTask = proc.StandardOutput.ReadToEndAsync();
                if (!proc.WaitForExit(120000))
                {
                    try { proc.Kill(true); } catch { }
                    proc.WaitForExit(5000);
                }

                var runErr = runErrTask.Result;
                _o.WriteLine("  run: exit=" + proc.ExitCode + " stderr=" + runErr.Replace("\r", "").Replace("\n", " | "));
                Assert.True(runErr.Length == 0, p.Name + " 运行异常: " + runErr.Substring(0, Math.Min(400, runErr.Length)));
                Assert.Equal(p.Exit, proc.ExitCode);
            }

            Assert.True(allZero, "SDK 注入后 Binder 出现诊断（见上方 #DIAGS / diag dump）");

            // B3g：Handle/Kernel32 的 import 块必须发射成 ImplMap + ModuleRef（P/Invoke）。
            using (var fs = File.OpenRead(Path.Combine(work, "math-abs.dll")))
            using (var pe = new PEReader(fs))
            {
                var md = pe.GetMetadataReader();
                Assert.Equal(1, md.GetTableRowCount(TableIndex.ModuleRef));
                Assert.Equal(1, md.GetTableRowCount(TableIndex.ImplMap));
                var closeHandle = md.MethodDefinitions
                    .Select(h => md.GetMethodDefinition(h))
                    .FirstOrDefault(m => md.GetString(m.Name) == "CloseHandle");
                Assert.False(closeHandle.Name.IsNil, "CloseHandle MethodDef missing");
                var import = closeHandle.GetImport();
                Assert.Equal((MethodImportAttributes)0x0304, import.Attributes); // stdcall | CharSetUnicode
                Assert.Equal("CloseHandle", md.GetString(import.Name));
                Assert.Equal("kernel32.dll", md.GetString(md.GetModuleReference(import.Module).Name));
                Assert.True((closeHandle.Attributes & MethodAttributes.PinvokeImpl) != 0, "CloseHandle must be PInvokeImpl");
                Assert.True((closeHandle.ImplAttributes & MethodImplAttributes.PreserveSig) != 0, "CloseHandle must be PreserveSig");
            }
        }

        /// <summary>
        /// facade 切片验收：最小库（Math/Convert/String + DirectoryInfo/Path/Enums/FileStream +
        /// Syscall 声明）在 **Co 自举编译器** 上编译并实跑。
        /// 覆盖：Math.Abs / string.Length / Convert.ToHexString / DirectoryInfo.Exists /
        /// FileStream 构造（enum 参数）+ Read + Position setter / StringFromChars（newobj string(char[])）。
        /// </summary>
        [Fact]
        public void SdkFacadeSlice_CompilesAndRuns()
        {
            var root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "Cocoa.SDK", "System.Core", "String.co")))
                root = Path.GetDirectoryName(root);
            var core = Path.Combine(root!, "src", "Cocoa.SDK", "System.Core");
            var lib = "";
            foreach (var f in new[] { "Math.co", "Convert.co", "String.co", "IO/Enums.co", "IO/DirectoryInfo.co", "IO/Path.co", "IO/FileStream.co" })
                lib += File.ReadAllText(Path.Combine(core, f)) + "\n";
            foreach (var f in Directory.GetFiles(Path.Combine(core, "Syscall"), "*.co").OrderBy(f => f, StringComparer.Ordinal))
                lib += File.ReadAllText(f) + "\n";

            var dataFile = Path.Combine(Path.GetTempPath(), "sdk-facade-fs-probe.txt");
            File.WriteAllText(dataFile, "COCOA");
            var dataPath = dataFile.Replace('\\', '/');

            var programs = new (string Name, string Src, int Exit)[]
            {
                ("math-abs", "using System\nfunction Main(): i32\n{\n    return System.Math.Abs(-7)\n}\n", 7),
                ("string-len", "using System\nfunction Main(): i32\n{\n    let s = \"Hello\"\n    return s.Length\n}\n", 5),
                ("convert-hex", "using System\nfunction Main(): i32\n{\n    let b = new u8[2]\n    b[0] = 171\n    b[1] = 205\n    let h = Convert.ToHexString(b)\n    return h.Length\n}\n", 4),
                ("dirinfo-exists", "using System\nusing System.IO\nfunction Main(): i32\n{\n    let d = new DirectoryInfo(\"C:/Windows\")\n    if !d.Exists { return 1 }\n    return 42\n}\n", 42),
                ("filestream-read", "using System\nusing System.IO\nfunction Main(): i32\n{\n    let f = new FileStream(\"" + dataPath + "\", FileMode.Open, FileAccess.Read, FileShare.Read)\n    let b = new u8[8]\n    let n = f.Read(b, 0, 5)\n    f.Position = 0\n    let n2 = f.Read(b, 0, 1)\n    f.Close()\n    if n != 5 { return 1 }\n    if n2 != 1 { return 2 }\n    if b[0] != 67 { return 3 }\n    return 42\n}\n", 42),
                ("string-fromchars", "using System\nusing System.Syscall\nfunction Main(): i32\n{\n    let c = new char[2]\n    c[0] = (char)72\n    c[1] = (char)105\n    let s = StringSyscall.StringFromChars(c)\n    if s.Length == 2 { return 42 }\n    return 1\n}\n", 42),
            };

            foreach (var p in programs)
            {
                var hex = SelfHostedEndToEndTests.RunSelfDriver(lib + p.Src);
                if (hex.StartsWith("ERR:", StringComparison.Ordinal))
                {
                    Assert.True(false, p.Name + " 自举发射失败: " + hex.Substring(0, Math.Min(600, hex.Length)));
                }

                var dir = Path.Combine(Path.GetTempPath(), "sdk-facade-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var dll = Path.Combine(dir, p.Name + ".dll");
                File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
                File.WriteAllText(Path.Combine(dir, p.Name + ".runtimeconfig.json"),
                    "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");

                var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
                {
                    WorkingDirectory = dir,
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
                _o.WriteLine(p.Name + ": exit=" + proc.ExitCode + " stderr=" + err.Replace("\r", "").Replace("\n", " | "));
                Assert.True(err.Length == 0, p.Name + " 运行异常: " + err.Substring(0, Math.Min(400, err.Length)));
                Assert.Equal(p.Exit, proc.ExitCode);
            }
        }

        private static (string Out, string Err, int Exit) Run(string work, string runnerDll, string programPath, string libPath)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                WorkingDirectory = work,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(runnerDll);
            psi.ArgumentList.Add(programPath);
            psi.ArgumentList.Add(libPath);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var so = proc.StandardOutput.ReadToEndAsync();
            var se = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(300000)) { try { proc.Kill(true); } catch { } proc.WaitForExit(5000); }
            return (so.Result, se.Result, proc.ExitCode);
        }

        // Runner：args[0]=用户程序, args[1]=库源码。
        // 先只做「绑定」并打印诊断数（闸门），再尝试发射并打印首错（信息性，不影响断言）。
        private const string ProbeMain =
            "using Cocoa.CodeAnalysis.Binding\n" +
            "using Cocoa.CodeGen\n" +
            "using System\n" +
            "\n" +
            "function Main(args: string[]): i32\n" +
            "{\n" +
            "    let src = File.ReadAllText(args[0])\n" +
            "    let lib = File.ReadAllText(args[1])\n" +
            "    let b = Binder.Create(src)\n" +
            "    b.IncludeLibrarySource(lib)\n" +
            "    b.BindCompilationUnit()\n" +
            "    Console.WriteLine(\"#DIAGS=\" + string(b.DiagnosticCount()))\n" +
            "    var d = 0\n" +
            "    while d < b.DiagnosticCount()\n" +
            "    {\n" +
            "        Console.WriteLine(\"#D \" + b.DiagnosticAt(d))\n" +
            "        d = d + 1\n" +
            "    }\n" +
            "    let hex = IlDriver.BuildDllHexWithLibrary(src, lib)\n" +
            "    var head = hex\n" +
            "    if head.Length > 90 { head = head.substring(0, 90) }\n" +
            "    Console.WriteLine(\"#EMIT \" + head)\n" +
            "    Console.WriteLine(\"#HEX \" + hex)\n" +
            "    return 0\n" +
            "}\n";
    }
}
