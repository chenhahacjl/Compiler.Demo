using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// P2 渲染调度：Window 的失效驱动（OnDemand）+ Dispatcher 优先级队列 + DispatcherTimer。
    /// 这些状态直接影响 Application 是否出帧，用解释器验证纯逻辑，不依赖平台窗口。
    /// </summary>
    public class RetainedSchedulingTests
    {
        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "Exception.co")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return dir!;
        }

        private static string[] CoreSources()
        {
            var root = Path.Combine(RepoRoot(), "src", "Cocoa.UI");
            var files = new List<string>
            {
                Path.Combine(root, "ImTypes.co"),
                Path.Combine(root, "ImGuiID.co"),
                Path.Combine(root, "ImGuiStorage.co"),
                Path.Combine(root, "ImGuiDrawList.co"),
                Path.Combine(root, "ImGuiStyle.co"),
                Path.Combine(root, "ImGuiIO.co"),
                Path.Combine(root, "ImGuiWindow.co"),
                Path.Combine(root, "ImGui.co"),
            };
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Rendering"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Platform"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Text"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Retained"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Threading"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Controls"), "*.co"));
            return files.ToArray();
        }

        private static string Run(string harness)
        {
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(harness));
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());

            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<Cocoa.CodeAnalysis.Symbols.VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(), string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            }
            finally
            {
                Console.SetOut(original);
            }

            return writer.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        }

        private const string WindowHarness = @"
using System
using System.UI
using System.UI.Controls

function Main(): i32
{
    var w = new Window()
    var dl = new ImGuiDrawList(2048)

    // 初始：需要首帧（布局脏 + 失效）。
    Console.WriteLine(""initial:"" + w.NeedsRender().ToString())

    w.RenderTo(dl)
    w.MarkRendered()
    Console.WriteLine(""after-render:"" + w.NeedsRender().ToString())

    w.Invalidate()
    Console.WriteLine(""invalidated:"" + w.NeedsRender().ToString())

    w.MarkRendered()
    w.Content = new TextBlock()
    Console.WriteLine(""content-set:"" + w.NeedsRender().ToString())

    w.RenderTo(dl)
    w.MarkRendered()
    Console.WriteLine(""settled:"" + w.NeedsRender().ToString())

    w.RenderMode = RenderMode.Continuous
    Console.WriteLine(""continuous:"" + w.NeedsRender().ToString())

    w.RenderMode = RenderMode.OnDemand
    w.MarkRendered()
    Console.WriteLine(""on-demand:"" + w.NeedsRender().ToString())

    // 程序化外观变化（不触发布局）也必须请求重画。
    w.Content = new TextBlock()
    w.RenderTo(dl)
    w.MarkRendered()
    Console.WriteLine(""before-visual:"" + w.NeedsRender().ToString())
    let block = w.Content as TextBlock
    block.Foreground = 12345
    Console.WriteLine(""after-visual:"" + w.NeedsRender().ToString())
    return 0
}";

        [Fact]
        public void Window_Invalidation_DrivesRendering()
        {
            Assert.Equal(
                "initial:True\n" +
                "after-render:False\n" +
                "invalidated:True\n" +
                "content-set:True\n" +
                "settled:False\n" +
                "continuous:True\n" +
                "on-demand:False\n" +
                "before-visual:False\n" +
                "after-visual:True",
                Run(WindowHarness));
        }

        private const string DispatcherHarness = @"
using System
using System.UI.Threading

class Log
{
    public field Text: string

    public constructor()
    {
        Text = """"
    }
}

class Op extends IDispatcherOperation
{
    private field _log: Log
    private field _name: string

    public constructor(log: Log, name: string)
    {
        _log = log
        _name = name
    }

    public function Invoke(): void
    {
        _log.Text = _log.Text + _name
    }
}

class TimerHandler extends ITimerHandler
{
    private field _log: Log

    public constructor(log: Log)
    {
        _log = log
    }

    public function OnTick(): void
    {
        _log.Text = _log.Text + ""t""
    }
}

function Main(): i32
{
    var log = new Log()
    var d = new Dispatcher()
    d.Post(new Op(log, ""a""), i32(DispatcherPriority.Normal))
    d.Post(new Op(log, ""b""), i32(DispatcherPriority.Render))
    d.Post(new Op(log, ""c""), i32(DispatcherPriority.Normal))
    Console.WriteLine(""posted:"" + d.PendingCount.ToString())
    d.ProcessQueue()
    Console.WriteLine(""order:"" + log.Text)

    var timer = new DispatcherTimer(new TimerHandler(log))
    timer.Interval = 10
    timer.Start()
    d.AddTimer(timer)
    d.ProcessTimers(i64(0))
    d.ProcessTimers(i64(5))
    Console.WriteLine(""early:"" + log.Text)
    d.ProcessTimers(i64(10))
    Console.WriteLine(""tick1:"" + log.Text)
    d.ProcessTimers(i64(25))
    Console.WriteLine(""tick2:"" + log.Text)
    return 0
}";

        [Fact]
        public void Dispatcher_PriorityAndTimer()
        {
            Assert.Equal(
                "posted:3\n" +
                "order:bac\n" +
                "early:bac\n" +
                "tick1:bact\n" +
                "tick2:bactt",
                Run(DispatcherHarness));
        }
    }
}
