using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Cocoa.IDE.Keybindings;

/// <summary>
/// R9.27：键盘快捷方式自定义对话框。
/// 左侧选择命令，右侧录制/编辑/清除快捷键并检测冲突；编辑在模型副本上进行，确定后一次性应用。
/// </summary>
public sealed class KeybindingDialog : Window
{
    private readonly KeybindingModel _model;
    private readonly ListBox _list = new();
    private readonly TextBlock _titleText;
    private readonly TextBlock _categoryText;
    private readonly TextBox _gestureBox;
    private readonly Button _recordButton;
    private readonly Button _applyButton;
    private readonly Button _defaultButton;
    private readonly Button _clearButton;
    private readonly TextBlock _errorText;

    private bool _syncingList;
    private bool _recording;
    private string? _selectedCommandId;

    public KeybindingState? ResultState { get; private set; }

    public KeybindingDialog(KeybindingState state)
    {
        _model = new KeybindingModel(KeybindingDefaults.CreateBuiltIns(), state);

        Title = "键盘快捷方式";
        Width = 820;
        Height = 580;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");

        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.SelectionChanged += OnSelectionChanged;

        _titleText = new TextBlock
        {
            FontSize = IdeMetrics.SectionFontSize,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeBrushes.Brush("TextBrush"),
        };
        _categoryText = new TextBlock
        {
            FontSize = IdeMetrics.CaptionFontSize,
            Foreground = ThemeBrushes.Brush("SubtleTextBrush"),
            Margin = new Thickness(0, 2, 0, 0),
        };

        _gestureBox = new TextBox
        {
            Watermark = "例如 Ctrl+Shift+N，或和弦键 Ctrl+K,C；留空表示禁用",
            FontSize = IdeMetrics.BodyFontSize,
        };
        _gestureBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ApplyGestureText();
                e.Handled = true;
            }
        };

        _recordButton = new Button { Content = "录制快捷键", MinWidth = 104 };
        _recordButton.Click += (_, _) => ToggleRecording();
        _applyButton = new Button { Content = "应用", MinWidth = 72 };
        _applyButton.Click += (_, _) => ApplyGestureText();
        _defaultButton = new Button { Content = "恢复默认", MinWidth = 88 };
        _defaultButton.Click += (_, _) => ResetSelected();
        _clearButton = new Button { Content = "清除", MinWidth = 72 };
        _clearButton.Click += (_, _) =>
        {
            _gestureBox.Text = "";
            ApplyGestureText();
        };

        _errorText = new TextBlock
        {
            FontSize = IdeMetrics.CaptionFontSize,
            Foreground = ThemeBrushes.Brush("ErrorBrush"),
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 16,
            Margin = new Thickness(0, 4, 0, 0),
        };

        Content = BuildContent();

        AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        RefreshList(null);
    }

    private Control BuildContent()
    {
        var listHost = new Border
        {
            BorderBrush = ThemeBrushes.Brush("SeparatorBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Child = _list,
        };

        var left = new DockPanel();
        var leftHeader = Header("命令（选择后编辑右侧快捷键）");
        DockPanel.SetDock(leftHeader, Dock.Top);
        left.Children.Add(leftHeader);
        left.Children.Add(listHost);

        var right = new StackPanel
        {
            Spacing = 8,
        };
        right.Children.Add(Header("快捷键"));
        right.Children.Add(_titleText);
        right.Children.Add(_categoryText);
        right.Children.Add(new TextBlock
        {
            Text = "快捷键",
            FontSize = IdeMetrics.CaptionFontSize,
            Foreground = ThemeBrushes.Brush("SubtleTextBrush"),
            Margin = new Thickness(0, 8, 0, 0),
        });
        right.Children.Add(_gestureBox);
        right.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _recordButton, _applyButton },
        });
        right.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _defaultButton, _clearButton },
        });
        right.Children.Add(_errorText);

        var main = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("3*,16,2*"),
        };
        Grid.SetColumn(left, 0);
        main.Children.Add(left);
        Grid.SetColumn(right, 2);
        main.Children.Add(right);

        var resetAll = new Button { Content = "全部重置", MinWidth = 96 };
        resetAll.Click += (_, _) => ResetAll();

        var ok = new Button
        {
            Content = "确定",
            MinWidth = IdeMetrics.DialogButtonMinWidth,
            IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0),
        };
        ok.Click += (_, _) =>
        {
            StopRecording();
            ResultState = _model.ToState();
            Close(true);
        };

        var cancel = new Button
        {
            Content = "取消",
            MinWidth = IdeMetrics.DialogButtonMinWidth,
            IsCancel = true,
        };
        cancel.Click += (_, _) => Close(false);

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            Margin = new Thickness(0, 12, 0, 0),
        };
        Grid.SetColumn(resetAll, 0);
        footer.Children.Add(resetAll);
        Grid.SetColumn(ok, 2);
        footer.Children.Add(ok);
        Grid.SetColumn(cancel, 3);
        footer.Children.Add(cancel);

        var root = new DockPanel { Margin = new Thickness(IdeMetrics.DialogPadding) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(main);
        return root;
    }

    private void RefreshList(string? selectId)
    {
        _syncingList = true;
        _list.Items.Clear();
        ListBoxItem? selected = null;
        foreach (var entry in _model.Entries)
        {
            var title = new TextBlock
            {
                Text = entry.Definition.DisplayName,
                FontSize = IdeMetrics.BodyFontSize,
                Foreground = ThemeBrushes.Brush("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var category = new TextBlock
            {
                Text = entry.Definition.Category,
                FontSize = IdeMetrics.CaptionFontSize,
                Foreground = ThemeBrushes.Brush("SubtleTextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
            };
            var gesture = new TextBlock
            {
                Text = string.IsNullOrEmpty(entry.Gesture) ? "（未绑定）" : entry.Gesture,
                FontSize = IdeMetrics.CaptionFontSize,
                Foreground = ThemeBrushes.Brush(entry.IsCustomized ? "IdentifierBrush" : "SubtleTextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 1),
            };
            Grid.SetColumn(title, 0);
            grid.Children.Add(title);
            Grid.SetColumn(category, 1);
            grid.Children.Add(category);
            Grid.SetColumn(gesture, 2);
            grid.Children.Add(gesture);

            var item = new ListBoxItem
            {
                Tag = entry.Definition.CommandId,
                Content = grid,
            };
            _list.Items.Add(item);
            if (selectId != null &&
                string.Equals(entry.Definition.CommandId, selectId, StringComparison.OrdinalIgnoreCase))
            {
                selected = item;
            }
        }
        _syncingList = false;

        if (selected == null && _list.ItemCount > 0)
            selected = _list.Items[0] as ListBoxItem;
        _list.SelectedItem = selected;
        _selectedCommandId = selected?.Tag as string;
        LoadSelected();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingList) return;
        _selectedCommandId = (_list.SelectedItem as ListBoxItem)?.Tag as string;
        StopRecording();
        LoadSelected();
    }

    private void LoadSelected()
    {
        var entry = _model.TryGet(_selectedCommandId);
        if (entry == null)
        {
            _titleText.Text = "（未选择命令）";
            _categoryText.Text = "";
            _gestureBox.Text = "";
            _errorText.Text = "";
            SetDetailEnabled(false);
            return;
        }

        SetDetailEnabled(true);
        _titleText.Text = entry.Definition.DisplayName;
        _categoryText.Text = $"{entry.Definition.Category} · 默认：{(string.IsNullOrEmpty(entry.Definition.DefaultGesture) ? "无" : entry.Definition.DefaultGesture)}";
        _gestureBox.Text = entry.Gesture;
        _errorText.Text = "";
    }

    private void SetDetailEnabled(bool enabled)
    {
        _gestureBox.IsEnabled = enabled;
        _recordButton.IsEnabled = enabled;
        _applyButton.IsEnabled = enabled;
        _defaultButton.IsEnabled = enabled;
        _clearButton.IsEnabled = enabled;
    }

    private void ToggleRecording()
    {
        if (_selectedCommandId == null) return;
        if (_recording)
        {
            StopRecording();
            return;
        }
        _recording = true;
        _recordButton.Content = "等待按键…（Esc 取消）";
        _errorText.Text = "";
        Focus();
    }

    private void StopRecording()
    {
        _recording = false;
        _recordButton.Content = "录制快捷键";
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_recording) return;

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            StopRecording();
            e.Handled = true;
            return;
        }

        if (KeybindingModel.IsModifierKey(e.Key)) return;
        var gesture = KeybindingModel.FormatGesture(e.Key, e.KeyModifiers);
        if (gesture.Length == 0) return;

        e.Handled = true;
        StopRecording();
        _gestureBox.Text = gesture;
        ApplyGestureText();
    }

    private void ApplyGestureText()
    {
        var id = _selectedCommandId;
        if (id == null) return;
        _model.TrySetGesture(id, _gestureBox.Text, out var error);
        if (error != null)
        {
            _errorText.Text = error;
            return;
        }
        _errorText.Text = "";
        RefreshList(id);
    }

    private void ResetSelected()
    {
        var id = _selectedCommandId;
        if (id == null) return;
        _model.Reset(id);
        _errorText.Text = "";
        RefreshList(id);
    }

    private void ResetAll()
    {
        _model.ResetAll();
        _errorText.Text = "";
        RefreshList(_selectedCommandId);
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        FontSize = IdeMetrics.SectionFontSize,
        Foreground = ThemeBrushes.Brush("TextBrush"),
        Margin = new Thickness(0, 4, 0, 0),
    };
}
