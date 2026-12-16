using System;
using System.Collections.Generic;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeGen.Interpreter;
using Cocoa.IDE.Services;
using Cocoa.Text;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.20 调试器深化：调用栈帧切换（各帧局部变量/监视求值）、首次异常断点、
    /// 立即窗口求值基础。
    /// </summary>
    public class RetainedR920IdeTests
    {
        private static Compilation CompileScript(string text, string fileName)
        {
            var tree = SyntaxTree.Parse(SourceText.From(text, fileName));
            return Compilation.CreateScript(null, tree);
        }

        [Fact]
        public void R920_DebuggerSession_FrameSelectionEvaluatesEachFrameLocals()
        {
            const string source =
                "function Inner(v: i32): i32\n" +
                "{\n" +
                "    let y = v + 1\n" +
                "    return y\n" +
                "}\n" +
                "\n" +
                "function Outer(x: i32): i32\n" +
                "{\n" +
                "    let z = x * 2\n" +
                "    let r = Inner(z)\n" +
                "    return r\n" +
                "}\n" +
                "\n" +
                "let result = Outer(3)\n" +
                "return result\n";

            var session = DebuggerSession.Create(CompileScript(source, "frames.co"));
            session.SetBreakpoint("frames.co", 3);

            session.Start();
            Assert.True(session.WaitForPause(TimeSpan.FromSeconds(10)), "应在 Inner 断点暂停");
            Assert.Equal(DebugPauseReason.Breakpoint, session.PauseReason);

            var frames = session.CallStack;
            Assert.True(frames.Count >= 2, $"应至少有 Inner/Outer 两帧，实际 {frames.Count}");
            Assert.Equal("Inner", frames[0].Function);
            Assert.Equal("Outer", frames[1].Function);

            // 顶帧：Inner 的形参 v = Outer 的 z = 6。
            var innerLocals = session.CurrentLocals!;
            Assert.Contains(innerLocals, l => l.Name == "v" && Equals(l.Value, 6));
            Assert.True(DebugExpressionEvaluator.TryEvaluate("v * 2", innerLocals, out var value, out var error));
            Assert.Null(error);
            Assert.Equal(12d, Convert.ToDouble(value));

            // 切换到外层帧：可看到 Outer 的形参 x / 局部变量 z，监视表达式按外层帧求值。
            var outerLocals = session.GetFrameLocals(1);
            Assert.NotNull(outerLocals);
            Assert.Contains(outerLocals!, l => l.Name == "x" && Equals(l.Value, 3));
            Assert.Contains(outerLocals!, l => l.Name == "z" && Equals(l.Value, 6));
            Assert.DoesNotContain(outerLocals!, l => l.Name == "v");
            Assert.True(DebugExpressionEvaluator.TryEvaluate("x + z * 2", outerLocals, out value, out error));
            Assert.Null(error);
            Assert.Equal(15d, Convert.ToDouble(value));

            Assert.Null(session.GetFrameLocals(-1));
            Assert.Null(session.GetFrameLocals(99));

            session.Continue();
            Assert.True(session.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Null(session.UnhandledException);
            Assert.Equal(7, session.ReturnValue);
        }

        [Fact]
        public void R920_DebuggerSession_FirstChanceExceptionPausesBeforeCatch()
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

            // 开启首次异常：在抛出点暂停（调用栈未展开），继续后正常进入 catch。
            var session = DebuggerSession.Create(CompileScript(source, "exc.co"));
            session.BreakOnFirstChanceExceptions = true;
            var pauses = new List<DebugPauseReason>();
            session.Paused += reason => pauses.Add(reason);
            session.Start();
            Assert.True(session.WaitForPause(TimeSpan.FromSeconds(10)), "应在首次异常处暂停");
            Assert.Equal(DebugPauseReason.Exception, session.PauseReason);
            Assert.Equal(DebugPauseReason.Exception, pauses.Single());
            Assert.NotNull(session.PausedException);
            Assert.IsType<DivideByZeroException>(session.PausedException);
            Assert.Equal(5, session.CallStack[0].Line);
            session.Continue();
            Assert.True(session.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Null(session.UnhandledException);
            Assert.Equal(2, session.ReturnValue);
            Assert.Single(pauses);

            // 未开启：异常被 catch 吞掉，不暂停。
            var quiet = DebuggerSession.Create(CompileScript(source, "exc.co"));
            var quietPauses = 0;
            quiet.Paused += _ => quietPauses++;
            quiet.Start();
            Assert.True(quiet.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.Equal(2, quiet.ReturnValue);
            Assert.Equal(0, quietPauses);
        }

        [Fact]
        public void R920_DebuggerSession_FirstChanceExceptionUnhandledAndServiceImmediateErrors()
        {
            const string source =
                "var zero = 0\n" +
                "var b = 1 / zero\n" +
                "return b\n";
            var session = DebuggerSession.Create(CompileScript(source, "unhandled.co"));
            session.BreakOnFirstChanceExceptions = true;
            session.Start();
            Assert.True(session.WaitForPause(TimeSpan.FromSeconds(10)));
            Assert.Equal(DebugPauseReason.Exception, session.PauseReason);
            Assert.Equal(2, session.CallStack[0].Line);
            session.Continue();
            Assert.True(session.WaitForExit(TimeSpan.FromSeconds(10)));
            Assert.IsType<DivideByZeroException>(session.UnhandledException);

            // 服务层：未暂停时立即窗口/监视求值返回明确错误；首次异常开关可配置。
            var service = new DebuggerService();
            Assert.False(service.BreakOnFirstChanceExceptions);
            service.BreakOnFirstChanceExceptions = true;
            Assert.True(service.BreakOnFirstChanceExceptions);
            Assert.Null(service.SelectedFrame);
            Assert.Null(service.SelectedFrameLocals);
            service.SelectFrame(3);
            Assert.Equal(0, service.SelectedFrameIndex);
            Assert.False(service.TryEvaluateImmediate("1 + 1", out _, out var error));
            Assert.False(string.IsNullOrEmpty(error));
        }
    }
}
