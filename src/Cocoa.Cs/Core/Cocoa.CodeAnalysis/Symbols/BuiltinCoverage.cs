using System;
using System.Collections.Immutable;
using System.Linq;

namespace Cocoa.CodeAnalysis.Symbols
{
    /// <summary>
    /// 内建原语的三后端覆盖表——新增一个 <see cref="BuiltinKind"/> 必须同时在此加一行，
    /// 否则 <c>BuiltinCoverageTests</c> 报"枚举值未声明覆盖"。
    /// 这是"新增原语忘记某个后端"从运行期 <c>InvalidOperationException</c> 提前为构建期失败的唯一执行点。
    ///
    /// 分派点来源（Backends 列的依据）：
    ///   Evaluator → Evaluator.Calls.cs / Evaluator.Members.cs
    ///   Il        → Emit/IL/IlEmitter.Expressions.cs（Random 为 switch 前的 if 分支）
    ///   Native    → Emit/Native/Lir/MirToLir.Builtins.cs / .Expressions.cs
    /// </summary>
    public static class BuiltinCoverage
    {
        private static readonly ImmutableArray<BuiltinCoverageRow> Rows = ImmutableArray.Create<BuiltinCoverageRow>(
            new(BuiltinKind.WriteLine, BuiltinBackend.All, null),
            new(BuiltinKind.Write, BuiltinBackend.All, null),
            new(BuiltinKind.ReadLine, BuiltinBackend.All, null),
            new(BuiltinKind.ReadKey, BuiltinBackend.All, null),
            new(BuiltinKind.Random, BuiltinBackend.All, null),
            new(BuiltinKind.Sleep, BuiltinBackend.All, null),
            new(BuiltinKind.TickCount, BuiltinBackend.All, null),
            new(BuiltinKind.UtcNowTicks, BuiltinBackend.Evaluator | BuiltinBackend.Il, "native DateTime（struct）尚不支持，且 GetSystemTimeAsFileTime 时钟原语未接入"),
            new(BuiltinKind.LocalNowTicks, BuiltinBackend.Evaluator | BuiltinBackend.Il, "native DateTime（struct）尚不支持，且 GetLocalTime 时钟原语未接入"),
            new(BuiltinKind.Exit, BuiltinBackend.All, null),
            new(BuiltinKind.Sqrt, BuiltinBackend.All, null),
            new(BuiltinKind.Beep, BuiltinBackend.All, null),
            new(BuiltinKind.DoubleToString, BuiltinBackend.All, null),
            new(BuiltinKind.StringFromChars, BuiltinBackend.All, null),
            new(BuiltinKind.FileReadAllText, BuiltinBackend.All, null),
            new(BuiltinKind.FileWriteAllText, BuiltinBackend.All, null),
            new(BuiltinKind.StringFromBytes, BuiltinBackend.All, null),
            new(BuiltinKind.StringToBytes, BuiltinBackend.All, null),
            new(BuiltinKind.FileReadAllBytes, BuiltinBackend.All, null),
            new(BuiltinKind.FileOpen, BuiltinBackend.All, null),
            new(BuiltinKind.FileSize, BuiltinBackend.All, null),
            new(BuiltinKind.FileSeek, BuiltinBackend.All, null),
            new(BuiltinKind.FileTell, BuiltinBackend.All, null),
            new(BuiltinKind.FileRead, BuiltinBackend.All, null),
            new(BuiltinKind.FileWrite, BuiltinBackend.All, null),
            new(BuiltinKind.FileClose, BuiltinBackend.All, null),
            new(BuiltinKind.FileWriteAllBytes, BuiltinBackend.All, null),
            new(BuiltinKind.FileGetLastWriteTimeUtcTicks, BuiltinBackend.Il, "native 无 GetLastWriteTimeUtc 时钟原语；Evaluator 未接文件时间戳（仅自举 CLI 增量构建用）"),
            new(BuiltinKind.FileExists, BuiltinBackend.All, null),
            new(BuiltinKind.FileDelete, BuiltinBackend.All, null),
            new(BuiltinKind.FileCopy, BuiltinBackend.All, null),
            new(BuiltinKind.DirectoryExists, BuiltinBackend.All, null),
            new(BuiltinKind.DeleteDirectory, BuiltinBackend.All, null),
            new(BuiltinKind.CreateDirectory, BuiltinBackend.All, null),
            new(BuiltinKind.GetEnvironmentVariable, BuiltinBackend.All, null),
            new(BuiltinKind.GetCurrentDirectory, BuiltinBackend.All, null),
            new(BuiltinKind.SetCurrentDirectory, BuiltinBackend.All, null),
            new(BuiltinKind.GetExecutablePath, BuiltinBackend.All, null),
            new(BuiltinKind.ObjectToString, BuiltinBackend.All, null),
            new(BuiltinKind.ObjectGetHashCode, BuiltinBackend.All, null),
            new(BuiltinKind.ObjectEquals, BuiltinBackend.All, null),
            new(BuiltinKind.ObjectGetType, BuiltinBackend.All, null),
            new(BuiltinKind.ObjectStaticEquals, BuiltinBackend.All, null),
            new(BuiltinKind.ObjectReferenceEquals, BuiltinBackend.All, null),
new(BuiltinKind.TypeName, BuiltinBackend.All, null),
            new(BuiltinKind.TypeFullName, BuiltinBackend.All, null),
            // C-1 反射子集：native 无宿主类型表（Type 值即 vtable 记录指针，无反查 member 分类的运行时通道）
            new(BuiltinKind.TypeIsClass, BuiltinBackend.Evaluator | BuiltinBackend.Il, "native Type 值为 vtable 记录指针，无反查 member 分类的运行时通道"),
            new(BuiltinKind.TypeIsValueType, BuiltinBackend.Evaluator | BuiltinBackend.Il, "native Type 值为 vtable 记录指针，无反查 member 分类的运行时通道"),
            new(BuiltinKind.TypeGetMethods, BuiltinBackend.Evaluator | BuiltinBackend.Il, "native Type 值为 vtable 记录指针，无反查成员列表的运行时通道"),
            new(BuiltinKind.TypeGetMethod, BuiltinBackend.Evaluator | BuiltinBackend.Il, "native Type 值为 vtable 记录指针，无反查成员列表的运行时通道"),
            new(BuiltinKind.TypeHasMethod, BuiltinBackend.Evaluator | BuiltinBackend.Il, "native Type 值为 vtable 记录指针，无反查成员列表的运行时通道"),
            new(BuiltinKind.Sha256Hash, BuiltinBackend.All, null),
            new(BuiltinKind.LaunchProcess, BuiltinBackend.All, null),
            new(BuiltinKind.CopyRange, BuiltinBackend.All, null),
            new(BuiltinKind.SelfIntrospect, BuiltinBackend.All, null));

        public static BuiltinCoverageRow? Get(BuiltinKind kind) => Rows.FirstOrDefault(r => r.Kind == kind);

        public static bool Supports(BuiltinBackend backend, BuiltinKind kind)
            => Get(kind)?.Backends.HasFlag(backend) == true;

        public static ImmutableArray<BuiltinCoverageRow> AllRows => Rows;

        public static ImmutableArray<BuiltinKind> AllKinds => Rows.Select(r => r.Kind).ToImmutableArray();

        public static ImmutableArray<BuiltinCoverageRow> KnownGaps =>
            Rows.Where(r => r.Backends != BuiltinBackend.All).ToImmutableArray();

        /// <summary>未声明原因的覆盖缺口——必须为空，否则说明新增了缺口但未记录。</summary>
        public static ImmutableArray<BuiltinCoverageRow> UnexplainedGaps =>
            KnownGaps.Where(r => r.GapReason is null).ToImmutableArray();

        /// <summary>未在覆盖表中声明的枚举值——必须为空，否则说明新增了 BuiltinKind 但忘记登记。</summary>
        public static ImmutableArray<BuiltinKind> UndeclaredKinds =>
            Enum.GetValues<BuiltinKind>().Cast<BuiltinKind>()
                .Except(Rows.Select(r => r.Kind))
                .ToImmutableArray();
    }
}
