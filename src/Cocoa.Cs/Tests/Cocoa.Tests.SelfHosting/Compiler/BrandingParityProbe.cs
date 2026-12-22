using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    /// <summary>
    /// 锁定 Co 侧 Logo/版本/生成源码头与 C# CocoaBranding 逐字节一致，防止两套常量漂移。
    /// </summary>
    public class BrandingParityProbe
    {
        [Fact]
        public void CoBranding_MatchesCSharp_ByteForByte()
        {
            var root = RepoRoot();
            var files = new[]
            {
                Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler", "CodeGen", "CocoaBranding.co"),
                Path.Combine(root, "src", "Cocoa.Co", "Cocoa.Compiler", "Format", "CoaBranding.co"),
            };

            var driver =
                "using System\n" +
                "using Cocoa\n" +
                "using Cocoa.CoaFormat\n" +
                "function Main(): i32\n" +
                "{\n" +
                "    Console.Write(\"V:\" + CocoaBranding.Version() + \"\\n\")\n" +
                "    Console.Write(\"L1:\" + CocoaBranding.Logo())\n" +
                "    Console.Write(\"H:\" + CocoaBranding.SourceHeader())\n" +
                "    Console.Write(\"EQ:\" + (CocoaBranding.Logo() == CoaBranding.Logo()).ToString() + \"\\n\")\n" +
                "    return 0\n" +
                "}\n";

            var trees = files.Select(f => SyntaxTree.Parse(File.ReadAllText(f))).ToList();
            trees.Add(SyntaxTree.Parse(driver));

            var original = Console.Out;
            string output;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);
                var compilation = Compilation.Create(
                    "Main",
                    new[] { typeof(object).Assembly.Location, typeof(Console).Assembly.Location },
                    trees.ToArray());
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.False(result.Diagnostics.HasErrors(),
                    string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
                output = writer.ToString().Replace("\r\n", "\n");
            }
            finally
            {
                Console.SetOut(original);
            }

            var expected =
                "V:" + CocoaBranding.Version + "\n" +
                "L1:" + CocoaBranding.Logo +
                "H:" + CocoaBranding.SourceHeader +
                "EQ:True\n";
            Assert.Equal(expected, output);
        }

        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "String.co")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return dir!;
        }
    }
}
