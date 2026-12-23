using System.Collections.Immutable;
using System.Linq;

namespace Cocoa.CodeAnalysis.Symbols
{
    /// <summary>
    /// 内置函数（功能层）：规格表生成符号，三后端按 <see cref="BuiltinKind"/> 映射实现。
    /// 规范名为 C# 风格 PascalCase（Print/Input/Random/Sleep/Now/Exit，6e-M17）—
    /// syscall 声明 `syscall function Print(...)` 精确命中；旧小写调用 `print(...)` 由
    /// <see cref="GetByName"/> 大小写不敏感回退兼容（Step 3 迁移后移除）。
    /// 新增功能层原语 = 1 行规格 + 三后端各 1 个 kind case + 1 个 IL 方法引用。
    /// </summary>
    public static class BuiltinFunctions
    {
        private static readonly ImmutableArray<BuiltinSpec> _specs = ImmutableArray.Create(
            new BuiltinSpec(BuiltinKind.WriteLine, "WriteLine", TypeSymbol.Void, new (string Name, TypeSymbol Type)[] { ("text", TypeSymbol.Object) }),
            new BuiltinSpec(BuiltinKind.Write, "Write", TypeSymbol.Void, new (string Name, TypeSymbol Type)[] { ("text", TypeSymbol.Object) }),
            new BuiltinSpec(BuiltinKind.ReadLine, "ReadLine", TypeSymbol.String, System.Array.Empty<(string, TypeSymbol)>()),
            new BuiltinSpec(BuiltinKind.ReadKey, "ReadKey", TypeSymbol.Char, new[] { ("intercept", TypeSymbol.Boolean) }),
            new BuiltinSpec(BuiltinKind.Random, "Random", TypeSymbol.Int32, new[] { ("max", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.Sleep, "Sleep", TypeSymbol.Void, new[] { ("ms", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.TickCount, "TickCount", TypeSymbol.Int32, System.Array.Empty<(string, TypeSymbol)>()),
            new BuiltinSpec(BuiltinKind.UtcNowTicks, "UtcNowTicks", TypeSymbol.Int64, System.Array.Empty<(string, TypeSymbol)>()),
            new BuiltinSpec(BuiltinKind.LocalNowTicks, "LocalNowTicks", TypeSymbol.Int64, System.Array.Empty<(string, TypeSymbol)>()),
            new BuiltinSpec(BuiltinKind.Exit, "Exit", TypeSymbol.Void, new[] { ("code", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.Sqrt, "Sqrt", TypeSymbol.Double, new[] { ("x", TypeSymbol.Double) }),
            new BuiltinSpec(BuiltinKind.Beep, "Beep", TypeSymbol.Void, new[] { ("frequency", TypeSymbol.Int32), ("duration", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.DoubleToString, "DoubleToString", TypeSymbol.String, new[] { ("value", TypeSymbol.Double) }),
            new BuiltinSpec(BuiltinKind.StringFromChars, "StringFromChars", TypeSymbol.String, new[] { ("chars", TypeSymbol.ArrayOf(TypeSymbol.Char)) }),
            new BuiltinSpec(BuiltinKind.StringFromBytes, "StringFromBytes", TypeSymbol.String, new[] { ("data", TypeSymbol.ArrayOf(TypeSymbol.UInt8)) }),
            new BuiltinSpec(BuiltinKind.StringToBytes, "StringToBytes", TypeSymbol.ArrayOf(TypeSymbol.UInt8), new[] { ("text", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.FileReadAllText, "ReadAllText", TypeSymbol.String, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.FileWriteAllText, "WriteAllText", TypeSymbol.Void, new[] { ("path", TypeSymbol.String), ("text", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.FileReadAllBytes, "ReadAllBytes", TypeSymbol.ArrayOf(TypeSymbol.UInt8), new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.FileWriteAllBytes, "WriteAllBytes", TypeSymbol.Void, new[] { ("path", TypeSymbol.String), ("data", TypeSymbol.ArrayOf(TypeSymbol.UInt8)) }),
            new BuiltinSpec(BuiltinKind.FileGetLastWriteTimeUtcTicks, "GetLastWriteTimeUtcTicks", TypeSymbol.Int64, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.FileOpen, "FileOpen", TypeSymbol.Int64, new[] { ("path", TypeSymbol.String), ("mode", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.FileSize, "FileSize", TypeSymbol.Int64, new[] { ("h", TypeSymbol.Int64) }),
            new BuiltinSpec(BuiltinKind.FileSeek, "FileSeek", TypeSymbol.Void, new[] { ("h", TypeSymbol.Int64), ("offset", TypeSymbol.Int64), ("origin", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.FileTell, "FileTell", TypeSymbol.Int64, new[] { ("h", TypeSymbol.Int64) }),
            new BuiltinSpec(BuiltinKind.FileRead, "FileRead", TypeSymbol.Int32, new[] { ("h", TypeSymbol.Int64), ("data", TypeSymbol.ArrayOf(TypeSymbol.UInt8)), ("start", TypeSymbol.Int32), ("count", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.FileWrite, "FileWrite", TypeSymbol.Void, new[] { ("h", TypeSymbol.Int64), ("data", TypeSymbol.ArrayOf(TypeSymbol.UInt8)), ("start", TypeSymbol.Int32), ("count", TypeSymbol.Int32) }),
            new BuiltinSpec(BuiltinKind.FileClose, "FileClose", TypeSymbol.Void, new[] { ("h", TypeSymbol.Int64) }),
            new BuiltinSpec(BuiltinKind.FileExists, "Exists", TypeSymbol.Boolean, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.GetEnvironmentVariable, "GetEnvironmentVariable", TypeSymbol.String, new[] { ("name", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.GetCurrentDirectory, "GetCurrentDirectory", TypeSymbol.String, System.Array.Empty<(string, TypeSymbol)>()),
            new BuiltinSpec(BuiltinKind.GetExecutablePath, "GetExecutablePath", TypeSymbol.String, System.Array.Empty<(string, TypeSymbol)>()),
            new BuiltinSpec(BuiltinKind.FileDelete, "Delete", TypeSymbol.Void, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.FileCopy, "Copy", TypeSymbol.Void, new[] { ("src", TypeSymbol.String), ("dst", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.DirectoryExists, "DirectoryExists", TypeSymbol.Boolean, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.DeleteDirectory, "DeleteDirectory", TypeSymbol.Void, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.CreateDirectory, "CreateDirectory", TypeSymbol.Void, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.SetCurrentDirectory, "SetCurrentDirectory", TypeSymbol.Void, new[] { ("path", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.Sha256Hash, "Sha256Hash", TypeSymbol.ArrayOf(TypeSymbol.UInt8), new[] { ("data", TypeSymbol.ArrayOf(TypeSymbol.UInt8)) }),
            new BuiltinSpec(BuiltinKind.LaunchProcess, "LaunchProcess", TypeSymbol.Int32, new[] { ("path", TypeSymbol.String), ("args", TypeSymbol.String), ("workdir", TypeSymbol.String) }),
            new BuiltinSpec(BuiltinKind.SelfIntrospect, "SelfIntrospect", TypeSymbol.Boolean, System.Array.Empty<(string, TypeSymbol)>()),

            // ---- System.Object / System.Type 成员（6e-M19 M2-c，统一入表；SystemObjectMembers 持单例并注册到类）----
            new BuiltinSpec(BuiltinKind.ObjectToString, "ToString", TypeSymbol.String, System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.ObjectGetHashCode, "GetHashCode", TypeSymbol.Int32, System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.ObjectEquals, "Equals", TypeSymbol.Boolean, new (string Name, TypeSymbol Type)[] { ("other", TypeSymbol.Object) }, BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.ObjectGetType, "GetType", NamedTypeSymbol.SystemType, System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.ObjectStaticEquals, "Equals", TypeSymbol.Boolean, new (string Name, TypeSymbol Type)[] { ("a", TypeSymbol.Object), ("b", TypeSymbol.Object) }, BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.ObjectReferenceEquals, "ReferenceEquals", TypeSymbol.Boolean, new (string Name, TypeSymbol Type)[] { ("a", TypeSymbol.Object), ("b", TypeSymbol.Object) }, BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.TypeName, "get_Name", TypeSymbol.String, System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.TypeFullName, "get_FullName", TypeSymbol.String, System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.TypeIsClass, "get_IsClass", TypeSymbol.Boolean, System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.TypeIsValueType, "get_IsValueType", TypeSymbol.Boolean, System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.TypeGetMethods, "GetMethods", TypeSymbol.ArrayOf(TypeSymbol.String), System.Array.Empty<(string, TypeSymbol)>(), BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.TypeGetMethod, "GetMethod", TypeSymbol.String, new (string Name, TypeSymbol Type)[] { ("name", TypeSymbol.String) }, BuiltinCategory.SystemMember),
            new BuiltinSpec(BuiltinKind.TypeHasMethod, "HasMethod", TypeSymbol.Boolean, new (string Name, TypeSymbol Type)[] { ("name", TypeSymbol.String) }, BuiltinCategory.SystemMember));

        /// <summary>
        /// 输出字符串并换行: void WriteLine(any text)（Console.WriteLine）
        /// </summary>
        public static readonly FunctionSymbol WriteLine = Create(BuiltinKind.WriteLine);

        /// <summary>
        /// 输出字符串不换行: void Write(any text)（Console.Write）
        /// </summary>
        public static readonly FunctionSymbol Write = Create(BuiltinKind.Write);

        /// <summary>
        /// 输入字符串: string ReadLine()（Console.ReadLine）
        /// </summary>
        public static readonly FunctionSymbol ReadLine = Create(BuiltinKind.ReadLine);

        /// <summary>
        /// 读取按键: char ReadKey(bool intercept)（Console.ReadKey(...).KeyChar）
        /// </summary>
        public static readonly FunctionSymbol ReadKey = Create(BuiltinKind.ReadKey);

        /// <summary>
        /// 随机数: int Random(int max)
        /// </summary>
        public static readonly FunctionSymbol Random = Create(BuiltinKind.Random);

        /// <summary>
        /// 休眠: void Sleep(int ms)
        /// </summary>
        public static readonly FunctionSymbol Sleep = Create(BuiltinKind.Sleep);

        /// <summary>
        /// 系统启动后毫秒数: int TickCount()（Environment.TickCount，对齐底层 GetTickCount）
        /// </summary>
        public static readonly FunctionSymbol TickCount = Create(BuiltinKind.TickCount);

        /// <summary>
        /// 当前 UTC 时间（100ns tick 数，i64）：`i64 UtcNowTicks()` → `DateTime.UtcNow.Ticks`。
        /// </summary>
        public static readonly FunctionSymbol UtcNowTicks = Create(BuiltinKind.UtcNowTicks);

        /// <summary>
        /// 当前本地时间（100ns tick 数，i64）：`i64 LocalNowTicks()` → `DateTime.Now.Ticks`。
        /// </summary>
        public static readonly FunctionSymbol LocalNowTicks = Create(BuiltinKind.LocalNowTicks);

        /// <summary>
        /// 退出进程: void Exit(int code)
        /// </summary>
        public static readonly FunctionSymbol Exit = Create(BuiltinKind.Exit);

        /// <summary>
        /// 平方根: double Sqrt(double x)（Math.Sqrt）
        /// </summary>
        public static readonly FunctionSymbol Sqrt = Create(BuiltinKind.Sqrt);

        /// <summary>
        /// 扬声器蜂鸣: void Beep(int frequency, int duration)（Console.Beep）
        /// </summary>
        public static readonly FunctionSymbol Beep = Create(BuiltinKind.Beep);

        /// <summary>双精度转字符串: string DoubleToString(double value)（facade System.Double.ToString 的底层原语）</summary>
        public static readonly FunctionSymbol DoubleToString = Create(BuiltinKind.DoubleToString);

        /// <summary>字符数组构造字符串: string StringFromChars(char[] chars)（6e-G7 ③a：StringBuilder 底座）。</summary>
        public static readonly FunctionSymbol StringFromChars = Create(BuiltinKind.StringFromChars);

        // ---- 文件 IO / 环境（6e-G7 ④）----
        public static readonly FunctionSymbol FileReadAllText = Create(BuiltinKind.FileReadAllText);
        public static readonly FunctionSymbol StringFromBytes = Create(BuiltinKind.StringFromBytes);
        public static readonly FunctionSymbol StringToBytes = Create(BuiltinKind.StringToBytes);
        public static readonly FunctionSymbol FileWriteAllText = Create(BuiltinKind.FileWriteAllText);
        public static readonly FunctionSymbol FileReadAllBytes = Create(BuiltinKind.FileReadAllBytes);
        public static readonly FunctionSymbol FileWriteAllBytes = Create(BuiltinKind.FileWriteAllBytes);
        /// <summary>
        /// 文件上次写入时间（UTC tick 数，i64）：`i64 GetLastWriteTimeUtcTicks(path)` → `File.GetLastWriteTimeUtc(path).Ticks`。
        /// 增量构建新鲜度判定（IncrementalCheck 时间戳模型）用。
        /// </summary>
        public static readonly FunctionSymbol FileGetLastWriteTimeUtcTicks = Create(BuiltinKind.FileGetLastWriteTimeUtcTicks);
        public static readonly FunctionSymbol FileOpenFn = Create(BuiltinKind.FileOpen);
        public static readonly FunctionSymbol FileSizeFn = Create(BuiltinKind.FileSize);
        public static readonly FunctionSymbol FileSeekFn = Create(BuiltinKind.FileSeek);
        public static readonly FunctionSymbol FileTellFn = Create(BuiltinKind.FileTell);
        public static readonly FunctionSymbol FileReadFn = Create(BuiltinKind.FileRead);
        public static readonly FunctionSymbol FileWriteFn = Create(BuiltinKind.FileWrite);
        public static readonly FunctionSymbol FileCloseFn = Create(BuiltinKind.FileClose);
        public static readonly FunctionSymbol FileExists = Create(BuiltinKind.FileExists);
        public static readonly FunctionSymbol GetEnvironmentVariable = Create(BuiltinKind.GetEnvironmentVariable);
        public static readonly FunctionSymbol GetCurrentDirectory = Create(BuiltinKind.GetCurrentDirectory);
        public static readonly FunctionSymbol GetExecutablePath = Create(BuiltinKind.GetExecutablePath);
        public static readonly FunctionSymbol FileDelete = Create(BuiltinKind.FileDelete);
        public static readonly FunctionSymbol FileCopy = Create(BuiltinKind.FileCopy);
        public static readonly FunctionSymbol DirectoryExists = Create(BuiltinKind.DirectoryExists);
        public static readonly FunctionSymbol DeleteDirectory = Create(BuiltinKind.DeleteDirectory);
        public static readonly FunctionSymbol CreateDirectory = Create(BuiltinKind.CreateDirectory);
        public static readonly FunctionSymbol SetCurrentDirectory = Create(BuiltinKind.SetCurrentDirectory);
        public static readonly FunctionSymbol Sha256Hash = Create(BuiltinKind.Sha256Hash);
        public static readonly FunctionSymbol LaunchProcess = Create(BuiltinKind.LaunchProcess);
        public static readonly FunctionSymbol SelfIntrospect = Create(BuiltinKind.SelfIntrospect);

        private static FunctionSymbol Create(BuiltinKind kind)
        {
            var spec = _specs.First(s => s.Kind == kind);
            var parameters = spec.Parameters.Select((p, i) => new ParameterSymbol(p.Name, p.Type, i)).ToImmutableArray();
            return new FunctionSymbol(spec.Name, parameters, spec.ReturnType, builtinKind: kind);
        }

        /// <summary>
        /// 获取所有内置函数（功能层）
        /// </summary>
        /// <returns></returns>
        public static IEnumerable<FunctionSymbol> GetAll()
            => SpecsOf(BuiltinCategory.Function).Select(s => GetByKind(s.Kind)!);

        /// <summary>按种类查找内置函数。</summary>
        public static FunctionSymbol? GetByKind(BuiltinKind kind)
        {
            return kind switch
            {
                BuiltinKind.WriteLine => WriteLine,
                BuiltinKind.Write => Write,
                BuiltinKind.ReadLine => ReadLine,
                BuiltinKind.ReadKey => ReadKey,
                BuiltinKind.Random => Random,
                BuiltinKind.Sleep => Sleep,
                BuiltinKind.TickCount => TickCount,
                BuiltinKind.UtcNowTicks => UtcNowTicks,
                BuiltinKind.LocalNowTicks => LocalNowTicks,
                BuiltinKind.Exit => Exit,
                BuiltinKind.Sqrt => Sqrt,
                BuiltinKind.Beep => Beep,
                BuiltinKind.DoubleToString => DoubleToString,
                BuiltinKind.StringFromChars => StringFromChars,
                BuiltinKind.FileReadAllText => FileReadAllText,
                BuiltinKind.StringFromBytes => StringFromBytes,
                BuiltinKind.StringToBytes => StringToBytes,
                BuiltinKind.FileWriteAllText => FileWriteAllText,
                BuiltinKind.FileReadAllBytes => FileReadAllBytes,
                BuiltinKind.FileWriteAllBytes => FileWriteAllBytes,
                BuiltinKind.FileGetLastWriteTimeUtcTicks => FileGetLastWriteTimeUtcTicks,
                BuiltinKind.FileOpen => FileOpenFn,
                BuiltinKind.FileSize => FileSizeFn,
                BuiltinKind.FileSeek => FileSeekFn,
                BuiltinKind.FileTell => FileTellFn,
                BuiltinKind.FileRead => FileReadFn,
                BuiltinKind.FileWrite => FileWriteFn,
                BuiltinKind.FileClose => FileCloseFn,
                BuiltinKind.FileExists => FileExists,
                BuiltinKind.GetEnvironmentVariable => GetEnvironmentVariable,
                BuiltinKind.GetCurrentDirectory => GetCurrentDirectory,
                BuiltinKind.GetExecutablePath => GetExecutablePath,
                BuiltinKind.FileDelete => FileDelete,
                BuiltinKind.FileCopy => FileCopy,
                BuiltinKind.DirectoryExists => DirectoryExists,
                BuiltinKind.DeleteDirectory => DeleteDirectory,
                BuiltinKind.CreateDirectory => CreateDirectory,
                BuiltinKind.SetCurrentDirectory => SetCurrentDirectory,
                BuiltinKind.Sha256Hash => Sha256Hash,
                BuiltinKind.LaunchProcess => LaunchProcess,
                BuiltinKind.SelfIntrospect => SelfIntrospect,
                _ => null,
            };
        }

        /// <summary>按名查找内置函数（`.coa` 反序列化时复用单例，保证发射器识别内置；大小写不敏感——syscall 声明可用 PascalCase 如 `Random` 命中 `random`）。</summary>
        public static FunctionSymbol? GetByName(string name)
        {
            foreach (var spec in SpecsOf(BuiltinCategory.Function))
            {
                if (string.Equals(spec.Name, name, System.StringComparison.OrdinalIgnoreCase))
                {
                    return GetByKind(spec.Kind);
                }
            }

            return null;
        }

        /// <summary>按 BuiltinKind 枚举名解析（`.coa` v3 序列化用名称字符串，替代 int——改名不再依赖枚举顺序）。</summary>
        internal static BuiltinKind? GetByKindName(string name) => FindByKindName(name, BuiltinCategory.Function);

        /// <summary>System.Object/Type 成员的 Kind 名解析（`.coa` 反序列化成员符号时用）。</summary>
        internal static BuiltinKind? GetMemberByKindName(string name) => FindByKindName(name, BuiltinCategory.SystemMember);

        /// <summary>单一描述符表按 Kind 查规格（含成员）。</summary>
        internal static BuiltinSpec? FindSpec(BuiltinKind kind)
        {
            foreach (var spec in _specs)
            {
                if (spec.Kind == kind)
                {
                    return spec;
                }
            }

            return null;
        }

        /// <summary>按分类枚举规格。</summary>
        private static IEnumerable<BuiltinSpec> SpecsOf(BuiltinCategory category)
            => _specs.Where(s => s.Category == category);

        private static BuiltinKind? FindByKindName(string name, BuiltinCategory category)
        {
            foreach (var spec in SpecsOf(category))
            {
                if (string.Equals(spec.Kind.ToString(), name, System.StringComparison.OrdinalIgnoreCase))
                {
                    return spec.Kind;
                }
            }

            return null;
        }
    }
}

