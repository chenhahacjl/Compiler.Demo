using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeGen.Native.Metadata;
using Cocoa.Targeting;
using Xunit;

namespace Cocoa.Tests.CodeGen.Branding
{
    /// <summary>
    /// 品牌标识嵌入回归：Logo 常量确定、managed PE / native PE / ELF / .coa 产物内嵌同一份
    /// 固定 ASCII Logo 字节，且不改变用户程序 stdout 输出。
    /// </summary>
    public class CocoaBrandingArtifactTests
    {
        [Fact]
        public void Logo_IsFixedSixLineAsciiBlock()
        {
            var lines = CocoaBranding.Logo.Split('\n');
            Assert.Equal(7, lines.Length); // 6 logo lines + trailing empty
            Assert.Equal(string.Empty, lines[6]);
            Assert.All(lines.Take(6), line => Assert.Equal(68, line.Length));
            Assert.Equal(414, CocoaBranding.Logo.Length);
            Assert.Equal(414, CocoaBranding.GetLogoBytes().Length);
            Assert.Equal(" _______", lines[0].Substring(0, 8));
            Assert.StartsWith("|_______|", lines[5]);
            Assert.Contains("Cocoa", "Cocoa " + CocoaBranding.Version);

            var header = CocoaBranding.CommentBlock;
            Assert.Equal(6, header.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.All(header.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => Assert.StartsWith("// ", line));
            Assert.EndsWith("\n\n", CocoaBranding.SourceHeader);
        }

        [Fact]
        public void ManagedPe_EmbedsCocoaLogoStream_AndStaysReadable()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-branding-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var dll = Path.Combine(dir, "brand.dll");
                var compilation = Compilation.Create(SyntaxTree.Parse("function Main(): i32 { return 42 }"));
                var diagnostics = compilation.Emit(
                    "brand",
                    new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location },
                    dll,
                    IlTarget.Parse("net9.0"),
                    emitLibrary: true);
                Assert.False(diagnostics.HasErrors(), string.Join("\n", diagnostics.Select(d => d.Message)));

                var bytes = File.ReadAllBytes(dll);
                Assert.Contains(CocoaBranding.MetadataStreamName, Encoding.ASCII.GetString(bytes));
                Assert.True(ContainsSequence(bytes, CocoaBranding.GetLogoBytes()), "managed PE missing logo bytes");

                using var pe = new PEReader(File.OpenRead(dll));
                var md = pe.GetMetadataReader();
                Assert.NotEmpty(md.TypeDefinitions);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void NativePe_EmbedsLogoInCocoaMetadataSection()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-branding-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var exe = Path.Combine(dir, "brand.exe");
                var compilation = Compilation.Create(SyntaxTree.Parse("function Main(): i32 { return 0 }"));
                var diagnostics = compilation.EmitNative("brand", exe, new TargetPlatform(TargetOS.Windows, Architecture.X64));
                Assert.False(diagnostics.HasErrors(), string.Join("\n", diagnostics.Select(d => d.Message)));

                var cocoa = ExtractPeSection(File.ReadAllBytes(exe), ".cocoa");
                Assert.NotEmpty(cocoa);
                Assert.Contains(CocoaBranding.MetadataStreamName, Encoding.ASCII.GetString(cocoa));
                Assert.True(ContainsSequence(cocoa, CocoaBranding.GetLogoBytes()), "native .cocoa missing logo bytes");
                var model = new CocoaMetadataReader(cocoa).Read();
                Assert.NotNull(model);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void LinuxElf_EmbedsLogoInCocoaMetadataSection()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-branding-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var elf = Path.Combine(dir, "brand.elf");
                var compilation = Compilation.Create(SyntaxTree.Parse("function Main(): i32 { return 0 }"));
                var diagnostics = compilation.EmitNative("brand", elf, new TargetPlatform(TargetOS.Linux, Architecture.X64));
                Assert.False(diagnostics.HasErrors(), string.Join("\n", diagnostics.Select(d => d.Message)));

                var cocoa = ExtractElfSection(File.ReadAllBytes(elf), ".cocoa");
                Assert.NotEmpty(cocoa);
                Assert.Contains(CocoaBranding.MetadataStreamName, Encoding.ASCII.GetString(cocoa));
                Assert.True(ContainsSequence(cocoa, CocoaBranding.GetLogoBytes()), "ELF .cocoa missing logo bytes");
                var model = new CocoaMetadataReader(cocoa).Read();
                Assert.NotNull(model);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void Coa_EmbedsBrandingNode_AndRoundTrips()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-branding-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var coaPath = Path.Combine(dir, "brand.coa");
                var compilation = Compilation.Create(SyntaxTree.Parse("namespace Brand\n{\n    function Add(a: i32, b: i32): i32\n    {\n        return a + b\n    }\n}\n"));
                var diagnostics = compilation.EmitCoa("brand", coaPath);
                Assert.False(diagnostics.HasErrors(), string.Join("\n", diagnostics.Select(d => d.Message)));

                var text = File.ReadAllText(coaPath);
                Assert.Contains("(branding ", text);
                Assert.NotNull(CoaSerializer.Read(text));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        private static bool ContainsSequence(byte[] haystack, byte[] needle)
        {
            if (needle.Length == 0) return true;
            for (var i = 0; i + needle.Length <= haystack.Length; i++)
            {
                var match = true;
                for (var j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }

                if (match) return true;
            }

            return false;
        }

        private static byte[] ExtractPeSection(byte[] image, string wantedName)
        {
            var peOffset = BitConverter.ToInt32(image, 0x3C);
            var numSections = BitConverter.ToInt16(image, peOffset + 6);
            var optSize = BitConverter.ToInt16(image, peOffset + 20);
            var sectionTable = peOffset + 24 + optSize;
            for (var i = 0; i < numSections; i++)
            {
                var st = sectionTable + i * 40;
                var name = Encoding.ASCII.GetString(image, st, 8).TrimEnd('\0');
                if (name != wantedName) continue;
                var rawSize = BitConverter.ToInt32(image, st + 16);
                var rawPtr = BitConverter.ToInt32(image, st + 20);
                var raw = new byte[rawSize];
                Array.Copy(image, rawPtr, raw, 0, rawSize);
                return raw;
            }

            return Array.Empty<byte>();
        }

        private static byte[] ExtractElfSection(byte[] image, string wantedName)
        {
            if (image.Length < 0x40 || image[0] != 0x7F || image[1] != (byte)'E' || image[2] != (byte)'L' || image[3] != (byte)'F')
                return Array.Empty<byte>();

            var shoff = BitConverter.ToInt64(image, 0x28);
            var shentsize = BitConverter.ToInt16(image, 0x3A);
            var shnum = BitConverter.ToInt16(image, 0x3C);
            var shstrndx = BitConverter.ToInt16(image, 0x3E);
            if (shentsize != 64 || shoff <= 0 || shnum <= 0 || shoff + (long)shnum * 64 > image.Length)
                return Array.Empty<byte>();

            var strBase = (int)(shoff + (long)shstrndx * 64);
            var strOffset = BitConverter.ToInt64(image, strBase + 0x18);
            var strSize = BitConverter.ToInt64(image, strBase + 0x20);
            if (strOffset < 0 || strSize < 0 || strOffset + strSize > image.Length)
                return Array.Empty<byte>();

            for (var i = 0; i < shnum; i++)
            {
                var baseOffset = (int)(shoff + (long)i * 64);
                var nameOffset = BitConverter.ToInt32(image, baseOffset);
                if (nameOffset <= 0 || nameOffset >= strSize) continue;
                var nameStart = (int)strOffset + nameOffset;
                var nameEnd = nameStart;
                while (nameEnd < image.Length && image[nameEnd] != 0) nameEnd++;
                var name = Encoding.ASCII.GetString(image, nameStart, nameEnd - nameStart);
                if (name != wantedName) continue;

                var secOffset = BitConverter.ToInt64(image, baseOffset + 0x18);
                var secSize = BitConverter.ToInt64(image, baseOffset + 0x20);
                if (secSize <= 0 || secOffset < 0 || secOffset + secSize > image.Length)
                    return Array.Empty<byte>();
                var raw = new byte[secSize];
                Array.Copy(image, (int)secOffset, raw, 0, raw.Length);
                return raw;
            }

            return Array.Empty<byte>();
        }
    }
}
