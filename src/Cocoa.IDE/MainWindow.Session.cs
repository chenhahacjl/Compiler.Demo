using Avalonia.Interactivity;
using Cocoa.IDE.Models;
using Cocoa.IDE.Services;

namespace Cocoa.IDE;

// R9.28：编辑器会话保存/恢复（解决方案路径 + 标签组/标签顺序/预览状态/光标位置）。
public partial class MainWindow
{
    private EditorSessionState CaptureEditorSession()
    {
        var solutionPath = ViewModel.SolutionTree.CurrentSolution?.FilePath
                           ?? ViewModel.SolutionTree.CurrentProject?.FilePath;
        return ViewModel.EditorTabs.CaptureSession(solutionPath);
    }

    private void SaveEditorSession()
    {
        SettingsService.Current.Settings.EditorSession = CaptureEditorSession();
        SettingsService.Current.Save();
    }

    /// <summary>
    /// 启动时尝试恢复上次会话：先重开仍存在的解决方案/项目，再按组恢复标签页，
    /// 跳过缺失文件并重建诊断。返回是否恢复了任何会话内容。
    /// </summary>
    private bool TryRestoreEditorSession()
    {
        var session = SettingsService.Current.Settings.EditorSession;
        if (session == null) return false;

        var restoredSolution = false;
        if (!string.IsNullOrWhiteSpace(session.SolutionPath) && File.Exists(session.SolutionPath))
        {
            ViewModel.OpenSolution(session.SolutionPath!);
            restoredSolution = true;
        }

        var restoredTabs = ViewModel.EditorTabs.RestoreSession(session);
        if (restoredTabs > 0)
        {
            ViewModel.ReanalyzeRestoredTabs();
            ViewModel.StatusBar.StatusText = $"已恢复上次会话（{restoredTabs} 个标签）";
        }
        return restoredTabs > 0 || restoredSolution;
    }

    private void OnSplitTabGroupClick(object? sender, RoutedEventArgs e)
    {
        var group = ViewModel.EditorTabs.SplitActiveTabToNewGroup();
        ViewModel.StatusBar.StatusText = $"已拆分到{group.Title}";
    }

    private void OnNextTabGroupClick(object? sender, RoutedEventArgs e)
    {
        var groups = ViewModel.EditorTabs.Groups;
        if (groups.Count <= 1)
        {
            ViewModel.StatusBar.StatusText = "当前只有一个标签组";
            return;
        }
        var index = groups.IndexOf(ViewModel.EditorTabs.ActiveGroup!);
        ViewModel.EditorTabs.ActivateGroup(groups[(index + 1) % groups.Count]);
    }
}
