using System;
using System.Collections.Generic;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeGen.Interpreter;
using Cocoa.IDE.LanguageServices;
using Cocoa.IDE.Services;
using Cocoa.IDE.ViewModels;
using Cocoa.Text;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.31 编辑器与调试器增强：
    /// 1) 编辑器：括号匹配（跳过字符串/注释）、自动缩进（回车继承/增级/拆行、`}` 自动退级）、花括号块折叠；
    /// 2) 调试器：DataTip 表达式提取与求值、异常设置（全部/按类型/基类链）、断点命中条件与计数、
    ///    日志断点（`{expr}` 插值且不暂停）。
    /// </summary>
    public class RetainedR931EditorDebuggerTests
    {
        private static Compilation CompileScript(string text, string fileName)
        {
            var tree = SyntaxTree.Parse(SourceText.From(text, fileName));
            return Compilation.CreateScript(null, tree);
        }

        [Fact]
        public void R931_BracketMatcher_MatchesPairsAndSkipsStringsComments()
        {
            var text =
                "function f(x)\n" +
                "{\n" +
                "    let a = (1 + [2, 3])\n" +
                "    // ( in comment\n" +
                "    let s = \"(\" + \"{\"\n" +
                "    return a\n" +
                "}";

            var openParen = text.IndexOf('(');
            var closeParen = text.IndexOf(')', openParen);
            var match = BracketMatcher.Find(text, openParen);
            Assert.NotNull(match);
            Assert.Equal(openParen, match!.OpenOffset);
            Assert.Equal(closeParen, match.CloseOffset);
            Assert.Equal(('(', ')'), (match.OpenChar, match.CloseChar));

            // 光标紧邻闭括号右侧也能匹配
            var afterClose = BracketMatcher.Find(text, closeParen + 1);
            Assert.NotNull(afterClose);
            Assert.Equal(openParen, afterClose!.OpenOffset);
            Assert.Equal(closeParen, afterClose.CloseOffset);

            // 方括号：光标紧邻左括号右侧
            var openBracket = text.IndexOf('[');
            var closeBracket = text.IndexOf(']', openBracket);
            var bracketMatch = BracketMatcher.Find(text, openBracket + 1);
            Assert.NotNull(bracketMatch);
            Assert.Equal(openBracket, bracketMatch!.OpenOffset);
            Assert.Equal(closeBracket, bracketMatch.CloseOffset);

            // 花括号：函数体首尾配对
            var openBrace = text.IndexOf('{');
            var closeBrace = text.LastIndexOf('}');
            var braceMatch = BracketMatcher.Find(text, closeBrace);
            Assert.NotNull(braceMatch);
            Assert.Equal(openBrace, braceMatch!.OpenOffset);
            Assert.Equal(closeBrace, braceMatch.CloseOffset);

            // 注释与字符串中的括号不参与匹配
            var commentBracket = text.IndexOf("// (") + 3;
            Assert.Equal('(', text[commentBracket]);
            Assert.Null(BracketMatcher.Find(text, commentBracket));
            var stringBracket = text.IndexOf("\"(\"") + 1;
            Assert.Equal('(', text[stringBracket]);
            Assert.Null(BracketMatcher.Find(text, stringBracket));

            // 错配 / 孤立 / 无括号 / 越界
            Assert.Null(BracketMatcher.Find("(]", 0));
            Assert.Null(BracketMatcher.Find("]", 0));
            Assert.Null(BracketMatcher.Find("var a = 1", 4));
            Assert.Null(BracketMatcher.Find("", 0));
            Assert.Null(BracketMatcher.Find(null, 0));
            Assert.Null(BracketMatcher.Find("()", -1));
            Assert.Null(BracketMatcher.Find("()", 99));
        }

        [Fact]
        public void R931_CodeIndentation_EnterIndentSplitAndClosingBraceDedent()
        {
            // 普通行回车继承当前缩进
            var text = "function f()\n{\n    var a = 1\n}";
            var caret = text.IndexOf("var a = 1") + "var a = 1".Length;
            var edit = CodeIndentation.OnEnter(text, caret, 4);
            Assert.NotNull(edit);
            Assert.Equal(caret, edit!.Value.Start);
            Assert.Equal(0, edit.Value.Length);
            Assert.Equal("\n    ", edit.Value.Replacement);
            Assert.Equal(caret + 5, edit.Value.CaretOffset);

            // 行尾 `{` 增加一级缩进
            var braceLine = "    if x {";
            var braceEdit = CodeIndentation.OnEnter(braceLine, braceLine.Length, 4);
            Assert.NotNull(braceEdit);
            Assert.Equal("\n        ", braceEdit!.Value.Replacement);

            // `{|}` 自动拆成三行，光标落在中间缩进行
            var pair = "if x {}";
            var pairCaret = pair.IndexOf('{') + 1;
            var split = CodeIndentation.OnEnter(pair, pairCaret, 4);
            Assert.NotNull(split);
            Assert.Equal(pairCaret, split!.Value.Start);
            Assert.Equal(0, split.Value.Length);
            Assert.Equal("\n    \n", split.Value.Replacement);
            Assert.Equal(pairCaret + 5, split.Value.CaretOffset);
            var applied = pair[..pairCaret] + split.Value.Replacement + pair[pairCaret..];
            Assert.Equal("if x {\n    \n}", applied);

            // `{   |}`（与右花括号间有空白）拆行时吞掉空白
            var spaced = "if x {   }";
            var spacedCaret = spaced.IndexOf('{') + 1;
            var spacedSplit = CodeIndentation.OnEnter(spaced, spacedCaret, 4);
            Assert.NotNull(spacedSplit);
            Assert.Equal(3, spacedSplit!.Value.Length);
            Assert.Equal("if x {\n    \n}", spaced[..spacedCaret] + spacedSplit.Value.Replacement + spaced[(spacedCaret + 3)..]);

            // 选中文本后回车：用新行+缩进替换选区
            var selected = "    var a = 1\n    var b = 2";
            var secondLineStart = selected.IndexOf("    var b");
            var selectionEdit = CodeIndentation.OnEnter(selected, secondLineStart, "    var b = 2".Length, 4);
            Assert.NotNull(selectionEdit);
            Assert.Equal(secondLineStart, selectionEdit!.Value.Start);
            Assert.Equal("    var b = 2".Length, selectionEdit.Value.Length);
            Assert.Equal("\n    ", selectionEdit.Value.Replacement);

            // CRLF 文档保留 CRLF
            var crlf = "    var a = 1\r\n";
            var crlfEdit = CodeIndentation.OnEnter(crlf, "    var a = 1".Length, 4);
            Assert.NotNull(crlfEdit);
            Assert.Equal("\r\n    ", crlfEdit!.Value.Replacement);
            Assert.Equal("\r\n", CodeIndentation.DetectNewLine(crlf));

            // `}` 自动退一级缩进（行首仅有空白）
            var closeText = "function f()\n{\n    ";
            var closeCaret = closeText.Length;
            var closeEdit = CodeIndentation.OnClosingBrace(closeText, closeCaret, 4);
            Assert.NotNull(closeEdit);
            Assert.Equal(closeText.IndexOf("    ", StringComparison.Ordinal), closeEdit!.Value.Start);
            Assert.Equal(4, closeEdit.Value.Length);
            Assert.Equal("}", closeEdit.Value.Replacement);
            Assert.Equal(closeEdit.Value.Start + 1, closeEdit.Value.CaretOffset);
            Assert.Equal("function f()\n{\n}", closeText[..closeEdit.Value.Start] + closeEdit.Value.Replacement);

            // 缩进不足一级 / 行首非空白 / 无可退空间：不生效
            Assert.Null(CodeIndentation.OnClosingBrace("  ", 2, 4));
            Assert.Null(CodeIndentation.OnClosingBrace("    var x", "    var x".Length, 4));
            Assert.Null(CodeIndentation.OnClosingBrace("", 0, 4));
            Assert.Null(CodeIndentation.OnClosingBrace(null, 0, 4));

            // Tab 缩进退级
            var tabText = "{\n\t";
            var tabEdit = CodeIndentation.OnClosingBrace(tabText, tabText.Length, 4);
            Assert.NotNull(tabEdit);
            Assert.Equal("}", tabEdit!.Value.Replacement);
            Assert.Equal(0, CodeIndentation.GetIndentWidth("x"));
            Assert.Equal(4, CodeIndentation.GetIndentWidth("\t"));
            Assert.Equal("  \t", CodeIndentation.GetLineIndent("  \tvar a"));
        }

        [Fact]
        public void R931_CodeFolding_ComputesMultilineBraceRegions()
        {
            var source =
                "function a()\n" +
                "{\n" +
                "    if x\n" +
                "    {\n" +
                "        return 1\n" +
                "    }\n" +
                "}\n";
            var regions = CodeFolding.Compute(source);
            Assert.Equal(2, regions.Count);

            var outer = regions[0];
            Assert.Equal(2, outer.StartLine);
            Assert.Equal(7, outer.EndLine);
            Assert.Equal('{', source[outer.StartOffset]);
            Assert.Equal('}', source[outer.EndOffset - 1]);

            var inner = regions[1];
            Assert.Equal(4, inner.StartLine);
            Assert.Equal(6, inner.EndLine);
            Assert.True(inner.StartOffset > outer.StartOffset);
            Assert.True(inner.EndOffset < outer.EndOffset);
            Assert.Contains("…", outer.Name);

            // 同一行 `{ ... }` 不折叠
            Assert.Empty(CodeFolding.Compute("if x { return 1 }"));
            // 字符串/注释中的花括号被忽略
            Assert.Empty(CodeFolding.Compute("var s = \"{\"\n// {\nvar t = \"}\"\n"));
            // 未闭合花括号不产生折叠
            Assert.Empty(CodeFolding.Compute("function f()\n{\n    return 1\n"));
            // 孤立闭花括号 + 未闭合开括号不产生折叠
            Assert.Empty(CodeFolding.Compute("}\n{"));
            Assert.Empty(CodeFolding.Compute(""));
            Assert.Empty(CodeFolding.Compute(null));
        }

        [Fact]
        public void R931_DebugDataTip_ExtractsMemberChainAndEvaluates()
        {
            var text = "let total = user.Name.Length + 1";
            Assert.Equal("user.Name.Length", DebugDataTip.FindExpression(text, text.IndexOf("Name", StringComparison.Ordinal)));
            Assert.Equal("user.Name.Length", DebugDataTip.FindExpression(text, text.IndexOf("user", StringComparison.Ordinal) + 1));
            Assert.Equal("total", DebugDataTip.FindExpression(text, text.IndexOf("total", StringComparison.Ordinal)));
            Assert.Null(DebugDataTip.FindExpression(text, text.IndexOf('+')));
            Assert.Null(DebugDataTip.FindExpression(text, text.IndexOf('1')));
            Assert.Null(DebugDataTip.FindExpression(text, text.IndexOf("let", StringComparison.Ordinal) + 1));
            Assert.Null(DebugDataTip.FindExpression("", 0));
            Assert.Null(DebugDataTip.FindExpression(null, 0));
            Assert.Null(DebugDataTip.FindExpression(text, -1));
            Assert.Null(DebugDataTip.FindExpression(text, 999));
            Assert.Equal("b", DebugDataTip.FindExpression("a . b", 4));
            Assert.Equal("a", DebugDataTip.FindExpression("a.", 0));

            var locals = new List<LocalVariable>
            {
                new("name", "string", "cocoa"),
                new("count", "int", 3),
            };
            var source = "let len = name.Length";
            Assert.True(DebugDataTip.TryBuild(source, source.IndexOf("name", StringComparison.Ordinal), locals, out var tip));
            Assert.Equal("name.Length = 5", tip);
            Assert.True(DebugDataTip.TryBuild("count + 1", 1, locals, out tip));
            Assert.Equal("count = 3", tip);
            Assert.False(DebugDataTip.TryBuild("missing + 1", 1, locals, out _));
            Assert.False(DebugDataTip.TryBuild("count + 1", 8, locals, out _));
            Assert.Equal("flag = true", DebugDataTip.Format("flag", true));
            Assert.Equal("x = \"a\\\"b\"", DebugDataTip.Format("x", "a\"b"));
        }

        [Fact]
        public void R931_DebugExceptionSettings_AllTypesBaseChainAndClone()
        {
            var settings = new DebuggerExceptionSettings();
            Assert.False(settings.ShouldBreak(new DivideByZeroException()));
            Assert.False(settings.ShouldBreak(new ArgumentException()));

            settings.BreakOnAllExceptions = true;
            Assert.True(settings.ShouldBreak(new ArgumentException()));
            settings.BreakOnAllExceptions = false;

            Assert.True(settings.SetTypeEnabled("DivideByZeroException", true));
            Assert.False(settings.SetTypeEnabled("DivideByZeroException", true));
            Assert.True(settings.IsEnabled("dividebyzeroexception"));
            Assert.True(settings.ShouldBreak(new DivideByZeroException()));
            Assert.False(settings.ShouldBreak(new ArgumentException()));

            // 基类链匹配：启用 Exception 命中全部派生异常
            settings.ClearTypes();
            settings.Enable("Exception");
            Assert.True(settings.ShouldBreak(new InvalidOperationException()));
            Assert.True(settings.ShouldBreak(new DivideByZeroException()));

            // 全名匹配
            settings.ClearTypes();
            Assert.True(settings.Enable("System.DivideByZeroException"));
            Assert.True(settings.ShouldBreak(new DivideByZeroException()));
            Assert.False(settings.ShouldBreak(new InvalidOperationException()));
            Assert.False(settings.Enable(""));
            Assert.False(settings.Enable("   "));

            var clone = settings.Clone();
            Assert.True(clone.IsEnabled("System.DivideByZeroException"));
            Assert.False(clone.BreakOnAllExceptions);
            clone.BreakOnAllExceptions = true;
            Assert.True(clone.ShouldBreak(new FormatException()));
            Assert.False(settings.ShouldBreak(new FormatException()));

            var other = new DebuggerExceptionSettings();
            other.SetTypeEnabled("FormatException", true);
            settings.CopyFrom(other);
            Assert.True(settings.IsEnabled("FormatException"));
            Assert.Equal(new[] { "FormatException" }, settings.BreakOnTypes.ToArray());
            settings.CopyFrom(null);
            Assert.True(settings.IsEnabled("FormatException"));
            Assert.Contains("DivideByZeroException", DebuggerExceptionSettings.KnownExceptionTypes);
        }

        [Fact]
        public void R931_BreakpointHitCondition_ParseAndShouldBreak()
        {
            Assert.True(BreakpointHitCondition.TryParse(">= 5", out var condition, out var error));
            Assert.Null(error);
            Assert.Equal(BreakpointHitConditionKind.GreaterOrEqual, condition.Kind);
            Assert.Equal(5, condition.Count);
            Assert.False(condition.ShouldBreak(4));
            Assert.True(condition.ShouldBreak(5));
            Assert.True(condition.ShouldBreak(6));

            // 纯数字等价于 >= N
            Assert.True(BreakpointHitCondition.TryParse("5", out condition, out error));
            Assert.Null(error);
            Assert.Equal(BreakpointHitConditionKind.GreaterOrEqual, condition.Kind);
            Assert.Equal(5, condition.Count);

            Assert.True(BreakpointHitCondition.TryParse("== 3", out condition, out error));
            Assert.Equal(BreakpointHitConditionKind.Equal, condition.Kind);
            Assert.False(condition.ShouldBreak(2));
            Assert.True(condition.ShouldBreak(3));
            Assert.False(condition.ShouldBreak(4));

            Assert.True(BreakpointHitCondition.TryParse("= 2", out condition, out error));
            Assert.Equal(BreakpointHitConditionKind.Equal, condition.Kind);
            Assert.Equal(2, condition.Count);

            Assert.True(BreakpointHitCondition.TryParse("% 2", out condition, out error));
            Assert.Equal(BreakpointHitConditionKind.Multiple, condition.Kind);
            Assert.False(condition.ShouldBreak(1));
            Assert.True(condition.ShouldBreak(2));
            Assert.False(condition.ShouldBreak(3));
            Assert.True(condition.ShouldBreak(4));

            Assert.False(BreakpointHitCondition.TryParse("", out _, out error));
            Assert.NotNull(error);
            Assert.False(BreakpointHitCondition.TryParse(null, out _, out error));
            Assert.NotNull(error);
            Assert.False(BreakpointHitCondition.TryParse(">= 0", out _, out error));
            Assert.NotNull(error);
            Assert.False(BreakpointHitCondition.TryParse("% -2", out _, out error));
            Assert.NotNull(error);
            Assert.False(BreakpointHitCondition.TryParse("abc", out _, out error));
            Assert.NotNull(error);

            Assert.Equal(">= 5", BreakpointHitCondition.Format(new BreakpointHitCondition(BreakpointHitConditionKind.GreaterOrEqual, 5)));
            Assert.Equal("== 3", BreakpointHitCondition.Format(new BreakpointHitCondition(BreakpointHitConditionKind.Equal, 3)));
            Assert.Equal("% 2", BreakpointHitCondition.Format(new BreakpointHitCondition(BreakpointHitConditionKind.Multiple, 2)));
        }

        [Fact]
        public void R931_DebugLogFormatter_InterpolatesExpressionsAndErrors()
        {
            var locals = new List<LocalVariable>
            {
                new("i", "int", 3),
                new("name", "string", "cocoa"),
                new("flag", "bool", true),
            };

            Assert.Equal("i=3, name=\"cocoa\"", DebugLogFormatter.Format("i={i}, name={name}", locals));
            Assert.Equal("i + 1 = 4", DebugLogFormatter.Format("i + 1 = {i + 1}", locals));
            Assert.Equal("{literal} 3", DebugLogFormatter.Format("{{literal}} {i}", locals));
            Assert.Equal("", DebugLogFormatter.Format(null, locals));
            Assert.Equal("", DebugLogFormatter.Format("", locals));
            Assert.Equal("plain", DebugLogFormatter.Format("plain", locals));
            Assert.Equal("v=null", DebugLogFormatter.Format("v={null}", locals));
            Assert.Equal("{}", DebugLogFormatter.Format("{}", locals));
            Assert.Equal("unclosed {i", DebugLogFormatter.Format("unclosed {i", locals));
            Assert.Contains("错误", DebugLogFormatter.Format("x={missing}", locals));
        }

        [Fact]
        public void R931_DebuggerSession_HitCountsAndLogBreakpoints()
        {
            const string loopSource =
                "var total = 0\n" +
                "for var i = 1 to 3\n" +
                "{\n" +
                "    total = total + i\n" +
                "}\n" +
                "return total\n";

            // 命中条件 >= 2：第 1 次不暂停，第 2/3 次暂停
            var session = DebuggerSession.Create(CompileScript(loopSource, "hit.co"));
            session.SetBreakpoint("hit.co", 4, hitCondition: ">= 2");
            var hitCounts = new List<int>();
            session.BreakpointHit += (file, line, count) =>
            {
                Assert.Equal("hit.co", file);
                Assert.Equal(4, line);
                hitCounts.Add(count);
            };
            var pauses = new List<int>();
            session.Paused += reason =>
            {
                Assert.Equal(DebugPauseReason.Breakpoint, reason);
                pauses.Add(session.CallStack[0].Line);
            };
            session.Start();
            Assert.True(session.WaitForPause(TimeSpan.FromSeconds(10)), "第 2 次命中应暂停");
            Assert.Equal(new[] { 1, 2 }, hitCounts.ToArray());
            Assert.Equal(new[] { 4 }, pauses.ToArray());
            Assert.Equal(2, session.GetHitCount("hit.co", 4));

            session.Continue();
            Assert.True(session.WaitForPause(TimeSpan.FromSeconds(10)), "第 3 次命中应继续暂停");
            Assert.Equal(new[] { 1, 2, 3 }, hitCounts.ToArray());
            Assert.Equal(new[] { 4, 4 }, pauses.ToArray());
            Assert.Equal(3, session.GetHitCount("hit.co", 4));

            session.Continue();
            Assert.True(session.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(6, session.ReturnValue);
            Assert.Null(session.UnhandledException);

            // 重置命中计数后重新从 1 计数：第 3 次命中不满足 >= 2，不再暂停
            var resetSession = DebuggerSession.Create(CompileScript(loopSource, "hit.co"));
            resetSession.SetBreakpoint("hit.co", 4, hitCondition: ">= 2");
            resetSession.Start();
            Assert.True(resetSession.WaitForPause(TimeSpan.FromSeconds(10)));
            Assert.Equal(2, resetSession.GetHitCount("hit.co", 4));
            resetSession.ResetHitCount("hit.co", 4);
            Assert.Equal(0, resetSession.GetHitCount("hit.co", 4));
            resetSession.Continue();
            Assert.True(resetSession.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(6, resetSession.ReturnValue);

            // 日志断点：每次命中输出插值消息且不暂停
            var logSession = DebuggerSession.Create(CompileScript(loopSource, "log.co"));
            logSession.SetBreakpoint("log.co", 4, logMessage: "i={i}, total={total}");
            var logs = new List<string>();
            logSession.LogMessage += message => logs.Add(message);
            var logPauses = 0;
            logSession.Paused += _ => logPauses++;
            logSession.Start();
            Assert.True(logSession.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(0, logPauses);
            Assert.Equal(new[] { "i=1, total=0", "i=2, total=1", "i=3, total=3" }, logs.ToArray());
            Assert.Equal(6, logSession.ReturnValue);
            Assert.Equal(3, logSession.GetHitCount("log.co", 4));

            // 日志断点 + 命中条件：仅在满足命中条件时输出
            var filteredSession = DebuggerSession.Create(CompileScript(loopSource, "log.co"));
            filteredSession.SetBreakpoint("log.co", 4, hitCondition: "% 2", logMessage: "even i={i}");
            var filteredLogs = new List<string>();
            filteredSession.LogMessage += message => filteredLogs.Add(message);
            filteredSession.Start();
            Assert.True(filteredSession.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(new[] { "even i=2" }, filteredLogs.ToArray());
            Assert.Equal(6, filteredSession.ReturnValue);
        }

        [Fact]
        public void R931_DebuggerSession_ExceptionSettingsBreakByType()
        {
            const string source =
                "var zero = 0\n" +
                "var a = 1\n" +
                "try\n" +
                "{\n" +
                "    var b = 1 / zero\n" +
                "    a = 100\n" +
                "}\n" +
                "catch (e: Exception)\n" +
                "{\n" +
                "    a = 2\n" +
                "}\n" +
                "return a\n";

            // 仅启用 DivideByZeroException：首次异常在抛出点暂停，继续后进入 catch
            var typed = DebuggerSession.Create(CompileScript(source, "exc.co"));
            Assert.False(typed.BreakOnFirstChanceExceptions);
            typed.ExceptionSettings.Enable("DivideByZeroException");
            var typedPauses = new List<DebugPauseReason>();
            typed.Paused += reason => typedPauses.Add(reason);
            typed.Start();
            Assert.True(typed.WaitForPause(TimeSpan.FromSeconds(10)), "DivideByZeroException 应触发首次异常暂停");
            Assert.Equal(DebugPauseReason.Exception, typed.PauseReason);
            Assert.IsType<DivideByZeroException>(typed.PausedException);
            Assert.Equal(5, typed.CallStack[0].Line);
            typed.Continue();
            Assert.True(typed.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(2, typed.ReturnValue);
            Assert.Equal(new[] { DebugPauseReason.Exception }, typedPauses.ToArray());

            // 启用其他类型：不暂停
            var otherType = DebuggerSession.Create(CompileScript(source, "exc.co"));
            otherType.ExceptionSettings.Enable("ArgumentException");
            var otherPauses = 0;
            otherType.Paused += _ => otherPauses++;
            otherType.Start();
            Assert.True(otherType.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(0, otherPauses);
            Assert.Equal(2, otherType.ReturnValue);

            // 原有“所有异常”开关保持语义
            var all = DebuggerSession.Create(CompileScript(source, "exc.co"));
            all.BreakOnFirstChanceExceptions = true;
            all.Start();
            Assert.True(all.WaitForPause(TimeSpan.FromSeconds(10)));
            Assert.Equal(DebugPauseReason.Exception, all.PauseReason);
            all.Continue();
            Assert.True(all.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(2, all.ReturnValue);
        }

        [Fact]
        public void R931_DebuggerService_BreakpointOptionsExceptionSettingsAndDisplay()
        {
            var service = new DebuggerService();
            service.SetBreakpoint("a.co", 3, "i > 0", enabled: true, hitCondition: ">= 2", logMessage: "i={i}");
            var info = service.AllBreakpointInfos.Single();
            Assert.Equal(3, info.Line);
            Assert.Equal("i > 0", info.Condition);
            Assert.True(info.IsEnabled);
            Assert.Equal(">= 2", info.HitCondition);
            Assert.Equal("i={i}", info.LogMessage);
            Assert.Equal(0, info.HitCount);

            Assert.True(service.TryValidateHitCondition(">= 2", out var error));
            Assert.Null(error);
            Assert.True(service.TryValidateHitCondition("   ", out error));
            Assert.Null(error);
            Assert.False(service.TryValidateHitCondition("bad", out error));
            Assert.NotNull(error);

            Assert.True(service.SetBreakpointHitCondition("a.co", 3, "% 2"));
            Assert.Equal("% 2", service.GetBreakpointInfos("a.co").Single().HitCondition);
            Assert.True(service.SetBreakpointLogMessage("a.co", 3, "x={i}"));
            Assert.Equal("x={i}", service.GetBreakpointInfos("a.co").Single().LogMessage);
            Assert.True(service.SetBreakpointCondition("a.co", 3, null));
            Assert.Null(service.GetBreakpointInfos("a.co").Single().Condition);
            Assert.False(service.SetBreakpointHitCondition("a.co", 99, ">= 1"));
            Assert.False(service.SetBreakpointLogMessage("a.co", 99, "x"));
            Assert.False(service.ResetHitCount("a.co", 99));
            Assert.True(service.ResetHitCount("a.co", 3));
            service.ResetAllHitCounts();

            // 异常设置通过服务代理并可应用/重置
            Assert.False(service.BreakOnFirstChanceExceptions);
            service.ExceptionSettings.Enable("DivideByZeroException");
            Assert.True(service.ExceptionSettings.Clone().IsEnabled("DivideByZeroException"));
            service.ApplyExceptionSettings(new DebuggerExceptionSettings { BreakOnAllExceptions = true });
            Assert.True(service.BreakOnFirstChanceExceptions);
            Assert.Empty(service.ExceptionSettings.BreakOnTypes);
            service.BreakOnFirstChanceExceptions = false;
            Assert.False(service.ExceptionSettings.BreakOnAllExceptions);
            service.SetExceptionTypeEnabled("FormatException", true);
            Assert.True(service.ExceptionSettings.IsEnabled("FormatException"));
            service.ResetExceptionSettings();
            Assert.Empty(service.ExceptionSettings.BreakOnTypes);
            Assert.False(service.BreakOnFirstChanceExceptions);

            // 断点列表行详情展示
            var item = new BreakpointItemViewModel(new BreakpointInfo("a.co", 3, "i > 0", true, 4, ">= 2", "i={i}"));
            Assert.Equal("条件: i > 0 · 命中: >= 2 · 日志: i={i} · 已命中 4 次", item.DetailsDisplay);
            Assert.Equal("i > 0", item.ConditionDisplay);
            Assert.Equal("命中 4 次", item.HitCountDisplay);
            Assert.True(item.IsLogPoint);
            Assert.True(item.HasHitCondition);

            var plain = new BreakpointItemViewModel(new BreakpointInfo("a.co", 5, null, true));
            Assert.Equal("（无条件）", plain.DetailsDisplay);
            Assert.Equal("（无条件）", plain.ConditionDisplay);
            Assert.Equal("", plain.HitCountDisplay);
            Assert.False(plain.IsLogPoint);
        }
    }
}
