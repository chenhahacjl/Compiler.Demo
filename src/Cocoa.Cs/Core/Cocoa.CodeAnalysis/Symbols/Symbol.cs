using System.Threading;

namespace Cocoa.CodeAnalysis.Symbols
{
    public abstract class Symbol
    {
        private static long _nextId;

        private protected Symbol(string name)
        {
            Name = name;
            Id = Interlocked.Increment(ref _nextId);
        }

        public abstract SymbolKind Kind { get; }
        public string Name { get; }

        /// <summary>进程内唯一标识（同一源码在不同 Compilation 中重建的符号实例不同）。</summary>
        public long Id { get; }

        /// <summary>6e-M24：文档注释规范化原文（由 Binder 回填；null = 无文档）。</summary>
        public string? DocumentationText { get; set; }

        public void WriteTo(TextWriter writer)
        {
            SymbolPrinter.WriteTo(this, writer);
        }

        public override string ToString()
        {
            using (var writer = new StringWriter())
            {
                WriteTo(writer);
                return writer.ToString();
            }
        }
    }
}
