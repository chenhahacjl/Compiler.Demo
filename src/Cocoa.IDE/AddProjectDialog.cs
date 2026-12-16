using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Cocoa.IDE.Services;

namespace Cocoa.IDE;

/// <summary>“向当前解决方案添加新建项目”对话框：选择模板 + 输入项目名。</summary>
public sealed class AddProjectDialog : Window
{
    private static readonly string[] BackendLabels = { "托管 (Managed)", "原生 (Native)" };

    private readonly ComboBox _templates;
    private readonly ComboBox _backend;
    private readonly TextBox _name;

    public AddProjectDialog()
    {
        Title = "新建项目";
        Width = 460;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeBrushes.Brush("PanelBrush");

        var specs = NewProjectService.LoadSpecs()
            .Where(s => s.Special != "Solution")
            .ToList();

        var root = new StackPanel
        {
            Margin = new Thickness(IdeMetrics.DialogPadding),
            Spacing = IdeMetrics.RowSpacing,
        };
        root.Children.Add(new TextBlock
        {
            Text = "将新建项目添加到当前解决方案：",
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("TextBrush"),
        });

        TextBlock FieldLabel(string text) => new()
        {
            Text = text,
            FontSize = IdeMetrics.BodyFontSize,
            Foreground = ThemeBrushes.Brush("SubtleTextBrush"),
            Margin = new Thickness(0, 4, 0, 0),
        };

        root.Children.Add(FieldLabel("模板"));
        _templates = new ComboBox
        {
            ItemsSource = specs.Select(s => s.Label).ToList(),
            SelectedIndex = specs.Count > 0 ? 0 : -1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        root.Children.Add(_templates);

        root.Children.Add(FieldLabel("后端"));
        _backend = new ComboBox
        {
            ItemsSource = BackendLabels.ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        root.Children.Add(_backend);

        root.Children.Add(FieldLabel("项目名称"));
        _name = new TextBox { Watermark = "MyLibrary" };
        root.Children.Add(_name);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var ok = new Button { Content = "确定", MinWidth = IdeMetrics.DialogButtonMinWidth, IsDefault = true };
        ok.Click += (_, _) =>
        {
            var label = _templates.SelectedItem as string;
            var spec = specs.FirstOrDefault(s => s.Label == label) ?? specs.FirstOrDefault();
            var name = _name.Text?.Trim();
            if (spec == null || string.IsNullOrWhiteSpace(name)) return;
            var backend = _backend.SelectedIndex == 1 ? "Native" : "Managed";
            Close(new NewProjectIntoResult(spec.Key, name, backend));
        };
        var cancel = new Button { Content = "取消", MinWidth = IdeMetrics.DialogButtonMinWidth, IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);

        Content = root;
        _name.AttachedToVisualTree += (_, _) => _name.Focus();
    }
}

public sealed record NewProjectIntoResult(string Template, string Name, string? Backend);
