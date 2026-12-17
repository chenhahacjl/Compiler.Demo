using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Cocoa.CodeAnalysis;

namespace Cocoa.IDE.Design;

/// <summary>
/// `.Design.co` 编解码（与 Co 侧 System.UI.Design.DesignCodeWriter/Reader 同一格式）：
/// 生成字段 + InitializeComponent（WinForms Form.Designer.cs 形态），
/// 保存后可由设计器重新加载编辑，不再有 sidecar 模型。
/// </summary>
public static class DesignCodec
{
    public static string Write(DesignDocument doc)
    {
        var s = new StringBuilder();
        s.Append(CocoaBranding.SourceHeader);
        s.Append("using System\n");
        s.Append("using System.UI\n");
        s.Append("using System.UI.Controls\n");
        s.Append('\n');
        s.Append("// 本文件由窗体设计器生成（").Append(doc.ClassName).Append(".Design.co）；手写请改 ")
            .Append(doc.ClassName).Append(".co。\n");
        s.Append('\n');
        s.Append("public partial class ").Append(doc.ClassName).Append('\n');
        s.Append("{\n");

        var fieldNames = new Dictionary<DesignItem, string>();
        var index = 0;
        foreach (var item in doc.Items)
        {
            var fieldName = FieldName(item, index);
            fieldNames[item] = fieldName;
            s.Append("    private field ").Append(fieldName).Append(": ")
                .Append(item.TypeName).Append('\n');
            index++;
        }

        s.Append('\n');
        s.Append("    private function InitializeComponent(): void\n");
        s.Append("    {\n");
        s.Append("        SuspendLayout()\n");
        s.Append('\n');
        if (!doc.IsUserControl)
            s.Append("        Title = ").Append(Quote(doc.Title)).Append('\n');
        s.Append("        Width = ").Append(doc.Width.ToString(CultureInfo.InvariantCulture)).Append('\n');
        s.Append("        Height = ").Append(doc.Height.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (doc.Background != 0)
            s.Append("        Background = ").Append(ColorExpr(doc.Background)).Append('\n');
        s.Append("        Padding = f32(").Append(F32Float(doc.Padding)).Append(")\n");
        foreach (var pair in doc.Events)
        {
            if (string.IsNullOrWhiteSpace(pair.Value))
                continue;
            s.Append("        ").Append(pair.Key).Append(" += ").Append(pair.Value.Trim()).Append('\n');
        }
        s.Append('\n');
        s.Append("        var canvas = new Canvas()\n");
        s.Append("        Content = canvas\n");

        var needSplit = false;
        var needLabel = false;
        var contextMenuBindings = new List<(string Control, string Menu)>();

        // 先序输出控件树：根项加入 canvas，容器子项加入父容器（坐标转为相对内容区）。
        var childrenMap = new Dictionary<DesignItem, List<DesignItem>>();
        var roots = new List<DesignItem>();
        foreach (var item in doc.Items)
        {
            var parent = item.Parent != null && fieldNames.ContainsKey(item.Parent) ? item.Parent : null;
            if (parent == null)
            {
                roots.Add(item);
            }
            else
            {
                if (!childrenMap.TryGetValue(parent, out var children))
                {
                    children = new List<DesignItem>();
                    childrenMap[parent] = children;
                }
                children.Add(item);
            }
        }

        void WriteItem(DesignItem item, string parentRef, int originX, int originY)
        {
            var name = fieldNames[item];
            s.Append('\n');
            s.Append("        ").Append(name).Append(" = new ").Append(item.TypeName).Append("()\n");
            if (item.IsLocked)
                s.Append("        // designer-lock\n");
            s.Append("        ").Append(name).Append(".Name = ").Append(Quote(item.Name)).Append('\n');
            s.Append("        ").Append(name).Append(".Left = ").Append(F32(item.Left - originX)).Append('\n');
            s.Append("        ").Append(name).Append(".Top = ").Append(F32(item.Top - originY)).Append('\n');
            s.Append("        ").Append(name).Append(".Width = ").Append(F32(item.Width)).Append('\n');
            s.Append("        ").Append(name).Append(".Height = ").Append(F32(item.Height)).Append('\n');
            if (item.Dock != DesignDockStyle.None)
                s.Append("        ").Append(name).Append(".DockStyle = DockStyle.").Append(item.Dock).Append('\n');
            if (item.Anchor != 5)
                s.Append("        ").Append(name).Append(".Anchor = ").Append(AnchorExpr(item.Anchor)).Append('\n');
            if (HasMargin(item))
            {
                s.Append("        ").Append(name).Append(".Margin = new Thickness(")
                    .Append(F32Expr(item.MarginLeft)).Append(", ")
                    .Append(F32Expr(item.MarginTop)).Append(", ")
                    .Append(F32Expr(item.MarginRight)).Append(", ")
                    .Append(F32Expr(item.MarginBottom)).Append(")\n");
            }
            if (item.MinWidth > 0)
                s.Append("        ").Append(name).Append(".MinWidth = ").Append(F32Expr(item.MinWidth)).Append('\n');
            if (item.MaxWidth > 0)
                s.Append("        ").Append(name).Append(".MaxWidth = ").Append(F32Expr(item.MaxWidth)).Append('\n');
            if (item.MinHeight > 0)
                s.Append("        ").Append(name).Append(".MinHeight = ").Append(F32Expr(item.MinHeight)).Append('\n');
            if (item.MaxHeight > 0)
                s.Append("        ").Append(name).Append(".MaxHeight = ").Append(F32Expr(item.MaxHeight)).Append('\n');

            switch (item.Kind)
            {
                case DesignItemKind.TextBlock:
                case DesignItemKind.TextBox:
                    s.Append("        ").Append(name).Append(".Text = ").Append(Quote(item.Text)).Append('\n');
                    break;
                case DesignItemKind.ComboBox:
                case DesignItemKind.ListBox:
                    s.Append("        ").Append(name).Append(".Items = SplitItems(").Append(Quote(item.Text)).Append(")\n");
                    s.Append("        ").Append(name).Append(".SelectedIndex = ")
                        .Append(item.SelectedIndex.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    needSplit = true;
                    break;
                case DesignItemKind.ScrollViewer:
                    s.Append("        ").Append(name).Append(".Content = MakeLabel(").Append(Quote(item.Text)).Append(")\n");
                    s.Append("        ").Append(name).Append(".ViewportHeight = ").Append(F32(item.Height)).Append('\n');
                    needLabel = true;
                    break;
                case DesignItemKind.Panel:
                case DesignItemKind.UserControl:
                    break;
                case DesignItemKind.FlowLayoutPanel:
                    if (item.FlowDirection != DesignFlowDirection.LeftToRight)
                        s.Append("        ").Append(name).Append(".FlowDirection = FlowDirection.")
                            .Append(item.FlowDirection.ToString()).Append('\n');
                    if (!item.WrapContents)
                        s.Append("        ").Append(name).Append(".WrapContents = false\n");
                    break;
                case DesignItemKind.SplitContainer:
                    if (!item.SplitVertical)
                        s.Append("        ").Append(name).Append(".Orientation = Orientation.Horizontal\n");
                    if (Math.Abs(item.SplitterDistance - 100) > 0.001)
                        s.Append("        ").Append(name).Append(".SplitterDistance = f32(")
                            .Append(F32Float(item.SplitterDistance)).Append(")\n");
                    if (Math.Abs(item.SplitterWidth - 4) > 0.001)
                        s.Append("        ").Append(name).Append(".SplitterWidth = f32(")
                            .Append(F32Float(item.SplitterWidth)).Append(")\n");
                    break;
                case DesignItemKind.GroupBox:
                    s.Append("        ").Append(name).Append(".Header = ").Append(Quote(item.Text)).Append('\n');
                    s.Append("        var ").Append(name).Append("Content = new Canvas()\n");
                    s.Append("        ").Append(name).Append(".Content = ").Append(name).Append("Content\n");
                    break;
                case DesignItemKind.NumericUpDown:
                {
                    var min = (int)Math.Round(item.Minimum);
                    var max = (int)Math.Round(item.Maximum);
                    var val = (int)Math.Round(item.Value);
                    if (min != 0)
                        s.Append("        ").Append(name).Append(".Minimum = ").Append(min.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    if (max != 100)
                        s.Append("        ").Append(name).Append(".Maximum = ").Append(max.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    if (val != 0)
                        s.Append("        ").Append(name).Append(".Value = ").Append(val.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    break;
                }
                case DesignItemKind.ProgressBar:
                {
                    var val = Math.Clamp(item.Value, 0.0, 1.0);
                    if (val != 0.0)
                        s.Append("        ").Append(name).Append(".Value = f32(").Append(F32Float(val)).Append(")\n");
                    break;
                }
                case DesignItemKind.Slider:
                {
                    if (item.Minimum != 0.0)
                        s.Append("        ").Append(name).Append(".Minimum = f32(").Append(F32Float(item.Minimum)).Append(")\n");
                    if (item.Maximum != 1.0)
                        s.Append("        ").Append(name).Append(".Maximum = f32(").Append(F32Float(item.Maximum)).Append(")\n");
                    if (item.IsInteger)
                        s.Append("        ").Append(name).Append(".IsInteger = true\n");
                    if (item.Value != 0.0)
                        s.Append("        ").Append(name).Append(".Value = f32(").Append(F32Float(item.Value)).Append(")\n");
                    if (!string.IsNullOrEmpty(item.Text))
                        s.Append("        ").Append(name).Append(".Label = ").Append(Quote(item.Text)).Append('\n');
                    break;
                }
                case DesignItemKind.TreeView:
                    WriteTreeNodes(s, name, item.Text);
                    break;
                case DesignItemKind.TabControl:
                {
                    var pages = ParseTabPages(item.Text);
                    var selected = Math.Clamp(item.SelectedIndex, 0, pages.Count - 1);
                    if (selected != 0)
                        s.Append("        ").Append(name).Append(".SelectedIndex = ")
                            .Append(selected.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    for (var p = 0; p < pages.Count; p++)
                    {
                        var pageVar = name + "Page" + (p + 1).ToString(CultureInfo.InvariantCulture);
                        s.Append("        var ").Append(pageVar).Append(" = new Canvas()\n");
                        s.Append("        ").Append(name).Append(".Add(").Append(Quote(pages[p]))
                            .Append(", ").Append(pageVar).Append(")\n");
                    }
                    break;
                }
                case DesignItemKind.ListView:
                    if (!string.IsNullOrWhiteSpace(item.Columns))
                        s.Append("        ").Append(name).Append(".Columns = SplitItems(").Append(Quote(item.Columns)).Append(")\n");
                    s.Append("        ").Append(name).Append(".Items = SplitItems(").Append(Quote(item.Text)).Append(")\n");
                    if (item.ListCheckBoxes)
                        s.Append("        ").Append(name).Append(".CheckBoxes = true\n");
                    s.Append("        ").Append(name).Append(".SelectedIndex = ")
                        .Append(item.SelectedIndex.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    needSplit = true;
                    break;
                case DesignItemKind.DataGridView:
                    if (!string.IsNullOrWhiteSpace(item.Columns))
                        s.Append("        ").Append(name).Append(".Columns = SplitItems(").Append(Quote(item.Columns)).Append(")\n");
                    s.Append("        ").Append(name).Append(".Rows = SplitItems(").Append(Quote(item.Text)).Append(")\n");
                    if (item.ReadOnly)
                        s.Append("        ").Append(name).Append(".ReadOnly = true\n");
                    s.Append("        ").Append(name).Append(".SelectedIndex = ")
                        .Append(item.SelectedIndex.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    needSplit = true;
                    break;
                case DesignItemKind.MenuStrip:
                case DesignItemKind.ToolStrip:
                case DesignItemKind.StatusStrip:
                case DesignItemKind.ContextMenuStrip:
                    s.Append("        ").Append(name).Append(".Items = SplitItems(").Append(Quote(item.Text)).Append(")\n");
                    s.Append("        ").Append(name).Append(".SelectedIndex = ")
                        .Append(item.SelectedIndex.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    needSplit = true;
                    break;
                case DesignItemKind.Separator:
                    break;
                default:
                    s.Append("        ").Append(name).Append(".Content = ").Append(Quote(item.Text)).Append('\n');
                    break;
            }

            if (item.IsFocusControl)
            {
                // UserControl 运行时不抢焦点，只有显式开启时才生成 Focusable = true。
                if (item.Kind == DesignItemKind.UserControl)
                {
                    if (item.Focusable)
                        s.Append("        ").Append(name).Append(".Focusable = true\n");
                }
                else if (!item.Focusable)
                {
                    s.Append("        ").Append(name).Append(".Focusable = false\n");
                }
            }
            if (item.IsFocusControl && item.TabIndexSet)
                s.Append("        ").Append(name).Append(".TabIndex = ")
                    .Append(item.TabIndex.ToString(CultureInfo.InvariantCulture)).Append('\n');

            if (item.Kind == DesignItemKind.TextBox)
            {
                if (item.Multiline)
                    s.Append("        ").Append(name).Append(".Multiline = true\n");
                if (item.ReadOnly)
                    s.Append("        ").Append(name).Append(".ReadOnly = true\n");
                if (!string.IsNullOrEmpty(item.PasswordChar))
                    s.Append("        ").Append(name).Append(".PasswordChar = '")
                        .Append(PasswordCharExpr(item.PasswordChar[0])).Append("'\n");
            }

            if (item.Kind != DesignItemKind.ContextMenuStrip &&
                !string.IsNullOrWhiteSpace(item.ContextMenuName))
            {
                foreach (var candidate in doc.Items)
                {
                    if (candidate.Kind != DesignItemKind.ContextMenuStrip) continue;
                    if (!string.Equals(candidate.Name, item.ContextMenuName, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(fieldNames[candidate], item.ContextMenuName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    contextMenuBindings.Add((name, fieldNames[candidate]));
                    break;
                }
            }

            // 设计期属性：只写非默认值，保持生成文件干净（与 WinForms 设计器一致）。
            if (!item.Visible)
                s.Append("        ").Append(name).Append(".Visible = false\n");
            if (!item.Enabled && item.Kind is not (DesignItemKind.TextBlock or DesignItemKind.Panel
                    or DesignItemKind.ProgressBar or DesignItemKind.Separator
                    or DesignItemKind.FlowLayoutPanel or DesignItemKind.SplitContainer))
                s.Append("        ").Append(name).Append(".IsEnabled = false\n");
            if (item.Checked && item.Kind is DesignItemKind.CheckBox or DesignItemKind.RadioButton)
                s.Append("        ").Append(name).Append(".IsChecked = true\n");
            if (!string.IsNullOrWhiteSpace(item.ToolTip))
                s.Append("        ").Append(name).Append(".ToolTip = ").Append(Quote(item.ToolTip)).Append('\n');
            if (item.Kind == DesignItemKind.TextBox && item.MaxLength != 128)
                s.Append("        ").Append(name).Append(".MaxLength = ")
                    .Append(item.MaxLength.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (item.Kind == DesignItemKind.Button && IsDialogResult(item.DialogResult) &&
                item.DialogResult != "None")
                s.Append("        ").Append(name).Append(".DialogResult = DialogResult.")
                    .Append(item.DialogResult).Append('\n');

            // 外观属性：颜色/字号为 0 时省略，保持生成文件干净。
            // ScrollViewer 本身不绘制文字，Foreground/FontSize 写到其内容标签上。
            var hasTextAppearance = item.Kind is not (DesignItemKind.Panel or DesignItemKind.GroupBox
                or DesignItemKind.TabControl or DesignItemKind.UserControl
                or DesignItemKind.ProgressBar or DesignItemKind.Separator
                or DesignItemKind.FlowLayoutPanel or DesignItemKind.SplitContainer);
            if (item.Foreground != 0 && hasTextAppearance)
            {
                s.Append("        ").Append(name);
                if (item.Kind == DesignItemKind.ScrollViewer)
                    s.Append(".Content");
                s.Append(".Foreground = ").Append(ColorExpr(item.Foreground)).Append('\n');
            }

            if (item.Background != 0)
                s.Append("        ").Append(name).Append(".Background = ")
                    .Append(ColorExpr(item.Background)).Append('\n');

            if (item.FontSize > 0 && hasTextAppearance)
            {
                s.Append("        ").Append(name);
                if (item.Kind == DesignItemKind.ScrollViewer)
                    s.Append(".Content");
                s.Append(".FontSize = f32(").Append(F32Float(item.FontSize)).Append(")\n");
            }

            // 事件绑定（WinForms 形态：button.Click += HandlerName）。
            foreach (var pair in item.Events)
            {
                if (string.IsNullOrWhiteSpace(pair.Value))
                    continue;
                s.Append("        ").Append(name).Append('.').Append(pair.Key)
                    .Append(" += ").Append(pair.Value.Trim()).Append('\n');
            }

            // 兼容旧设计文件里的 Command 表达式。
            if (!string.IsNullOrWhiteSpace(item.Command))
                s.Append("        ").Append(name).Append(".Command = ").Append(item.Command.Trim()).Append('\n');

            // ContextMenuStrip 是非可视组件：不加入画布，由控件的 ContextMenuStrip 属性持有。
            if (item.Kind == DesignItemKind.ContextMenuStrip)
            {
                // 组件没有画布父级，也不需要 Children.Add。
            }
            else
            {
                s.Append("        ").Append(parentRef).Append(".Children.Add(").Append(name).Append(")\n");
            }

            if (childrenMap.TryGetValue(item, out var children))
            {
                if (item.Kind == DesignItemKind.TabControl)
                {
                    var pages = ParseTabPages(item.Text);
                    for (var p = 0; p < pages.Count; p++)
                    {
                        var pageVar = name + "Page" + (p + 1).ToString(CultureInfo.InvariantCulture);
                        foreach (var child in children)
                        {
                            var childPage = Math.Clamp(child.TabPageIndex, 0, pages.Count - 1);
                            if (childPage == p)
                                WriteItem(child, pageVar, item.ContentOrigin.X, item.ContentOrigin.Y);
                        }
                    }
                }
                else
                {
                    var childParentRef = item.Kind == DesignItemKind.GroupBox ? name + "Content" : name;
                    foreach (var child in children)
                        WriteItem(child, childParentRef, item.ContentOrigin.X, item.ContentOrigin.Y);
                }
            }
        }

        foreach (var root in roots)
            WriteItem(root, "canvas", 0, 0);

        // ContextMenuStrip 可能排在控件之后声明，统一在所有控件创建完成后再绑定。
        foreach (var binding in contextMenuBindings)
            s.Append("        ").Append(binding.Control).Append(".ContextMenuStrip = ")
                .Append(binding.Menu).Append('\n');

        s.Append('\n');
        s.Append("        ResumeLayout()\n");
        s.Append("    }\n");

        if (needSplit)
        {
            s.Append('\n');
            s.Append("    private function SplitItems(text: string): string[]\n");
            s.Append("    {\n");
            s.Append("        return text.Split(';')\n");
            s.Append("    }\n");
        }

        if (needLabel)
        {
            s.Append('\n');
            s.Append("    private function MakeLabel(text: string): TextBlock\n");
            s.Append("    {\n");
            s.Append("        var label = new TextBlock()\n");
            s.Append("        label.Text = text\n");
            s.Append("        return label\n");
            s.Append("    }\n");
        }

        s.Append("}\n");
        return s.ToString();
    }

    public static DesignDocument Read(string text, IReadOnlyCollection<string>? userControlTypes = null)
    {
        var doc = new DesignDocument();
        var lines = text.Split('\n');
        var inInit = false;
        DesignItem? current = null;
        var currentName = "";
        var varMap = new Dictionary<string, DesignItem>(StringComparer.Ordinal);
        var treeNodes = new Dictionary<string, (DesignItem Tree, int Depth)>(StringComparer.Ordinal);
        var tabPages = new Dictionary<string, (DesignItem Owner, int PageIndex)>(StringComparer.Ordinal);
        var tabPageCounts = new Dictionary<DesignItem, int>();

        void ShiftSubtree(DesignItem item, int dx, int dy)
        {
            item.Left += dx;
            item.Top += dy;
            foreach (var child in doc.ChildrenOf(item))
                ShiftSubtree(child, dx, dy);
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Contains("partial class "))
            {
                doc.ClassName = Between(line, "partial class ", "\n").Trim();
                if (doc.ClassName.Contains(' '))
                    doc.ClassName = doc.ClassName.Split(' ')[0];
            }

            if (line.Contains("InitializeComponent(): void"))
            {
                inInit = true;
                continue;
            }

            if (!inInit) continue;
            if (line == "}") break;

            if (line.StartsWith("Title = "))
            {
                doc.Title = Unquote(AfterEquals(line));
            }
            else if (line.Contains(" += ") && !line.Contains('.'))
            {
                // 窗体级事件：Load += OnFormLoad / Shown += OnFormShown ...
                var arrow = line.IndexOf(" += ", StringComparison.Ordinal);
                if (arrow > 0)
                {
                    var eventName = line.Substring(0, arrow).Trim();
                    var handler = line.Substring(arrow + 4).Trim();
                    if (eventName.Length > 0 && handler.Length > 0)
                        doc.Events[eventName] = handler;
                }
            }
            else if (line.StartsWith("Width = "))
            {
                doc.Width = ParseInt(AfterEquals(line));
            }
            else if (line.StartsWith("Height = "))
            {
                doc.Height = ParseInt(AfterEquals(line));
            }
            else if (line.StartsWith("Background = "))
            {
                doc.Background = ParseColor(AfterEquals(line));
            }
            else if (line.StartsWith("Padding = "))
            {
                doc.Padding = ParseF32(AfterEquals(line));
            }
            else if (line == "// designer-lock")
            {
                if (current != null) current.IsLocked = true;
            }
            else if (line.Contains(" = new ") && line.EndsWith("()"))
            {
                var type = Between(line, " = new ", "()");
                var name = line.StartsWith("var ")
                    ? Between(line, "var ", " = new ")
                    : BeforeToken(line, " = new ");
                if (type == "Canvas")
                {
                    // GroupBox 内部 Canvas 变量：<groupBox>Content = new Canvas()。
                    if (name.EndsWith("Content", StringComparison.Ordinal))
                    {
                        var ownerVar = name.Substring(0, name.Length - "Content".Length);
                        if (varMap.TryGetValue(ownerVar, out var owner) && owner.Kind == DesignItemKind.GroupBox)
                            varMap[name] = owner;
                    }
                }
                else
                {
                    var kind = KindOf(type);
                    var customUserControl = false;
                    if (kind == DesignItemKind.Button && userControlTypes != null &&
                        userControlTypes.Any(t => string.Equals(t, type, StringComparison.Ordinal)))
                    {
                        kind = DesignItemKind.UserControl;
                        customUserControl = true;
                    }
                    var item = new DesignItem
                    {
                        Name = name,
                        Kind = kind,
                        CustomType = customUserControl ? type : "",
                        Width = 120,
                        Height = 28,
                        Minimum = 0,
                        Maximum = kind == DesignItemKind.NumericUpDown ? 100 : 1,
                        Focusable = kind is not (DesignItemKind.Panel or DesignItemKind.GroupBox
                            or DesignItemKind.TabControl or DesignItemKind.UserControl
                            or DesignItemKind.ProgressBar or DesignItemKind.Separator
                            or DesignItemKind.MenuStrip or DesignItemKind.StatusStrip
                            or DesignItemKind.FlowLayoutPanel or DesignItemKind.SplitContainer
                            or DesignItemKind.ContextMenuStrip),
                    };
                    doc.Add(item);
                    varMap[name] = item;
                    current = item;
                    currentName = name;
                }
            }
            else if (line.StartsWith("var ") && line.Contains(".Add(", StringComparison.Ordinal) &&
                     !line.Contains(".Children.Add(", StringComparison.Ordinal))
            {
                // TreeView 节点：var treeView1Node1 = treeView1.Add("Root") / 父节点.Add("Child")。
                var nodeVar = Between(line, "var ", " = ").Trim();
                var rest = AfterEquals(line);
                var addIndex = rest.IndexOf(".Add(", StringComparison.Ordinal);
                if (nodeVar.Length > 0 && addIndex > 0)
                {
                    var ownerName = rest.Substring(0, addIndex).Trim();
                    var header = StringArg(rest);
                    DesignItem? tree = null;
                    var depth = 0;
                    if (varMap.TryGetValue(ownerName, out var ownerItem))
                    {
                        if (ownerItem.Kind == DesignItemKind.TreeView)
                        {
                            tree = ownerItem;
                            depth = 0;
                        }
                    }
                    else if (treeNodes.TryGetValue(ownerName, out var info))
                    {
                        tree = info.Tree;
                        depth = info.Depth + 1;
                    }

                    if (tree != null && header.Length > 0)
                    {
                        if (tree.Text.Length > 0)
                            tree.Text += ";";
                        tree.Text += new string('>', depth) + header;
                        treeNodes[nodeVar] = (tree, depth);
                    }
                }
            }
            else if (line.Contains(".Children.Add("))
            {
                // 容器子项：groupBoxContent.Children.Add(btn) / panel.Children.Add(btn)。
                var marker = line.IndexOf(".Children.Add(", StringComparison.Ordinal);
                var open = line.IndexOf('(', marker);
                var close = line.IndexOf(')', open + 1);
                if (marker > 0 && open > marker && close > open + 1)
                {
                    var parentVar = line.Substring(0, marker).Trim();
                    var childVar = line.Substring(open + 1, close - open - 1).Trim();
                    if (tabPages.TryGetValue(parentVar, out var pageInfo) &&
                        varMap.TryGetValue(childVar, out var pageChild) &&
                        !ReferenceEquals(pageInfo.Owner, pageChild) &&
                        !DesignDocument.IsDescendantOf(pageInfo.Owner, pageChild))
                    {
                        pageChild.Parent = pageInfo.Owner;
                        pageChild.TabPageIndex = pageInfo.PageIndex;
                        var origin = pageInfo.Owner.ContentOrigin;
                        ShiftSubtree(pageChild, origin.X, origin.Y);
                    }
                    else if (varMap.TryGetValue(parentVar, out var parent) &&
                        varMap.TryGetValue(childVar, out var child) &&
                        !ReferenceEquals(parent, child) &&
                        !DesignDocument.IsDescendantOf(parent, child))
                    {
                        child.Parent = parent;
                        var origin = parent.ContentOrigin;
                        ShiftSubtree(child, origin.X, origin.Y);
                    }
                }
            }
            else if (line.Contains(".ContextMenuStrip = "))
            {
                // ContextMenuStrip 绑定统一生成在 InitializeComponent 末尾，owner 不一定是当前 current。
                var marker = line.IndexOf(".ContextMenuStrip = ", StringComparison.Ordinal);
                var ownerName = line.Substring(0, marker).Trim();
                if (varMap.TryGetValue(ownerName, out var ownerItem))
                    ownerItem.ContextMenuName = AfterEquals(line).Trim();
            }
            else if (current != null && line.StartsWith(currentName + "."))
            {
                if (line.Contains(".Name = "))
                {
                    current.Name = Unquote(AfterEquals(line));
                }
                else if (line.Contains(".Columns = SplitItems("))
                {
                    current.Columns = StringArg(line);
                }
                else if (line.Contains(".Rows = SplitItems("))
                {
                    current.Text = StringArg(line);
                }
                else if (line.Contains(".Items = SplitItems("))
                {
                    current.Text = StringArg(line);
                }
                else if (line.Contains(".Content.Foreground = "))
                {
                    current.Foreground = ParseColor(AfterEquals(line));
                }
                else if (line.Contains(".Content.FontSize = "))
                {
                    current.FontSize = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".Content = MakeLabel("))
                {
                    current.Text = StringArg(line);
                }
                else if (line.Contains(".Header = "))
                {
                    current.Text = Unquote(AfterEquals(line));
                }
                else if (line.Contains(".Content = ") || line.Contains(".Text = "))
                {
                    // groupBox.Content = groupBoxContent 是内容 Canvas 绑定，不覆盖 Header 文本。
                    var value = AfterEquals(line);
                    if (!line.Contains(".Content = ") || value.StartsWith("\""))
                        current.Text = Unquote(value);
                }
                else if (line.Contains(".Add(") && current.Kind == DesignItemKind.TabControl)
                {
                    // TabControl 页签：tabControl1.Add("Header", tabControl1Page1)。
                    var header = StringArg(line);
                    var lastQuote = line.LastIndexOf('"');
                    var close = line.LastIndexOf(')');
                    var comma = lastQuote >= 0 ? line.IndexOf(',', lastQuote + 1) : -1;
                    if (comma > lastQuote && close > comma)
                    {
                        var pageVar = line.Substring(comma + 1, close - comma - 1).Trim();
                        tabPageCounts.TryGetValue(current, out var pageIndex);
                        if (header.Length == 0)
                            header = "Tab " + (pageIndex + 1).ToString(CultureInfo.InvariantCulture);
                        if (current.Text.Length > 0)
                            current.Text += ";";
                        current.Text += header;
                        tabPages[pageVar] = (current, pageIndex);
                        tabPageCounts[current] = pageIndex + 1;
                    }
                }
                else if (line.Contains(".SelectedIndex = "))
                {
                    current.SelectedIndex = ParseInt(AfterEquals(line));
                }
                else if (line.Contains(".Minimum = "))
                {
                    current.Minimum = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".Maximum = "))
                {
                    current.Maximum = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".Value = "))
                {
                    current.Value = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".IsInteger = "))
                {
                    current.IsInteger = string.Equals(AfterEquals(line), "true", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".Label = "))
                {
                    current.Text = Unquote(AfterEquals(line));
                }
                else if (line.Contains(".DockStyle = "))
                {
                    current.Dock = ParseDock(AfterEquals(line));
                }
                else if (line.Contains(".Anchor = "))
                {
                    current.Anchor = ParseAnchor(AfterEquals(line));
                }
                else if (line.Contains(".Margin = new Thickness("))
                {
                    var m = AfterEquals(line);
                    var open = m.IndexOf("Thickness(", StringComparison.Ordinal);
                    if (open >= 0) m = m.Substring(open + "Thickness(".Length);
                    var close = m.LastIndexOf(')');
                    if (close >= 0) m = m.Substring(0, close);
                    var parts = m.Split(',');
                    if (parts.Length >= 4)
                    {
                        current.MarginLeft = ParseF32(parts[0]);
                        current.MarginTop = ParseF32(parts[1]);
                        current.MarginRight = ParseF32(parts[2]);
                        current.MarginBottom = ParseF32(parts[3]);
                    }
                }
                else if (line.Contains(".MinWidth = "))
                {
                    current.MinWidth = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".MaxWidth = "))
                {
                    current.MaxWidth = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".MinHeight = "))
                {
                    current.MinHeight = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".MaxHeight = "))
                {
                    current.MaxHeight = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".Focusable = "))
                {
                    current.Focusable = !string.Equals(AfterEquals(line), "false", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".TabIndex = "))
                {
                    current.TabIndex = ParseInt(AfterEquals(line));
                    current.TabIndexSet = true;
                }
                else if (line.Contains(".Visible = "))
                {
                    current.Visible = !string.Equals(AfterEquals(line), "false", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".IsEnabled = "))
                {
                    current.Enabled = !string.Equals(AfterEquals(line), "false", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".IsChecked = "))
                {
                    current.Checked = string.Equals(AfterEquals(line), "true", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".ToolTip = "))
                {
                    current.ToolTip = Unquote(AfterEquals(line));
                }
                else if (line.Contains(".MaxLength = "))
                {
                    current.MaxLength = ParseInt(AfterEquals(line));
                }
                else if (line.Contains(".DialogResult = "))
                {
                    current.DialogResult = NormalizeDialogResult(AfterEquals(line));
                }
                else if (line.Contains(".Foreground = "))
                {
                    current.Foreground = ParseColor(AfterEquals(line));
                }
                else if (line.Contains(".Background = "))
                {
                    current.Background = ParseColor(AfterEquals(line));
                }
                else if (line.Contains(".FontSize = "))
                {
                    current.FontSize = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".FlowDirection = FlowDirection."))
                {
                    var value = AfterEquals(line);
                    var dot = value.LastIndexOf('.');
                    var name = dot >= 0 ? value.Substring(dot + 1).Trim() : value.Trim();
                    if (Enum.TryParse<DesignFlowDirection>(name, true, out var dir))
                        current.FlowDirection = dir;
                }
                else if (line.Contains(".WrapContents = "))
                {
                    current.WrapContents = !string.Equals(AfterEquals(line), "false", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".Orientation = Orientation."))
                {
                    current.SplitVertical = !AfterEquals(line).Contains("Horizontal", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".SplitterDistance = "))
                {
                    current.SplitterDistance = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".SplitterWidth = "))
                {
                    current.SplitterWidth = ParseF32(AfterEquals(line));
                }
                else if (line.Contains(".Multiline = "))
                {
                    current.Multiline = string.Equals(AfterEquals(line), "true", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".ReadOnly = "))
                {
                    current.ReadOnly = string.Equals(AfterEquals(line), "true", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".CheckBoxes = "))
                {
                    current.ListCheckBoxes = string.Equals(AfterEquals(line), "true", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains(".PasswordChar = "))
                {
                    var value = AfterEquals(line).Trim();
                    if (value.Length >= 3 && value[0] == '\'')
                    {
                        var ch = value[1];
                        if (ch == '\\' && value.Length >= 4)
                        {
                            var esc = value[2];
                            ch = esc == 'n' ? '\n' : esc == 'r' ? '\r' : esc == 't' ? '\t' : esc;
                        }
                        current.PasswordChar = ch.ToString();
                    }
                }
                else if (line.Contains(".ContextMenuStrip = "))
                {
                    current.ContextMenuName = AfterEquals(line).Trim();
                }
                else if (line.Contains(".Command = "))
                {
                    current.Command = AfterEquals(line);
                }
                else if (line.Contains(" += "))
                {
                    var rest = line.Substring(currentName.Length + 1);
                    var arrow = rest.IndexOf(" += ", StringComparison.Ordinal);
                    if (arrow > 0)
                    {
                        var eventName = rest.Substring(0, arrow).Trim();
                        var handler = rest.Substring(arrow + 4).Trim();
                        if (eventName.Length > 0 && handler.Length > 0)
                            current.Events[eventName] = handler;
                    }
                }
                else if (line.Contains(".Left = "))
                {
                    current.Left = I32Value(line);
                }
                else if (line.Contains(".Top = "))
                {
                    current.Top = I32Value(line);
                }
                else if (line.Contains(".Width = "))
                {
                    current.Width = I32Value(line);
                }
                else if (line.Contains(".Height = "))
                {
                    current.Height = I32Value(line);
                }
            }
        }

        foreach (var item in doc.Items)
        {
            if (item.Kind == DesignItemKind.TabControl && string.IsNullOrWhiteSpace(item.Text))
                item.Text = "Tab 1";
        }

        return doc;
    }

    private static DesignItemKind KindOf(string type) => type switch
    {
        "TextBlock" => DesignItemKind.TextBlock,
        "TextBox" => DesignItemKind.TextBox,
        "CheckBox" => DesignItemKind.CheckBox,
        "RadioButton" => DesignItemKind.RadioButton,
        "ComboBox" => DesignItemKind.ComboBox,
        "ScrollViewer" => DesignItemKind.ScrollViewer,
        "ListBox" => DesignItemKind.ListBox,
        "Panel" => DesignItemKind.Panel,
        "GroupBox" => DesignItemKind.GroupBox,
        "NumericUpDown" => DesignItemKind.NumericUpDown,
        "ProgressBar" => DesignItemKind.ProgressBar,
        "Slider" => DesignItemKind.Slider,
        "Separator" => DesignItemKind.Separator,
        "TreeView" => DesignItemKind.TreeView,
        "TabControl" => DesignItemKind.TabControl,
        "ListView" => DesignItemKind.ListView,
        "DataGridView" => DesignItemKind.DataGridView,
        "MenuStrip" => DesignItemKind.MenuStrip,
        "ToolStrip" => DesignItemKind.ToolStrip,
        "StatusStrip" => DesignItemKind.StatusStrip,
        "FlowLayoutPanel" => DesignItemKind.FlowLayoutPanel,
        "SplitContainer" => DesignItemKind.SplitContainer,
        "ContextMenuStrip" => DesignItemKind.ContextMenuStrip,
        _ => DesignItemKind.Button,
    };

    /// <summary>解析 ';' 分隔的列表（忽略空项并 Trim；用于 ListView/DataGridView 列与 Strip 条目预览）。</summary>
    internal static List<string> ParseList(string? text)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var raw in text.Split(';'))
        {
            var item = raw.Trim();
            if (item.Length > 0)
                list.Add(item);
        }
        return list;
    }

    /// <summary>解析 '|' 分隔的表格单元格（保留空单元格）。</summary>
    internal static List<string> ParseCells(string? row)
    {
        var list = new List<string>();
        if (row == null) return list;
        foreach (var raw in row.Split('|'))
            list.Add(raw.Trim());
        return list;
    }

    /// <summary>解析 TabControl 页签标题：';' 分隔；结果至少包含 1 页。</summary>
    internal static List<string> ParseTabPages(string? text)
    {
        var pages = new List<string>();
        if (!string.IsNullOrWhiteSpace(text))
        {
            foreach (var raw in text.Split(';'))
            {
                var header = raw.Trim();
                if (header.Length > 0)
                    pages.Add(header);
            }
        }
        if (pages.Count == 0)
            pages.Add("Tab 1");
        return pages;
    }

    /// <summary>解析 TreeView 节点文本：';' 分隔，前导 '>' 数量表示层级。</summary>
    internal static List<(int Depth, string Header)> ParseTreeNodes(string? spec)
    {
        var nodes = new List<(int Depth, string Header)>();
        if (string.IsNullOrWhiteSpace(spec))
            return nodes;

        foreach (var raw in spec.Split(';'))
        {
            var entry = raw.Trim();
            if (entry.Length == 0)
                continue;
            var depth = 0;
            while (depth < entry.Length && entry[depth] == '>')
                depth++;
            var header = entry.Substring(depth).Trim();
            if (header.Length == 0)
                continue;
            nodes.Add((depth, header));
        }
        return nodes;
    }

    /// <summary>生成 TreeView 节点构造代码（每个有子节点的节点自动展开，便于运行时/设计预览看到层级）。</summary>
    private static void WriteTreeNodes(StringBuilder s, string name, string spec)
    {
        var nodes = ParseTreeNodes(spec);
        var stack = new List<string>();
        var expanded = new List<string>();
        var counter = 0;
        foreach (var (rawDepth, header) in nodes)
        {
            var depth = Math.Min(rawDepth, stack.Count);
            var parentRef = depth == 0 ? name : stack[depth - 1];
            if (depth > 0 && !expanded.Contains(parentRef))
                expanded.Add(parentRef);

            var varName = name + "Node" + (++counter).ToString(CultureInfo.InvariantCulture);
            s.Append("        var ").Append(varName).Append(" = ").Append(parentRef)
                .Append(".Add(").Append(Quote(header)).Append(")\n");
            if (stack.Count > depth)
                stack.RemoveRange(depth, stack.Count - depth);
            stack.Add(varName);
        }

        foreach (var parentVar in expanded)
            s.Append("        ").Append(parentVar).Append(".IsExpanded = true\n");
    }

    /// <summary>PasswordChar 的 Co 字符字面量转义（单引号内）。</summary>
    private static string PasswordCharExpr(char ch) => ch switch
    {
        '\\' => "\\\\",
        '\'' => "\\'",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        _ => ch.ToString(),
    };

    /// <summary>把控件名规范成合法 Co 标识符（字段名不能为空、不能以数字开头）。</summary>
    private static string FieldName(DesignItem item, int index)
    {
        var name = item.Name?.Trim() ?? "";
        if (name.Length == 0)
            return "item" + index.ToString(CultureInfo.InvariantCulture);

        var s = new StringBuilder(name.Length + 1);
        foreach (var c in name)
            s.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');

        if (!char.IsLetter(s[0]) && s[0] != '_')
            s.Insert(0, '_');

        return s.ToString();
    }

    private static readonly string[] DialogResultNames =
    {
        "None", "OK", "Cancel", "Abort", "Retry", "Ignore", "Yes", "No",
    };

    private static bool IsDialogResult(string name) =>
        Array.Exists(DialogResultNames, n => string.Equals(n, name, StringComparison.Ordinal));

    internal static string NormalizeDialogResult(string? value)
    {
        var name = (value ?? "").Trim();
        var dot = name.LastIndexOf('.');
        if (dot >= 0)
            name = name.Substring(dot + 1);

        foreach (var candidate in DialogResultNames)
        {
            if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }
        return "None";
    }

    private static string AnchorExpr(int anchor)
    {
        if (anchor == 0) return "AnchorStyles.None";
        var parts = new List<string>();
        if ((anchor & 1) != 0) parts.Add("AnchorStyles.Top");
        if ((anchor & 2) != 0) parts.Add("AnchorStyles.Bottom");
        if ((anchor & 4) != 0) parts.Add("AnchorStyles.Left");
        if ((anchor & 8) != 0) parts.Add("AnchorStyles.Right");
        return string.Join(" | ", parts);
    }

    private static DesignDockStyle ParseDock(string value)
    {
        var name = value.Trim();
        var dot = name.LastIndexOf('.');
        if (dot >= 0) name = name.Substring(dot + 1);
        return name switch
        {
            "Top" => DesignDockStyle.Top,
            "Bottom" => DesignDockStyle.Bottom,
            "Left" => DesignDockStyle.Left,
            "Right" => DesignDockStyle.Right,
            "Fill" => DesignDockStyle.Fill,
            _ => DesignDockStyle.None,
        };
    }

    private static int ParseAnchor(string value)
    {
        var result = 0;
        if (value.Contains("Top", StringComparison.Ordinal)) result |= 1;
        if (value.Contains("Bottom", StringComparison.Ordinal)) result |= 2;
        if (value.Contains("Left", StringComparison.Ordinal)) result |= 4;
        if (value.Contains("Right", StringComparison.Ordinal)) result |= 8;
        return result;
    }

    private static string F32(int value) => "f32(" + value.ToString(CultureInfo.InvariantCulture) + ".0)";

    private static string F32Float(double value) =>
        value.ToString("0.0###", CultureInfo.InvariantCulture);

    private static string F32Expr(double value) => "f32(" + F32Float(value) + ")";

    private static bool HasMargin(DesignItem item) =>
        item.MarginLeft != 0 || item.MarginTop != 0 || item.MarginRight != 0 || item.MarginBottom != 0;

    /// <summary>ABGR 整数 → `ImGuiStyle.Abgr(r, g, b, a)` 生成表达式。</summary>
    private static string ColorExpr(int abgr)
    {
        var a = (abgr >> 24) & 0xFF;
        var b = (abgr >> 16) & 0xFF;
        var g = (abgr >> 8) & 0xFF;
        var r = abgr & 0xFF;
        return "ImGuiStyle.Abgr(" + r.ToString(CultureInfo.InvariantCulture) + ", "
            + g.ToString(CultureInfo.InvariantCulture) + ", "
            + b.ToString(CultureInfo.InvariantCulture) + ", "
            + a.ToString(CultureInfo.InvariantCulture) + ")";
    }

    /// <summary>
    /// 解析颜色：支持 `ImGuiStyle.Abgr(r,g,b,a)`、`#RRGGBB`、`#AARRGGBB`
    /// 以及十进制 ABGR 整数。空串 = 0（默认）。
    /// </summary>
    internal static int ParseColor(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0)
            return 0;

        var abgrIndex = t.IndexOf("Abgr(", StringComparison.OrdinalIgnoreCase);
        if (abgrIndex >= 0)
        {
            var open = t.IndexOf('(', abgrIndex);
            var close = t.IndexOf(')', open + 1);
            if (open >= 0 && close > open)
            {
                var parts = t.Substring(open + 1, close - open - 1).Split(',');
                if (parts.Length >= 3)
                {
                    var r = ParseInt(parts[0]);
                    var g = ParseInt(parts[1]);
                    var b = ParseInt(parts[2]);
                    var a = parts.Length >= 4 ? ParseInt(parts[3]) : 255;
                    return PackAbgr(r, g, b, a);
                }
            }
            return 0;
        }

        var hex = t;
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            hex = hex.Substring(2);
        else if (hex.StartsWith("#", StringComparison.Ordinal))
            hex = hex.Substring(1);

        if (hex.Length == 6 &&
            uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return PackAbgr((int)((rgb >> 16) & 0xFF), (int)((rgb >> 8) & 0xFF), (int)(rgb & 0xFF), 255);
        }

        if (hex.Length == 8 &&
            uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
        {
            return PackAbgr((int)((argb >> 16) & 0xFF), (int)((argb >> 8) & 0xFF), (int)(argb & 0xFF),
                (int)((argb >> 24) & 0xFF));
        }

        // 兼容直接写 ABGR 十进制。
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var abgr))
            return abgr;

        return 0;
    }

    private static int PackAbgr(int r, int g, int b, int a) =>
        unchecked((int)(((uint)(a & 0xFF) << 24) | ((uint)(b & 0xFF) << 16) |
                        ((uint)(g & 0xFF) << 8) | (uint)(r & 0xFF)));

    internal static bool TryParseColor(string? text, out int abgr)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0)
        {
            abgr = 0;
            return true;
        }

        if (t.IndexOf("Abgr(", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            abgr = ParseColor(t);
            return true;
        }

        var hex = t.StartsWith("#", StringComparison.Ordinal) ? t.Substring(1) : t;
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            hex = hex.Substring(2);

        if ((hex.Length == 6 || hex.Length == 8) &&
            uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            abgr = ParseColor(t);
            return true;
        }

        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            abgr = value;
            return true;
        }

        abgr = 0;
        return false;
    }

    internal static string ColorToHex(int abgr)
    {
        if (abgr == 0)
            return "";
        var a = (abgr >> 24) & 0xFF;
        var b = (abgr >> 16) & 0xFF;
        var g = (abgr >> 8) & 0xFF;
        var r = abgr & 0xFF;
        return a == 255
            ? $"#{r:X2}{g:X2}{b:X2}"
            : $"#{a:X2}{r:X2}{g:X2}{b:X2}";
    }

    private static double ParseF32(string line)
    {
        var t = line.Trim();
        var open = t.IndexOf("f32(", StringComparison.OrdinalIgnoreCase);
        if (open >= 0)
        {
            var start = open + 4;
            var close = t.IndexOf(')', start);
            t = close > start ? t.Substring(start, close - start) : t.Substring(start);
        }

        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static string Quote(string text) =>
        "\"" + text
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t") + "\"";

    private static string Between(string s, string startToken, string endToken)
    {
        var start = s.IndexOf(startToken, StringComparison.Ordinal);
        if (start < 0) return "";
        start += startToken.Length;
        var rest = s.Substring(start);
        var end = rest.IndexOf(endToken, StringComparison.Ordinal);
        return end < 0 ? rest : rest.Substring(0, end);
    }

    private static string BeforeToken(string s, string token)
    {
        var i = s.IndexOf(token, StringComparison.Ordinal);
        return i < 0 ? s.Trim() : s.Substring(0, i).Trim();
    }

    private static string AfterEquals(string line)
    {
        var i = line.IndexOf(" = ", StringComparison.Ordinal);
        return i < 0 ? "" : line.Substring(i + 3).Trim();
    }

    internal static string Unquote(string text)
    {
        var t = text.Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
            t = t.Substring(1, t.Length - 2);
        if (t.IndexOf('\\') < 0)
            return t;

        var sb = new StringBuilder(t.Length);
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] != '\\' || i + 1 >= t.Length)
            {
                sb.Append(t[i]);
                continue;
            }
            var next = t[++i];
            switch (next)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case '0': sb.Append('\0'); break;
                case '\\': sb.Append('\\'); break;
                case '"': sb.Append('"'); break;
                case '\'': sb.Append('\''); break;
                default:
                    sb.Append('\\');
                    sb.Append(next);
                    break;
            }
        }
        return sb.ToString();
    }

    private static string StringArg(string line)
    {
        var first = line.IndexOf('"');
        if (first < 0) return "";
        var last = line.LastIndexOf('"');
        if (last <= first) return "";
        return Unquote(line.Substring(first, last - first + 1));
    }

    private static int I32Value(string line)
    {
        var i = line.IndexOf("f32(", StringComparison.Ordinal);
        if (i < 0) return 0;
        var rest = line.Substring(i + 4);
        var dot = rest.IndexOf('.');
        var number = dot < 0 ? rest.Trim() : rest.Substring(0, dot).Trim();
        return ParseInt(number);
    }

    private static int ParseInt(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
