using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class CharLitProbe
    {
        private readonly ITestOutputHelper _o;
        public CharLitProbe(ITestOutputHelper o) { _o = o; }
        [Fact]
        public void Check()
        {
            // 源里含 char 字面量 '\n'，dump lexer 产出的 CharToken 的 Text
            var src = "let c = '\\n'";
            foreach (var (label, dll) in new[]
            {
                ("runner", Path.Combine(Path.GetTempPath(), "cocoa-a1d", "bf1c2f94a0104292896a80c4f20242e5", "Runner.dll")),
                ("B1", Path.Combine(Path.GetTempPath(), "B1.final.dll")),
            })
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
                var lexer = create.Invoke(null, new object[] { src })!;
                var res = "";
                for (int i = 0; i < 6; i++)
                {
                    var tok = next.Invoke(lexer, null)!;
                    var k = kindM.Invoke(tok, null)?.ToString();
                    var t = textM.Invoke(tok, null)?.ToString() ?? "";
                    var codes = string.Join(",", t.Select(c => (int)c));
                    res += $"{k}[{codes}] ";
                    if (k == "EndOfFileToken") break;
                }
                _o.WriteLine($"[{label}] {res}");
                // 回归断言：'\n' 必须被识别为单个 Char token（text='\\n'），不能拆成 Error/Identifier/Error
                if (label == "B1")
                    Assert.Contains("Char[39,92,110,39]", res);
            }
        }
    }
}
