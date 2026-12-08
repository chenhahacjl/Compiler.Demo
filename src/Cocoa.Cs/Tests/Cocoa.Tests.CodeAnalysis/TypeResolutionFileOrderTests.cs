using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.Text;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// B3y 回归：非泛型类型与同名泛型模板共存时（System.Collections.IEnumerator 与
    /// System.Collections.Generic.IEnumerator&lt;T&gt;），裸名引用必须稳定命中非泛型，
    /// 不得依赖文件/声明顺序。
    /// </summary>
    public class TypeResolutionFileOrderTests
    {
        private const string GenericSource = @"
namespace System.Collections.Generic
{
    public interface IEnumerator<T>
    {
        function MoveNext(): bool
    }
}
";

        private const string NonGenericSource = @"
namespace System.Collections
{
    public interface IEnumerable
    {
        function GetEnumerator(): IEnumerator
    }

    public interface IEnumerator
    {
        function MoveNext(): bool
    }

    public interface ICollection extends IEnumerable
    {
        property Count: i32 { get; }
    }
}
";

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NonGenericType_WinsOverGenericTemplate_RegardlessOfFileOrder(bool genericFirst)
        {
            var generic = SyntaxTree.Parse(SourceText.From(GenericSource, "generic.co"));
            var nonGeneric = SyntaxTree.Parse(SourceText.From(NonGenericSource, "nonGeneric.co"));
            var trees = genericFirst ? new[] { generic, nonGeneric } : new[] { nonGeneric, generic };

            var diagnostics = Compilation.Create(trees).GetDiagnostics();

            Assert.DoesNotContain(diagnostics, d => d.IsError);
        }

        [Fact]
        public void GenericReference_StillRequiresTypeArguments()
        {
            var generic = SyntaxTree.Parse(SourceText.From(GenericSource, "generic.co"));
            var consumer = SyntaxTree.Parse(SourceText.From(@"
namespace Consumer
{
    public class C
    {
        public function M(x: IEnumerator): void { }
    }
}
", "consumer.co"));

            var diagnostics = Compilation.Create(generic, consumer).GetDiagnostics();

            Assert.Contains(diagnostics, d => d.IsError);
        }
    }
}
