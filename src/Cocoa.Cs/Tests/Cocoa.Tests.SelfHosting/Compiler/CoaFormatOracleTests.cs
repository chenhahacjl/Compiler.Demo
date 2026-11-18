using Cocoa.CodeAnalysis.Serialization;
using System;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>S0: 验证最小 CoaFormat v1 子集（空段 + checksum）能被 C# 轨 CoaSerializer.Read 接受。</summary>
    public class CoaFormatOracleTests
    {
        private static string WithChecksum(string payload)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
            return payload + "(checksum sha256:" + hash + ")\n";
        }

        [Fact]
        public void MinimalCoA_AcceptedByCSharpReader()
        {
            // 顶层段顺序 symbols→bodies→manifest，均空；checksum 由 harness 追加。
            var payload = "(coa COCOA 1\n  (symbols)\n  (bodies)\n  (manifest (requires any))\n)\n";
            var text = WithChecksum(payload);
            var program = CoaSerializer.Read(text, "CoCompiler", ImmutableArray<CoaProgram>.Empty);
            Assert.Empty(program.Functions);
            Assert.Empty(program.Globals);
            Assert.Empty(program.Enums);
            Assert.Empty(program.Classes);
        }

        [Fact]
        public void MissingChecksum_Rejected()
        {
            var payload = "(coa COCOA 1\n  (symbols)\n)\n";
            Assert.Throws<InvalidDataException>(() => CoaSerializer.Read(payload, "X", ImmutableArray<CoaProgram>.Empty));
        }
    }
}
