using System;
using System.Collections.Generic;

namespace Cocoa.IDE.Design;

/// <summary>设计期控件类型（与 Co 侧 System.UI.Design.DesignItemKind 对齐）。</summary>
public enum DesignItemKind
{
    Button = 0,
    TextBlock = 1,
    TextBox = 2,
    CheckBox = 3,
    RadioButton = 4,
    ComboBox = 5,
    ScrollViewer = 6,
    ListBox = 7,
}

/// <summary>设计期控件快照（对应 Co 侧 DesignItem）。</summary>
public sealed class DesignItem
{
    public string Name { get; set; } = "";
    public DesignItemKind Kind { get; set; } = DesignItemKind.Button;
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; } = 100;
    public int Height { get; set; } = 28;

    /// <summary>普通控件显示文本；ComboBox 为 ';' 分隔候选项；ScrollViewer 为内容文本。</summary>
    public string Text { get; set; } = "";

    public int SelectedIndex { get; set; }

    /// <summary>事件/命令表达式（写到 `控件.Command = ...`，如 `new CalcCommand(this, "1")`）。</summary>
    public string Command { get; set; } = "";

    /// <summary>事件绑定：事件名 → 处理器函数名（生成 `控件.事件 += 函数名`，签名 `(sender: Object, e: EventArgs)`）。</summary>
    public Dictionary<string, string> Events { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>是否可获得焦点（按钮默认 true；键盘统一的窗体设为 false，避免 Enter 双触发）。</summary>
    public bool Focusable { get; set; } = true;

    /// <summary>运行时是否显示（设计器画布始终显示，便于继续编辑）。</summary>
    public bool Visible { get; set; } = true;

    /// <summary>运行时是否可用（生成 `IsEnabled = false`）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>CheckBox / RadioButton 的默认勾选状态（生成 `IsChecked = true`）。</summary>
    public bool Checked { get; set; }

    /// <summary>鼠标悬停提示（生成 `ToolTip = "..."`）。</summary>
    public string ToolTip { get; set; } = "";

    /// <summary>TextBox 最大字符数（运行时默认 128）。</summary>
    public int MaxLength { get; set; } = 128;

    /// <summary>Button 的对话框返回值（None/OK/Cancel/...；None 时不生成）。</summary>
    public string DialogResult { get; set; } = "None";

    /// <summary>文字颜色（ImGuiStyle.Abgr 的 ABGR 整数；0 = 主题默认）。</summary>
    public int Foreground { get; set; }

    /// <summary>背景颜色（0 = 控件主题默认；TextBlock 默认透明）。</summary>
    public int Background { get; set; }

    /// <summary>字号（像素；0 = 主题默认 15）。</summary>
    public double FontSize { get; set; }

    /// <summary>Tab 键焦点顺序（0 起；数字小的先获得焦点）。</summary>
    public int TabIndex { get; set; }

    /// <summary>是否已显式设置 TabIndex（用于 .Design.co 往返；未设置时不生成）。</summary>
    public bool TabIndexSet { get; set; }

    public string TypeName => Kind switch
    {
        DesignItemKind.TextBlock => "TextBlock",
        DesignItemKind.TextBox => "TextBox",
        DesignItemKind.CheckBox => "CheckBox",
        DesignItemKind.RadioButton => "RadioButton",
        DesignItemKind.ComboBox => "ComboBox",
        DesignItemKind.ScrollViewer => "ScrollViewer",
        DesignItemKind.ListBox => "ListBox",
        _ => "Button",
    };

    public DesignItem Clone()
    {
        var copy = new DesignItem
        {
            Name = Name,
            Kind = Kind,
            Left = Left,
            Top = Top,
            Width = Width,
            Height = Height,
            Text = Text,
            SelectedIndex = SelectedIndex,
            Command = Command,
            Focusable = Focusable,
            Visible = Visible,
            Enabled = Enabled,
            Checked = Checked,
            ToolTip = ToolTip,
            MaxLength = MaxLength,
            DialogResult = DialogResult,
            Foreground = Foreground,
            Background = Background,
            FontSize = FontSize,
            TabIndex = TabIndex,
            TabIndexSet = TabIndexSet,
        };
        foreach (var pair in Events)
            copy.Events[pair.Key] = pair.Value;
        return copy;
    }
}

/// <summary>设计期窗体文档（对应 Co 侧 DesignDocument）。</summary>
public sealed class DesignDocument
{
    private readonly List<DesignItem> _items = new();

    public string Namespace { get; set; } = "DesignerDemo";
    public string ClassName { get; set; } = "Form1";
    public string Title { get; set; } = "Form1";
    public int Width { get; set; } = 640;
    public int Height { get; set; } = 480;

    /// <summary>窗体背景色（0 = 主题 WindowBg）。</summary>
    public int Background { get; set; }

    /// <summary>窗体级事件：事件名 → 处理器函数名（Load / Shown / FormClosing / FormClosed）。</summary>
    public Dictionary<string, string> Events { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<DesignItem> Items => _items;
    public int Count => _items.Count;
    public DesignItem this[int index] => _items[index];

    /// <summary>文档里是否已有显式 Tab 顺序（决定新增控件是否接着编号）。</summary>
    public bool HasExplicitTabOrder
    {
        get
        {
            foreach (var item in _items)
            {
                if (item.TabIndexSet)
                    return true;
            }
            return false;
        }
    }

    /// <summary>下一个可用的 TabIndex（没有显式顺序时为 0）。</summary>
    public int NextTabIndex()
    {
        var max = -1;
        foreach (var item in _items)
        {
            if (item.TabIndexSet && item.TabIndex > max)
                max = item.TabIndex;
        }
        return max + 1;
    }

    public void Clear() => _items.Clear();

    public void Add(DesignItem item) => _items.Add(item);

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        _items.RemoveAt(index);
    }

    /// <summary>层级重排：把 sourceIndex 移到 targetIndex。</summary>
    public void Move(int sourceIndex, int targetIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= _items.Count ||
            targetIndex < 0 || targetIndex >= _items.Count ||
            sourceIndex == targetIndex) return;

        var item = _items[sourceIndex];
        _items.RemoveAt(sourceIndex);
        _items.Insert(targetIndex, item);
    }

    public string NextName(DesignItemKind kind)
    {
        var prefix = kind switch
        {
            DesignItemKind.TextBlock => "textBlock",
            DesignItemKind.TextBox => "textBox",
            DesignItemKind.CheckBox => "checkBox",
            DesignItemKind.RadioButton => "radioButton",
            DesignItemKind.ComboBox => "comboBox",
            DesignItemKind.ScrollViewer => "scrollViewer",
            DesignItemKind.ListBox => "listBox",
            _ => "button",
        };
        return prefix + (_items.Count + 1);
    }

    public DesignItem AddItem(DesignItemKind kind)
    {
        var item = new DesignItem
        {
            Kind = kind,
            Name = NextName(kind),
            Left = 20 + _items.Count * 8,
            Top = 20 + _items.Count * 8,
            Width = 120,
            Height = 28,
            Text = "Button",
        };

        switch (kind)
        {
            case DesignItemKind.TextBlock:
                item.Text = "Label";
                item.Width = 100;
                item.Height = 18;
                break;
            case DesignItemKind.TextBox:
                item.Text = "";
                item.Width = 160;
                item.Height = 24;
                break;
            case DesignItemKind.CheckBox:
                item.Text = "Check";
                item.Width = 100;
                item.Height = 18;
                break;
            case DesignItemKind.RadioButton:
                item.Text = "Radio";
                item.Width = 100;
                item.Height = 18;
                break;
            case DesignItemKind.ComboBox:
                item.Text = "Alpha;Beta;Gamma";
                item.Width = 160;
                item.Height = 24;
                break;
            case DesignItemKind.ScrollViewer:
                item.Text = "scroll content";
                item.Width = 180;
                item.Height = 120;
                break;
            case DesignItemKind.ListBox:
                item.Text = "Alpha;Beta;Gamma";
                item.Width = 160;
                item.Height = 100;
                item.SelectedIndex = 0;
                break;
        }

        _items.Add(item);
        return item;
    }

    public DesignDocument Clone()
    {
        var copy = new DesignDocument
        {
            Namespace = Namespace,
            ClassName = ClassName,
            Title = Title,
            Width = Width,
            Height = Height,
            Background = Background,
        };
        foreach (var pair in Events)
            copy.Events[pair.Key] = pair.Value;
        foreach (var item in _items) copy.Add(item.Clone());
        return copy;
    }
}

/// <summary>文档快照撤销/重做（对应 Co 侧 DesignHistory）。</summary>
public sealed class DesignHistory
{
    private readonly List<DesignDocument> _undo = new();
    private readonly List<DesignDocument> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    public void Record(DesignDocument doc)
    {
        _undo.Add(doc.Clone());
        _redo.Clear();
    }

    public DesignDocument? Undo(DesignDocument current)
    {
        if (_undo.Count == 0) return null;
        _redo.Add(current.Clone());
        var prev = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        return prev;
    }

    public DesignDocument? Redo(DesignDocument current)
    {
        if (_redo.Count == 0) return null;
        _undo.Add(current.Clone());
        var next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        return next;
    }
}
