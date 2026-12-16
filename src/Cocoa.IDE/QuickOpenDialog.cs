using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Cocoa.IDE.Services;

namespace Cocoa.IDE;

/// <summary>快速打开（Ctrl+P）：按文件名/路径模糊筛选项目文件，回车或双击打开。</summary>
public sealed class QuickOpenDialog : Window
{
    private readonly TextBox _query;
    private readonly ListBox _list;
    private readonly List<string> _files;
    private readonly string? _baseDirectory;
    private readonly IReadOnlyList<string>? _recentPaths;
    private IReadOnlyList<QuickOpenMatch> _matches = Array.Empty<QuickOpenMatch>();

    public QuickOpenDialog(
        IReadOnlyList<string> files,
        string? baseDirectory,
        IReadOnlyList<string>? recentPaths = null)
    {
        _files = files.ToList();
        _baseDirectory = baseDirectory;
        _recentPaths = recentPaths;

        Title = "快速打开 / 最近切换";
        Width = 620;
        Height = 440;
        MinWidth = 460;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");

        var root = new DockPanel { Margin = new Thickness(IdeMetrics.DialogPadding) };

        _query = new TextBox
        {
            Watermark = "输入文件名/路径片段（空查询显示最近打开；支持子序列匹配，Enter 打开，Esc 取消）",
            Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(_query, Dock.Top);
        root.Children.Add(_query);

        _list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
        };
        root.Children.Add(new Border
        {
            Background = ThemeBrushes.Brush("PanelBrush"),
            BorderBrush = ThemeBrushes.Brush("SeparatorBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = _list,
        });
        Content = root;

        _query.TextChanged += (_, _) => Refresh();
        _query.KeyDown += OnQueryKeyDown;
        _list.DoubleTapped += (_, _) => Accept();

        Refresh();
        _query.AttachedToVisualTree += (_, _) => _query.Focus();
    }

    private void Refresh()
    {
        _matches = QuickOpenService.Filter(_files, _query.Text, _baseDirectory, 100, _recentPaths);
        _list.ItemsSource = _matches.Select(m => m.DisplayPath).ToList();
        if (_matches.Count > 0)
            _list.SelectedIndex = 0;
    }

    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                if (_matches.Count > 0)
                    _list.SelectedIndex = Math.Min(_matches.Count - 1, Math.Max(0, _list.SelectedIndex) + 1);
                e.Handled = true;
                break;
            case Key.Up:
                if (_matches.Count > 0)
                    _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
                e.Handled = true;
                break;
            case Key.Enter:
                Accept();
                e.Handled = true;
                break;
            case Key.Escape:
                Close(null);
                e.Handled = true;
                break;
        }
    }

    private void Accept()
    {
        var index = _list.SelectedIndex;
        if (index < 0 || index >= _matches.Count) index = 0;
        if (_matches.Count == 0) return;
        Close(_matches[index].FilePath);
    }
}

/// <summary>从当前解决方案的项目中选择一个项目（用于“添加项目引用…”）。</summary>
public sealed class ProjectPickerDialog : Window
{
    private readonly ListBox _list;

    public ProjectPickerDialog(IReadOnlyList<(string Label, string Path)> projects)
    {
        Title = "添加项目引用";
        Width = 460;
        Height = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");
        var root = new DockPanel { Margin = new Thickness(IdeMetrics.DialogPadding) };

        var header = new TextBlock
        {
            Text = "选择要引用的类库/程序集项目：",
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("TextBrush"),
            Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        _list = new ListBox
        {
            ItemsSource = projects.Select(p => p.Label).ToList(),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
        };
        if (projects.Count > 0) _list.SelectedIndex = 0;
        root.Children.Add(new Border
        {
            Background = ThemeBrushes.Brush("PanelBrush"),
            BorderBrush = ThemeBrushes.Brush("SeparatorBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = _list,
        });

        void Accept()
        {
            var index = _list.SelectedIndex;
            if (index >= 0 && index < projects.Count)
                Close(projects[index].Path);
        }

        var ok = new Button { Content = "确定", MinWidth = IdeMetrics.DialogButtonMinWidth, IsDefault = true };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "取消", MinWidth = IdeMetrics.DialogButtonMinWidth, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        _list.DoubleTapped += (_, _) => Accept();

        Content = root;
    }
}
