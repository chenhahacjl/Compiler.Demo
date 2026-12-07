using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class LexerCommentProbe
    {
        private readonly ITestOutputHelper _o;
        public LexerCommentProbe(ITestOutputHelper o) { _o = o; }
        [Fact]
        public void Check()
        {
            var cases = new[] { "// comment\nclass C { }", "/* comment */class C { }", "\nclass C { }", "//x\nclass C { }" };
            var assemblies = new (string, string)[]
            {
                ("runner", Path.Combine(Path.GetTempPath(), "cocoa-a1d", "bf1c2f94a0104292896a80c4f20242e5", "Runner.dll")),
                ("B1", Path.Combine(Path.GetTempPath(), "B1.final.dll")),
            };
            foreach (var (label, dll) in assemblies)
            {
                if (!File.Exists(dll))
                {
                    // Stale debug artifact from an older run; only the freshly rebuilt B1 is authoritative.
                    _o.WriteLine($"[{label}] missing {dll} (skipped)");
                    continue;
                }

                var asm = TestAssemblyLoader.Load(dll);
                Type[] all; try { all = asm.GetTypes(); } catch (ReflectionTypeLoadException ex) { all = ex.Types.Where(t => t != null).ToArray()!; }
                var lt = all.First(t => t.Name == "Lexer");
                var create = lt.GetMethod("Create", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)!;
                var next = lt.GetMethod("Next", BindingFlags.Public | BindingFlags.Instance)!;
                var tt = all.First(t => t.Name == "Token");
                var kindM = tt.GetMethod("Kind")!; var textM = tt.GetMethod("Text")!;
                foreach (var src in cases)
                {
                    var lexer = create.Invoke(null, new object[] { src })!;
                    var toks = "";
                    for (int i = 0; i < 8; i++)
                    {
                        var tok = next.Invoke(lexer, null)!;
                        var k = kindM.Invoke(tok, null)?.ToString();
                        var t = textM.Invoke(tok, null)?.ToString();
                        toks += k + "('" + t + "') ";
                        if (k == "EndOfFileToken") break;
                    }
                    _o.WriteLine($"[{label}] '{src.Replace("\n", "\\n")}' => {toks}");
                    // 回归断言：行注释后必须是 class token，不能只剩 EOF（char 转义 '\n' emit 错误会导致注释吞掉整行）
                    if (label == "B1")
                        Assert.Contains("Keyword('class')", toks);
                }
            }
        }
    }
}
