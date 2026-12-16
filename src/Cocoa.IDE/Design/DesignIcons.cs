using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Cocoa.IDE.Design;

/// <summary>工具箱/文档大纲里的小图标（纯矢量绘制，不依赖图标字体）。</summary>
internal static class DesignIcons
{
    private static readonly IBrush IconFill = new SolidColorBrush(Color.Parse("#243247"));

    private static IBrush Accent(string hex) => new SolidColorBrush(Color.Parse(hex));

    /// <summary>窗体节点图标（标题栏 + 客户区）。</summary>
    public static Control Window(double size = 16)
    {
        var stroke = Accent("#8AB4F8");
        var body = new Border
        {
            Width = size - 2,
            Height = size - 5,
            CornerRadius = new CornerRadius(2),
            Background = IconFill,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var title = new Border
        {
            Height = 3,
            Background = stroke,
            CornerRadius = new CornerRadius(2, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };

        var frame = new Grid { Width = size - 2, Height = size - 5 };
        frame.Children.Add(body);
        frame.Children.Add(title);

        return new Panel
        {
            Width = size,
            Height = size,
            Children = { frame },
        };
    }

    /// <summary>控件类型图标。</summary>
    public static Control Create(DesignItemKind kind, double size = 16)
    {
        var icon = new Panel
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        switch (kind)
        {
            case DesignItemKind.Button:
            {
                var stroke = Accent("#4C9AFF");
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 6,
                    CornerRadius = new CornerRadius(3),
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new Border
                {
                    Width = size - 8,
                    Height = 2,
                    CornerRadius = new CornerRadius(1),
                    Background = stroke,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            }

            case DesignItemKind.TextBlock:
            {
                icon.Children.Add(new TextBlock
                {
                    Text = "A",
                    FontSize = 12,
                    FontWeight = FontWeight.Bold,
                    Foreground = Accent("#E6E6E6"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            }

            case DesignItemKind.TextBox:
            {
                var frame = new Border
                {
                    Width = size - 2,
                    Height = size - 6,
                    Background = IconFill,
                    BorderBrush = Accent("#9CDCFE"),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                icon.Children.Add(frame);
                icon.Children.Add(new Rectangle
                {
                    Width = 1,
                    Height = 5,
                    Fill = Accent("#9CDCFE"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 0, 0),
                });
                break;
            }

            case DesignItemKind.CheckBox:
            {
                var stroke = Accent("#73C991");
                icon.Children.Add(new Border
                {
                    Width = size - 5,
                    Height = size - 5,
                    CornerRadius = new CornerRadius(2),
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new TextBlock
                {
                    Text = "✓",
                    FontSize = 8,
                    Foreground = stroke,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, 0),
                });
                break;
            }

            case DesignItemKind.RadioButton:
            {
                var stroke = Accent("#73C991");
                icon.Children.Add(new Ellipse
                {
                    Width = size - 4,
                    Height = size - 4,
                    Stroke = stroke,
                    StrokeThickness = 1,
                    Fill = IconFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = stroke,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            }

            case DesignItemKind.ComboBox:
            {
                var stroke = Accent("#9CDCFE");
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 6,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new TextBlock
                {
                    Text = "▾",
                    FontSize = 7,
                    Foreground = stroke,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 2, 0),
                });
                break;
            }

            case DesignItemKind.ListBox:
            {
                var stroke = Accent("#9CDCFE");
                var frame = new Border
                {
                    Width = size - 2,
                    Height = size - 4,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var rows = new StackPanel
                {
                    Spacing = 1.5,
                    Margin = new Thickness(2, 2, 2, 2),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                for (var i = 0; i < 3; i++)
                {
                    rows.Children.Add(new Border
                    {
                        Height = 1.5,
                        Background = i == 0 ? stroke : Accent("#6A6A6A"),
                    });
                }
                frame.Child = rows;
                icon.Children.Add(frame);
                break;
            }

            case DesignItemKind.UserControl:
            {
                var stroke = Accent("#4C9AFF");
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 2,
                    CornerRadius = new CornerRadius(2),
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new Border
                {
                    Width = 5,
                    Height = 3,
                    Background = Accent("#DCDCAA"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(3, 3, 0, 0),
                });
                icon.Children.Add(new Border
                {
                    Width = 6,
                    Height = 2,
                    Background = stroke,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 3, 3),
                });
                break;
            }

            case DesignItemKind.Panel:
            {
                var stroke = Accent("#DCDCAA");
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 2,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new Border
                {
                    Width = 5,
                    Height = 5,
                    Background = stroke,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(4, 4, 0, 0),
                });
                icon.Children.Add(new Border
                {
                    Width = 4,
                    Height = 1.5,
                    Background = stroke,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 2, 3),
                });
                break;
            }

            case DesignItemKind.GroupBox:
            {
                var stroke = Accent("#DCDCAA");
                var frame = new Border
                {
                    Width = size - 2,
                    Height = size - 3,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var body = new StackPanel
                {
                    Spacing = 1.5,
                    Margin = new Thickness(2, 4, 2, 2),
                };
                body.Children.Add(new Border { Height = 2, Background = stroke });
                body.Children.Add(new Border { Height = 1.5, Background = Accent("#6A6A6A") });
                frame.Child = body;
                icon.Children.Add(frame);
                break;
            }

            case DesignItemKind.NumericUpDown:
            {
                var stroke = Accent("#9CDCFE");
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 6,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new TextBlock
                {
                    Text = "±",
                    FontSize = 9,
                    Foreground = stroke,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, 0),
                });
                break;
            }

            case DesignItemKind.ProgressBar:
            {
                var stroke = Accent("#4EC9B0");
                var frame = new Border
                {
                    Width = size - 2,
                    Height = 6,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new Border
                    {
                        Width = size - 8,
                        Height = 2,
                        Background = stroke,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                icon.Children.Add(frame);
                break;
            }

            case DesignItemKind.Slider:
            {
                var stroke = Accent("#4C9AFF");
                icon.Children.Add(new Rectangle
                {
                    Width = size - 3,
                    Height = 2,
                    Fill = Accent("#6A6A6A"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Fill = stroke,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(size * 0.25, 0, 0, 0),
                });
                break;
            }

            case DesignItemKind.Separator:
            {
                icon.Children.Add(new Rectangle
                {
                    Width = size - 3,
                    Height = 2,
                    Fill = Accent("#DCDCAA"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            }

            case DesignItemKind.TabControl:
            {
                var stroke = Accent("#DCDCAA");
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 4,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1),
                });
                icon.Children.Add(new Border
                {
                    Width = 5,
                    Height = 3,
                    Background = stroke,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(2, 1, 0, 0),
                });
                icon.Children.Add(new Border
                {
                    Width = 5,
                    Height = 3,
                    Background = Accent("#6A6A6A"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(8, 1, 0, 0),
                });
                break;
            }

            case DesignItemKind.TreeView:
            {
                var stroke = Accent("#73C991");
                var lines = new StackPanel
                {
                    Spacing = 2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                lines.Children.Add(new Border { Width = size - 4, Height = 2, Background = stroke });
                lines.Children.Add(new Border { Width = size - 8, Height = 2, Background = stroke, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 0, 0) });
                lines.Children.Add(new Border { Width = size - 10, Height = 2, Background = Accent("#6A6A6A"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(5, 0, 0, 0) });
                icon.Children.Add(lines);
                break;
            }

            case DesignItemKind.ListView:
            {
                var stroke = Accent("#9CDCFE");
                var frame = new Border
                {
                    Width = size - 2,
                    Height = size - 4,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var rows = new StackPanel { Spacing = 1.5, Margin = new Thickness(2, 2, 2, 2) };
                rows.Children.Add(new Border { Height = 2, Background = stroke });
                for (var i = 0; i < 3; i++)
                    rows.Children.Add(new Border { Height = 1.5, Background = i == 0 ? stroke : Accent("#6A6A6A") });
                frame.Child = rows;
                icon.Children.Add(frame);
                break;
            }

            case DesignItemKind.DataGridView:
            {
                var stroke = Accent("#73C991");
                var grid = new StackPanel
                {
                    Spacing = 1,
                    Margin = new Thickness(3, 3, 3, 3),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                for (var r = 0; r < 3; r++)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
                    for (var c = 0; c < 3; c++)
                    {
                        row.Children.Add(new Border
                        {
                            Width = 2.5,
                            Height = 2.2,
                            Background = r == 0 ? stroke : Accent("#6A6A6A"),
                        });
                    }
                    grid.Children.Add(row);
                }
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 2,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = grid,
                });
                break;
            }

            case DesignItemKind.MenuStrip:
            {
                var stroke = Accent("#DCDCAA");
                var items = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                items.Children.Add(new Border { Width = 4, Height = 2.5, Background = stroke });
                items.Children.Add(new Border { Width = 3, Height = 2.5, Background = stroke });
                items.Children.Add(new Border { Width = 3, Height = 2.5, Background = Accent("#6A6A6A") });
                icon.Children.Add(items);
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = 1,
                    Background = stroke,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 2),
                });
                break;
            }

            case DesignItemKind.ContextMenuStrip:
            {
                var stroke = Accent("#DCDCAA");
                var box = new Border
                {
                    Width = size - 4,
                    Height = size - 4,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var rows = new StackPanel
                {
                    Spacing = 1.5,
                    Margin = new Thickness(2, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                rows.Children.Add(new Border { Height = 1.5, Background = stroke });
                rows.Children.Add(new Border { Height = 1.5, Width = 6, HorizontalAlignment = HorizontalAlignment.Left, Background = Accent("#6A6A6A") });
                rows.Children.Add(new Border { Height = 1.5, Width = 5, HorizontalAlignment = HorizontalAlignment.Left, Background = Accent("#6A6A6A") });
                box.Child = rows;
                icon.Children.Add(box);
                break;
            }

            case DesignItemKind.ToolStrip:
            {
                var stroke = Accent("#4C9AFF");
                var items = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                items.Children.Add(new Border { Width = 5, Height = 7, Background = IconFill, BorderBrush = stroke, BorderThickness = new Thickness(1) });
                items.Children.Add(new Border { Width = 5, Height = 7, Background = IconFill, BorderBrush = Accent("#6A6A6A"), BorderThickness = new Thickness(1) });
                icon.Children.Add(items);
                break;
            }

            case DesignItemKind.FlowLayoutPanel:
            {
                var stroke = Accent("#9CDCFE");
                var wrap = new WrapPanel
                {
                    Width = size - 4,
                    Height = size - 4,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                for (var i = 0; i < 4; i++)
                {
                    wrap.Children.Add(new Border
                    {
                        Width = 5,
                        Height = 5,
                        Margin = new Thickness(0.5),
                        Background = IconFill,
                        BorderBrush = i < 2 ? stroke : Accent("#6A6A6A"),
                        BorderThickness = new Thickness(1),
                    });
                }
                icon.Children.Add(wrap);
                break;
            }

            case DesignItemKind.SplitContainer:
            {
                var stroke = Accent("#DCDCAA");
                icon.Children.Add(new Border
                {
                    Width = size - 2,
                    Height = size - 4,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new Border
                {
                    Width = 2,
                    Height = size - 4,
                    Background = Accent("#4C9AFF"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            }

            case DesignItemKind.StatusStrip:
            {
                var stroke = Accent("#9CDCFE");
                var bar = new Border
                {
                    Width = size - 2,
                    Height = 5,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 2),
                };
                var segments = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, Margin = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center };
                segments.Children.Add(new Border { Width = 4, Height = 1.5, Background = stroke });
                segments.Children.Add(new Border { Width = 3, Height = 1.5, Background = Accent("#6A6A6A") });
                bar.Child = segments;
                icon.Children.Add(bar);
                break;
            }

            default:
            {
                var stroke = Accent("#C586C0");
                icon.Children.Add(new Border
                {
                    Width = size - 4,
                    Height = size - 4,
                    Background = IconFill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                icon.Children.Add(new TextBlock
                {
                    Text = "↕",
                    FontSize = 8,
                    Foreground = stroke,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            }
        }

        return icon;
    }
}
