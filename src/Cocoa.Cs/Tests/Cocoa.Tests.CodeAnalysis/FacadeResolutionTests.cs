using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Bound;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// facade 成员路由不得被 <see cref="ExternalTypeResolver"/> 缓存的外部 BCL 类型劫持：
    /// `i32.Parse` 必须绑定到 System.Core 的 Cocoa facade 类（带函数体），否则求值器
    /// `_functions` 查不到而抛 KeyNotFoundException。回归全量测试顺序相关的偶发失败。
    /// </summary>
    public class FacadeResolutionTests
    {
        [Fact]
        public void FacadeMember_NotHijackedByCachedExternalType()
        {
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };

            // 清除可能被其它测试写入的缓存项，再污染缓存：
            // 外部解析器返回 BCL System.Int32（含 Parse 方法、无 Cocoa 绑定体）。
            var cacheField = typeof(ExternalTypeResolver).GetField("_cache", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(cacheField);
            var cache = (ConcurrentDictionary<string, NamedTypeSymbol?>)cacheField!.GetValue(null)!;
            cache.TryRemove("System.Int32", out _);

            var external = ExternalTypeResolver.TryResolve("System.Int32", references);
            Assert.NotNull(external);
            Assert.True(external!.IsExternal);
            Assert.NotEmpty(external.GetMethods("Parse"));

            var source = @"
using System
function Main(): i32
{
    Console.WriteLine(i32.Parse(""42"").ToString())
    return 0
}";
            var compilation = Compilation.Create("Main", references, SyntaxTree.Parse(source));

            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.Equal("42\n", writer.ToString().Replace("\r\n", "\n"));
            }
            catch (Exception ex)
            {
                Assert.True(false, "EX: " + ex.Message + "\nOUT:\n" + writer.ToString());
            }
            finally
            {
                Console.SetOut(original);
            }
        }
    }
}
