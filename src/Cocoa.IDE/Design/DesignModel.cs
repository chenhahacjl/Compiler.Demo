using System;
using System.Collections.Generic;
using System.Linq;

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
    Panel = 8,
    GroupBox = 9,
    UserControl = 10,
    NumericUpDown = 11,
    ProgressBar = 12,
    Slider = 13,
    Separator = 14,
    TreeView = 15,
    TabControl = 16,
    ListView = 17,
    DataGridView = 18,
    MenuStrip = 19,
    ToolStrip = 20,
    StatusStrip = 21,
    FlowLayoutPanel = 22,
    SplitContainer = 23,
    ContextMenuStrip = 24,
}

/// <summary>FlowLayoutPanel 流式方向（与运行时 FlowDirection 对齐）。</summary>
public enum DesignFlowDirection
{
    LeftToRight = 0,
    TopDown = 1,
    RightToLeft = 2,
    BottomUp = 3,
}

/// <summary>WinForms DockStyle 数值与运行时 System.UI.DockStyle 对齐。</summary>
public enum DesignDockStyle
{
    None = 0,
    Top = 1,
    Bottom = 2,
    Left = 3,
    Right = 4,
    Fill = 5,
}

/// <summary>设计期控件快照（对应 Co 侧 DesignItem）。</summary>
public sealed class DesignItem
{
    public string Name { get; set; } = "";
    public DesignItemKind Kind { get; set; } = DesignItemKind.Button;

    /// <summary>UserControl 实例的自定义类名（如 `MyWidget`）；普通控件为空。</summary>
    public string CustomType { get; set; } = "";

    /// <summary>父容器（Panel / GroupBox）；null 表示直接位于窗体画布上。</summary>
    public DesignItem? Parent { get; set; }

    /// <summary>设计期锁定：禁止在画布上拖动/缩放/删除/对齐/分布（仅设计器使用，写入 .Design.co 注释）。</summary>
    public bool IsLocked { get; set; }

    /// <summary>设计期坐标始终是相对窗体客户区的绝对坐标；容器子项写入 .Design.co 时转为相对坐标。</summary>
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; } = 100;
    public int Height { get; set; } = 28;

    /// <summary>普通控件显示文本；ComboBox/ListBox/Strip 为 ';' 分隔条目；ListView/DataGridView 为 ';' 分隔行（'|' 分隔单元格）；ScrollViewer 为内容文本。</summary>
    public string Text { get; set; } = "";

    /// <summary>ListView/DataGridView 的列标题（';' 分隔）。</summary>
    public string Columns { get; set; } = "";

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

    /// <summary>TextBox 多行模式。</summary>
    public bool Multiline { get; set; }

    /// <summary>TextBox / DataGridView 只读。</summary>
    public bool ReadOnly { get; set; }

    /// <summary>TextBox 密码掩码字符（空串 = 不掩码）。</summary>
    public string PasswordChar { get; set; } = "";

    /// <summary>ListView 每行显示复选框。</summary>
    public bool ListCheckBoxes { get; set; }

    /// <summary>FlowLayoutPanel 流式方向。</summary>
    public DesignFlowDirection FlowDirection { get; set; } = DesignFlowDirection.LeftToRight;

    /// <summary>FlowLayoutPanel 是否自动换行/换列（默认 true）。</summary>
    public bool WrapContents { get; set; } = true;

    /// <summary>SplitContainer 分隔条方向（true = 左右分栏 Vertical，false = 上下分栏 Horizontal）。</summary>
    public bool SplitVertical { get; set; } = true;

    /// <summary>SplitContainer 分隔条位置（像素）。</summary>
    public double SplitterDistance { get; set; } = 100;

    /// <summary>SplitContainer 分隔条宽度（像素）。</summary>
    public double SplitterWidth { get; set; } = 4;

    /// <summary>绑定到该控件的右键菜单名称（ContextMenuStrip.Name；空 = 不绑定）。</summary>
    public string ContextMenuName { get; set; } = "";

    /// <summary>Button 的对话框返回值（None/OK/Cancel/...；None 时不生成）。</summary>
    public string DialogResult { get; set; } = "None";

    /// <summary>文字颜色（ImGuiStyle.Abgr 的 ABGR 整数；0 = 主题默认）。</summary>
    public int Foreground { get; set; }

    /// <summary>背景颜色（0 = 控件主题默认；TextBlock 默认透明）。</summary>
    public int Background { get; set; }

    /// <summary>字号（像素；0 = 主题默认 15）。</summary>
    public double FontSize { get; set; }

    /// <summary>WinForms DockStyle：None/Top/Bottom/Left/Right/Fill。</summary>
    public DesignDockStyle Dock { get; set; } = DesignDockStyle.None;

    /// <summary>WinForms Anchor 位值：Top=1/Bottom=2/Left=4/Right=8；默认 Top | Left = 5。</summary>
    public int Anchor { get; set; } = 5;

    /// <summary>是否使用默认布局（Dock=None 且 Anchor=Top|Left）。</summary>
    public bool HasDefaultLayout => Dock == DesignDockStyle.None && Anchor == 5;

    /// <summary>数值控件（NumericUpDown/Slider/ProgressBar）的最小值。</summary>
    public double Minimum { get; set; }

    /// <summary>数值控件的最大值（NumericUpDown 默认 100，Slider/ProgressBar 默认 1）。</summary>
    public double Maximum { get; set; } = 1;

    /// <summary>数值控件的当前值。</summary>
    public double Value { get; set; }

    /// <summary>Slider 的整数模式（IsInteger）。</summary>
    public bool IsInteger { get; set; }

    /// <summary>父容器为 TabControl 时，该控件所属页签下标（0 起）。</summary>
    public int TabPageIndex { get; set; }

    /// <summary>四边外边距（生成 Margin = new Thickness(l,t,r,b)）。</summary>
    public double MarginLeft { get; set; }
    public double MarginTop { get; set; }
    public double MarginRight { get; set; }
    public double MarginBottom { get; set; }

    /// <summary>最小/最大尺寸（0 = 不限制）。</summary>
    public double MinWidth { get; set; }
    public double MaxWidth { get; set; }
    public double MinHeight { get; set; }
    public double MaxHeight { get; set; }

    /// <summary>Tab 键焦点顺序（0 起；数字小的先获得焦点）。</summary>
    public int TabIndex { get; set; }

    /// <summary>是否已显式设置 TabIndex（用于 .Design.co 往返；未设置时不生成）。</summary>
    public bool TabIndexSet { get; set; }

    /// <summary>是否可容纳子控件（Panel / GroupBox / TabControl / FlowLayoutPanel）。</summary>
    public bool IsContainer =>
        Kind is DesignItemKind.Panel or DesignItemKind.GroupBox or DesignItemKind.TabControl
            or DesignItemKind.FlowLayoutPanel;

    /// <summary>参与 Tab 顺序/焦点属性生成的控件类型（容器、TextBlock、菜单栏/状态栏与纯展示控件不参与）。</summary>
    public bool IsFocusControl =>
        Kind is not (DesignItemKind.TextBlock or DesignItemKind.Panel or DesignItemKind.GroupBox
            or DesignItemKind.TabControl or DesignItemKind.ProgressBar or DesignItemKind.Separator
            or DesignItemKind.MenuStrip or DesignItemKind.StatusStrip
            or DesignItemKind.FlowLayoutPanel or DesignItemKind.SplitContainer
            or DesignItemKind.ContextMenuStrip);

    /// <summary>是否是非可视组件（ContextMenuStrip 在运行时单独实例化并由控件右键触发，不加入画布）。</summary>
    public bool IsComponent => Kind == DesignItemKind.ContextMenuStrip;

    /// <summary>容器内容区的左上角（设计期绝对坐标）：GroupBox 有标题栏与内边距，TabControl 顶部有 28px 页签条。</summary>
    public (int X, int Y) ContentOrigin => Kind switch
    {
        DesignItemKind.GroupBox => (Left + 8, Top + 24),
        DesignItemKind.TabControl => (Left, Top + 28),
        _ => (Left, Top),
    };

    public string TypeName => Kind switch
    {
        DesignItemKind.TextBlock => "TextBlock",
        DesignItemKind.TextBox => "TextBox",
        DesignItemKind.CheckBox => "CheckBox",
        DesignItemKind.RadioButton => "RadioButton",
        DesignItemKind.ComboBox => "ComboBox",
        DesignItemKind.ScrollViewer => "ScrollViewer",
        DesignItemKind.ListBox => "ListBox",
        DesignItemKind.Panel => "Panel",
        DesignItemKind.GroupBox => "GroupBox",
        DesignItemKind.NumericUpDown => "NumericUpDown",
        DesignItemKind.ProgressBar => "ProgressBar",
        DesignItemKind.Slider => "Slider",
        DesignItemKind.Separator => "Separator",
        DesignItemKind.TreeView => "TreeView",
        DesignItemKind.TabControl => "TabControl",
        DesignItemKind.ListView => "ListView",
        DesignItemKind.DataGridView => "DataGridView",
        DesignItemKind.MenuStrip => "MenuStrip",
        DesignItemKind.ToolStrip => "ToolStrip",
        DesignItemKind.StatusStrip => "StatusStrip",
        DesignItemKind.FlowLayoutPanel => "FlowLayoutPanel",
        DesignItemKind.SplitContainer => "SplitContainer",
        DesignItemKind.ContextMenuStrip => "ContextMenuStrip",
        DesignItemKind.UserControl => string.IsNullOrWhiteSpace(CustomType) ? "UserControl" : CustomType,
        _ => "Button",
    };

    public DesignItem Clone()
    {
        var copy = new DesignItem
        {
            Name = Name,
            Kind = Kind,
            CustomType = CustomType,
            Parent = null,
            IsLocked = IsLocked,
            Left = Left,
            Top = Top,
            Width = Width,
            Height = Height,
            Text = Text,
            Columns = Columns,
            SelectedIndex = SelectedIndex,
            Command = Command,
            Focusable = Focusable,
            Visible = Visible,
            Enabled = Enabled,
            Checked = Checked,
            ToolTip = ToolTip,
            MaxLength = MaxLength,
            Multiline = Multiline,
            ReadOnly = ReadOnly,
            PasswordChar = PasswordChar,
            ListCheckBoxes = ListCheckBoxes,
            FlowDirection = FlowDirection,
            WrapContents = WrapContents,
            SplitVertical = SplitVertical,
            SplitterDistance = SplitterDistance,
            SplitterWidth = SplitterWidth,
            ContextMenuName = ContextMenuName,
            DialogResult = DialogResult,
            Foreground = Foreground,
            Background = Background,
            FontSize = FontSize,
            Dock = Dock,
            Anchor = Anchor,
            Minimum = Minimum,
            Maximum = Maximum,
            Value = Value,
            IsInteger = IsInteger,
            TabPageIndex = TabPageIndex,
            MarginLeft = MarginLeft,
            MarginTop = MarginTop,
            MarginRight = MarginRight,
            MarginBottom = MarginBottom,
            MinWidth = MinWidth,
            MaxWidth = MaxWidth,
            MinHeight = MinHeight,
            MaxHeight = MaxHeight,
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

    /// <summary>true = 设计的是 UserControl（基类 UserControl，不生成 Title/窗体事件）；false = Window 窗体。</summary>
    public bool IsUserControl { get; set; }

    public int Width { get; set; } = 640;
    public int Height { get; set; } = 480;

    /// <summary>窗体背景色（0 = 主题 WindowBg）。</summary>
    public int Background { get; set; }

    /// <summary>窗体/UserControl 根 Padding（f32，默认 0）。</summary>
    public double Padding { get; set; }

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

    public int IndexOf(DesignItem? item)
    {
        if (item == null) return -1;
        for (var i = 0; i < _items.Count; i++)
            if (ReferenceEquals(_items[i], item)) return i;
        return -1;
    }

    /// <summary>判断 item 是否位于 ancestor 的子树内（不含自身）。</summary>
    public static bool IsDescendantOf(DesignItem item, DesignItem ancestor)
    {
        var p = item.Parent;
        while (p != null)
        {
            if (ReferenceEquals(p, ancestor)) return true;
            p = p.Parent;
        }
        return false;
    }

    /// <summary>节点在树中的深度（根级控件为 0）。</summary>
    public int GetDepth(int index)
    {
        if (index < 0 || index >= _items.Count) return 0;
        var depth = 0;
        var p = _items[index].Parent;
        while (p != null && IndexOf(p) >= 0)
        {
            depth++;
            p = p.Parent;
        }
        return depth;
    }

    /// <summary>按文档顺序返回直接子项。</summary>
    public List<DesignItem> ChildrenOf(DesignItem parent)
    {
        var list = new List<DesignItem>();
        foreach (var item in _items)
            if (ReferenceEquals(item.Parent, parent)) list.Add(item);
        return list;
    }

    /// <summary>子树在扁平列表中的结束下标（不含）；扁平列表保持先序（父在子前）。</summary>
    public int SubtreeEnd(int index)
    {
        if (index < 0 || index >= _items.Count) return index;
        var end = index + 1;
        var root = _items[index];
        while (end < _items.Count && IsDescendantOf(_items[end], root)) end++;
        return end;
    }

    /// <summary>按 Parent 关系插入到父容器子树的末尾（保持先序）；根级追加到末尾。</summary>
    public void AddTree(DesignItem item)
    {
        if (item.Parent == null || IndexOf(item.Parent) < 0)
        {
            item.Parent = null;
            _items.Add(item);
            return;
        }

        var pi = IndexOf(item.Parent);
        var idx = pi + 1;
        while (idx < _items.Count && IsDescendantOf(_items[idx], item.Parent)) idx++;
        _items.Insert(idx, item);
    }

    /// <summary>
    /// 更改控件（连同其子树）的父容器，保持先序结构与绝对坐标不变（屏幕位置不变）。
    /// newParent 为 null 表示移到窗体根层级。禁止移动到自身或自己的后代。
    /// </summary>
    public bool Reparent(DesignItem item, DesignItem? newParent)
    {
        var index = IndexOf(item);
        if (index < 0) return false;
        if (newParent != null)
        {
            if (!newParent.IsContainer || IndexOf(newParent) < 0) return false;
            if (ReferenceEquals(newParent, item) || IsDescendantOf(newParent, item)) return false;
        }

        if (ReferenceEquals(item.Parent, newParent)) return false;

        var end = SubtreeEnd(index);
        var subtree = _items.GetRange(index, end - index);
        _items.RemoveRange(index, end - index);
        item.Parent = newParent;

        if (newParent == null)
        {
            _items.AddRange(subtree);
        }
        else
        {
            var pi = IndexOf(newParent);
            var idx = pi + 1;
            while (idx < _items.Count && IsDescendantOf(_items[idx], newParent)) idx++;
            _items.InsertRange(idx, subtree);
        }
        return true;
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        _items.RemoveAt(index);
    }

    /// <summary>删除整个子树（容器连同其所有子控件）。</summary>
    public void RemoveSubtreeAt(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        var end = SubtreeEnd(index);
        _items.RemoveRange(index, end - index);
    }

    /// <summary>同级 Z 顺序重排：选中项在同父级的兄弟中移到最前/最后，子树随父移动。</summary>
    public void ReorderSiblings(IEnumerable<DesignItem> selected, bool toFront)
    {
        var selectedSet = new HashSet<DesignItem>(selected);
        if (selectedSet.Count == 0) return;

        var roots = new List<DesignItem>();
        var groups = new Dictionary<DesignItem, List<DesignItem>>();
        foreach (var item in _items)
        {
            var parent = item.Parent != null && IndexOf(item.Parent) >= 0 ? item.Parent : null;
            if (parent == null)
            {
                roots.Add(item);
            }
            else
            {
                if (!groups.TryGetValue(parent, out var list))
                {
                    list = new List<DesignItem>();
                    groups[parent] = list;
                }
                list.Add(item);
            }
        }

        if (roots.Any(selectedSet.Contains))
        {
            var chosen = roots.Where(selectedSet.Contains).ToList();
            var rest = roots.Where(i => !selectedSet.Contains(i)).ToList();
            roots = toFront ? rest.Concat(chosen).ToList() : chosen.Concat(rest).ToList();
        }
        foreach (var pair in groups)
        {
            var list = pair.Value;
            if (!list.Any(selectedSet.Contains)) continue;
            var chosen = list.Where(selectedSet.Contains).ToList();
            var rest = list.Where(i => !selectedSet.Contains(i)).ToList();
            groups[pair.Key] = toFront ? rest.Concat(chosen).ToList() : chosen.Concat(rest).ToList();
        }

        _items.Clear();
        void Emit(DesignItem item)
        {
            _items.Add(item);
            if (groups.TryGetValue(item, out var children))
            {
                foreach (var child in children)
                    Emit(child);
            }
        }
        foreach (var root in roots)
            Emit(root);
    }

    /// <summary>用另一文档的控件树替换当前控件（保留 Parent 层级，撤销/重做/读取共用）。</summary>
    public void CopyItemsFrom(DesignDocument other)
    {
        _items.Clear();
        var map = new Dictionary<DesignItem, DesignItem>();
        foreach (var item in other._items)
        {
            var copy = item.Clone();
            map[item] = copy;
            _items.Add(copy);
        }
        foreach (var item in other._items)
        {
            if (item.Parent != null && map.TryGetValue(item.Parent, out var parent))
                map[item].Parent = parent;
        }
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

    public string NextName(DesignItemKind kind, string? customType = null)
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
            DesignItemKind.Panel => "panel",
            DesignItemKind.GroupBox => "groupBox",
            DesignItemKind.NumericUpDown => "numericUpDown",
            DesignItemKind.ProgressBar => "progressBar",
            DesignItemKind.Slider => "slider",
            DesignItemKind.Separator => "separator",
            DesignItemKind.TreeView => "treeView",
            DesignItemKind.TabControl => "tabControl",
            DesignItemKind.ListView => "listView",
            DesignItemKind.DataGridView => "dataGridView",
            DesignItemKind.MenuStrip => "menuStrip",
            DesignItemKind.ToolStrip => "toolStrip",
            DesignItemKind.StatusStrip => "statusStrip",
            DesignItemKind.FlowLayoutPanel => "flowLayoutPanel",
            DesignItemKind.SplitContainer => "splitContainer",
            DesignItemKind.ContextMenuStrip => "contextMenuStrip",
            DesignItemKind.UserControl => UserControlPrefix(customType),
            _ => "button",
        };
        var n = _items.Count + 1;
        while (_items.Any(it => string.Equals(it.Name, prefix + n, StringComparison.OrdinalIgnoreCase)))
            n++;
        return prefix + n;
    }

    private static string UserControlPrefix(string? customType)
    {
        var name = (customType ?? "").Trim();
        if (name.Length == 0) return "userControl";
        var chars = name.ToCharArray();
        chars[0] = char.ToLowerInvariant(chars[0]);
        return new string(chars);
    }

    /// <summary>新增控件；parent 非空时作为该容器的子项（Left/Top 仍存设计期绝对坐标）。</summary>
    public DesignItem AddItem(DesignItemKind kind, DesignItem? parent = null, string? customType = null)
    {
        var siblings = parent != null ? ChildrenOf(parent).Count : 0;
        var originX = 0;
        var originY = 0;
        if (parent != null)
        {
            var origin = parent.ContentOrigin;
            originX = origin.X;
            originY = origin.Y;
        }
        var offset = parent != null ? 8 + siblings * 8 : 20 + _items.Count * 8;

        var item = new DesignItem
        {
            Kind = kind,
            Name = NextName(kind, customType),
            CustomType = customType ?? "",
            Parent = parent,
            Left = originX + offset,
            Top = originY + offset,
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
            case DesignItemKind.Panel:
                item.Text = "";
                item.Width = 260;
                item.Height = 160;
                item.Focusable = false;
                break;
            case DesignItemKind.GroupBox:
                item.Text = "Group";
                item.Width = 240;
                item.Height = 160;
                item.Focusable = false;
                break;
            case DesignItemKind.UserControl:
                item.Text = "";
                item.Width = 200;
                item.Height = 120;
                item.Focusable = false;
                break;
            case DesignItemKind.NumericUpDown:
                item.Text = "";
                item.Width = 120;
                item.Height = 26;
                item.Minimum = 0;
                item.Maximum = 100;
                item.Value = 0;
                break;
            case DesignItemKind.ProgressBar:
                item.Text = "";
                item.Width = 200;
                item.Height = 16;
                item.Minimum = 0;
                item.Maximum = 1;
                item.Value = 0.5;
                item.Focusable = false;
                break;
            case DesignItemKind.Slider:
                item.Text = "Slider";
                item.Width = 220;
                item.Height = 22;
                item.Minimum = 0;
                item.Maximum = 1;
                item.Value = 0.5;
                break;
            case DesignItemKind.Separator:
                item.Text = "";
                item.Width = 220;
                item.Height = 9;
                item.Focusable = false;
                break;
            case DesignItemKind.TreeView:
                item.Text = "Root;>Child;>>Leaf;>Child2;Second";
                item.Width = 180;
                item.Height = 140;
                break;
            case DesignItemKind.TabControl:
                item.Text = "Tab 1;Tab 2";
                item.Width = 360;
                item.Height = 240;
                item.Focusable = false;
                break;
            case DesignItemKind.ListView:
                item.Columns = "Name;Value";
                item.Text = "Alpha|1;Beta|2;Gamma|3";
                item.Width = 280;
                item.Height = 160;
                item.SelectedIndex = 0;
                break;
            case DesignItemKind.DataGridView:
                item.Columns = "ID;Name;Status";
                item.Text = "1|Alpha|Ready;2|Beta|Busy;3|Gamma|Ready";
                item.Width = 300;
                item.Height = 180;
                item.SelectedIndex = 0;
                break;
            case DesignItemKind.MenuStrip:
                item.Text = "File;Edit;View;Help";
                item.Width = 320;
                item.Height = 26;
                item.SelectedIndex = -1;
                item.Focusable = false;
                break;
            case DesignItemKind.ToolStrip:
                item.Text = "New;Open;Save";
                item.Width = 240;
                item.Height = 30;
                item.SelectedIndex = -1;
                break;
            case DesignItemKind.StatusStrip:
                item.Text = "Ready;Ln 1, Col 1";
                item.Width = 320;
                item.Height = 24;
                item.SelectedIndex = -1;
                item.Focusable = false;
                break;
            case DesignItemKind.FlowLayoutPanel:
                item.Text = "";
                item.Width = 320;
                item.Height = 160;
                item.Focusable = false;
                item.FlowDirection = DesignFlowDirection.LeftToRight;
                item.WrapContents = true;
                break;
            case DesignItemKind.SplitContainer:
                item.Text = "";
                item.Width = 360;
                item.Height = 200;
                item.Focusable = false;
                item.SplitVertical = true;
                item.SplitterDistance = 100;
                item.SplitterWidth = 4;
                break;
            case DesignItemKind.ContextMenuStrip:
                item.Text = "Cut;Copy;Paste";
                item.Width = 180;
                item.Height = 104;
                item.SelectedIndex = -1;
                item.Focusable = false;
                break;
        }

        AddTree(item);
        return item;
    }

    public DesignDocument Clone()
    {
        var copy = new DesignDocument
        {
            Namespace = Namespace,
            ClassName = ClassName,
            Title = Title,
            IsUserControl = IsUserControl,
            Width = Width,
            Height = Height,
            Background = Background,
            Padding = Padding,
        };
        foreach (var pair in Events)
            copy.Events[pair.Key] = pair.Value;
        copy.CopyItemsFrom(this);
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

    /// <summary>直接压入一份已经克隆好的修改前快照（用于“先修改再判断是否有变化”的场景，避免空操作污染撤销栈）。</summary>
    public void RecordSnapshot(DesignDocument snapshot)
    {
        _undo.Add(snapshot.Clone());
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
