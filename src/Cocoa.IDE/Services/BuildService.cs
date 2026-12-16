using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using Cocoa.Build;
using Cocoa.IDE.ViewModels;

namespace Cocoa.IDE.Services;

/// <summary>F6 构建 + F5 运行。<see cref="ProjectBuilder"/>/<see cref="SolutionBuilder"/> 用
/// <see cref="TextWriter"/> 输出消息。诊断行格式：<c>file(line,col,line2,col2): [error:|warning:] message</c>
/// （位置均为 1-based；C3 起带位置诊断由编译器补 <c>error:</c>/<c>warning:</c> 前缀，据此区分严重性，
/// 缺前缀时按错误处理以保证旧格式跳转可用）。构建级 <c>error:</c>/<c>warning:</c> 行另行计数。</summary>
public sealed class BuildService
{
    private static readonly Regex DiagRegex =
        new(@"^(?<file>.+?)\((?<sl>\d+),(?<sc>\d+),(?<el>\d+),(?<ec>\d+)\): (?:(?<sev>error|warning): )?(?<msg>.+)$",
            RegexOptions.Compiled);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Process? _runningProcess;

    /// <summary>(success, errors, warnings) — UI 线程触发</summary>
    public event Action<bool, int, int>? BuildFinished;

    /// <summary>(exitCode) — 运行结束（UI 线程触发）</summary>
    public event Action<int>? RunFinished;

    /// <summary>原始输出行 — UI 线程触发</summary>
    public event Action<string>? OutputLine;

    /// <summary>(file, line, col, message, isError) 定位诊断 — UI 线程触发</summary>
    public event Action<string, int, int, string, bool>? ErrorReported;

    public async Task<bool> BuildProjectAsync(CocoaProjectFile project, bool noIncremental = false,
        ProjectConfiguration? configuration = null)
    {
        return await RunCoreAsync(w => ProjectBuilder.Build(project, new ProjectBuildOptions
        {
            NoIncremental = noIncremental,
            ConfigurationOverride = configuration,
        }, w).Success);
    }

    public async Task<bool> BuildSolutionAsync(CocoaSolutionFile solution, bool noIncremental = false,
        ProjectConfiguration? configuration = null)
    {
        return await RunCoreAsync(w => SolutionBuilder.Build(solution, new ProjectBuildOptions
        {
            NoIncremental = noIncremental,
            ConfigurationOverride = configuration,
        }, w));
    }

    public async Task<bool> RunAsync(CocoaProjectFile project, ProjectConfiguration? configuration = null,
        string? arguments = null)
    {
        var effectiveConfiguration = configuration ?? project.Configuration;
        var built = await BuildProjectAsync(project, configuration: effectiveConfiguration);
        if (!built) return false;

        var exePath = ProjectLaunchHelper.GetExecutablePath(project, effectiveConfiguration);
        if (!File.Exists(exePath))
        {
            // 构建已通过 BuildFinished 汇报结果；此处仅报告缺少产物，不再重复触发
            Dispatcher.UIThread.Post(() => OutputLine?.Invoke($"error: executable '{exePath}' was not produced by the build"));
            return false;
        }

        var workingDir = Path.GetDirectoryName(exePath) ?? project.Directory;
        var extraArguments = arguments?.Trim() ?? "";

        return await Task.Run(() =>
        {
            // F13：以独立控制台窗口运行（不重定向 stdin/out/err），程序自身的输入输出在 OS 控制台可用
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                CreateNoWindow = false,
                WorkingDirectory = workingDir,
                Arguments = extraArguments,
            };

            Process? proc = null;
            try
            {
                proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.Start();
                _runningProcess = proc;

                var pid = proc.Id;
                Dispatcher.UIThread.Post(() =>
                    OutputLine?.Invoke($"程序已在独立窗口启动（PID {pid}），退出后将在此显示退出代码。"));

                proc.WaitForExit();
                var exitCode = proc.ExitCode;
                Dispatcher.UIThread.Post(() =>
                {
                    OutputLine?.Invoke($"程序已退出，退出代码 {exitCode}。");
                    RunFinished?.Invoke(exitCode);
                });
                return exitCode == 0;
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() => OutputLine?.Invoke($"error: failed to launch '{exePath}': {ex.Message}"));
                return false;
            }
            finally
            {
                _runningProcess = null;
                proc?.Dispose();
            }
        });
    }

    /// <summary>终止当前正在运行的程序（若有）。</summary>
    public void Stop()
    {
        var proc = _runningProcess;
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // 进程可能已退出，忽略
        }
    }

    private async Task<bool> RunCoreAsync(Func<TextWriter, bool> build)
    {
        await _gate.WaitAsync();
        var errors = 0;
        var warnings = 0;

        try
        {
            return await Task.Run(() =>
            {
                using var writer = new SinkTextWriter(line =>
                {
                    var (file, sl, sc, msg, diagIsError) = ParseDiagLine(line);
                    bool? isError = null;
                    if (file != null)
                    {
                        isError = diagIsError;
                    }
                    else if (line.StartsWith("error:", StringComparison.Ordinal))
                    {
                        isError = true;
                    }
                    else if (line.StartsWith("warning:", StringComparison.Ordinal))
                    {
                        isError = false;
                    }

                    if (isError == true) errors++;
                    else if (isError == false) warnings++;

                    var capturedFile = file;
                    var capturedSl = sl;
                    var capturedSc = sc;
                    var capturedMsg = msg ?? "";
                    var capturedIsError = diagIsError;

                    Dispatcher.UIThread.Post(() =>
                    {
                        OutputLine?.Invoke(line);
                        if (capturedFile != null)
                            ErrorReported?.Invoke(capturedFile, capturedSl, capturedSc, capturedMsg, capturedIsError);
                    });
                });

                var ok = build(writer);

                Dispatcher.UIThread.Post(() => BuildFinished?.Invoke(ok, errors, warnings));
                return ok;
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    private static (string? file, int line, int col, string? msg, bool isError) ParseDiagLine(string line)
    {
        var m = DiagRegex.Match(line);
        if (!m.Success) return (null, 0, 0, null, true);
        return (
            m.Groups["file"].Value,
            int.Parse(m.Groups["sl"].Value),
            int.Parse(m.Groups["sc"].Value),
            m.Groups["msg"].Value,
            !string.Equals(m.Groups["sev"].Value, "warning", StringComparison.Ordinal)
        );
    }
}

/// <summary>把后台构建的 <see cref="TextWriter"/> 输出按行转发到回调。</summary>
public sealed class SinkTextWriter : TextWriter
{
    private readonly Action<string> _onLine;
    private readonly StringBuilder _line = new();

    public SinkTextWriter(Action<string> onLine) => _onLine = onLine;

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        if (value == '\n')
        {
            var text = _line.ToString();
            _line.Clear();
            if (text.Length > 0) _onLine(text);
        }
        else if (value != '\r')
        {
            _line.Append(value);
        }
    }

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;

        foreach (var ch in value)
            Write(ch);
    }
}