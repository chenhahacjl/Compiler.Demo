using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Cocoa.CodeGen.Interpreter;

namespace Cocoa.IDE;

/// <summary>
/// R9.31 异常设置对话框：选择首次异常中断行为（所有异常类型，或仅选中的异常类型及其派生类型），
/// 支持勾选常见异常、添加自定义异常类型与恢复默认；在副本上编辑，确定后一次性应用。
/// </summary>
public sealed class ExceptionSettingsDialog : Window
{
    private readonly DebuggerExceptionSettings _draft;
    private readonly List<string> _types = new();
    private readonly StackPanel _typeRows = new() { Spacing = 2 };
    private readonly CheckBox _breakAll;
    private readonly TextBox _customTypeBox;
    private readonly TextBlock _errorText;

    public DebuggerExceptionSettings? Result { get; private set; }

    public ExceptionSettingsDialog(DebuggerExceptionSettings settings)
    {
        _draft = settings.Clone();
        Title = "异常设置";
        Width = 520;
        Height = 560;
        MinWidth = 420;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");

        var header = new TextBlock
        {
            Text = "首次异常时中断（即使异常会被 catch 捕获）",
            FontSize = IdeMetrics.SectionFontSize,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemeBrushes.Brush("TextBrush"),
        };

        _breakAll = new CheckBox
        {
            Content = "所有异常类型",
            IsChecked = _draft.BreakOnAllExceptions,
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("TextBrush"),
        };
        ToolTip.SetTip(_breakAll, "任何异常首次抛出时在抛出点暂停");
        _breakAll.IsCheckedChanged += (_, _) => OnBreakAllChanged(_breakAll.IsChecked == true);

        var hint = new TextBlock
        {
            Text = "或仅对下列异常类型（含其派生类型）首次抛出时中断：",
            FontSize = IdeMetrics.CaptionFontSize,
            Foreground = ThemeBrushes.Brush("SubtleTextBrush"),
            Margin = new Thickness(0, 8, 0, 0),
        };

        _customTypeBox = new TextBox
        {
            Watermark = "自定义异常类型（如 MyException 或 System.DivideByZeroException）",
            FontSize = IdeMetrics.BodyFontSize,
        };
        _customTypeBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            AddCustomType();
            e.Handled = true;
        };
        var addButton = new Button { Content = "添加类型", MinWidth = 84 };
        addButton.Click += (_, _) => AddCustomType();

        _errorText = new TextBlock
        {
            FontSize = IdeMetrics.CaptionFontSize,
            Foreground = ThemeBrushes.Brush("ErrorBrush"),
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 16,
        };

        var addRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 8, 0, 0),
        };
        Grid.SetColumn(_customTypeBox, 0);
        addRow.Children.Add(_customTypeBox);
        Grid.SetColumn(addButton, 1);
        addButton.Margin = new Thickness(6, 0, 0, 0);
        addRow.Children.Add(addButton);

        _types.AddRange(DebuggerExceptionSettings.KnownExceptionTypes);
        foreach (var type in _draft.BreakOnTypes)
        {
            if (!_types.Contains(type, StringComparer.OrdinalIgnoreCase))
                _types.Add(type);
        }
        RebuildRows();

        var listHost = new Border
        {
            BorderBrush = ThemeBrushes.Brush("SeparatorBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 8, 0, 0),
            Child = new ScrollViewer
            {
                MaxHeight = 330,
                Padding = new Thickness(6, 4),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = _typeRows,
            },
        };

        var resetButton = new Button { Content = "恢复默认", MinWidth = 96 };
        resetButton.Click += (_, _) => ResetDefaults();

        var okButton = new Button
        {
            Content = "确定",
            MinWidth = IdeMetrics.DialogButtonMinWidth,
            IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0),
        };
        okButton.Click += (_, _) =>
        {
            Result = _draft.Clone();
            Result.BreakOnAllExceptions = _breakAll.IsChecked == true;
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

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(_breakAll);
        body.Children.Add(hint);
        body.Children.Add(addRow);
        body.Children.Add(listHost);
        body.Children.Add(_errorText);

        var root = new DockPanel { Margin = new Thickness(IdeMetrics.DialogPadding) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(false);
            }
        };
    }

    private void OnBreakAllChanged(bool isChecked)
    {
        _draft.BreakOnAllExceptions = isChecked;
        _typeRows.IsEnabled = !isChecked;
    }

    private void RebuildRows()
    {
        _typeRows.Children.Clear();
        _typeRows.IsEnabled = _breakAll.IsChecked != true;
        foreach (var type in _types)
        {
            var captured = type;
            var checkBox = new CheckBox
            {
                Content = type,
                IsChecked = _draft.IsEnabled(type),
                FontSize = IdeMetrics.BodyFontSize,
                Foreground = ThemeBrushes.Brush("TextBrush"),
            };
            ToolTip.SetTip(checkBox, "首次抛出该类型（及其派生类型）时中断");
            checkBox.IsCheckedChanged += (_, _) => OnTypeToggled(captured, checkBox.IsChecked == true);
            _typeRows.Children.Add(checkBox);
        }
    }

    private void OnTypeToggled(string typeName, bool enabled)
    {
        _draft.SetTypeEnabled(typeName, enabled);
        _errorText.Text = "";
    }

    private void AddCustomType()
    {
        var name = _customTypeBox.Text?.Trim() ?? "";
        if (name.Length == 0) return;
        if (!IsValidTypeName(name))
        {
            _errorText.Text = "异常类型名无效：仅允许字母/数字/下划线/点号/加号，且以字母或下划线开头";
            return;
        }
        if (_types.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            _errorText.Text = $"该类型已在列表中：{name}";
            return;
        }

        _types.Add(name);
        _draft.SetTypeEnabled(name, true);
        _customTypeBox.Text = "";
        _errorText.Text = "";
        RebuildRows();
    }

    private void ResetDefaults()
    {
        _breakAll.IsChecked = false;
        _draft.BreakOnAllExceptions = false;
        _draft.ClearTypes();
        _types.Clear();
        _types.AddRange(DebuggerExceptionSettings.KnownExceptionTypes);
        _errorText.Text = "";
        RebuildRows();
    }

    private static bool IsValidTypeName(string name)
    {
        if (name.Length == 0) return false;
        if (!(char.IsLetter(name[0]) || name[0] == '_')) return false;
        foreach (var ch in name)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '_' or '.' or '+')) return false;
        }
        return true;
    }
}
