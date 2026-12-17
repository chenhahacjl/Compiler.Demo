using System.Diagnostics;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Cocoa.IDE.Services;
using Cocoa.IDE.Toolbar;
using Cocoa.IDE.ViewModels;

namespace Cocoa.IDE;

// R9.26：可扩展主工具栏（模型驱动；支持自定义显隐/顺序、运行期注册扩展项与外部工具命令）。
public partial class MainWindow : Window
{
    private ToolbarModel _toolbarModel = null!;
    private readonly Dictionary<string, Action> _toolbarCommandHandlers = new(StringComparer.OrdinalIgnoreCase);
    private ComboBox? _toolbarConfigCombo;
    private bool _syncingToolbarConfig;
    private ContextMenu? _toolbarMenu;

    /// <summary>R9.26：创建工具栏模型并恢复上次显隐/顺序；订阅变化以重建控件并保存。</summary>
    private void SetupToolbar()
    {
        _toolbarModel = new ToolbarModel(ToolbarDefaults.CreateBuiltIns(), SettingsService.Current.Settings.Toolbar);
        _toolbarModel.Changed += OnToolbarChanged;

        _toolbarMenu = new ContextMenu();
        _toolbarMenu.Opening += (_, _) => PopulateToolbarMenu(_toolbarMenu);
        MainToolbarBorder.ContextMenu = _toolbarMenu;

        ToolbarScroll.AddHandler(InputElement.PointerWheelChangedEvent, OnToolbarWheel,
            RoutingStrategies.Bubble, handledEventsToo: true);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BuildConfiguration))
                SyncToolbarConfigSelection();
        };

        RebuildToolbar();
    }

    /// <summary>
    /// 扩展 API：运行期注册一个自定义工具栏命令（定义可为 Button/Text，IconKey 支持内置键名或几何路径）。
    /// </summary>
    public bool RegisterToolbarCommand(ToolbarItemDefinition definition, Action execute)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(execute);
        if (!_toolbarModel.RegisterItem(definition))
            return false;

        var registered = _toolbarModel.TryGet(definition.Id)?.Definition ?? definition;
        var commandId = string.IsNullOrWhiteSpace(registered.CommandId) ? registered.Id : registered.CommandId!;
        _toolbarCommandHandlers[commandId] = execute;
        RebuildToolbar();
        return true;
    }

    /// <summary>扩展 API：移除运行期注册的工具栏命令（按工具栏项 id）。</summary>
    public bool UnregisterToolbarCommand(string id)
    {
        var entry = _toolbarModel.TryGet(id);
        if (entry == null) return false;
        var definition = entry.Definition;
        if (definition.Kind == ToolbarItemKind.CustomTool) return false;
        var commandId = string.IsNullOrWhiteSpace(definition.CommandId) ? definition.Id : definition.CommandId!;
        _toolbarCommandHandlers.Remove(commandId);
        return _toolbarModel.UnregisterItem(definition.Id);
    }

    private void OnToolbarChanged()
    {
        RebuildToolbar();
        SaveToolbar();
    }

    private void SaveToolbar()
    {
        if (_toolbarModel == null) return;
        SettingsService.Current.Settings.Toolbar = _toolbarModel.ToState();
        SettingsService.Current.Save();
    }

    private void RebuildToolbar()
    {
        ToolbarItems.Children.Clear();
        _toolbarConfigCombo = null;

        string? previousGroup = null;
        foreach (var entry in _toolbarModel.VisibleEntries)
        {
            var control = BuildToolbarControl(entry);
            if (control == null) continue;

            if (previousGroup != null &&
                !string.Equals(previousGroup, entry.Definition.Group, StringComparison.Ordinal))
            {
                var separator = new Border();
                separator.Classes.Add("toolbarSeparator");
                ToolbarItems.Children.Add(separator);
            }

            ToolbarItems.Children.Add(control);
            previousGroup = entry.Definition.Group;
        }
    }

    private Control? BuildToolbarControl(ToolbarEntry entry)
    {
        var definition = entry.Definition;
        switch (definition.Kind)
        {
            case ToolbarItemKind.BuildConfiguration:
            {
                var panel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var label = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(definition.Title) ? "配置:" : definition.Title,
                    FontSize = IdeMetrics.BodyFontSize,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 0, 0),
                };
                ThemeBrushes.Bind(label, TextBlock.ForegroundProperty, "TextBrush");

                var combo = new ComboBox
                {
                    ItemsSource = ViewModel.BuildConfigurations,
                    SelectedItem = ViewModel.BuildConfiguration,
                    Width = 96,
                    Height = IdeMetrics.ControlHeight,
                    FontSize = IdeMetrics.BodyFontSize,
                };
                combo.SelectionChanged += (_, _) =>
                {
                    if (_syncingToolbarConfig) return;
                    if (combo.SelectedItem is string value &&
                        !string.Equals(ViewModel.BuildConfiguration, value, StringComparison.Ordinal))
                    {
                        ViewModel.BuildConfiguration = value;
                    }
                };
                if (!string.IsNullOrWhiteSpace(definition.Tooltip))
                    ToolTip.SetTip(combo, definition.Tooltip);

                panel.Children.Add(label);
                panel.Children.Add(combo);
                _toolbarConfigCombo = combo;
                return panel;
            }
            case ToolbarItemKind.Text:
            {
                var button = new Button
                {
                    Content = definition.Title,
                    FontSize = IdeMetrics.BodyFontSize,
                    Padding = new Thickness(10, 3),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                if (!string.IsNullOrWhiteSpace(definition.Tooltip))
                    ToolTip.SetTip(button, definition.Tooltip);
                AttachToolbarAction(button, entry);
                return button;
            }
            case ToolbarItemKind.CustomTool:
            {
                var button = new Button
                {
                    Padding = new Thickness(7, 3),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var icon = new PathIcon
                {
                    Data = ResolveToolbarIcon("Tool"),
                    Width = 14,
                    Height = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var text = new TextBlock
                {
                    Text = definition.Title,
                    FontSize = IdeMetrics.BodyFontSize,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ThemeBrushes.Bind(text, TextBlock.ForegroundProperty, "TextBrush");
                row.Children.Add(icon);
                row.Children.Add(text);
                button.Content = row;
                ToolTip.SetTip(button, string.IsNullOrWhiteSpace(definition.Tooltip) ? definition.Title : definition.Tooltip);
                AttachToolbarAction(button, entry);
                return button;
            }
            default:
            {
                var button = new Button
                {
                    VerticalAlignment = VerticalAlignment.Center,
                };
                button.Classes.Add("toolButton");
                if (!string.IsNullOrWhiteSpace(definition.Tooltip))
                    ToolTip.SetTip(button, definition.Tooltip);

                var geometry = ResolveToolbarIcon(definition.IconKey);
                if (geometry != null)
                {
                    var icon = new PathIcon { Data = geometry };
                    icon.Classes.Add("toolIcon");
                    button.Content = icon;
                }
                else
                {
                    button.Content = definition.Title;
                }

                AttachToolbarAction(button, entry);
                return button;
            }
        }
    }

    private void AttachToolbarAction(Button button, ToolbarEntry entry)
    {
        var definition = entry.Definition;
        if (definition.Kind == ToolbarItemKind.CustomTool && entry.CustomCommand != null)
        {
            button.Click += (_, _) => LaunchCustomTool(definition.Id);
            return;
        }

        var commandId = string.IsNullOrWhiteSpace(definition.CommandId) ? definition.Id : definition.CommandId!;
        if (_toolbarCommandHandlers.TryGetValue(commandId, out var handler))
        {
            button.Click += (_, _) => handler();
            return;
        }

        if (string.Equals(commandId, "startargs", StringComparison.OrdinalIgnoreCase))
        {
            button.Click += (_, e) => OnProjectStartArguments(button, e);
            return;
        }

        var command = ResolveToolbarCommand(commandId);
        if (command != null)
            button.Command = command;
    }

    private ICommand? ResolveToolbarCommand(string commandId) => commandId switch
    {
        "NewProject" => ViewModel.NewProjectCommand,
        "OpenFile" => ViewModel.OpenFileCommand,
        "OpenSolutionPicker" => ViewModel.OpenSolutionPickerCommand,
        "Save" => ViewModel.SaveCommand,
        "SaveAll" => ViewModel.SaveAllCommand,
        "Undo" => ViewModel.UndoCommand,
        "Redo" => ViewModel.RedoCommand,
        "Cut" => ViewModel.CutCommand,
        "Copy" => ViewModel.CopyCommand,
        "Paste" => ViewModel.PasteCommand,
        "Build" => ViewModel.BuildCommand,
        "Rebuild" => ViewModel.RebuildCommand,
        "Clean" => ViewModel.CleanCommand,
        "Run" => ViewModel.RunCommand,
        "DebugStart" => ViewModel.DebugStartCommand,
        "Stop" => ViewModel.StopCommand,
        "ToggleBookmark" => ViewModel.ToggleBookmarkCommand,
        "ToggleBreakpoint" => ViewModel.ToggleBreakpointCommand,
        "ToggleDesigner" => ViewModel.ToggleDesignerCommand,
        "FindInFiles" => ViewModel.FindInFilesCommand,
        "QuickOpen" => ViewModel.QuickOpenCommand,
        _ => null,
    };

    private static Geometry? ResolveToolbarIcon(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return key switch
        {
            "NewProject" => Icons.NewProject,
            "OpenFile" => Icons.OpenFile,
            "OpenSolution" => Icons.OpenSolution,
            "Save" => Icons.Save,
            "SaveAll" => Icons.SaveAll,
            "Undo" => Icons.Undo,
            "Redo" => Icons.Redo,
            "Cut" => Icons.Cut,
            "Copy" => Icons.Copy,
            "Paste" => Icons.Paste,
            "Build" => Icons.Build,
            "Rebuild" => Icons.Refresh,
            "Clean" => Icons.Clean,
            "Run" => Icons.Run,
            "Debug" => Icons.Debug,
            "Stop" => Icons.Stop,
            "Bookmark" => Icons.Bookmark,
            "Breakpoint" => Icons.Breakpoint,
            "Form" => Icons.Get(Icons.Form),
            "Find" => Icons.Find,
            "QuickOpen" => Icons.QuickOpen,
            "Tool" => Icons.Build,
            "Info" => Icons.Info,
            "Refresh" => Icons.Refresh,
            "Sync" => Icons.Sync,
            _ when key.StartsWith("M", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("F", StringComparison.OrdinalIgnoreCase) => TryParseGeometry(key),
            _ => null,
        };
    }

    private static Geometry? TryParseGeometry(string data)
    {
        try
        {
            return Icons.Get(data);
        }
        catch
        {
            return null;
        }
    }

    private void SyncToolbarConfigSelection()
    {
        if (_toolbarConfigCombo == null) return;
        _syncingToolbarConfig = true;
        try
        {
            if (!string.Equals(_toolbarConfigCombo.SelectedItem as string, ViewModel.BuildConfiguration, StringComparison.Ordinal))
                _toolbarConfigCombo.SelectedItem = ViewModel.BuildConfiguration;
        }
        finally
        {
            _syncingToolbarConfig = false;
        }
    }

    private void LaunchCustomTool(string itemId)
    {
        var command = _toolbarModel.TryGetCustomCommand(itemId);
        if (command == null) return;

        try
        {
            var workingDirectory = string.IsNullOrWhiteSpace(command.WorkingDirectory)
                ? ""
                : Environment.ExpandEnvironmentVariables(command.WorkingDirectory);
            if (workingDirectory.Length > 0 && !Directory.Exists(workingDirectory))
            {
                ViewModel.StatusBar.StatusText = $"自定义工具工作目录不存在：{workingDirectory}";
                ViewModel.Output.AppendLine($"error: 自定义工具“{command.Title}”的工作目录不存在：{workingDirectory}");
                return;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = Environment.ExpandEnvironmentVariables(command.Command),
                Arguments = Environment.ExpandEnvironmentVariables(command.Arguments ?? ""),
                UseShellExecute = true,
            };
            if (workingDirectory.Length > 0)
                startInfo.WorkingDirectory = workingDirectory;

            Process.Start(startInfo);
            ViewModel.StatusBar.StatusText = $"已启动外部工具：{command.Title}";
        }
        catch (Exception ex)
        {
            ViewModel.StatusBar.StatusText = $"启动外部工具失败：{command.Title}";
            ViewModel.Output.AppendLine($"error: 启动外部工具“{command.Title}”失败：{ex.Message}");
        }
    }

    private void OnToolbarWheel(object? sender, PointerWheelEventArgs e)
    {
        var max = Math.Max(0, ToolbarScroll.Extent.Width - ToolbarScroll.Viewport.Width);
        if (max <= 0) return;
        var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        if (delta == 0) return;
        var x = Math.Clamp(ToolbarScroll.Offset.X - delta * 48, 0, max);
        ToolbarScroll.Offset = new Vector(x, 0);
        e.Handled = true;
    }

    private void OnToolbarMoreClick(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        PopulateToolbarMenu(menu);
        menu.Open(ToolbarMoreButton);
    }

    private void PopulateToolbarMenu(ContextMenu menu)
    {
        menu.Items.Clear();

        var customize = new MenuItem { Header = "自定义工具栏…" };
        customize.Click += async (_, _) => await ShowToolbarCustomizeDialogAsync();
        menu.Items.Add(customize);

        var reset = new MenuItem { Header = "重置工具栏" };
        reset.Click += (_, _) => _toolbarModel.Reset();
        menu.Items.Add(reset);
        menu.Items.Add(new Separator());

        var toggle = new MenuItem { Header = "显示/隐藏" };
        string? previousGroup = null;
        foreach (var entry in _toolbarModel.Entries)
        {
            if (previousGroup != null &&
                !string.Equals(previousGroup, entry.Definition.Group, StringComparison.Ordinal))
            {
                toggle.Items.Add(new Separator());
            }
            previousGroup = entry.Definition.Group;

            var itemId = entry.Definition.Id;
            var item = new MenuItem
            {
                Header = entry.Definition.Title,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = entry.Visible,
            };
            item.Click += (_, _) => _toolbarModel.SetVisible(itemId, item.IsChecked);
            toggle.Items.Add(item);
        }
        menu.Items.Add(toggle);
    }

    private async void OnToolbarCustomizeClick(object? sender, RoutedEventArgs e)
        => await ShowToolbarCustomizeDialogAsync();

    private void OnToolbarResetClick(object? sender, RoutedEventArgs e) => _toolbarModel.Reset();

    private async Task ShowToolbarCustomizeDialogAsync()
    {
        var dialog = new ToolbarCustomizeDialog(_toolbarModel.BaseDefinitions, _toolbarModel.ToState());
        var ok = await dialog.ShowDialog<bool?>(this);
        if (ok == true && dialog.ResultState != null)
        {
            _toolbarModel.ApplyState(dialog.ResultState);
            ViewModel.StatusBar.StatusText = "工具栏设置已更新";
        }
    }
}
