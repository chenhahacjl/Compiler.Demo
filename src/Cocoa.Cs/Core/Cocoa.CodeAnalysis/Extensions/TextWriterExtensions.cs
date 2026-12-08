using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;
using Cocoa.Text;
using System.CodeDom.Compiler;
using System.Diagnostics;

namespace Cocoa.CodeAnalysis.Extensions
{
    public static class TextWriterExtensions
    {
        private static bool IsConsole(this TextWriter writer)
        {
            if (writer == Console.Out)
            {
                return !Console.IsOutputRedirected;
            }

            if (writer == Console.Error)
            {
                return !Console.IsErrorRedirected && !Console.IsOutputRedirected; // Color codes are always output to Console.Out
            }

            if (writer is IndentedTextWriter indentedTextWriter && indentedTextWriter.InnerWriter.IsConsole())
            {
                return true;
            }

            return false;
        }

        private static void SetForeground(this TextWriter writer, ConsoleColor color)
        {
            if (writer.IsConsole())
            {
                Console.ForegroundColor = color;
            }
        }

        private static void ResetColor(this TextWriter writer)
        {
            if (writer.IsConsole())
            {
                Console.ResetColor();
            }
        }

        public static void WriteKeyword(this TextWriter writer, SyntaxKind kind)
        {
            var text = SyntaxFacts.GetText(kind);

            Debug.Assert(kind.IsKeyword() && text != null);

            writer.WriteKeyword(text);
        }

        public static void WriteKeyword(this TextWriter writer, string text)
        {
            writer.SetForeground(ConsoleColor.Blue);
            writer.Write(text);
            writer.ResetColor();
        }

        public static void WriteIdentifier(this TextWriter writer, string text)
        {
            writer.SetForeground(ConsoleColor.DarkYellow);
            writer.Write(text);
            writer.ResetColor();
        }

        public static void WriteNumber(this TextWriter writer, string text)
        {
            writer.SetForeground(ConsoleColor.Cyan);
            writer.Write(text);
            writer.ResetColor();
        }

        public static void WriteString(this TextWriter writer, string text)
        {
            writer.SetForeground(ConsoleColor.Magenta);
            writer.Write(text);
            writer.ResetColor();
        }

        public static void WriteSpace(this TextWriter writer)
        {
            writer.WritePunctuation(" ");
        }

        public static void WriteComment(this TextWriter writer, string text)
        {
            writer.SetForeground(ConsoleColor.DarkGreen);
            writer.Write("// ");
            writer.Write(text);
            writer.ResetColor();
        }

        public static void WritePunctuation(this TextWriter writer, SyntaxKind kind)
        {
            var text = SyntaxFacts.GetText(kind);

            Debug.Assert(text != null);

            writer.WritePunctuation(text);
        }

        public static void WritePunctuation(this TextWriter writer, string text)
        {
            writer.SetForeground(ConsoleColor.DarkGray);
            writer.Write(text);
            writer.ResetColor();
        }

        public static void WriteDiagnostics(this TextWriter writer, IEnumerable<Diagnostic> diagnostics)
        {
            foreach (var diagnostic in diagnostics.Where(d => d.Location.Text == null))
            {
                var messageColor = diagnostic.IsWarning ? ConsoleColor.DarkYellow : ConsoleColor.DarkRed;
                writer.SetForeground(messageColor);
                writer.Write(diagnostic.Message);
                writer.ResetColor();
            }

            foreach (var diagnostic in diagnostics.Where(d => d.Location.Text != null)
                                                  .OrderBy(diag => diag.Location.FileName)
                                                  .ThenBy(diag => diag.Location.Span.Start)
                                                  .ThenBy(diag => diag.Location.Span.Length))
            {
                var text = diagnostic.Location.Text;
                var fileName = diagnostic.Location.FileName;
                var startLine = diagnostic.Location.StartLine + 1;
                var startCharacter = diagnostic.Location.StartCharacter + 1;
                var endLine = diagnostic.Location.EndLine + 1;
                var endCharacter = diagnostic.Location.EndCharacter + 1;

                var span = diagnostic.Location.Span;
                var spanStart = Math.Clamp(span.Start, 0, text.Length);
                var lineIndex = text.GetLineIndex(spanStart);
                var line = text.Lines[lineIndex];

                writer.WriteLine();

                var messageColor = diagnostic.IsWarning ? ConsoleColor.DarkYellow : ConsoleColor.DarkRed;
                writer.SetForeground(messageColor);
                writer.Write($"{fileName}({startLine},{startCharacter},{endLine},{endCharacter}): ");
                // C3：带位置的诊断补严重性前缀，便于构建输出/IDE 区分 error 与 warning
                writer.Write(diagnostic.IsWarning ? "warning: " : "error: ");
                writer.WriteLine(diagnostic);
                writer.ResetColor();

                // 诊断 span 可能跨行（如整声明节点/文档注释块）：高亮只取首行片段，
                // 否则 suffix 起点越过行尾会得到负长度并抛 ArgumentOutOfRangeException。
                var spanEnd = Math.Clamp(span.End, spanStart, text.Length);
                var highlightEnd = Math.Min(spanEnd, line.End);

                var prefixSpan = TextSpan.FromBounds(line.Start, spanStart);
                var highlightSpan = TextSpan.FromBounds(spanStart, highlightEnd);
                var suffixSpan = TextSpan.FromBounds(highlightEnd, line.End);

                var prefix = text.ToString(prefixSpan);
                var error = text.ToString(highlightSpan);
                var suffix = text.ToString(suffixSpan);

                writer.Write($"    {prefix}");

                writer.SetForeground(ConsoleColor.DarkRed);
                writer.Write(error);
                writer.ResetColor();

                writer.Write(suffix);

                writer.WriteLine();
            }

            writer.WriteLine();
        }
    }
}
