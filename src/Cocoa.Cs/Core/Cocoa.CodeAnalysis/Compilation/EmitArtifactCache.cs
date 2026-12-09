using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Cocoa.Text;
using System.Collections.Generic;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.Targeting;

namespace Cocoa.CodeAnalysis
{
    /// <summary>
    /// managed IL 发射产物缓存（重复编译/测试加速用，默认关闭）。
    /// 键 = 语法树文本 + 引用文件大小/时间戳 + 目标框架 + 已加载的 <c>Cocoa.*</c> 程序集戳；
    /// 只缓存「零诊断」的成功发射。命中时把缓存的 DLL/PDB 复制回 <c>outputPath</c> 并返回空诊断，
    /// 与重新发射的结果一致。测试工程在模块初始化时 <see cref="Enable"/>，使同一份 self-host
    /// 编译器（或同一 runner 模板）在一次进程内只构建一次，并在多次测试运行之间复用。
    /// </summary>
    public static class EmitArtifactCache
    {
        private const string CacheVersion = "v1";

        private static readonly bool DebugLog =
            Environment.GetEnvironmentVariable("COCOA_EMIT_CACHE_DEBUG") == "1";

        private static string? _root;

        /// <summary>缓存是否已启用。</summary>
        public static bool Enabled => Volatile.Read(ref _root) != null;

        /// <summary>启用缓存（重复调用以最后一次目录为准）。</summary>
        public static void Enable(string? directory = null)
        {
            var root = directory ?? Path.Combine(Path.GetTempPath(), "cocoa-emit-cache-" + CacheVersion);
            Directory.CreateDirectory(root);
            Volatile.Write(ref _root, root);
            Prune(root);
        }

        /// <summary>关闭缓存（不影响已写入磁盘的产物）。</summary>
        public static void Disable() => Volatile.Write(ref _root, null);

        /// <summary>计算缓存键；禁用或含不可缓存选项时返回 null。</summary>
        internal static string? ComputeKey(
            Compilation compilation,
            string moduleName,
            string[] references,
            IlTarget target,
            bool emitLibrary,
            ushort subsystem,
            bool cacheable)
        {
            if (!cacheable || Volatile.Read(ref _root) == null)
            {
                Debug("skip: cacheable=" + cacheable + " enabled=" + Enabled);
                return null;
            }

            var sb = new StringBuilder(1 << 16);
            sb.Append(CacheVersion).Append('\n');
            sb.Append(moduleName).Append('|').Append(emitLibrary ? '1' : '0').Append('\n');
            sb.Append("subsystem:").Append(subsystem).Append('\n');
            sb.Append(target.Runtime).Append('|')
              .Append(target.Version).Append('|')
              .Append(target.Arch).Append('|')
              .Append(target.Prefer32Bit ? '1' : '0').Append('\n');

            AppendAssemblyStamps(sb);

            foreach (var reference in compilation.References)
            {
                var display = reference.Display;
                sb.Append("R:").Append(display).Append('\n');
                AppendFileStamp(sb, display);
            }

            foreach (var reference in references)
            {
                sb.Append("r:").Append(reference).Append('\n');
                AppendFileStamp(sb, reference);
            }

            foreach (var library in compilation.CoaLibraries)
            {
                var path = library.SourcePath;
                if (string.IsNullOrEmpty(path))
                {
                    Debug("skip: coa without source path (" + library.Name + ")");
                    return null;
                }

                sb.Append("C:").Append(library.Name).Append('|').Append(path).Append('\n');
                AppendFileStamp(sb, path);
            }

            foreach (var tree in compilation.SyntaxTrees)
            {
                sb.Append("T:").Append(tree.Text.ToString()).Append('\n');
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash);
        }

        /// <summary>若缓存命中，复制 DLL/PDB 到 <paramref name="outputPath"/> 并返回缓存的诊断；未命中返回 null。</summary>
        internal static ImmutableArray<Diagnostic>? TryRestore(string key, string moduleName, string outputPath, IlTarget target, bool emitLibrary)
        {
            var root = Volatile.Read(ref _root);
            if (root == null)
            {
                return null;
            }

            var entry = Path.Combine(root, key);
            var dll = Path.Combine(entry, moduleName + ".dll");
            if (!File.Exists(dll))
            {
                Debug("miss " + key);
                return null;
            }

            Debug("hit " + key);

            try
            {
                var outputDir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(outputDir))
                {
                    Directory.CreateDirectory(outputDir);
                }

                File.Copy(dll, outputPath, overwrite: true);
                var pdb = PdbPath(outputPath, moduleName);
                var cachedPdb = Path.Combine(entry, moduleName + ".pdb");
                if (File.Exists(cachedPdb))
                {
                    File.Copy(cachedPdb, pdb, overwrite: true);
                }

                // The emitter writes a runtimeconfig.json next to netcore exes; a cache hit skips the
                // emitter, so regenerate it here or the restored exe cannot be launched by `dotnet`.
                if (!emitLibrary && target.Runtime == IlRuntime.NetCore)
                {
                    var corePath = SystemLibrary.TryResolveCoaPath("System.Core");
                    IReadOnlyList<string>? probingPaths = null;
                    if (!string.IsNullOrEmpty(corePath))
                    {
                        var coreDir = Path.GetDirectoryName(corePath);
                        if (!string.IsNullOrEmpty(coreDir))
                        {
                            probingPaths = new[] { coreDir };
                        }
                    }

                    File.WriteAllText(Path.ChangeExtension(outputPath, ".runtimeconfig.json"), target.GetRuntimeConfigJson(probingPaths));
                }

                return ReadDiagnostics(Path.Combine(entry, moduleName + ".diag"));
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>把成功发射的 DLL/PDB/诊断写入缓存（并发写同一键时后写覆盖，产物相同）。</summary>
        internal static void Store(string key, string moduleName, string outputPath, ImmutableArray<Diagnostic> diagnostics)
        {
            var root = Volatile.Read(ref _root);
            if (root == null || !File.Exists(outputPath))
            {
                Debug("store-skip root=" + (root != null) + " exists=" + File.Exists(outputPath));
                return;
            }

            try
            {
                var entry = Path.Combine(root, key);
                Directory.CreateDirectory(entry);
                CopyAtomic(outputPath, Path.Combine(entry, moduleName + ".dll"));

                var pdb = PdbPath(outputPath, moduleName);
                if (File.Exists(pdb))
                {
                    CopyAtomic(pdb, Path.Combine(entry, moduleName + ".pdb"));
                }

                var diag = Path.Combine(entry, moduleName + ".diag");
                var tmp = diag + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, SerializeDiagnostics(diagnostics), new UTF8Encoding(false));
                File.Move(tmp, diag, overwrite: true);
                Debug("store " + key + " diags=" + diagnostics.Length);
            }
            catch (IOException e)
            {
                Debug("store-error " + e.GetType().Name + " " + e.Message);
            }
            catch (UnauthorizedAccessException e)
            {
                Debug("store-error " + e.GetType().Name + " " + e.Message);
            }
        }

        internal static void Debug(string message)
        {
            if (!DebugLog)
            {
                return;
            }

            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "cocoa-emit-cache.log"),
                    DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static string SerializeDiagnostics(ImmutableArray<Diagnostic> diagnostics)
        {
            if (diagnostics.IsDefaultOrEmpty)
            {
                return "";
            }

            var sb = new StringBuilder();
            foreach (var diagnostic in diagnostics)
            {
                sb.Append(diagnostic.IsError ? 'E' : 'W').Append('|');
                sb.Append(diagnostic.Code ?? "").Append('|');
                sb.Append((diagnostic.Message ?? "")
                    .Replace("\\", "\\\\")
                    .Replace("\r", "\\r")
                    .Replace("\n", "\\n"));
                sb.Append('\n');
            }

            return sb.ToString();
        }

        private static ImmutableArray<Diagnostic> ReadDiagnostics(string path)
        {
            if (!File.Exists(path))
            {
                return ImmutableArray<Diagnostic>.Empty;
            }

            var builder = ImmutableArray.CreateBuilder<Diagnostic>();
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length < 3)
                {
                    continue;
                }

                var first = line.IndexOf('|');
                var second = first < 0 ? -1 : line.IndexOf('|', first + 1);
                if (first < 0 || second < 0)
                {
                    continue;
                }

                var isError = line[0] == 'E';
                var code = line.Substring(first + 1, second - first - 1);
                var message = Unescape(line.Substring(second + 1));
                builder.Add(isError
                    ? Diagnostic.Error(ZeroLocation, message, code.Length == 0 ? null : code)
                    : Diagnostic.Warning(ZeroLocation, message, code.Length == 0 ? null : code));
            }

            return builder.ToImmutable();
        }

        private static string Unescape(string value)
        {
            if (value.IndexOf('\\') < 0)
            {
                return value;
            }

            var sb = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != '\\' || i + 1 >= value.Length)
                {
                    sb.Append(value[i]);
                    continue;
                }

                i++;
                sb.Append(value[i] switch
                {
                    'r' => '\r',
                    'n' => '\n',
                    _ => value[i],
                });
            }

            return sb.ToString();
        }

        private static readonly TextLocation ZeroLocation = default;

        private static string PdbPath(string outputPath, string moduleName)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            return Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir, moduleName + ".pdb");
        }

        private static void CopyAtomic(string source, string destination)
        {
            var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.Copy(source, tmp, overwrite: true);
            File.Move(tmp, destination, overwrite: true);
        }

        private static void AppendFileStamp(StringBuilder sb, string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    sb.Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>编译器/发射器自身变了就要整体失效；只统计已加载的 Cocoa.* 程序集。</summary>
        private static void AppendAssemblyStamps(StringBuilder sb)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()
                         .OrderBy(a => a.FullName, StringComparer.Ordinal))
            {
                var name = assembly.FullName;
                if (name == null || !name.StartsWith("Cocoa.", StringComparison.Ordinal))
                {
                    continue;
                }

                sb.Append("A:").Append(name);
                if (!assembly.IsDynamic)
                {
                    var location = assembly.Location;
                    AppendFileStamp(sb, location);
                }

                sb.Append('\n');
            }
        }

        private static void Prune(string root)
        {
            try
            {
                var cutoff = DateTime.UtcNow - TimeSpan.FromDays(14);
                foreach (var entry in Directory.EnumerateDirectories(root))
                {
                    try
                    {
                        var info = new DirectoryInfo(entry);
                        if (info.LastWriteTimeUtc < cutoff)
                        {
                            info.Delete(recursive: true);
                        }
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
