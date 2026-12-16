using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Cocoa.IDE.Design;

/// <summary>事件绑定向导结果。</summary>
public sealed record EventBindingWizardResult(string EventName, string Handler);

/// <summary>
/// 事件绑定向导：选择事件 → 新建处理器或绑定到已有函数 → 预览生成绑定行与处理器签名。
/// 只返回选择结果，由设计器负责写入事件表与代码文件。
/// </summary>
public sealed class EventBindingWizardDialog : Window
{
    private const string NewHandlerChoice = "（新建处理器）";

    private readonly IReadOnlyList<(string Name, string Description)> _events;
    private readonly IReadOnlyList<string> _existingHandlers;
    private readonly Func<string, string> _defaultHandlerFor;
    private readonly Func<string, string, string> _bindingFor;
    private readonly ComboBox _eventBox = new() { FontSize = 12 };
    private readonly ComboBox _handlerChoiceBox = new() { FontSize = 12 };
    private readonly TextBox _newHandlerBox = new() { FontSize = 12 };
    private readonly TextBlock _eventDescription = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#B0B0B0")) };
    private readonly TextBlock _preview = new() { FontSize = 12, FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New"), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#FF6B6B")) };
    private string _lastDefaultHandler = "";

    public EventBindingWizardDialog(
        string targetLabel,
        IReadOnlyList<(string Name, string Description)> events,
        IReadOnlyList<string> existingHandlers,
        Func<string, string> defaultHandlerFor,
        Func<string, string, string> bindingFor)
    {
        _events = events;
        _existingHandlers = existingHandlers;
        _defaultHandlerFor = defaultHandlerFor;
        _bindingFor = bindingFor;

        Title = "事件绑定向导";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        root.Children.Add(new TextBlock
        {
            Text = "目标：" + targetLabel,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
        });

        root.Children.Add(new TextBlock { Text = "事件", FontSize = 11 });
        _eventBox.ItemsSource = events.Select(e => e.Name).ToList();
        _eventBox.SelectedIndex = events.Count > 0 ? 0 : -1;
        root.Children.Add(_eventBox);
        root.Children.Add(_eventDescription);

        root.Children.Add(new TextBlock { Text = "处理方式", FontSize = 11 });
        var choices = new List<string> { NewHandlerChoice };
        choices.AddRange(existingHandlers);
        _handlerChoiceBox.ItemsSource = choices;
        _handlerChoiceBox.SelectedIndex = 0;
        root.Children.Add(_handlerChoiceBox);

        root.Children.Add(new TextBlock { Text = "处理器函数名", FontSize = 11 });
        root.Children.Add(_newHandlerBox);

        root.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#252526")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3F3F46")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 6),
            Child = _preview,
        });
        root.Children.Add(_error);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var cancelBtn = new Button { Content = "取消", MinWidth = 80, IsCancel = true };
        cancelBtn.Click += (_, _) => Close(null);
        var okBtn = new Button { Content = "确定", MinWidth = 80, IsDefault = true };
        okBtn.Click += (_, _) => TryAccept();
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);
        root.Children.Add(buttons);

        Content = root;

        _eventBox.SelectionChanged += (_, _) => OnEventChanged();
        _handlerChoiceBox.SelectionChanged += (_, _) => OnHandlerModeChanged();
        _newHandlerBox.TextChanged += (_, _) => UpdatePreview();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(null);
            }
        };

        OnEventChanged();
    }

    private string? SelectedEventName =>
        _eventBox.SelectedItem as string ?? (_events.Count > 0 ? _events[0].Name : null);

    private void OnEventChanged()
    {
        var index = _eventBox.SelectedIndex;
        if (index < 0 || index >= _events.Count) return;
        _eventDescription.Text = _events[index].Description;
        if (_handlerChoiceBox.SelectedIndex <= 0)
        {
            var defaultHandler = _defaultHandlerFor(_events[index].Name);
            if (string.IsNullOrWhiteSpace(_newHandlerBox.Text) ||
                string.Equals(_newHandlerBox.Text, _lastDefaultHandler, StringComparison.Ordinal))
            {
                _newHandlerBox.Text = defaultHandler;
            }
            _lastDefaultHandler = defaultHandler;
        }
        UpdatePreview();
    }

    private void OnHandlerModeChanged()
    {
        var existing = _handlerChoiceBox.SelectedIndex > 0
            ? _handlerChoiceBox.SelectedItem as string
            : null;
        if (existing != null)
        {
            _newHandlerBox.Text = existing;
            _newHandlerBox.IsEnabled = false;
        }
        else
        {
            _newHandlerBox.IsEnabled = true;
            var eventName = SelectedEventName;
            if (eventName != null && string.IsNullOrWhiteSpace(_newHandlerBox.Text))
                _newHandlerBox.Text = _defaultHandlerFor(eventName);
        }
        _error.Text = "";
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var eventName = SelectedEventName;
        var handler = _newHandlerBox.Text?.Trim() ?? "";
        if (eventName == null || handler.Length == 0)
        {
            _preview.Text = "（请输入处理器函数名）";
            return;
        }
        var binding = _bindingFor(eventName, handler);
        var stub = DesignEventCode.HandlerSignature(handler);
        var exists = _existingHandlers.Contains(handler, StringComparer.Ordinal);
        _preview.Text = binding + "\n" + (exists ? "// 复用已有函数 " + handler : stub);
    }

    private void TryAccept()
    {
        var eventName = SelectedEventName;
        if (eventName == null)
        {
            _error.Text = "请选择事件";
            return;
        }

        var handler = _newHandlerBox.Text?.Trim() ?? "";
        if (!DesignEventCode.IsValidIdentifier(handler))
        {
            _error.Text = "处理器函数名无效：需为合法标识符（字母/下划线开头，仅含字母数字下划线）";
            return;
        }

        if (_handlerChoiceBox.SelectedIndex > 0)
        {
            var existing = _handlerChoiceBox.SelectedItem as string ?? handler;
            Close(new EventBindingWizardResult(eventName, existing));
            return;
        }

        Close(new EventBindingWizardResult(eventName, handler));
    }
}
