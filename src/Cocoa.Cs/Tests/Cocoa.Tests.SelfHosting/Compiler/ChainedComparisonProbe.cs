using System;
using System.Collections.Generic;
using System.IO;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class ChainedComparisonProbe
    {
        private readonly ITestOutputHelper _o;
        public ChainedComparisonProbe(ITestOutputHelper o) { _o = o; }

        // ---- C# 轨：解析 + Evaluate ----
        private object CsEval(string expr)
        {
            // 用 CreateScript + 顶层表达式语句，Evaluate 直接返回表达式值。
            var text = expr + "\n";
            var tree = SyntaxTree.Parse(text);
            var comp = Compilation.CreateScript(null, tree);
            var r = comp.Evaluate(new Dictionary<VariableSymbol, object>());
            _o.WriteLine("[CS] " + expr + " => " + r.Value + " diags=" + string.Join("|", System.Linq.Enumerable.Select(r.Diagnostics, d => d.Message)));
            return r.Value!;
        }

        // ---- Co 轨：自举编译器端到端 ----
        private int CoRun(string body)
        {
            var src = "function Main(): i32\n{\n" + body + "\n}\n";
            var hex = SelfHostedEndToEndTests.RunSelfDriver(src);
            _o.WriteLine("[CO] hex=" + hex.Substring(0, Math.Min(30, hex.Length)));
            if (hex.StartsWith("ERR:")) { _o.WriteLine(hex.Substring(0, Math.Min(240, hex.Length))); return -999; }
            var dir = Path.Combine(Path.GetTempPath(), "cocoa-chaincmp", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var dll = Path.Combine(dir, "C.dll");
            File.WriteAllBytes(dll, SelfHostedEndToEndTests.HexToBytes(hex));
            File.WriteAllText(Path.Combine(dir, "C.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net9.0\",\"framework\":{\"name\":\"Microsoft.NETCore.App\",\"version\":\"9.0.0\"}}}");
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var err = proc.StandardError.ReadToEnd(); proc.WaitForExit(60000);
            _o.WriteLine("[CO] exit=" + proc.ExitCode + " err=" + err.Trim().Substring(0, Math.Min(200, err.Trim().Length)));
            return proc.ExitCode;
        }

        [Fact]
        public void CsTrack_ChainedComparison()
        {
            Assert.Equal(true, CsEval("10 < 50 && 50 < 100"));   // 基线：显式 &&
            Assert.Equal(true, CsEval("10 < 50 < 100"));        // 链式
            Assert.Equal(false, CsEval("100 < 50 < 200"));      // false
            Assert.Equal(true, CsEval("1 <= 50 <= 99"));        // <= 链
            Assert.Equal(true, CsEval("10 < 50 < 100 < 200")); // 四项链
        }

        [Fact]
        public void CoTrack_ChainedComparison()
        {
            Assert.Equal(1, CoRun("    let a = 50\n    if 10 < a < 100 { return 1 }\n    return 0\n"));
            Assert.Equal(0, CoRun("    let a = 50\n    if 100 < a < 200 { return 1 }\n    return 0\n"));
            Assert.Equal(1, CoRun("    let a = 50\n    if 1 <= a <= 99 { return 1 }\n    return 0\n"));
            Assert.Equal(1, CoRun("    if 10 < 50 < 100 < 200 { return 1 }\n    return 0\n"));
        }
    }
}
