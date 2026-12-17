using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Cocoa.IDE.Toolbar;

/// <summary>
/// R9.26：自定义工具栏对话框。
/// 左侧勾选/上移/下移全部工具栏项（内置项、扩展项与外部工具），右侧增删改外部工具命令；
/// 所有编辑在模型副本上进行，点击“确定”后通过 <see cref="ResultState"/> 一次性应用。
/// </summary>
public sealed class ToolbarCustomizeDialog : Window
{
    private readonly ToolbarModel _model;
    private readonly ListBox _itemsList = new();
    private readonly Button _upButton;
    private readonly Button _downButton;
    private readonly ListBox _customList = new();
    private readonly TextBox _titleBox = new();
    private readonly TextBox _commandBox = new();
    private readonly TextBox _argumentsBox = new();
    private readonly TextBox _workDirBox = new();
    private readonly TextBox _tooltipBox = new();
    private readonly Button _browseCommandButton;
    private readonly Button _browseWorkDirButton;
    private readonly Button _newCustomButton;
    private readonly Button _deleteCustomButton;
    private readonly Button _saveCustomButton;
    private readonly TextBlock _customError;

    private bool _syncingItems;
    private bool _syncingCustom;
    private string? _selectedItemId;
    private string? _editingCustomId;

    public ToolbarState? ResultState { get; private set; }

    public ToolbarCustomizeDialog(IReadOnlyList<ToolbarItemDefinition> definitions, ToolbarState state)
    {
        _model = new ToolbarModel(definitions ?? ToolbarDefaults.CreateBuiltIns(), state);

        Title = "自定义工具栏";
        Width = 880;
        Height = 620;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");

        _itemsList.Background = Brushes.Transparent;
        _itemsList.BorderThickness = new Thickness(0);
        _itemsList.SelectionChanged += OnItemSelectionChanged;

        _customList.Background = Brushes.Transparent;
        _customList.BorderThickness = new Thickness(0);
        _customList.SelectionChanged += OnCustomSelectionChanged;

        _upButton = new Button { Content = "上移", MinWidth = 72 };
        _upButton.Click += (_, _) => MoveSelectedItem(-1);
        _downButton = new Button { Content = "下移", MinWidth = 72 };
        _downButton.Click += (_, _) => MoveSelectedItem(1);

        _titleBox.Watermark = "显示在工具栏上的标题";
        _commandBox.Watermark = "可执行文件或命令（如 notepad.exe）";
        _argumentsBox.Watermark = "命令行参数（可为空）";
        _workDirBox.Watermark = "工作目录（可为空）";
        _tooltipBox.Watermark = "悬停提示（可为空）";

        _browseCommandButton = new Button { Content = "浏览…", Margin = new Thickness(6, 0, 0, 0) };
        _browseCommandButton.Click += async (_, _) => await BrowseCommandAsync();
        _browseWorkDirButton = new Button { Content = "浏览…", Margin = new Thickness(6, 0, 0, 0) };
        _browseWorkDirButton.Click += async (_, _) => await BrowseWorkingDirectoryAsync();

        _newCustomButton = new Button { Content = "新建", MinWidth = 64 };
        _newCustomButton.Click += (_, _) => BeginNewCustom();
        _deleteCustomButton = new Button { Content = "删除", MinWidth = 64, IsEnabled = false };
        _deleteCustomButton.Click += (_, _) => DeleteCustom();
        _saveCustomButton = new Button
        {
            Content = "添加工具",
            MinWidth = 96,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        _saveCustomButton.Click += (_, _) => SaveCustomFromFields();

        _customError = new TextBlock
        {
            FontSize = IdeMetrics.CaptionFontSize,
            Foreground = ThemeBrushes.Brush("ErrorBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };

        Content = BuildContent();
        RefreshItemsList(null);
        RefreshCustomList(null);
        LoadCustomFields(null);
    }

    private Control BuildContent()
    {
        // ── 左：工具栏项显隐与排序 ──
        var left = new DockPanel();
        var leftHeader = Header("工具栏项（勾选显示；选中后上移/下移调整顺序）");
        DockPanel.SetDock(leftHeader, Dock.Top);
        left.Children.Add(leftHeader);

        var moveButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { _upButton, _downButton },
        };
        DockPanel.SetDock(moveButtons, Dock.Bottom);
        left.Children.Add(moveButtons);
        left.Children.Add(Framed(_itemsList));

        // ── 右：自定义外部工具 ──
        var right = new DockPanel();
        var rightHeader = Header("自定义外部工具");
        DockPanel.SetDock(rightHeader, Dock.Top);
        right.Children.Add(rightHeader);

        var customListHost = Framed(_customList);
        customListHost.Height = 112;
        DockPanel.SetDock(customListHost, Dock.Top);
        right.Children.Add(customListHost);

        var customButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 6, 0, 8),
            Children = { _newCustomButton, _deleteCustomButton },
        };
        DockPanel.SetDock(customButtons, Dock.Top);
        right.Children.Add(customButtons);

        var editorBottom = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 6, 0, 0),
            Children = { _customError, _saveCustomButton },
        };
        DockPanel.SetDock(editorBottom, Dock.Bottom);
        right.Children.Add(editorBottom);

        var commandRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_commandBox, 0);
        commandRow.Children.Add(_commandBox);
        Grid.SetColumn(_browseCommandButton, 1);
        commandRow.Children.Add(_browseCommandButton);

        var workDirRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_workDirBox, 0);
        workDirRow.Children.Add(_workDirBox);
        Grid.SetColumn(_browseWorkDirButton, 1);
        workDirRow.Children.Add(_browseWorkDirButton);

        var fields = new StackPanel();
        fields.Children.Add(Field("标题", _titleBox));
        fields.Children.Add(Field("命令", commandRow));
        fields.Children.Add(Field("参数", _argumentsBox));
        fields.Children.Add(Field("工作目录", workDirRow));
        fields.Children.Add(Field("悬停提示", _tooltipBox));
        right.Children.Add(new ScrollViewer
        {
            Content = fields,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        // ── 主体与页脚 ──
        var mainGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("3*,16,2*"),
        };
        Grid.SetColumn(left, 0);
        mainGrid.Children.Add(left);
        Grid.SetColumn(right, 2);
        mainGrid.Children.Add(right);

        var resetButton = new Button { Content = "重置布局", MinWidth = 96 };
        resetButton.Click += (_, _) => ResetLayout();

        var okButton = new Button
        {
            Content = "确定",
            MinWidth = IdeMetrics.DialogButtonMinWidth,
            IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0),
        };
        okButton.Click += (_, _) =>
        {
            ResultState = _model.ToState();
            Close(true);
        };

        var cancelButton = new Button
        {
            Content = "取消",
            MinWidth = IdeMetrics.DialogButtonMinWidth,
            IsCancel = true,
        };
        cancelButton.Click += (_, _) => Close(false);

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            Margin = new Thickness(0, 12, 0, 0),
        };
        Grid.SetColumn(resetButton, 0);
        footer.Children.Add(resetButton);
        Grid.SetColumn(okButton, 2);
        footer.Children.Add(okButton);
        Grid.SetColumn(cancelButton, 3);
        footer.Children.Add(cancelButton);

        var root = new DockPanel { Margin = new Thickness(IdeMetrics.DialogPadding) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(mainGrid);
        return root;
    }

    private void RefreshItemsList(string? selectId)
    {
        _syncingItems = true;
        _itemsList.Items.Clear();
        ListBoxItem? selected = null;
        foreach (var entry in _model.Entries)
        {
            var item = new ListBoxItem
            {
                Tag = entry.Definition.Id,
                Content = BuildItemRow(entry),
            };
            _itemsList.Items.Add(item);
            if (selectId != null &&
                string.Equals(entry.Definition.Id, selectId, StringComparison.OrdinalIgnoreCase))
            {
                selected = item;
            }
        }
        _syncingItems = false;

        _itemsList.SelectedItem = selected;
        _selectedItemId = selected != null ? selectId : null;
        UpdateMoveButtons();
    }

    private Control BuildItemRow(ToolbarEntry entry)
    {
        var id = entry.Definition.Id;
        var check = new CheckBox
        {
            IsChecked = entry.Visible,
            MinWidth = 0,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        check.Click += (_, _) =>
        {
            _model.SetVisible(id, check.IsChecked == true);
            UpdateMoveButtons();
        };

        var title = new TextBlock
        {
            Text = entry.Definition.Title,
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("TextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var group = new TextBlock
        {
            Text = entry.Definition.Group,
            FontSize = IdeMetrics.CaptionFontSize,
            Foreground = ThemeBrushes.Brush("SubtleTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 1),
        };
        Grid.SetColumn(check, 0);
        grid.Children.Add(check);
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);
        Grid.SetColumn(group, 2);
        grid.Children.Add(group);
        return grid;
    }

    private void OnItemSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingItems) return;
        _selectedItemId = (_itemsList.SelectedItem as ListBoxItem)?.Tag as string;
        UpdateMoveButtons();
    }

    private void UpdateMoveButtons()
    {
        if (_selectedItemId == null)
        {
            _upButton.IsEnabled = false;
            _downButton.IsEnabled = false;
            return;
        }

        var entries = _model.Entries;
        var index = -1;
        for (var i = 0; i < entries.Count; i++)
        {
            if (string.Equals(entries[i].Definition.Id, _selectedItemId, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        _upButton.IsEnabled = index > 0;
        _downButton.IsEnabled = index >= 0 && index < entries.Count - 1;
    }

    private void MoveSelectedItem(int delta)
    {
        var id = _selectedItemId;
        if (id == null) return;
        if (!_model.Move(id, delta)) return;
        RefreshItemsList(id);
    }

    private void ResetLayout()
    {
        _model.Reset();
        RefreshItemsList(_selectedItemId);
        RefreshCustomList(_editingCustomId);
        LoadCustomFields(_editingCustomId);
    }

    private void RefreshCustomList(string? selectId)
    {
        _syncingCustom = true;
        _customList.Items.Clear();
        ListBoxItem? selected = null;
        foreach (var custom in _model.CustomCommands)
        {
            var text = new TextBlock
            {
                Text = custom.Title,
                FontSize = IdeMetrics.BodyFontSize,
                Foreground = ThemeBrushes.Brush("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var item = new ListBoxItem
            {
                Tag = custom.Id,
                Content = text,
            };
            ToolTip.SetTip(item, string.IsNullOrWhiteSpace(custom.Arguments)
                ? custom.Command
                : custom.Command + " " + custom.Arguments);
            _customList.Items.Add(item);
            if (selectId != null && string.Equals(custom.Id, selectId, StringComparison.OrdinalIgnoreCase))
                selected = item;
        }
        _syncingCustom = false;

        _customList.SelectedItem = selected;
    }

    private void OnCustomSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingCustom) return;
        var id = (_customList.SelectedItem as ListBoxItem)?.Tag as string;
        LoadCustomFields(id);
    }

    private void LoadCustomFields(string? id)
    {
        _editingCustomId = id;
        if (id != null && _model.TryGetCustomCommand(id) is { } command)
        {
            _titleBox.Text = command.Title;
            _commandBox.Text = command.Command;
            _argumentsBox.Text = command.Arguments;
            _workDirBox.Text = command.WorkingDirectory;
            _tooltipBox.Text = command.Tooltip;
            _deleteCustomButton.IsEnabled = true;
            _saveCustomButton.Content = "保存修改";
        }
        else
        {
            _editingCustomId = null;
            _titleBox.Text = "";
            _commandBox.Text = "";
            _argumentsBox.Text = "";
            _workDirBox.Text = "";
            _tooltipBox.Text = "";
            _deleteCustomButton.IsEnabled = false;
            _saveCustomButton.Content = "添加工具";
        }
        _customError.Text = "";
    }

    private void BeginNewCustom()
    {
        _customList.SelectedItem = null;
        LoadCustomFields(null);
        _titleBox.Focus();
    }

    private void SaveCustomFromFields()
    {
        var command = new ToolbarCustomCommand
        {
            Id = _editingCustomId ?? "",
            Title = _titleBox.Text ?? "",
            Command = _commandBox.Text ?? "",
            Arguments = _argumentsBox.Text ?? "",
            WorkingDirectory = _workDirBox.Text ?? "",
            Tooltip = _tooltipBox.Text ?? "",
        };
        var id = _model.UpsertCustomCommand(command, out var error);
        if (id == null)
        {
            _customError.Text = error ?? "保存失败。";
            return;
        }

        _editingCustomId = id;
        RefreshItemsList(id);
        RefreshCustomList(id);
        LoadCustomFields(id);
    }

    private void DeleteCustom()
    {
        if (_editingCustomId == null) return;
        var id = _editingCustomId;
        if (!_model.RemoveCustomCommand(id)) return;
        _editingCustomId = null;
        RefreshItemsList(null);
        RefreshCustomList(null);
        LoadCustomFields(null);
    }

    private async Task BrowseCommandAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择可执行文件",
            AllowMultiple = false,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            _commandBox.Text = path;
    }

    private async Task BrowseWorkingDirectoryAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择工作目录",
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            _workDirBox.Text = path;
    }

    private static Border Framed(Control child) => new()
    {
        BorderBrush = ThemeBrushes.Brush("SeparatorBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(3),
        Child = child,
    };

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        FontSize = IdeMetrics.SectionFontSize,
        Foreground = ThemeBrushes.Brush("TextBrush"),
        Margin = new Thickness(0, 4, 0, 0),
    };

    private static Control Field(string label, Control control) => new StackPanel
    {
        Spacing = 3,
        Margin = new Thickness(0, 0, 0, 6),
        Children =
        {
            new TextBlock
            {
                Text = label,
                FontSize = IdeMetrics.CaptionFontSize,
                Foreground = ThemeBrushes.Brush("SubtleTextBrush"),
            },
            control,
        },
    };
}
