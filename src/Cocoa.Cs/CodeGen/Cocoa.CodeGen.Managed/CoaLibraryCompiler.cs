using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.IlMetadata;
using Cocoa.CodeAnalysis.Lowering;
using System.Collections.Immutable;
using System.IO;

using Cocoa.CodeAnalysis;
using Cocoa.Targeting;

namespace Cocoa.CodeGen.Managed
{
    /// <summary>
    /// `.coa` → 托管库 dll 发射（动态链接阶段 A1）：加载语义层程序集，直接构造无入口的
    /// BoundProgram（顶层函数由 IlEmitter 挂 <see cref="IlEmitter"/> 的 &lt;CocoaTopLevel&gt; 容器；
    /// 枚举按 int32 表示；容器类为普通静态类），复用既有 emitLibrary 管线产出标准 .NET 库——
    /// 供消费方 exe 运行期依赖（阶段 A 动态链接）与 C# 互操作。
    /// </summary>
    public static class CoaLibraryCompiler
    {
        /// <summary>从 `.coa` 文件发射同名托管库 dll。返回诊断（含错误时调用方不应使用产物）。</summary>
        public static ImmutableArray<Diagnostic> EmitManagedDll(string coaPath, string dllPath, IlTarget target)
        {
            // 6f-2：库体引用系统库符号——读侧以系统库为 external 解析（Console/Array/…），
            // 库内跨库调用经 BuildExternalProvenance 目录映射到对应 Managed dll 的动态链接。
            var external = SystemLibrary.Load();
            return EmitManagedDllCore(CoaSerializer.Load(coaPath, external), dllPath, target, BuildExternalProvenance(external));
        }

        /// <summary>从内存中的 CoaProgram 发射托管库 dll（仅系统库外部目录）。</summary>
        public static ImmutableArray<Diagnostic> EmitManagedDll(CoaProgram coa, string dllPath, IlTarget target)
        {
            return EmitManagedDllCore(coa, dllPath, target, BuildExternalProvenance(SystemLibrary.Load()));
        }

        /// <summary>6f-2：从内存中的 CoaProgram 发射托管库 dll，外部目录 = 完整库集合（系统库 + 引用用户库）——
        /// 库间动态链接（阶段 A3）：本库体调用其他用户库时，对该库符号命中 provenance → Call [X.Managed]member。
        /// 自身从目录排除（自身符号按本地方法/类型发射）。</summary>
        public static ImmutableArray<Diagnostic> EmitManagedDll(CoaProgram coa, string dllPath, IlTarget target, ImmutableArray<CoaProgram> allLibraries)
        {
            var builder = ImmutableDictionary.CreateBuilder<object, string>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
            foreach (var library in allLibraries)
            {
                if (ReferenceEquals(library, coa) || string.IsNullOrEmpty(library.Name))
                {
                    continue;
                }

                PopulateProvenance(builder, library);
            }

            return EmitManagedDllCore(coa, dllPath, target, builder.ToImmutable());
        }

        private static ImmutableArray<Diagnostic> EmitManagedDllCore(CoaProgram coa, string dllPath, IlTarget target, ImmutableDictionary<object, string> coaAssemblies)
        {
            // 6e 跨库里程碑：gcls 开放方法（泛型定义/泛型方法，开放类型参数无法编码 IL）不进库发射——
            // 否则其 ContainingClass（泛型定义类）被当作普通类发射，遇 K/T 报 Unexpected type K。
            // S-7：.coa 库体为 raw 结构化 HIR —— 送入 BoundProgram 前统一 Lower 为 MIR（IlEmitter 消费契约）。
            var functionsBuilder = ImmutableDictionary.CreateBuilder<CodeAnalysis.Symbols.FunctionSymbol, BoundBlockStatement>();
            foreach (var pair in coa.Bodies)
            {
                if (pair.Key.ContainingClass?.IsGenericDefinition == true || pair.Key.IsGenericMethod)
                {
                    continue;
                }

                functionsBuilder.Add(pair.Key, Lowerer.Lower(pair.Key, pair.Value));
            }

            // 6e-M35：库 extern 函数（import P/Invoke，无 body）同样进发射清单——本地 MethodDef+ImplMap（kernel32.dll 等 native import）
            // 用户接口/抽象类方法：无 body 但必须有 MethodDef（abstract virtual newslot），否则消费方
            // 无法解析接口成员 MemberRef（Co IlDriver 已按同一规则发射，此处对齐）。
            foreach (var fn in coa.Functions)
            {
                if (functionsBuilder.ContainsKey(fn))
                {
                    continue;
                }

                if (fn.IsExtern ||
                    (fn.IsAbstract && fn.ContainingClass?.IsGenericDefinition != true))
                {
                    functionsBuilder.Add(fn, new BoundBlockStatement(null!, ImmutableArray<BoundStatement>.Empty));
                }
            }

            // 无入口的纯库程序集：Main/Script 均空，emitLibrary 走库 PE 形态
            var program = new BoundProgram(
                previous: null,
                diagnostics: ImmutableArray<Diagnostic>.Empty,
                mainFunction: null,
                scriptFunction: null,
                functions: functionsBuilder.ToImmutable(),
                classes: coa.Classes);

            var moduleName = Path.GetFileNameWithoutExtension(dllPath);
            var references = IlReferenceResolver.ResolveDefaultReferences(target)
                ?? new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location };

            // 动态链接库：分发面即公共契约——internal 门面也发布为 public（消费方跨程序集调用必需）
            return IlEmitter.Emit(program, moduleName, references, dllPath, target, emitLibrary: true, coaAssemblies: coaAssemblies, publishPublicSurface: true);
        }

        /// <summary>
        /// 6f-2：外部库符号 → Managed dll 程序集名 溯源目录（动态链接 A3）。与 CocoaBinder 动态 provenance
        /// 同构：A1 库发射时跨库调用（本库体调用 System.Core 等）需在 coaAssemblies 命中才能输出
        /// `Call [X.Managed]member` 而非落到本地方法定义。用户库间依赖后续经 refcoa 拓扑扩展。
        /// </summary>
        private static ImmutableDictionary<object, string> BuildExternalProvenance(ImmutableArray<CoaProgram> external)
        {
            var builder = ImmutableDictionary.CreateBuilder<object, string>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
            foreach (var library in external)
            {
                if (string.IsNullOrEmpty(library.Name))
                {
                    continue;
                }

                PopulateProvenance(builder, library);
            }

            return builder.ToImmutable();
        }

        private static void PopulateProvenance(ImmutableDictionary<object, string>.Builder builder, CoaProgram library)
        {
            foreach (var fn in library.Functions)
            {
                if (fn.IsExtern || fn.BuiltinKind != null)
                {
                    continue;
                }

                builder[fn] = library.Name;
                var containingClass = fn.ContainingClass;
                if (containingClass is { } cc2 &&
                    cc2 != NamedTypeSymbol.SystemObject &&
                    cc2 != NamedTypeSymbol.SystemType)
                {
                    builder[cc2] = library.Name;
                }
            }

            foreach (var containerClass in library.Classes)
            {
                if (containerClass != NamedTypeSymbol.SystemObject &&
                    containerClass != NamedTypeSymbol.SystemType)
                {
                    builder[containerClass] = library.Name;
                }
            }
        }
    }
}
