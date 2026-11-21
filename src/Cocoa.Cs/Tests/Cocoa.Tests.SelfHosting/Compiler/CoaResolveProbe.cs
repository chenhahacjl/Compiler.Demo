using System;
using System.IO;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Cocoa.Tests.SelfHosting.Compiler
{
    public class CoaResolveProbe
    {
        private readonly ITestOutputHelper _o;
        public CoaResolveProbe(ITestOutputHelper o) { _o = o; }

        /// <summary>
        /// 回归：coa 泛型类型（含 System.Collections.Immutable.ImmutableArray）能作为字段类型解析。
        /// BindGlobalScope 须把 coa GlobalNamespace 树传入 binder，否则 LookupType 找不到 gcls。
        /// </summary>
        [Fact]
        public void ImmutableArrayShortNameResolves()
        {
            var root = @"E:\C# Code\Compiler.Demo";
            var coreCoa = Path.Combine(root, "src", "Cocoa.Cs", "libs", "System.Core.coa");
            var immCoa = Path.Combine(root, "src", "Cocoa.Cs", "libs", "System.Collections.Immutable.coa");

            var src =
                "using System.Collections.Immutable\n" +
                "class Holder { private field items: ImmutableArray<i32> public constructor() {} }\n" +
                "function Main(): i32 { return 42 }\n";

            var compilation = Compilation.Create(
                new[] { coreCoa, immCoa, typeof(object).Assembly.Location, typeof(Console).Assembly.Location },
                SyntaxTree.Parse(src));
            _o.WriteLine("directTryGetType=" + (compilation.GlobalNamespace.TryGetType("System.Collections.Immutable.ImmutableArray") != null));
            var result = compilation.Evaluate(new System.Collections.Generic.Dictionary<Cocoa.CodeAnalysis.Symbols.VariableSymbol, object>());
            var diags = string.Join(" | ", System.Linq.Enumerable.Select(result.Diagnostics, d => d.Message));
            _o.WriteLine("diags=" + diags.Substring(0, Math.Min(400, diags.Length)));
            Assert.False(result.Diagnostics.HasErrors(), diags);
        }
    }
}
