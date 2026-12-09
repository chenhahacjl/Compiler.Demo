using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Cocoa.IDE.Design;

/// <summary>
/// IDE 内窗体设计器（Avalonia/C#）：加载/保存 `.Design.co`，工具箱、层级、画布拖拽、
/// 属性编辑、对齐、网格吸附、撤销/重做。与 Co 侧 System.UI.Design 的代码格式互通。
/// </summary>
public sealed class DesignerWindow : Window
{
    private static readonly IBrush CanvasBg = new SolidColorBrush(Color.Parse("#1E1E1E"));
    private static readonly IBrush ItemFill = new SolidColorBrush(Color.Parse("#3A3A3A"));
    private static readonly IBrush ItemFillSelected = new SolidColorBrush(Color.Parse("#35507A"));
    private static readonly IBrush ItemStroke = new SolidColorBrush(Color.Parse("#606060"));
    private static readonly IBrush ItemStrokeSelected = new SolidColorBrush(Color.Parse("#4C9AFF"));

    private readonly DesignDocument _doc = new();
    private readonly DesignHistory _history = new();
    private readonly Canvas _canvas = new();
    private readonly ListBox _hierarchy = new();
    private readonly List<Border> _borders = new();
    private readonly HashSet<int> _selection = new();
    private readonly TextBox _nameBox = new();
    private readonly TextBox _leftBox = new();
    private readonly TextBox _topBox = new();
    private readonly TextBox _wBox = new();
    private readonly TextBox _hBox = new();
    private readonly TextBox _textBox = new();
    private readonly TextBox _selBox = new();
    private readonly TextBox _pathBox = new();
    private readonly TextBlock _status = new() { Text = "ready" };

    private int _primary = -1;
    private bool _snap = true;
    private int _grid = 5;
    private bool _dragActive;
    private Point _dragStart;
    private int _dragPrimaryOrigX;
    private int _dragPrimaryOrigY;
    private readonly Dictionary<int, (int X, int Y)> _dragOrig = new();
    private bool _syncing;

    public DesignerWindow()
    {
        Title = "窗体设计器 (.Design.co)";
        Width = 1040;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel();

        var toolbar = new StackPanel { Spacing = 4, Margin = new Thickness(8) };

        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        addRow.Children.Add(MakeButton("Button", () => Add(DesignItemKind.Button)));
        addRow.Children.Add(MakeButton("Label", () => Add(DesignItemKind.TextBlock)));
        addRow.Children.Add(MakeButton("TextBox", () => Add(DesignItemKind.TextBox)));
        addRow.Children.Add(MakeButton("CheckBox", () => Add(DesignItemKind.CheckBox)));
        addRow.Children.Add(MakeButton("Radio", () => Add(DesignItemKind.RadioButton)));
        addRow.Children.Add(MakeButton("Combo", () => Add(DesignItemKind.ComboBox)));
        addRow.Children.Add(MakeButton("Scroll", () => Add(DesignItemKind.ScrollViewer)));
        addRow.Children.Add(MakeButton("Delete", DeleteSelected));
        addRow.Children.Add(MakeButton("Undo", Undo));
        addRow.Children.Add(MakeButton("Redo", Redo));
        toolbar.Children.Add(addRow);

        var alignRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        alignRow.Children.Add(MakeButton("Align L", () => Align(0)));
        alignRow.Children.Add(MakeButton("Align T", () => Align(1)));
        alignRow.Children.Add(MakeButton("Align R", () => Align(2)));
        alignRow.Children.Add(MakeButton("Align B", () => Align(3)));
        alignRow.Children.Add(MakeButton("Center H", () => Align(4)));
        alignRow.Children.Add(MakeButton("Center V", () => Align(5)));
        alignRow.Children.Add(MakeButton("Snap: on", ToggleSnap));
        alignRow.Children.Add(MakeButton("Save", Save));
        alignRow.Children.Add(MakeButton("Load", Load));
        toolbar.Children.Add(alignRow);

        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        var pathBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(8, 0, 8, 6),
        };
        pathBar.Children.Add(new TextBlock { Text = "文件", VerticalAlignment = VerticalAlignment.Center });
        _pathBox.Text = "Form1.Design.co";
        _pathBox.Width = 320;
        pathBar.Children.Add(_pathBox);
        pathBar.Children.Add(_status);
        DockPanel.SetDock(pathBar, Dock.Top);
        root.Children.Add(pathBar);

        var left = new StackPanel { Spacing = 4, Margin = new Thickness(8, 0, 4, 8), Width = 200 };
        left.Children.Add(new TextBlock { Text = "层级" });
        _hierarchy.Height = 520;
        _hierarchy.SelectionChanged += (_, _) => OnHierarchySelectionChanged();
        left.Children.Add(_hierarchy);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(left);

        var right = new StackPanel { Spacing = 4, Margin = new Thickness(4, 0, 8, 8), Width = 220 };
        right.Children.Add(new TextBlock { Text = "属性" });
        right.Children.Add(Field("Name", _nameBox));
        right.Children.Add(Field("Left", _leftBox));
        right.Children.Add(Field("Top", _topBox));
        right.Children.Add(Field("Width", _wBox));
        right.Children.Add(Field("Height", _hBox));
        right.Children.Add(Field("Text/Items", _textBox));
        right.Children.Add(Field("SelectedIndex", _selBox));
        var apply = new Button { Content = "Apply", HorizontalAlignment = HorizontalAlignment.Stretch };
        apply.Click += (_, _) => ApplyProperties();
        right.Children.Add(apply);
        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(right);

        var canvasHost = new Border
        {
            Margin = new Thickness(4, 0, 4, 8),
            Background = CanvasBg,
            BorderBrush = new SolidColorBrush(Color.Parse("#333333")),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = _canvas,
            },
        };
        _canvas.Background = CanvasBg;
        _canvas.Width = _doc.Width;
        _canvas.Height = _doc.Height;
        _canvas.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, _canvas))
            {
                ClearSelection();
            }
        };
        root.Children.Add(canvasHost);

        Content = root;
        Refresh();
    }

    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }

    private static Control Field(string label, TextBox box)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 11 });
        panel.Children.Add(box);
        return panel;
    }

    private void Add(DesignItemKind kind)
    {
        _history.Record(_doc);
        var item = _doc.AddItem(kind);
        _primary = _doc.Count - 1;
        _selection.Clear();
        _selection.Add(_primary);
        Refresh();
    }

    private void DeleteSelected()
    {
        if (_selection.Count == 0) return;
        _history.Record(_doc);
        foreach (var index in _selection.OrderByDescending(i => i))
        {
            _doc.RemoveAt(index);
        }
        ClearSelection();
        Refresh();
    }

    private void Undo()
    {
        var prev = _history.Undo(_doc);
        if (prev == null) { _status.Text = "nothing to undo"; return; }
        Replace(prev);
        _status.Text = "undo";
    }

    private void Redo()
    {
        var next = _history.Redo(_doc);
        if (next == null) { _status.Text = "nothing to redo"; return; }
        Replace(next);
        _status.Text = "redo";
    }

    private void Replace(DesignDocument doc)
    {
        _doc.Namespace = doc.Namespace;
        _doc.ClassName = doc.ClassName;
        _doc.Title = doc.Title;
        _doc.Width = doc.Width;
        _doc.Height = doc.Height;
        _doc.Clear();
        foreach (var item in doc.Items) _doc.Add(item.Clone());
        ClearSelection();
        Refresh();
    }

    private void ToggleSnap()
    {
        _snap = !_snap;
        _status.Text = _snap ? "snap on" : "snap off";
    }

    private void Align(int mode)
    {
        if (_selection.Count < 2) { _status.Text = "select 2+ for align"; return; }
        var indices = _selection.ToList();
        var minL = indices.Min(i => _doc[i].Left);
        var minT = indices.Min(i => _doc[i].Top);
        var maxR = indices.Max(i => _doc[i].Left + _doc[i].Width);
        var maxB = indices.Max(i => _doc[i].Top + _doc[i].Height);
        _history.Record(_doc);
        foreach (var i in indices)
        {
            var item = _doc[i];
            switch (mode)
            {
                case 0: item.Left = minL; break;
                case 1: item.Top = minT; break;
                case 2: item.Left = maxR - item.Width; break;
                case 3: item.Top = maxB - item.Height; break;
                case 4: item.Left = (minL + maxR - item.Width) / 2; break;
                case 5: item.Top = (minT + maxB - item.Height) / 2; break;
            }
        }
        _status.Text = "aligned";
        Refresh();
    }

    private void ApplyProperties()
    {
        if (_primary < 0 || _primary >= _doc.Count) { _status.Text = "no selection"; return; }
        _history.Record(_doc);
        var item = _doc[_primary];
        if (!string.IsNullOrWhiteSpace(_nameBox.Text)) item.Name = _nameBox.Text!.Trim();
        item.Left = ParseInt(_leftBox.Text, item.Left);
        item.Top = ParseInt(_topBox.Text, item.Top);
        item.Width = Math.Max(16, ParseInt(_wBox.Text, item.Width));
        item.Height = Math.Max(12, ParseInt(_hBox.Text, item.Height));
        item.Text = _textBox.Text ?? "";
        item.SelectedIndex = ParseInt(_selBox.Text, item.SelectedIndex);
        _status.Text = "applied";
        Refresh();
    }

    private void Save()
    {
        var path = string.IsNullOrWhiteSpace(_pathBox.Text) ? "Form1.Design.co" : _pathBox.Text!.Trim();
        File.WriteAllText(path, DesignCodec.Write(_doc));
        _status.Text = "saved " + path;
    }

    private void Load()
    {
        var path = string.IsNullOrWhiteSpace(_pathBox.Text) ? "Form1.Design.co" : _pathBox.Text!.Trim();
        if (!File.Exists(path)) { _status.Text = path + " not found"; return; }
        var doc = DesignCodec.Read(File.ReadAllText(path));
        _history.Clear();
        Replace(doc);
        _status.Text = "loaded " + path;
    }

    private void Refresh()
    {
        _canvas.Width = _doc.Width;
        _canvas.Height = _doc.Height;
        _canvas.Children.Clear();
        _borders.Clear();

        for (var i = 0; i < _doc.Count; i++)
        {
            var index = i;
            var item = _doc[i];
            var border = new Border
            {
                Width = item.Width,
                Height = item.Height,
                Background = _selection.Contains(i) ? ItemFillSelected : ItemFill,
                BorderBrush = _selection.Contains(i) ? ItemStrokeSelected : ItemStroke,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = Preview(item),
                    FontSize = 12,
                    Margin = new Thickness(4, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            Canvas.SetLeft(border, item.Left);
            Canvas.SetTop(border, item.Top);
            border.PointerPressed += (_, e) => OnItemPressed(index, border, e);
            border.PointerMoved += (_, e) => { if (_dragActive) UpdateDrag(e); };
            border.PointerReleased += (_, e) =>
            {
                _dragActive = false;
                _dragOrig.Clear();
                e.Pointer.Capture(null);
                UpdatePropertyFields();
            };
            _canvas.Children.Add(border);
            _borders.Add(border);
        }

        _syncing = true;
        _hierarchy.ItemsSource = _doc.Items.Select((it, i) => $"{i}: {it.Name} ({it.TypeName})").ToList();
        _hierarchy.SelectedIndex = _primary >= 0 && _primary < _doc.Count ? _primary : -1;
        _syncing = false;

        UpdatePropertyFields();
    }

    private static string Preview(DesignItem item)
    {
        return item.Kind switch
        {
            DesignItemKind.ComboBox => item.Text.Split(';').FirstOrDefault() ?? "",
            DesignItemKind.ScrollViewer => "[scroll] " + item.Text,
            _ => item.Text,
        };
    }

    private void UpdatePropertyFields()
    {
        if (_primary < 0 || _primary >= _doc.Count)
        {
            _nameBox.Text = "";
            _leftBox.Text = "";
            _topBox.Text = "";
            _wBox.Text = "";
            _hBox.Text = "";
            _textBox.Text = "";
            _selBox.Text = "";
            return;
        }

        var item = _doc[_primary];
        _nameBox.Text = item.Name;
        _leftBox.Text = item.Left.ToString(CultureInfo.InvariantCulture);
        _topBox.Text = item.Top.ToString(CultureInfo.InvariantCulture);
        _wBox.Text = item.Width.ToString(CultureInfo.InvariantCulture);
        _hBox.Text = item.Height.ToString(CultureInfo.InvariantCulture);
        _textBox.Text = item.Text;
        _selBox.Text = item.SelectedIndex.ToString(CultureInfo.InvariantCulture);
    }

    private void OnItemPressed(int index, Border border, PointerPressedEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl)
        {
            if (!_selection.Remove(index)) _selection.Add(index);
            _primary = index;
        }
        else if (!_selection.Contains(index))
        {
            _selection.Clear();
            _selection.Add(index);
            _primary = index;
        }
        else
        {
            _primary = index;
        }

        _history.Record(_doc);
        _dragActive = true;
        _dragStart = e.GetPosition(_canvas);
        _dragOrig.Clear();
        foreach (var i in _selection)
        {
            if (i >= 0 && i < _doc.Count) _dragOrig[i] = (_doc[i].Left, _doc[i].Top);
        }
        _dragPrimaryOrigX = _doc[index].Left;
        _dragPrimaryOrigY = _doc[index].Top;
        e.Pointer.Capture(border);
        e.Handled = true;
        ApplySelectionVisuals();
    }

    private void UpdateDrag(PointerEventArgs e)
    {
        if (_selection.Count == 0 || !_dragOrig.ContainsKey(_primary)) return;
        var p = e.GetPosition(_canvas);
        var dx = p.X - _dragStart.X;
        var dy = p.Y - _dragStart.Y;
        var ddx = (int)Math.Round(dx);
        var ddy = (int)Math.Round(dy);
        if (_snap)
        {
            ddx = Snap(_dragPrimaryOrigX + ddx) - _dragPrimaryOrigX;
            ddy = Snap(_dragPrimaryOrigY + ddy) - _dragPrimaryOrigY;
        }

        foreach (var pair in _dragOrig)
        {
            var i = pair.Key;
            if (i < 0 || i >= _doc.Count || i >= _borders.Count) continue;
            var left = Math.Max(0, pair.Value.X + ddx);
            var top = Math.Max(0, pair.Value.Y + ddy);
            _doc[i].Left = left;
            _doc[i].Top = top;
            Canvas.SetLeft(_borders[i], left);
            Canvas.SetTop(_borders[i], top);
        }
    }

    private int Snap(int value)
    {
        if (!_snap || _grid <= 0) return value;
        var half = _grid / 2;
        return (value + half) / _grid * _grid;
    }

    private void OnHierarchySelectionChanged()
    {
        if (_syncing) return;
        var index = _hierarchy.SelectedIndex;
        if (index < 0 || index >= _doc.Count) { ClearSelection(); return; }
        _selection.Clear();
        _selection.Add(index);
        _primary = index;
        ApplySelectionVisuals();
        UpdatePropertyFields();
    }

    private void ClearSelection()
    {
        _selection.Clear();
        _primary = -1;
        ApplySelectionVisuals();
        _syncing = true;
        _hierarchy.SelectedIndex = -1;
        _syncing = false;
        UpdatePropertyFields();
    }

    private void ApplySelectionVisuals()
    {
        for (var i = 0; i < _borders.Count; i++)
        {
            var selected = _selection.Contains(i);
            _borders[i].Background = selected ? ItemFillSelected : ItemFill;
            _borders[i].BorderBrush = selected ? ItemStrokeSelected : ItemStroke;
        }
    }

    private static int ParseInt(string? text, int fallback) =>
        int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
}
