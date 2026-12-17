using System;
using System.Linq;
using Cocoa.IDE.Design;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.30 设计器增强纯逻辑：
    /// 1) 智能标记目录（Dock/Anchor 预设勾选、顺序/锁定/居中/重置动作、居中位置计算）；
    /// 2) 属性重置（单属性/布局/外观/全部与各控件类型默认值，保留名称/父容器/自定义类型/事件；窗体根属性）；
    /// 3) 工具箱拖放负载编码解码、落点父容器判定（跳过锁定/不可用容器、取最深）与落点居中钳制。
    /// </summary>
    public class RetainedR930DesignerTests
    {
        [Fact]
        public void R930_SmartTagCatalog_PresetsCheckedActionsAndCenter()
        {
            Assert.Empty(DesignSmartTagCatalog.Build(null));

            var item = new DesignItem
            {
                Kind = DesignItemKind.Button,
                Name = "button1",
                Dock = DesignDockStyle.Fill,
                Anchor = 9,
            };
            var actions = DesignSmartTagCatalog.Build(item);

            var dock = actions.Where(a => a.Group == "Dock").ToList();
            Assert.Equal(6, dock.Count);
            Assert.Equal(new[] { 0, 5, 1, 2, 3, 4 }, dock.Select(a => a.Value).ToArray());
            Assert.Equal(1, dock.Count(a => a.IsChecked));
            var checkedDock = dock.Single(a => a.IsChecked);
            Assert.Equal((int)DesignDockStyle.Fill, checkedDock.Value);
            Assert.Contains("填满父容器", checkedDock.Label);
            Assert.Equal(DesignSmartTagActionKind.SetDock, checkedDock.Kind);

            var anchor = actions.Where(a => a.Group == "Anchor").ToList();
            Assert.Equal(7, anchor.Count);
            Assert.Equal(new[] { 5, 9, 6, 10, 13, 7, 15 }, anchor.Select(a => a.Value).ToArray());
            Assert.Equal("锚定：右上", anchor.Single(a => a.IsChecked).Label);
            Assert.Contains("四边拉伸", anchor.Single(a => a.Value == 15).Label);

            Assert.Equal(1, actions.Count(a => a.Kind == DesignSmartTagActionKind.CenterInParent));
            Assert.Equal(1, actions.Count(a => a.Kind == DesignSmartTagActionKind.ResetLayout));
            Assert.Equal(1, actions.Count(a => a.Kind == DesignSmartTagActionKind.BringToFront));
            Assert.Equal(1, actions.Count(a => a.Kind == DesignSmartTagActionKind.SendToBack));
            Assert.Equal(1, actions.Count(a => a.Kind == DesignSmartTagActionKind.ResetAppearance));
            Assert.Equal(1, actions.Count(a => a.Kind == DesignSmartTagActionKind.ResetAllProperties));
            var toggle = actions.Single(a => a.Kind == DesignSmartTagActionKind.ToggleLock);
            Assert.Equal("锁定控件", toggle.Label);

            item.IsLocked = true;
            var lockedToggle = DesignSmartTagCatalog.Build(item)
                .Single(a => a.Kind == DesignSmartTagActionKind.ToggleLock);
            Assert.Equal("解锁控件", lockedToggle.Label);

            // 居中位置：区域内居中 + 区域偏移 + 控件大于区域时钳制到左上
            Assert.Equal((260, 226), DesignSmartTagCatalog.CenterPosition(0, 0, 640, 480, 120, 28));
            Assert.Equal((50, 46), DesignSmartTagCatalog.CenterPosition(10, 10, 200, 100, 120, 28));
            Assert.Equal((10, 20), DesignSmartTagCatalog.CenterPosition(10, 20, 50, 20, 120, 28));
            Assert.Equal((150, 166), DesignSmartTagCatalog.CenterPosition(100, 100, 200, 160, 100, 28));
        }

        [Fact]
        public void R930_PropertyReset_ItemLayoutAppearanceAllAndForm()
        {
            var doc = new DesignDocument();
            var panel = doc.AddItem(DesignItemKind.Panel);
            panel.Left = 100;
            panel.Top = 100;
            panel.Width = 300;
            panel.Height = 200;
            var button = doc.AddItem(DesignItemKind.Button, panel);
            button.Name = "btnSave";
            button.CustomType = "MyButton";
            button.Events["Click"] = "OnSave";

            // 未知属性与 (Name)/Parent 不支持重置
            Assert.False(DesignPropertyReset.ResetItemProperty(doc, button, "(Name)"));
            Assert.False(DesignPropertyReset.ResetItemProperty(doc, button, "Parent"));
            Assert.False(DesignPropertyReset.ResetItemProperty(doc, button, "NoSuchProperty"));
            Assert.False(DesignPropertyReset.ResetItemProperty(doc, button, null));
            Assert.False(DesignPropertyReset.ResetItemProperty(doc, null!, "Width"));
            Assert.False(DesignPropertyReset.CanResetItemProperty("(Name)"));
            Assert.True(DesignPropertyReset.CanResetItemProperty("Dock"));

            // 逐项制造非默认值再重置
            button.IsLocked = true;
            button.Left = 999;
            button.Top = 888;
            button.Width = 11;
            button.Height = 12;
            button.MarginLeft = button.MarginTop = button.MarginRight = button.MarginBottom = 7;
            button.MinWidth = button.MaxWidth = button.MinHeight = button.MaxHeight = 55;
            button.Anchor = 15;
            button.Dock = DesignDockStyle.Fill;
            button.Background = 0x112233;
            button.Foreground = 0x445566;
            button.FontSize = 22;
            button.Text = "Save";
            button.ToolTip = "tip";
            button.Command = "cmd";
            button.Visible = false;
            button.Enabled = false;
            button.Focusable = false;
            button.TabIndex = 9;
            button.TabIndexSet = true;
            button.DialogResult = "OK";
            button.ContextMenuName = "menu1";

            var expectedLeft = panel.ContentOrigin.X;
            var expectedTop = panel.ContentOrigin.Y;
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Locked"));
            Assert.False(button.IsLocked);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Left"));
            Assert.Equal(expectedLeft, button.Left);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Top"));
            Assert.Equal(expectedTop, button.Top);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Width"));
            Assert.Equal(DesignPropertyReset.DefaultWidth(DesignItemKind.Button), button.Width);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Height"));
            Assert.Equal(DesignPropertyReset.DefaultHeight(DesignItemKind.Button), button.Height);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Margin"));
            Assert.All(new[] { button.MarginLeft, button.MarginTop, button.MarginRight, button.MarginBottom }, v => Assert.Equal(0, v));
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "MinWidth"));
            Assert.Equal(0, button.MinWidth);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "MaxWidth"));
            Assert.Equal(0, button.MaxWidth);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "MinHeight"));
            Assert.Equal(0, button.MinHeight);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "MaxHeight"));
            Assert.Equal(0, button.MaxHeight);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Anchor"));
            Assert.Equal(5, button.Anchor);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Dock"));
            Assert.Equal(DesignDockStyle.None, button.Dock);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Background"));
            Assert.Equal(0, button.Background);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Foreground"));
            Assert.Equal(0, button.Foreground);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "FontSize"));
            Assert.Equal(0, button.FontSize);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Text"));
            Assert.Equal("Button", button.Text);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "ToolTip"));
            Assert.Equal("", button.ToolTip);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Command"));
            Assert.Equal("", button.Command);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Visible"));
            Assert.True(button.Visible);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Enabled"));
            Assert.True(button.Enabled);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "Focusable"));
            Assert.True(button.Focusable);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "TabIndex"));
            Assert.Equal(0, button.TabIndex);
            Assert.False(button.TabIndexSet);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "DialogResult"));
            Assert.Equal("None", button.DialogResult);
            Assert.True(DesignPropertyReset.ResetItemProperty(doc, button, "ContextMenu"));
            Assert.Equal("", button.ContextMenuName);

            // 名称/父容器/自定义类型/事件绑定始终保留
            Assert.Equal("btnSave", button.Name);
            Assert.Same(panel, button.Parent);
            Assert.Equal("MyButton", button.CustomType);
            Assert.Equal("OnSave", button.Events["Click"]);

            // 布局重置保留外观/文本/锁定；外观重置保留布局/文本
            button.Left = 500;
            button.Top = 400;
            button.Width = 33;
            button.Height = 44;
            button.MarginLeft = 3;
            button.MinWidth = 9;
            button.Anchor = 15;
            button.Dock = DesignDockStyle.Bottom;
            button.Text = "KeepMe";
            button.FontSize = 19;
            button.IsLocked = true;
            Assert.True(DesignPropertyReset.ResetLayoutProperties(doc, button));
            Assert.Equal(expectedLeft, button.Left);
            Assert.Equal(expectedTop, button.Top);
            Assert.Equal(DesignPropertyReset.DefaultWidth(DesignItemKind.Button), button.Width);
            Assert.Equal(DesignPropertyReset.DefaultHeight(DesignItemKind.Button), button.Height);
            Assert.Equal(0, button.MarginLeft);
            Assert.Equal(0, button.MinWidth);
            Assert.Equal(5, button.Anchor);
            Assert.Equal(DesignDockStyle.None, button.Dock);
            Assert.Equal("KeepMe", button.Text);
            Assert.Equal(19, button.FontSize);
            Assert.True(button.IsLocked);

            button.Background = 0x111111;
            button.Foreground = 0x222222;
            button.FontSize = 24;
            button.Visible = false;
            button.Enabled = false;
            button.ToolTip = "tip2";
            Assert.True(DesignPropertyReset.ResetAppearanceProperties(doc, button));
            Assert.Equal(0, button.Background);
            Assert.Equal(0, button.Foreground);
            Assert.Equal(0, button.FontSize);
            Assert.True(button.Visible);
            Assert.True(button.Enabled);
            Assert.Equal("", button.ToolTip);
            Assert.Equal("KeepMe", button.Text);
            Assert.True(button.IsLocked);

            // 全部属性重置：解锁并重置全部（保留名称/父/自定义类型/事件）
            button.Left = 500;
            button.Text = "Changed";
            button.IsLocked = true;
            button.TabIndex = 4;
            button.TabIndexSet = true;
            Assert.True(DesignPropertyReset.ResetAllItemProperties(doc, button));
            Assert.Equal(expectedLeft, button.Left);
            Assert.Equal("Button", button.Text);
            Assert.False(button.IsLocked);
            Assert.Equal(0, button.TabIndex);
            Assert.False(button.TabIndexSet);
            Assert.Equal("btnSave", button.Name);
            Assert.Same(panel, button.Parent);
            Assert.Equal("MyButton", button.CustomType);
            Assert.Equal("OnSave", button.Events["Click"]);

            // 各控件类型默认值
            var textBox = doc.AddItem(DesignItemKind.TextBox);
            textBox.MaxLength = 5;
            textBox.Multiline = true;
            textBox.ReadOnly = true;
            textBox.PasswordChar = "*";
            DesignPropertyReset.ResetItemProperty(doc, textBox, "MaxLength");
            DesignPropertyReset.ResetItemProperty(doc, textBox, "Multiline");
            DesignPropertyReset.ResetItemProperty(doc, textBox, "ReadOnly");
            DesignPropertyReset.ResetItemProperty(doc, textBox, "PasswordChar");
            Assert.Equal(128, textBox.MaxLength);
            Assert.False(textBox.Multiline);
            Assert.False(textBox.ReadOnly);
            Assert.Equal("", textBox.PasswordChar);

            var combo = doc.AddItem(DesignItemKind.ComboBox);
            combo.Text = "X;Y";
            combo.SelectedIndex = 1;
            DesignPropertyReset.ResetItemProperty(doc, combo, "Items");
            DesignPropertyReset.ResetItemProperty(doc, combo, "SelectedIndex");
            Assert.Equal("Alpha;Beta;Gamma", combo.Text);
            Assert.Equal(0, combo.SelectedIndex);

            var tab = doc.AddItem(DesignItemKind.TabControl);
            tab.Text = "A;B;C";
            tab.SelectedIndex = 2;
            DesignPropertyReset.ResetItemProperty(doc, tab, "Pages");
            DesignPropertyReset.ResetItemProperty(doc, tab, "SelectedIndex");
            Assert.Equal("Tab 1;Tab 2", tab.Text);
            Assert.Equal(0, tab.SelectedIndex);

            var num = doc.AddItem(DesignItemKind.NumericUpDown);
            num.Minimum = 10;
            num.Maximum = 50;
            num.Value = 25;
            DesignPropertyReset.ResetItemProperty(doc, num, "Minimum");
            DesignPropertyReset.ResetItemProperty(doc, num, "Maximum");
            DesignPropertyReset.ResetItemProperty(doc, num, "Value");
            Assert.Equal(0, num.Minimum);
            Assert.Equal(100, num.Maximum);
            Assert.Equal(0, num.Value);

            var slider = doc.AddItem(DesignItemKind.Slider);
            slider.Minimum = 2;
            slider.Maximum = 9;
            slider.Value = 3;
            slider.IsInteger = true;
            DesignPropertyReset.ResetItemProperty(doc, slider, "Minimum");
            DesignPropertyReset.ResetItemProperty(doc, slider, "Maximum");
            DesignPropertyReset.ResetItemProperty(doc, slider, "Value");
            DesignPropertyReset.ResetItemProperty(doc, slider, "IsInteger");
            Assert.Equal(0, slider.Minimum);
            Assert.Equal(1, slider.Maximum);
            Assert.Equal(0.5, slider.Value);
            Assert.False(slider.IsInteger);

            var progress = doc.AddItem(DesignItemKind.ProgressBar);
            progress.Maximum = 2;
            progress.Value = 0.9;
            DesignPropertyReset.ResetItemProperty(doc, progress, "Maximum");
            DesignPropertyReset.ResetItemProperty(doc, progress, "Value");
            Assert.Equal(1, progress.Maximum);
            Assert.Equal(0.5, progress.Value);

            var listView = doc.AddItem(DesignItemKind.ListView);
            listView.Columns = "X";
            listView.Text = "X";
            listView.ListCheckBoxes = true;
            listView.SelectedIndex = 2;
            DesignPropertyReset.ResetItemProperty(doc, listView, "Columns");
            DesignPropertyReset.ResetItemProperty(doc, listView, "Items");
            DesignPropertyReset.ResetItemProperty(doc, listView, "CheckBoxes");
            DesignPropertyReset.ResetItemProperty(doc, listView, "SelectedIndex");
            Assert.Equal("Name;Value", listView.Columns);
            Assert.Equal("Alpha|1;Beta|2;Gamma|3", listView.Text);
            Assert.False(listView.ListCheckBoxes);
            Assert.Equal(0, listView.SelectedIndex);

            var grid = doc.AddItem(DesignItemKind.DataGridView);
            grid.Columns = "X";
            grid.Text = "X";
            grid.ReadOnly = true;
            grid.SelectedIndex = 2;
            DesignPropertyReset.ResetItemProperty(doc, grid, "Columns");
            DesignPropertyReset.ResetItemProperty(doc, grid, "Rows");
            DesignPropertyReset.ResetItemProperty(doc, grid, "ReadOnly");
            DesignPropertyReset.ResetItemProperty(doc, grid, "SelectedIndex");
            Assert.Equal("ID;Name;Status", grid.Columns);
            Assert.Equal("1|Alpha|Ready;2|Beta|Busy;3|Gamma|Ready", grid.Text);
            Assert.False(grid.ReadOnly);
            Assert.Equal(0, grid.SelectedIndex);

            var flow = doc.AddItem(DesignItemKind.FlowLayoutPanel);
            flow.FlowDirection = DesignFlowDirection.BottomUp;
            flow.WrapContents = false;
            DesignPropertyReset.ResetItemProperty(doc, flow, "FlowDirection");
            DesignPropertyReset.ResetItemProperty(doc, flow, "WrapContents");
            Assert.Equal(DesignFlowDirection.LeftToRight, flow.FlowDirection);
            Assert.True(flow.WrapContents);

            var split = doc.AddItem(DesignItemKind.SplitContainer);
            split.SplitVertical = false;
            split.SplitterDistance = 55;
            split.SplitterWidth = 12;
            DesignPropertyReset.ResetItemProperty(doc, split, "Orientation");
            DesignPropertyReset.ResetItemProperty(doc, split, "SplitterDistance");
            DesignPropertyReset.ResetItemProperty(doc, split, "SplitterWidth");
            Assert.True(split.SplitVertical);
            Assert.Equal(100, split.SplitterDistance);
            Assert.Equal(4, split.SplitterWidth);

            var tree = doc.AddItem(DesignItemKind.TreeView);
            tree.Text = "Only";
            DesignPropertyReset.ResetItemProperty(doc, tree, "Nodes");
            Assert.Equal("Root;>Child;>>Leaf;>Child2;Second", tree.Text);

            foreach (var stripKind in new[]
                     {
                         DesignItemKind.MenuStrip, DesignItemKind.ToolStrip,
                         DesignItemKind.StatusStrip, DesignItemKind.ContextMenuStrip,
                     })
            {
                var strip = doc.AddItem(stripKind);
                var original = strip.Text;
                strip.Text = "Changed";
                strip.SelectedIndex = 3;
                DesignPropertyReset.ResetItemProperty(doc, strip, "Items");
                DesignPropertyReset.ResetItemProperty(doc, strip, "SelectedIndex");
                Assert.Equal(original, strip.Text);
                Assert.Equal(-1, strip.SelectedIndex);
            }

            var check = doc.AddItem(DesignItemKind.CheckBox);
            check.Checked = true;
            DesignPropertyReset.ResetItemProperty(doc, check, "Checked");
            Assert.False(check.Checked);

            var group = doc.AddItem(DesignItemKind.GroupBox);
            group.Text = "Changed";
            DesignPropertyReset.ResetItemProperty(doc, group, "Header");
            Assert.Equal("Group", group.Text);
            Assert.False(DesignPropertyReset.ResetItemProperty(doc, button, "Header"));

            // 窗体根属性重置
            doc.ClassName = "MyForm";
            doc.IsUserControl = false;
            doc.Title = "Changed Title";
            doc.Width = 100;
            doc.Height = 120;
            doc.Padding = 9;
            doc.Background = 0x123456;
            Assert.False(DesignPropertyReset.ResetFormProperty(doc, "NoSuch"));
            Assert.True(DesignPropertyReset.ResetFormProperty(doc, "Title"));
            Assert.Equal("MyForm", doc.Title);
            Assert.True(DesignPropertyReset.ResetFormProperty(doc, "Width"));
            Assert.Equal(640, doc.Width);
            Assert.True(DesignPropertyReset.ResetFormProperty(doc, "Height"));
            Assert.Equal(480, doc.Height);
            Assert.True(DesignPropertyReset.ResetFormProperty(doc, "Padding"));
            Assert.Equal(0, doc.Padding);
            Assert.True(DesignPropertyReset.ResetFormProperty(doc, "Background"));
            Assert.Equal(0, doc.Background);

            doc.Title = "X2";
            doc.Width = 10;
            doc.Height = 10;
            doc.Padding = 3;
            doc.Background = 0x1;
            Assert.True(DesignPropertyReset.ResetAllFormProperties(doc));
            Assert.Equal("MyForm", doc.Title);
            Assert.Equal(640, doc.Width);
            Assert.Equal(480, doc.Height);
            Assert.Equal(0, doc.Padding);
            Assert.Equal(0, doc.Background);

            doc.IsUserControl = true;
            doc.ClassName = "MyPanel";
            doc.Title = "Whatever";
            Assert.True(DesignPropertyReset.ResetFormProperty(doc, "Title"));
            Assert.Equal("MyPanel", doc.Title);
        }

        [Fact]
        public void R930_ToolboxDrag_PayloadDecodeParentAndPlacement()
        {
            var encodedButton = DesignToolboxDrag.Encode(DesignItemKind.Button);
            Assert.True(DesignToolboxDrag.TryDecode(encodedButton, out var kind, out var customType));
            Assert.Equal(DesignItemKind.Button, kind);
            Assert.Null(customType);

            var encodedUser = DesignToolboxDrag.Encode(DesignItemKind.UserControl, "MyWidget");
            Assert.True(DesignToolboxDrag.TryDecode(encodedUser, out kind, out customType));
            Assert.Equal(DesignItemKind.UserControl, kind);
            Assert.Equal("MyWidget", customType);

            Assert.True(DesignToolboxDrag.TryDecode("cocoa-designer-toolbox:1", out kind, out customType));
            Assert.Equal(DesignItemKind.TextBlock, kind);
            Assert.Null(customType);

            Assert.False(DesignToolboxDrag.TryDecode(null, out _, out _));
            Assert.False(DesignToolboxDrag.TryDecode("", out _, out _));
            Assert.False(DesignToolboxDrag.TryDecode("plain text", out _, out _));
            Assert.False(DesignToolboxDrag.TryDecode("cocoa-designer-toolbox:abc|X", out _, out _));
            Assert.False(DesignToolboxDrag.TryDecode("cocoa-designer-toolbox:999|X", out _, out _));

            var doc = new DesignDocument { Width = 640, Height = 480 };
            var panel = doc.AddItem(DesignItemKind.Panel);
            panel.Left = 100;
            panel.Top = 100;
            panel.Width = 200;
            panel.Height = 160;
            var group = doc.AddItem(DesignItemKind.GroupBox, panel);
            group.Left = 120;
            group.Top = 130;
            group.Width = 100;
            group.Height = 80;

            // 落点在嵌套容器时取最深的容器；只在外层时取外层；画布空白返回 null
            Assert.Same(group, DesignToolboxDrop.FindDropParent(doc, 150, 150));
            Assert.Same(panel, DesignToolboxDrop.FindDropParent(doc, 110, 110));
            Assert.Null(DesignToolboxDrop.FindDropParent(doc, 20, 20));

            // 谓词排除后回退到外层容器
            Assert.Same(panel, DesignToolboxDrop.FindDropParent(doc, 150, 150, c => !ReferenceEquals(c, group)));

            // 锁定容器不接收落点
            panel.IsLocked = true;
            Assert.Null(DesignToolboxDrop.FindDropParent(doc, 150, 150));
            panel.IsLocked = false;

            // 落点居中与钳制
            Assert.Equal((270, 226), DesignToolboxDrop.ResolvePlacement(doc, null, 100, 28, 320, 240));
            Assert.Equal((0, 0), DesignToolboxDrop.ResolvePlacement(doc, null, 100, 28, 0, 0));
            Assert.Equal((540, 452), DesignToolboxDrop.ResolvePlacement(doc, null, 100, 28, 640, 480));

            // 父容器内放置钳制到父容器客户区
            Assert.Equal((150, 166), DesignToolboxDrop.ResolvePlacement(doc, panel, 100, 28, 200, 180));
            Assert.Equal((100, 100), DesignToolboxDrop.ResolvePlacement(doc, panel, 100, 28, 105, 105));
            Assert.Equal((200, 232), DesignToolboxDrop.ResolvePlacement(doc, panel, 100, 28, 300, 260));

            // GroupBox 内容区有内边距偏移（Left+8, Top+24），落点不能放到内容区之外
            Assert.Equal((128, 154), DesignToolboxDrop.ResolvePlacement(doc, group, 50, 20, 105, 105));
        }
    }
}
