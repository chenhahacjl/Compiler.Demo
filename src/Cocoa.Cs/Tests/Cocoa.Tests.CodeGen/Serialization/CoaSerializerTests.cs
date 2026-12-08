using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.CodeGen.Native;
using Cocoa.Targeting;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Immutable;
using Xunit;

namespace Cocoa.Tests.CodeGen.Serialization
{
    /// <summary>
    /// coa 库相关测试串行集合：成员测试会改写进程级 COCOA_STDLIB 并 Reset stdlib，
    /// 与其他消费 stdlib 的测试并行时产生注入窗口竞争（G7 期间实证），故整体禁并行。
    /// </summary>
    [CollectionDefinition("StdLibSequence", DisableParallelization = true)]
    public class StdLibSequenceCollection
    {
    }

    [Collection("StdLibSequence")]
    public class CoaSerializerTests
    {
        private static readonly string TestRoot = Path.Combine(Path.GetTempPath(), "cocoa-coa-tests");

        private const string LibrarySource = @"
namespace MyLib
{
    public enum Color { Red, Green, Blue }

    function Add(a: i32, b: i32): i32
    {
        return a + b
    }

    function Factorial(n: i32): i32
    {
        var result = 1
        for var i = 1 to n
        {
            result = result * i
        }
        return result
    }

    function Sum(items: i32[]): i32
    {
        var total = 0
        for var i = 0 to items.Length - 1
        {
            total = total + items[i]
        }
        return total
    }

    function IsGreen(c: Color): bool
    {
        return c == Color.Green
    }

    function Countdown(n: i32): i32
    {
        var steps = 0
        var current = n
        while current > 0
        {
            steps = steps + 1
            current = current - 1
        }
        return steps
    }

    function Greet(name: string): string
    {
        return ""Hello "" + name
    }
}
";

        private static string NewDir()
        {
            var dir = Path.Combine(TestRoot, System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string EmitLibrary(string dir, string source)
        {
            var libPath = Path.Combine(dir, "Lib.co");
            File.WriteAllText(libPath, source);
            var compilation = Compilation.Create(SyntaxTree.Load(libPath));

            var output = Path.Combine(dir, "Lib.coa");
            var diagnostics = compilation.EmitCoa("Lib", output);
            Assert.True(diagnostics.Length == 0, string.Join("; ", diagnostics));

            return output;
        }

        private static string FindSdkCoa()
        {
            var dir = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(dir, "src", "Cocoa.Cs", "libs", "System.Core.coa")))
            {
                dir = Directory.GetParent(dir)!.FullName;
            }

            return Path.Combine(dir, "src", "Cocoa.Cs", "libs", "System.Core.coa");
        }

        [Fact]
        public void G7_GenericDefinition_RoundTrips_TypeFlow()
        {
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    public class Box<T>
    {
        private field _value: T

        public constructor(v: T)
        {
            _value = v
        }

        public function Get(): T
        {
            return _value
        }

        public static function Echo(input: Box<T>): Box<T>
        {
            return input
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var text = File.ReadAllText(output);
            Assert.True(text.Contains("(gcls"), "coa 缺少 gcls 节点，实际前 600 字符：\n" + text.Substring(0, Math.Min(600, text.Length)));
            Assert.Contains("(tpar", text);
            Assert.Contains("!MyLib.Box.T", text);
            Assert.Contains("MyLib.Box`1#!MyLib.Box.T", text);

            var loaded = CoaSerializer.Load(output);
            Assert.True(loaded.GenericDefinitions.Length == 1,
                "gdefs=" + loaded.GenericDefinitions.Length +
                " classes=[" + string.Join(",", loaded.Classes.Select(c => c.FullName + (c.IsGenericDefinition ? "<GEN>" : ""))) + "]");

            var box = loaded.GenericDefinitions[0];
            Assert.Equal("MyLib.Box", box.FullName);
            Assert.True(box.IsGenericDefinition);

            var tParameter = Assert.Single(box.TypeParameters);
            Assert.Equal("T", tParameter.Name);
            Assert.True(box.Methods.Length == 3, "methods=[" + string.Join(",", box.Methods.Select(m => m.Name + (m.IsStatic ? "(static)" : ""))) + "]");
            Assert.Equal(0, tParameter.Ordinal);
            Assert.Same(box, tParameter.OwningClass);

            var valueField = box.Fields.Single(f => f.Name == "_value");
            var openReference = Assert.IsType<TypeParameterSymbol>(valueField.Type);
            Assert.Equal("T", openReference.Name);
            Assert.Same(box, openReference.OwningClass);

            var echo = box.Methods.Single(m => m.Name == "Echo");
            Assert.True(echo.IsStatic);
            var parameterType = Assert.IsType<InstantiatedTypeSymbol>(echo.Parameters[0].Type);
            Assert.Same(box, parameterType.GenericDefinition);
            Assert.Equal("T", Assert.IsType<TypeParameterSymbol>(parameterType.TypeArguments[0]).Name);
            var returnType = Assert.IsType<InstantiatedTypeSymbol>(echo.ReturnType);
            Assert.Same(parameterType, returnType);
        }

        [Fact]
        public void G7_InterfaceDeclaration_RoundTrips_ImplementsList()
        {
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    public interface IMarker
    {
    }

    public class Box extends IMarker
    {
        public static function Describe(): string
        {
            return ""box""
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var text = File.ReadAllText(output);
            Assert.True(text.Contains("iface:true"), "coa 缺少接口位，实际：\n" + text.Substring(0, Math.Min(600, text.Length)));
            Assert.Contains("iface:false", text);
            Assert.Contains("ifaces:1", text);

            var loaded = CoaSerializer.Load(output);
            var shape = loaded.Classes.Single(c => c.FullName == "MyLib.IMarker");
            Assert.True(shape.IsInterface, "IMarker 应反序列化为接口");
            var box = loaded.Classes.Single(c => c.FullName == "MyLib.Box");
            Assert.False(box.IsInterface);
            var iface = Assert.Single(box.Interfaces);
            Assert.Equal("MyLib.IMarker", iface.FullName);
        }

        [Fact]
        public void G7_FunctionType_RoundTrips_FntyRef()
        {
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    function Wrap(f: (i32) -> i32, n: i32): i32
    {
        return n
    }

    function HighOrder(g: ((i32) -> i32) -> i32): i32
    {
        return 0
    }
}
";
            var output = EmitLibrary(dir, source);
            var text = File.ReadAllText(output);
            Assert.True(text.Contains("fnty{"), "coa 缺少 fnty 节点，实际：\n" + text.Substring(0, Math.Min(600, text.Length)));

            var loaded = CoaSerializer.Load(output);
            var wrap = loaded.Functions.Single(f => f.Name == "Wrap");
            var fType = Assert.IsType<FunctionTypeSymbol>(wrap.Parameters[0].Type);
            Assert.Single(fType.ParameterTypes);
            Assert.Same(TypeSymbol.Int32, fType.ParameterTypes[0]);
            Assert.Same(TypeSymbol.Int32, fType.ReturnType);

            var high = loaded.Functions.Single(f => f.Name == "HighOrder");
            var hType = Assert.IsType<FunctionTypeSymbol>(high.Parameters[0].Type);
            Assert.Same(TypeSymbol.Int32, hType.ReturnType);
            var inner = Assert.IsType<FunctionTypeSymbol>(Assert.Single(hType.ParameterTypes));
            Assert.Same(TypeSymbol.Int32, inner.ParameterTypes[0]);
            Assert.Same(TypeSymbol.Int32, inner.ReturnType);
        }

        [Fact]
        public void Coa_Emit_WritesFile()
        {
            var output = EmitLibrary(NewDir(), LibrarySource);
            Assert.True(File.Exists(output));
            var text = File.ReadAllText(output);
            Assert.Contains("COCOA", text);
        }

        [Fact]
        public void Coa_Read_Rejects_UnknownVersion()
        {
            var source = "(coa COCOA 99)\n";
            var exception = Assert.Throws<InvalidDataException>(() => CoaSerializer.Read(source + ChecksumLine(source)));
            Assert.Contains("version 99", exception.Message);
            Assert.Contains("rebuild", exception.Message);
        }

        [Fact]
        public void Coa_InstantiatedGenericMember_IsNotSerializedAsDefinitionContract()
        {
            // 回归（SDK Dictionary/KeyValuePair 事故）：绑定 `pair.Value`（Pair<K>，K 属于 Box）
            // 会把实例化副本的访问器放进 program.Functions。写侧若把它当定义契约写出，读侧会按
            // mangle 头回落到 Pair<T> 定义并挂上 `get_Value(): K`；随后 Pair<T> 被实例化时复制出
            // 签名含他人类型参数的成员，IlEmitter 报 `Unexpected type K`。
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    public class Pair<T>
    {
        private field _value: T

        public constructor(v: T)
        {
            _value = v
        }

        public property Value: T
        {
            get
            {
                return _value
            }
        }
    }

    public class Box<K>
    {
        private field _value: K

        public constructor(v: K)
        {
            _value = v
        }

        public function Describe(pair: Pair<K>): K
        {
            return pair.Value
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var text = File.ReadAllText(output);

            // 实例化副本成员（owner 字段带 mangle）不得作为独立 fn 声明落盘。
            // 注意 fn 键/参数类型里正常会出现 mangle（如 Pair`1#...），断言只看 owner 字段值。
            Assert.DoesNotContain(text.Split('\n'), HasMangledOwnerField);

            var loaded = CoaSerializer.Load(output);
            var pair = Assert.Single(loaded.GenericDefinitions, g => g.Name == "Pair");
            var getter = Assert.Single(pair.Methods, m => m.Name == "get_Value");
            Assert.Same(pair.TypeParameters[0], getter.ReturnType);

            // 调用点仍能经 mangle 头回落到定义类方法（否则 Describe 的体读不回）。
            var box = Assert.Single(loaded.GenericDefinitions, g => g.Name == "Box");
            Assert.Contains(box.Methods, m => m.Name == "Describe");
        }

        [Fact]
        public void Coa_InstantiatedOwnerDeclaration_DoesNotPolluteDefinition()
        {
            // 读侧防御：旧写侧产物可能残留实例化副本的 fn 声明（mangle owner）。
            // 读侧必须解析其符号键，但不得把成员挂到定义类（否则定义被污染且实例化签名错乱）。
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    public class Pair<T>
    {
        private field _value: T

        public constructor(v: T)
        {
            _value = v
        }

        public property Value: T
        {
            get
            {
                return _value
            }
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var text = File.ReadAllText(output);

            var checksumIndex = text.LastIndexOf("(checksum", StringComparison.Ordinal);
            Assert.True(checksumIndex > 0);
            var payload = text.Substring(0, checksumIndex);

            // 在 gcls 已注册之后、bodies 之前插入旧式实例化声明（返回 @i32，明显不属于定义契约）。
            var insertAt = payload.IndexOf("  (bodies", StringComparison.Ordinal);
            Assert.True(insertAt > 0);
            const string legacyFn =
                "    (fn Lib!MyLib.Pair`1#@i32.get_Value[] name:get_Value tps:0 ret:@i32 ns:- " +
                "owner:MyLib.Pair`1#@i32 extern:false dll:- cc:winapi builtin:- entry:- charset:- " +
                "attrs:- static:false ctor:false acc:true virt:false abs:false ovr:false seal:false params:0)\n";
            var polluted = payload.Substring(0, insertAt) + legacyFn + payload.Substring(insertAt);

            var loaded = CoaSerializer.Read(polluted + ChecksumLine(polluted), "Lib", ImmutableArray<CoaProgram>.Empty);
            var pair = Assert.Single(loaded.GenericDefinitions, g => g.Name == "Pair");
            var getter = Assert.Single(pair.Methods, m => m.Name == "get_Value");
            Assert.Same(pair.TypeParameters[0], getter.ReturnType);
            Assert.DoesNotContain(pair.Methods, m => ReferenceEquals(m.ReturnType, TypeSymbol.Int32));
        }

        private static bool HasMangledOwnerField(string line)
        {
            const string label = " owner:";
            var index = line.IndexOf(label, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            var start = index + label.Length;
            var end = line.IndexOf(' ', start);
            var owner = end < 0 ? line.Substring(start) : line.Substring(start, end - start);
            return owner.Contains('`') && owner.Contains('#');
        }

        private static string ChecksumLine(string payload)
        {
            var hex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
            return "(checksum sha256:" + hex + ")";
        }

        [Fact]
        public void Coa_Checksum_Emitted_And_Accepted()
        {
            var output = EmitLibrary(NewDir(), LibrarySource);
            var text = File.ReadAllText(output);

            Assert.Contains("(checksum sha256:", text);
            CoaSerializer.Read(text);
        }

        [Fact]
        public void Coa_Checksum_Tamper_Rejected()
        {
            var output = EmitLibrary(NewDir(), LibrarySource);
            var text = File.ReadAllText(output);

            // 改动正文任意字节（此处改函数名一个字符）→ 校验和不再匹配
            var tampered = text.Replace("name:Add", "name:Adx");
            Assert.NotEqual(text, tampered);

            var exception = Assert.Throws<InvalidDataException>(() => CoaSerializer.Read(tampered));
            Assert.Contains("checksum mismatch", exception.Message);
        }

        [Fact]
        public void Coa_Checksum_Missing_Rejected()
        {
            var output = EmitLibrary(NewDir(), LibrarySource);
            var text = File.ReadAllText(output);

            var markerIndex = text.LastIndexOf("(checksum ", StringComparison.Ordinal);
            Assert.True(markerIndex >= 0);
            var withoutChecksum = text.Substring(0, markerIndex);

            var exception = Assert.Throws<InvalidDataException>(() => CoaSerializer.Read(withoutChecksum));
            Assert.Contains("checksum missing", exception.Message);
        }

        [Fact]
        public void Coa_Serialize_RoundTrip_Stable()
        {
            var output = EmitLibrary(NewDir(), LibrarySource);
            var text = File.ReadAllText(output);

            var coa = CoaSerializer.Read(text);

            using var writer = new StringWriter();
            CoaSerializer.Write(writer, coa);

            Assert.Equal(text, writer.ToString());
        }

        [Fact]
        public void M32_Attribute_Channel_RoundTrips()
        {
            var source = @"
using System

namespace Lib
{
    class TestAttribute extends Attribute
    {
    }

    [Test] function F(): void
    {
    }
}
";
            var output = EmitLibrary(NewDir(), source);
            var text = File.ReadAllText(output);
            Assert.True(text.Contains("attrs:"), "coa 缺 attrs: 字段：\n" + string.Join("\n", text.Split('\n').Where(l => l.Contains(" F")).Take(2)));

            // external 挂载 SDK（System.Attribute 基类解析）
            var sdk = CoaSerializer.Load(FindSdkCoa());
            var loaded = CoaSerializer.Load(output, ImmutableArray.Create(sdk));
            var f = loaded.Functions.First(x => x.Name == "F");
            Assert.True(f.Attributes.Any(a => a.Type.Name == "TestAttribute"), "F 读回缺 TestAttribute，实际数=" + f.Attributes.Length);
        }

        [Fact]
        public void Coa_Deserialize_Symbols()
        {
            var output = EmitLibrary(NewDir(), LibrarySource);
            var coa = CoaSerializer.Read(File.ReadAllText(output));

            Assert.Contains(coa.Functions, f => f.Name == "Add");
            Assert.Contains(coa.Functions, f => f.Name == "Factorial");
            Assert.Contains(coa.Functions, f => f.Name == "Sum");
            Assert.Contains(coa.Functions, f => f.Name == "IsGreen");
            Assert.Contains(coa.Functions, f => f.Name == "Greet");
            Assert.Contains(coa.Enums, e => e.Name == "Color");
            Assert.Contains(coa.Bodies.Keys, f => f.Name == "Factorial");
            Assert.Equal(CoaRequirement.Any, coa.Requires);
            Assert.Contains(coa.Namespaces, ns => ns == "MyLib");

            var add = Assert.Single(coa.Functions, f => f.Name == "Add");
            Assert.Equal(2, add.Parameters.Length);
            Assert.Same(TypeSymbol.Int32, add.ReturnType);
            Assert.Same(TypeSymbol.Int32, add.Parameters[0].Type);
        }

        [Fact]
        public void Coa_Builtin_RoundTrips_ToSingleton()
        {
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    class Native
    {
        syscall function WriteLine(text: string): void
    }

    function SayHi(): void
    {
        Native.WriteLine(""hi"")
    }
}
";
            var output = EmitLibrary(dir, source);
            var coa = CoaSerializer.Read(File.ReadAllText(output));

            var body = coa.Bodies[Assert.Single(coa.Functions, f => f.Name == "SayHi")];
            var call = FindCallToPrint(body);
            Assert.NotNull(call);
            Assert.Equal(Cocoa.CodeAnalysis.Symbols.BuiltinKind.WriteLine, call!.Method!.BuiltinKind);
        }

        private static Cocoa.CodeAnalysis.Bound.BoundMemberCallExpression? FindCallToPrint(Cocoa.CodeAnalysis.Bound.BoundNode node)
        {
            if (node is Cocoa.CodeAnalysis.Bound.BoundMemberCallExpression call &&
                call.Method?.BuiltinKind == Cocoa.CodeAnalysis.Symbols.BuiltinKind.WriteLine)
            {
                return call;
            }

            foreach (var child in EnumerateChildren(node))
            {
                var found = FindCallToPrint(child);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static System.Collections.Generic.IEnumerable<Cocoa.CodeAnalysis.Bound.BoundNode> EnumerateChildren(Cocoa.CodeAnalysis.Bound.BoundNode node)
        {
            switch (node.Kind)
            {
                case Cocoa.CodeAnalysis.Bound.BoundNodeKind.BlockStatement:
                    foreach (var s in ((Cocoa.CodeAnalysis.Bound.BoundBlockStatement)node).Statements)
                    {
                        yield return s;
                    }
                    break;
                case Cocoa.CodeAnalysis.Bound.BoundNodeKind.ExpressionStatement:
                    yield return ((Cocoa.CodeAnalysis.Bound.BoundExpressionStatement)node).Expression;
                    break;
                case Cocoa.CodeAnalysis.Bound.BoundNodeKind.MemberCallExpression:
                    yield return ((Cocoa.CodeAnalysis.Bound.BoundMemberCallExpression)node).Expression;
                    foreach (var a in ((Cocoa.CodeAnalysis.Bound.BoundMemberCallExpression)node).Arguments)
                    {
                        yield return a;
                    }
                    break;
            }
        }

        [Fact]
        public void Coa_Reject_Entry()
        {
            var dir = NewDir();
            var source = @"using System

namespace MyLib
{
    function Main(): void
    {
        Console.WriteLine(""hi"")
    }
}
";
            var libPath = Path.Combine(dir, "Lib.co");
            File.WriteAllText(libPath, source);
            var compilation = Compilation.Create(SyntaxTree.Load(libPath));

            var diagnostics = compilation.EmitCoa("Lib", Path.Combine(dir, "Lib.coa"));
            Assert.True(diagnostics.HasErrors());
            Assert.Contains("入口", diagnostics[0].Message);
        }

        [Fact]
        public void Coa_Reject_NoNamespace()
        {
            var dir = NewDir();
            var source = @"
function Add(a: i32, b: i32): i32
{
    return a + b
}
";
            var libPath = Path.Combine(dir, "Lib.co");
            File.WriteAllText(libPath, source);
            var compilation = Compilation.Create(SyntaxTree.Load(libPath));

            var diagnostics = compilation.EmitCoa("Lib", Path.Combine(dir, "Lib.coa"));
            Assert.True(diagnostics.HasErrors());
            Assert.Contains("namespace", diagnostics[0].Message);
        }

        [Fact]
        public void Coa_PlainInstanceClass_Serializes()
        {
            // 6e-Step D-b：普通实例类（base=Object、真实例语义：实例字段/实例方法）现可入 .coa——
            // 读侧往返可重建（曾拒绝"实例类"，门放行为容器判定专门豁免）。
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    public class Point
    {
        private field _x: i32
        public function X(): i32 { return _x }
    }
}
";
            var libPath = Path.Combine(dir, "Lib.co");
            File.WriteAllText(libPath, source);
            var compilation = Compilation.Create(SyntaxTree.Load(libPath));

            var output = Path.Combine(dir, "Lib.coa");
            var diagnostics = compilation.EmitCoa("Lib", output);
            Assert.False(diagnostics.HasErrors());

            var loaded = CoaSerializer.Load(output);
            var point = Assert.Single(loaded.Classes, c => c.Name == "Point");
            Assert.Equal("MyLib.Point", point.FullName);
            Assert.Contains(point.Methods, m => m.Name == "X");
        }

        [Fact]
        public void Coa_EmptyContainerBaseCtor_ReferenceResolves()
        {
            // 回归：派生类 ctor 体里的 `base()` 会引用基类的隐式构造器。
            // 基类是「空容器类」（无实例字段/实例方法）时，RegisterFunction 曾把它过滤掉，
            // 于是 coa 里写出悬空引用，读回抛
            // `Unknown function 'Lib!MyLib.Base.Base[]'`。
            // 修法：收集函数体时把构造链目标强制登记（RegisterFunction(force: true)）。
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    public class Base
    {
    }

    public class Derived extends Base
    {
        private field _value: i32

        public constructor(value: i32)
        {
            _value = value
        }

        public property Value: i32
        {
            get
            {
                return _value
            }
        }
    }
}
";
            var output = EmitLibrary(dir, source);

            // 旧实现会在这里抛 InvalidDataException（悬空 base ctor 引用）
            var coa = CoaSerializer.Load(output);
            var baseClass = Assert.Single(coa.Classes, c => c.Name == "Base");
            Assert.Contains(baseClass.Methods, m => m.IsConstructor && m.Parameters.Length == 0);

            var ctorFn = Assert.Single(
                coa.Functions,
                f => f.IsConstructor && f.ContainingClass != null && f.ContainingClass.Name == "Base");
            Assert.Equal(0, ctorFn.Parameters.Length);
        }

        [Fact]
        public void Coa_ContainerClass_RoundTrips()
        {
            var dir = NewDir();
            var source = @"
namespace System
{
    class Runtime
    {
        syscall function WriteLine(text: string): void
        syscall function Random(max: i32): i32
    }

    class Utils
    {
        static function Triple(x: i32): i32
        {
            return x * 3
        }

        static function Max(a: i32, b: i32): i32
        {
            if (a > b) return a
            return b
        }
    }

    namespace Math
    {
        function Max(a: i32, b: i32): i32
        {
            if (a > b) return a
            return b
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var coa = CoaSerializer.Read(File.ReadAllText(output));

            var runtime = Assert.Single(coa.Classes, c => c.Name == "Runtime");
            Assert.Equal("System", runtime.Namespace);
            Assert.Equal("System.Runtime", runtime.FullName);

            var print = Assert.Single(runtime.Methods, m => m.Name == "WriteLine");
            Assert.True(print.IsStatic);
            Assert.Equal(BuiltinKind.WriteLine, print.BuiltinKind);
            Assert.Same(runtime, print.ContainingClass);

            // 6e-M18：静态方法容器类（方法带函数体）符号往返
            var utils = Assert.Single(coa.Classes, c => c.Name == "Utils");
            Assert.Equal("System.Utils", utils.FullName);
            Assert.Equal(2, utils.Methods.Length);

            var triple = Assert.Single(utils.Methods, m => m.Name == "Triple");
            Assert.True(triple.IsStatic);
            Assert.Same(utils, triple.ContainingClass);
            Assert.Contains(coa.Functions, f => f.Name == "Triple" && f.ContainingClass == utils);

            var utilsMax = Assert.Single(utils.Methods, m => m.Name == "Max");
            Assert.Same(utils, utilsMax.ContainingClass);
            Assert.Contains(coa.Functions, f => f.Name == "Max" && f.ContainingClass == utils);

            var math = Assert.Single(coa.Functions, f => f.Name == "Max" && f.ContainingClass == null);
            Assert.Equal("System.Math", math.Namespace);
        }

        [Fact]
        public void Coa_ExternEntryPointCharSet_RoundTrips()
        {
            var dir = NewDir();
            var source = @"
namespace System
{
    class Kernel32
    {
        import kernel32.dll
        {
            static stdcall function GetTickCountAlias(): i32
                extern(entry = GetTickCount, charset = ansi)
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var coa = CoaSerializer.Read(File.ReadAllText(output));

            var kernel32 = Assert.Single(coa.Classes, c => c.Name == "Kernel32");
            var method = Assert.Single(kernel32.Methods, m => m.Name == "GetTickCountAlias");

            Assert.True(method.IsExtern);
            Assert.Equal("kernel32.dll", method.DllName);
            Assert.Equal("GetTickCount", method.EntryPoint);
            Assert.Equal(CharSet.Ansi, method.CharSet);
        }

        [Fact]
        public void Coa_ExternDefaultCharsetUnicode_WhenNoMetadata()
        {
            var dir = NewDir();
            var source = @"
namespace System
{
    class Kernel32
    {
        import kernel32.dll
        {
            static stdcall function GetTickCount(): i32
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var coa = CoaSerializer.Read(File.ReadAllText(output));

            var kernel32 = Assert.Single(coa.Classes, c => c.Name == "Kernel32");
            var method = Assert.Single(kernel32.Methods, m => m.Name == "GetTickCount");

            Assert.Null(method.EntryPoint);
            Assert.Equal(CharSet.Unicode, method.CharSet);
        }

        [Fact]
        public void Coa_ContainerClass_StaticMethod_EndToEnd()
        {
            var dir = NewDir();
            var source = @"
namespace System
{
    class Utils
    {
        static function Triple(x: i32): i32
        {
            return x * 3
        }

        static function Max(a: i32, b: i32): i32
        {
            if (a > b) return a
            return b
        }
    }
}
";
            var diagnostics = Compilation.Create(SyntaxTree.Parse(source)).EmitCoa("System.Core", Path.Combine(dir, "System.Core.coa"));
            Assert.Empty(diagnostics);
            Assert.True(File.Exists(Path.Combine(dir, "System.Core.coa")));

            var previous = Environment.GetEnvironmentVariable("COCOA_STDLIB");
            try
            {
                Environment.SetEnvironmentVariable("COCOA_STDLIB", dir);
                SystemLibrary.Reset();

                var compilation = Compilation.Create(SyntaxTree.Parse(@"using System

function Main(): i32
{
    return Utils.Triple(3) + Utils.Max(2, 7)
}"));
                var result = compilation.Evaluate(new System.Collections.Generic.Dictionary<Cocoa.CodeAnalysis.Symbols.VariableSymbol, object>());
                Assert.Empty(result.Diagnostics);
                Assert.Equal(9 + 7, result.Value);
            }
            finally
            {
                Environment.SetEnvironmentVariable("COCOA_STDLIB", previous);
                SystemLibrary.Reset();
            }
        }

        [Fact]
        public void SystemLibrary_Probe_FindsLibsUpTree()
        {
            var root = Path.Combine(Path.GetTempPath(), "cocoa-libs-probe", Guid.NewGuid().ToString("N"));
            var deep = Path.Combine(root, "x", "y", "bin");
            Directory.CreateDirectory(deep);
            Directory.CreateDirectory(Path.Combine(root, "libs"));
            File.WriteAllText(Path.Combine(root, "libs", "System.Core.coa"), "(coa COCOA 1)");

            var isolatedRoot = Path.Combine(Path.GetTempPath(), "cocoa-libs-probe", Guid.NewGuid().ToString("N"));
            var isolated = Path.Combine(isolatedRoot, "plain", "deeper");
            Directory.CreateDirectory(isolated);

            try
            {
                Assert.Equal(Path.GetFullPath(Path.Combine(root, "libs")), SystemLibrary.FindLibsStore(deep));
                Assert.Null(SystemLibrary.FindLibsStore(isolated));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
                Directory.Delete(isolatedRoot, recursive: true);
            }
        }

        [Fact]
        public void Coa_SystemLibrary_Loads_WhenPresent()
        {
            var baseDirectory = Path.GetDirectoryName(typeof(CoaSerializerTests).Assembly.Location)!;
            var systemCore = Path.Combine(baseDirectory, "System.Core.coa");

            if (!File.Exists(systemCore))
            {
                return; // 系统库未部署时跳过（降级语义）
            }

            SystemLibrary.Reset();
            var libraries = SystemLibrary.Load();
            Assert.NotEmpty(libraries);

            var core = Assert.Single(libraries, lib => lib.Classes.Any(c => c.Name == "Runtime"));
            var runtime = Assert.Single(core.Classes, c => c.Name == "Runtime");
            Assert.Equal("System.Runtime", runtime.FullName);

            // Syscall 收口：Console 输出原语迁至 System.Syscall.ConsoleSyscall（方法/内建绑定随容器）
            var consoleSyscall = Assert.Single(core.Classes, c => c.Name == "ConsoleSyscall");
            Assert.Equal("System.Syscall.ConsoleSyscall", consoleSyscall.FullName);
            Assert.Contains(consoleSyscall.Methods, m => m.Name == "WriteLine" && m.BuiltinKind == BuiltinKind.WriteLine);

            // 6e-M18：Math 为静态容器类（方法含类归属）
            var math = Assert.Single(core.Classes, c => c.Name == "Math");
            Assert.Equal("System.Math", math.FullName);
            Assert.Contains(math.Methods, m => m.Name == "Max" && m.IsStatic);
            Assert.Contains(core.Functions, f => f.Name == "Max" && f.ContainingClass == math);
        }

        [Fact]
        public void Coa_SystemLibrary_Discovers_Additional_Modules()
        {
            // 多程序集发现（6e-M17）：目录内 System*.coa 自动加载，核心 System.Core.coa 强制首位；
            // 未来大功能模块（System.Net.coa 等）放入目录即生效。本测试用临时 System.Demo.coa 模拟。
            var baseDirectory = Path.GetDirectoryName(typeof(CoaSerializerTests).Assembly.Location)!;
            if (!File.Exists(Path.Combine(baseDirectory, "System.Core.coa")))
            {
                return; // 核心库未部署时跳过（降级语义）
            }

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-coa-discovery", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // 部署场景：把核心库也放入该目录（模拟编译器部署目录含 System.Core.coa + 未来模块）
                File.Copy(Path.Combine(baseDirectory, "System.Core.coa"), Path.Combine(dir, "System.Core.coa"));

                var demoTree = SyntaxTree.Parse(@"
namespace System.Demo
{
    function Ping(): i32
    {
        return 42
    }
}");
                var diagnostics = Compilation.Create(demoTree).EmitCoa("System.Demo", Path.Combine(dir, "System.Demo.coa"));
                Assert.Empty(diagnostics);
                Assert.True(File.Exists(Path.Combine(dir, "System.Demo.coa")));

                var previous = Environment.GetEnvironmentVariable("COCOA_STDLIB");
                try
                {
                    Environment.SetEnvironmentVariable("COCOA_STDLIB", dir);
                    SystemLibrary.Reset();
                    var libraries = SystemLibrary.Load();

                    Assert.Equal(2, libraries.Length);
                    Assert.Contains(libraries, lib => lib.Namespaces.Contains("System.Demo"));
                    Assert.Contains(libraries, lib => lib.Classes.Any(c => c.Name == "Runtime"));
                    Assert.Equal("System.Runtime", libraries[0].Classes.First(c => c.Name == "Runtime").FullName);

                    // 端到端：用户程序同时命中核心库与额外模块（同 scope 注入）
                    var compilation = Compilation.Create(SyntaxTree.Parse(@"using System

function Main(): i32
{
    Console.WriteLine(System.Demo.Ping())
    return System.Demo.Ping()
}"));
                    var result = compilation.Evaluate(new System.Collections.Generic.Dictionary<Cocoa.CodeAnalysis.Symbols.VariableSymbol, object>());
                    Assert.Empty(result.Diagnostics);
                    Assert.Equal(42, result.Value);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("COCOA_STDLIB", previous);
                    SystemLibrary.Reset();
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Coa_SystemLibrary_Discovers_From_CocoaSdk()
        {
            // VS/dotnet 风格发布布局：SDK 放在 <exe>/SDK，经 COCOA_SDK env 或 ./SDK 相对发现。
            // 本测试验证 COCOA_SDK env 指向目录时优先加载（优先级高于 COCOA_STDLIB）。
            var baseDirectory = Path.GetDirectoryName(typeof(CoaSerializerTests).Assembly.Location)!;
            if (!File.Exists(Path.Combine(baseDirectory, "System.Core.coa")))
            {
                return; // 核心库未部署时跳过（降级语义）
            }

            var dir = Path.Combine(Path.GetTempPath(), "cocoa-sdk-discovery", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.Copy(Path.Combine(baseDirectory, "System.Core.coa"), Path.Combine(dir, "System.Core.coa"));

                var previousSdk = Environment.GetEnvironmentVariable("COCOA_SDK");
                var previousStdlib = Environment.GetEnvironmentVariable("COCOA_STDLIB");
                try
                {
                    // COCOA_SDK 指向目录：应优先于 COCOA_STDLIB（干扰值指向不存在目录）
                    Environment.SetEnvironmentVariable("COCOA_SDK", dir);
                    Environment.SetEnvironmentVariable("COCOA_STDLIB", Path.Combine(Path.GetTempPath(), "does-not-exist-sdk-probe"));
                    SystemLibrary.Reset();
                    var libraries = SystemLibrary.Load();

                    Assert.NotEmpty(libraries);
                    Assert.Contains(libraries, lib => lib.Classes.Any(c => c.Name == "Runtime"));
                }
                finally
                {
                    Environment.SetEnvironmentVariable("COCOA_SDK", previousSdk);
                    Environment.SetEnvironmentVariable("COCOA_STDLIB", previousStdlib);
                    SystemLibrary.Reset();
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void FacadeInstanceClass_RoundTrips_MemberFlags()
        {
            // 6b：facade 实例类（映射 BCL、体内不经 coa 执行）按符号序列化——属性访问器（acc 位）往返一致；
            // facade 构造器不经 coa（绑定期经 facade→BCL 合成），IsFacadeClass 由注入侧按 FacadeTargets 补齐。
            // 换门即 System.Core.coa（含 Exception.co）重建成功、消费方 `new Exception(...)` 可绑定。
            var dir = NewDir();
            var source = @"
namespace System
{
   [Facade(""System.Exception"")] public class Exception
    {
        public constructor(message: string)
        {
        }

        public property Message: string
        {
            get
            {
                return """"
            }
        }
    }
}
";
            var output = EmitLibrary(dir, source);

            var loaded = CoaSerializer.Load(output);
            var facadeClass = loaded.Classes.Single(c => c.FullName == "System.Exception");
            Assert.False(facadeClass.IsInterface);

            var accessor = loaded.Functions.SingleOrDefault(f => f.ContainingClass == facadeClass && f.IsPropertyAccessor);
            Assert.NotNull(accessor);
            Assert.True(accessor!.IsPropertyAccessor);
            Assert.Equal("get_Message", accessor.Name);

            var message = facadeClass.GetProperty("Message");
            Assert.NotNull(message);
            Assert.Same(Cocoa.CodeAnalysis.Symbols.TypeSymbol.String, message!.Type);
            Assert.Same(accessor, message.Getter);
        }

        [Fact]
        public void FacadeException_NewBinds_AgainstRebuiltCoreCod()
        {
            // 6b E2E：消费方程序以 `using System` 绑定 `new Exception(...)` + catch + `e.Message`——依赖重建后的
            // System.Core.coa 提供 Exception facade 类壳（构造器经 FacadeTargets 合成、Message 属性经 props 序列化挂接 get_Message）。
            // 注：Evaluator 不支持 try/catch（TryStatement 未实现），此处仅验证绑定无错误。
            var compilation = Compilation.Create(SyntaxTree.Parse(@"using System

function Main(): i32
{
    var thrown = false
    try
    {
        throw new Exception(""boom"")
        thrown = true
    }
    catch (e: Exception)
    {
        System.Console.WriteLine(e.Message)
    }
    if thrown != false return 1
    return 0
}"));
            var errors = compilation.GlobalScope.Diagnostics.Where(d => d.IsError).ToArray();
            Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d => d.Message)));
        }

        [Fact]
        public void GenericOpenBody_ObjectCreation_RoundTrips()
        {
            // M0-1c：开放泛型体内的对象创建 `new Foo<T>(...)`（BoundObjectCreationExpression）随库携带——
            // 序列化为 objnew 节点（类类型 + 实参），读侧按类型+元数重解析构造器。
            var dir = NewDir();
            var source = @"
namespace MyLib
{
    public class Enumerator<T>
    {
        public function Enumerator(v: T)
        {
        }
    }

    public class Wrapper<T>
    {
        public function Make(v: T): Enumerator<T>
        {
            return new Enumerator<T>(v)
        }
    }
}
";
            var output = EmitLibrary(dir, source);
            var text = File.ReadAllText(output);
            Assert.Contains("(objnew", text);

            var loaded = CoaSerializer.Load(output);
            Assert.Contains(loaded.GenericDefinitions, g => g.FullName == "MyLib.Wrapper");
            Assert.Contains(loaded.GenericDefinitions, g => g.FullName == "MyLib.Enumerator");
        }

        [Fact]
        public void GenericIface_TypeParam_NotConflated()
        {
            // 泛型基接口实例化不得串味到其他类同类参数名：HashSet<T> extends ICollection<T>
            // 的 iface 实参必须限定为 !Test.HashSet.T（IList<T> 共存时 IList.T 不得被复用）。
            var dir = NewDir();
            var source = @"
namespace Test
{
    public interface ICollection<T>
    {
        function Add(item: T): bool
    }

    public interface IList<T> extends ICollection<T>
    {
        function Get(i: i32): T
    }

    public class HashSet<T> extends ICollection<T>
    {
        public function Add(item: T): bool
        {
            return true
        }
    }
}
";
            var libPath = Path.Combine(dir, "Lib.co");
            File.WriteAllText(libPath, source);
            var compilation = Compilation.Create(SyntaxTree.Load(libPath));
            var output = Path.Combine(dir, "Lib.coa");
            var diagnostics = compilation.EmitCoa("Lib", output);
            Assert.True(diagnostics.Length == 0, string.Join("; ", diagnostics.Select(d => d.Message)));

            var text = File.ReadAllText(output);
            var hashIdx = text.IndexOf("(gcls Test.HashSet");
            var tparIdx = text.IndexOf("tparams:", hashIdx);
            var header = text.Substring(hashIdx, tparIdx - hashIdx);
            Assert.Contains("Test.ICollection`1#!Test.HashSet.T", header);
            Assert.DoesNotContain("!Test.IList.T", header);
        }

        [Fact]
        public void S7_Coa_StoresStructuredHir_NotGotoOnly()
        {
            // S-7：.coa bodies 存 raw（未 Lower）结构化 HIR——for/while/if 保留，而非 Lowerer 的 goto/label 形态。
            var output = EmitLibrary(NewDir(), LibrarySource);
            var text = File.ReadAllText(output);

            // 序列化源含 for range（Factorial/Sum）、while（Countdown）→ 文本应见 (for / (while / (if
            Assert.Contains("(while", text);
            Assert.Contains("(for ", text);

            // LibrarySource 无 goto 语义（无 break/continue/label），结构化 HIR 不应出现 goto 指令
            Assert.DoesNotContain("(goto", text);
            Assert.DoesNotContain("(cgoto", text);
        }

        [Fact]
        public void S7_Coa_LinkedLibrary_Lowers_AtConsumptionAndRuns()
        {
            // S-7 链接边界：.coa 库为 HIR（含 while/for），消费方编译时经链接处补 Lower → MIR
            // 三后端（Evaluator/IL/native x64）可正常绑定运行——语义等价锁定。
            var dir = NewDir();
            var libSource = @"
namespace MyLib
{
    function SumTo(n: i32): i32
    {
        var total = 0
        var i = 1
        while i <= n
        {
            total = total + i
            i = i + 1
        }
        return total
    }
}
";

            var coaPath = EmitLibrary(dir, libSource);
            var text = File.ReadAllText(coaPath);
            Assert.Contains("(while", text);

            var appSource = @"
using MyLib

function Main(): void
{
    System.Console.WriteLine(SumTo(4))
}
";

            // Evaluator
            var evalCompilation = Compilation.Create(new[] { coaPath }, SyntaxTree.Parse(appSource));
            var original = Console.Out;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);
                var result = evalCompilation.Evaluate(new System.Collections.Generic.Dictionary<Cocoa.CodeAnalysis.Symbols.VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal("10", writer.ToString().Replace("\r\n", "\n").Trim());
            }
            finally
            {
                Console.SetOut(original);
            }

            // IL
            var refs = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location, coaPath };
            var ilTree = SyntaxTree.Parse(appSource);
            var ilCompilation = Compilation.Create("Main", refs, ilTree);
            var exePath = Path.Combine(dir, "app-il.exe");
            var ilDiagnostics = ilCompilation.Emit("app-il", refs, exePath, Cocoa.Targeting.IlTarget.Parse("net9.0"));
            Assert.Empty(ilDiagnostics.Select(d => d.Message));

            var psi = new ProcessStartInfo("dotnet", $"\"{exePath}\"")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using (var process = Process.Start(psi)!)
            using (var output = new MemoryStream())
            {
                var outputTask = process.StandardOutput.BaseStream.CopyToAsync(output);
                Assert.True(process.WaitForExit(15000), "il app timeout");
                outputTask.Wait();
                Assert.Equal(0, process.ExitCode);
                Assert.Equal("10", Encoding.UTF8.GetString(output.ToArray()).Replace("\r\n", "\n").Replace("\r", "\n").Trim());
            }

            // native x64
            TargetPlatform.TryParse("windows-x64", out var platform);
            var nativeCompilation = Compilation.Create(new[] { coaPath }, SyntaxTree.Parse(appSource));
            var nativeExe = Path.Combine(dir, "app-native-x64.exe");
            var nativeDiagnostics = nativeCompilation.EmitNative("app-native", nativeExe, platform);
            Assert.Empty(nativeDiagnostics.Select(d => d.Message));
            var stdout = Cocoa.Tests.CodeGen.Emit.Native.NativeEmitTests.Run(nativeExe);
            Assert.Equal("10", stdout.Replace("\r\n", "\n").Replace("\r", "\n").Trim());
        }
    }
}
