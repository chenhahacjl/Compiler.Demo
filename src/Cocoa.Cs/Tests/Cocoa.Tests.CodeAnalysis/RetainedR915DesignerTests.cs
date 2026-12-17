using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.IDE.Design;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.15 设计器体验升级：工具箱分组/搜索、新控件与属性编解码/代码生成、
    /// TabControl 页签管理、智能对齐/等间距提示。
    /// </summary>
    public class RetainedR915DesignerTests
    {
        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "src", "Cocoa.SDK", "System.Core", "Exception.co")))
                dir = Path.GetDirectoryName(dir);

            Assert.NotNull(dir);
            return dir!;
        }

        private static string[] CoreSources()
        {
            var root = Path.Combine(RepoRoot(), "src", "Cocoa.UI");
            var files = new List<string>
            {
                Path.Combine(root, "ImTypes.co"),
                Path.Combine(root, "ImGuiID.co"),
                Path.Combine(root, "ImGuiStorage.co"),
                Path.Combine(root, "ImGuiDrawList.co"),
                Path.Combine(root, "ImGuiStyle.co"),
                Path.Combine(root, "ImGuiIO.co"),
                Path.Combine(root, "ImGuiWindow.co"),
                Path.Combine(root, "ImGui.co"),
            };
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Rendering"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Platform"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Text"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Retained"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Threading"), "*.co"));
            files.AddRange(Directory.GetFiles(Path.Combine(root, "Controls"), "*.co"));
            return files.ToArray();
        }

        private static string Run(List<SyntaxTree> trees)
        {
            var references = new[] { typeof(object).Assembly.Location, typeof(System.Console).Assembly.Location };
            var compilation = Compilation.Create("Main", references, trees.ToArray());
            var original = Console.Out;
            using var writer = new StringWriter();
            try
            {
                Console.SetOut(writer);
                var result = compilation.Evaluate(new Dictionary<VariableSymbol, object>());
                Assert.True(!result.Diagnostics.HasErrors(),
                    string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                return writer.ToString().Replace("\r\n", "\n");
            }
            finally
            {
                Console.SetOut(original);
            }
        }

        [Fact]
        public void R915_Toolbox_GroupsCollapseAndSearch()
        {
            var entries = DesignToolbox.StandardEntries;
            Assert.Contains(entries, e => e.Kind == DesignItemKind.ContextMenuStrip && e.Category == "菜单与工具栏");
            Assert.Contains(entries, e => e.Kind == DesignItemKind.FlowLayoutPanel && e.Category == "容器");
            Assert.Contains(entries, e => e.Kind == DesignItemKind.SplitContainer && e.Category == "容器");

            var rows = DesignToolbox.BuildRows(entries, "", null);
            Assert.Equal(new[] { "常用", "数据", "菜单与工具栏", "容器", "其他" },
                rows.Where(r => r.IsHeader).Select(r => r.English).ToArray());
            Assert.Equal("6", rows.First(r => r.IsHeader && r.English == "容器").Chinese);
            Assert.Equal(1, DesignToolbox.FirstSelectableIndex(rows));
            Assert.Contains(rows, r => !r.IsHeader && r.Kind == DesignItemKind.ContextMenuStrip);

            var collapsed = new HashSet<string>(StringComparer.Ordinal);
            Assert.True(DesignToolbox.ToggleCategory(collapsed, "数据"));
            var collapsedRows = DesignToolbox.BuildRows(entries, "", collapsed);
            Assert.Contains(collapsedRows, r => r.IsHeader && r.English == "数据");
            Assert.DoesNotContain(collapsedRows, r => !r.IsHeader && r.Category == "数据");
            Assert.Contains(collapsedRows, r => !r.IsHeader && r.Kind == DesignItemKind.Button);

            // 搜索忽略折叠状态，可按中文/分类/英文匹配。
            var searchRows = DesignToolbox.BuildRows(entries, "菜单", collapsed);
            Assert.Contains(searchRows, r => !r.IsHeader && r.Kind == DesignItemKind.MenuStrip);
            Assert.Contains(searchRows, r => !r.IsHeader && r.Kind == DesignItemKind.ContextMenuStrip);
            Assert.DoesNotContain(searchRows, r => !r.IsHeader && r.Kind == DesignItemKind.Button);
            Assert.Contains(DesignToolbox.BuildRows(entries, "Flow", collapsed),
                r => !r.IsHeader && r.Kind == DesignItemKind.FlowLayoutPanel);

            Assert.False(DesignToolbox.ToggleCategory(collapsed, "数据"));
            Assert.Contains(DesignToolbox.BuildRows(entries, "", collapsed),
                r => !r.IsHeader && r.Kind == DesignItemKind.TreeView);
        }

        [Fact]
        public void R915_TabPages_AddRemoveRenameMoveRemapChildren()
        {
            var doc = new DesignDocument();
            var tab = doc.AddItem(DesignItemKind.TabControl);
            var a = doc.AddItem(DesignItemKind.Button, tab);
            a.TabPageIndex = 0;
            var b = doc.AddItem(DesignItemKind.Button, tab);
            b.TabPageIndex = 1;
            Assert.Equal(new[] { "Tab 1", "Tab 2" }, DesignTabPages.GetPages(tab));

            var added = DesignTabPages.AddPage(doc, tab, "Settings");
            Assert.Equal(2, added);
            Assert.Equal(2, tab.SelectedIndex);
            Assert.Equal("Settings", DesignTabPages.GetPages(tab)[2]);
            Assert.Equal(0, a.TabPageIndex);
            Assert.Equal(1, b.TabPageIndex);

            // 把 Settings 移到最前：选中页 2 -> 0，原页 0/1 后移。
            Assert.True(DesignTabPages.MovePage(doc, tab, 2, 0));
            Assert.Equal(new[] { "Settings", "Tab 1", "Tab 2" }, DesignTabPages.GetPages(tab));
            Assert.Equal(0, tab.SelectedIndex);
            Assert.Equal(1, a.TabPageIndex);
            Assert.Equal(2, b.TabPageIndex);

            Assert.True(DesignTabPages.RenamePage(tab, 1, "General"));
            Assert.Equal("General", DesignTabPages.GetPages(tab)[1]);
            Assert.False(DesignTabPages.RenamePage(tab, 1, "General"));

            // 删除 General（index 1）：该页上的 a 移到相邻页 1（Tab 2），b 的页号 2 -> 1。
            Assert.True(DesignTabPages.RemovePage(doc, tab, 1));
            Assert.Equal(new[] { "Settings", "Tab 2" }, DesignTabPages.GetPages(tab));
            Assert.Equal(0, tab.SelectedIndex);
            Assert.Equal(1, a.TabPageIndex);
            Assert.Equal(1, b.TabPageIndex);

            // 删除最后一页后剩 1 页，不能再删；默认新增页名避免与现有标题重复。
            Assert.True(DesignTabPages.RemovePage(doc, tab, 0));
            Assert.Single(DesignTabPages.GetPages(tab));
            Assert.False(DesignTabPages.RemovePage(doc, tab, 0));
            var next = DesignTabPages.AddPage(doc, tab);
            Assert.Equal(1, next);
            Assert.Equal("Tab 3", DesignTabPages.GetPages(tab)[1]);

            // 自定义标题里的 ';' 不能破坏页签编码。
            DesignTabPages.RenamePage(tab, 1, "A;B");
            Assert.Equal(new[] { "Tab 2", "A,B" }, DesignTabPages.GetPages(tab));
        }

        [Fact]
        public void R915_SmartGuides_AlignAndEqualSpacing()
        {
            var doc = new DesignDocument { Width = 800, Height = 600 };
            var other = doc.AddItem(DesignItemKind.Button);
            other.Left = 100; other.Top = 20; other.Width = 80; other.Height = 30;
            var moving = doc.AddItem(DesignItemKind.Button);
            moving.Left = 98; moving.Top = 100; moving.Width = 60; moving.Height = 20;

            var align = DesignSmartGuides.Compute(doc.Items, 1, 98, 100, 60, 20, 800, 600, 4);
            Assert.Equal(2, align.DeltaX);
            Assert.Equal(0, align.DeltaY);
            Assert.Contains(align.Guides, g => g.Vertical && g.Position == 100);
            Assert.Empty(align.Spacing);

            // 两控件之间等间距：A right=150，B left=300，移动宽 60；居中 left 应为 (150+300-60)/2=195。
            var spaced = new DesignDocument { Width = 800, Height = 600 };
            var leftItem = spaced.AddItem(DesignItemKind.Button);
            leftItem.Left = 100; leftItem.Top = 100; leftItem.Width = 50; leftItem.Height = 40;
            var rightItem = spaced.AddItem(DesignItemKind.Button);
            rightItem.Left = 300; rightItem.Top = 100; rightItem.Width = 50; rightItem.Height = 40;
            var mid = spaced.AddItem(DesignItemKind.Button);
            mid.Left = 192; mid.Top = 100; mid.Width = 60; mid.Height = 40;

            var hSnap = DesignSmartGuides.Compute(spaced.Items, 2, 192, 100, 60, 40, 800, 600, 4);
            Assert.Equal(3, hSnap.DeltaX);
            Assert.Equal(2, hSnap.Spacing.Count(g => g.Horizontal && g.Gap == 45));
            Assert.Contains(hSnap.Spacing, g => g.Horizontal && g.GapStart == 150 && g.GapEnd == 195 && g.Gap == 45);
            Assert.Contains(hSnap.Spacing, g => g.Horizontal && g.GapStart == 255 && g.GapEnd == 300 && g.Gap == 45);

            // 垂直等间距：上 bottom=140，下 top=300，移动高 50；居中 top=(140+300-50)/2=195。
            var vDoc = new DesignDocument { Width = 800, Height = 600 };
            var topItem = vDoc.AddItem(DesignItemKind.Button);
            topItem.Left = 100; topItem.Top = 100; topItem.Width = 40; topItem.Height = 40;
            var bottomItem = vDoc.AddItem(DesignItemKind.Button);
            bottomItem.Left = 100; bottomItem.Top = 300; bottomItem.Width = 40; bottomItem.Height = 40;
            var tall = vDoc.AddItem(DesignItemKind.Button);
            tall.Left = 100; tall.Top = 197; tall.Width = 40; tall.Height = 50;

            var vSnap = DesignSmartGuides.Compute(vDoc.Items, 2, 100, 197, 40, 50, 800, 600, 4);
            Assert.Equal(-2, vSnap.DeltaY);
            Assert.Equal(2, vSnap.Spacing.Count(g => !g.Horizontal && g.Gap == 55));
            Assert.Contains(vSnap.Spacing, g => !g.Horizontal && g.GapStart == 140 && g.GapEnd == 195 && g.Gap == 55);
            Assert.Contains(vSnap.Spacing, g => !g.Horizontal && g.GapStart == 245 && g.GapEnd == 300 && g.Gap == 55);

            // 复制已有间距：A right=140，B left=180（gap=40）；移动放在 B 右侧 gap 38 处应吸附到 40。
            var matchDoc = new DesignDocument { Width = 800, Height = 600 };
            var m1 = matchDoc.AddItem(DesignItemKind.Button);
            m1.Left = 100; m1.Top = 100; m1.Width = 40; m1.Height = 40;
            var m2 = matchDoc.AddItem(DesignItemKind.Button);
            m2.Left = 180; m2.Top = 100; m2.Width = 40; m2.Height = 40;
            var m3 = matchDoc.AddItem(DesignItemKind.Button);
            m3.Left = 258; m3.Top = 100; m3.Width = 50; m3.Height = 40;

            var mSnap = DesignSmartGuides.Compute(matchDoc.Items, 2, 258, 100, 50, 40, 800, 600, 4);
            Assert.Equal(2, mSnap.DeltaX);
            Assert.Contains(mSnap.Spacing, g => g.Horizontal && g.GapStart == 140 && g.GapEnd == 180 && g.Gap == 40);
            Assert.Contains(mSnap.Spacing, g => g.Horizontal && g.GapStart == 220 && g.GapEnd == 260 && g.Gap == 40);
        }

        [Fact]
        public void R915_Codec_RoundTripNewControlsAndProperties()
        {
            var doc = new DesignDocument
            {
                Namespace = "R915Demo",
                ClassName = "FormR915",
                Title = "R915 Demo",
                Width = 720,
                Height = 520,
            };
            var btn = doc.AddItem(DesignItemKind.Button);
            btn.Name = "button1";
            btn.Left = 20; btn.Top = 20; btn.Width = 100; btn.Height = 28; btn.Text = "Open";

            var flow = doc.AddItem(DesignItemKind.FlowLayoutPanel);
            flow.Name = "flowLayoutPanel1";
            flow.Left = 20; flow.Top = 80; flow.Width = 300; flow.Height = 120;
            flow.FlowDirection = DesignFlowDirection.TopDown;
            flow.WrapContents = false;
            var flowChild = doc.AddItem(DesignItemKind.Button, flow);
            flowChild.Name = "flowButton1";
            flowChild.Left = 30; flowChild.Top = 90; flowChild.Width = 90; flowChild.Height = 28;
            flowChild.Text = "InFlow";

            var split = doc.AddItem(DesignItemKind.SplitContainer);
            split.Name = "splitContainer1";
            split.Left = 340; split.Top = 80; split.Width = 300; split.Height = 160;
            split.SplitVertical = false;
            split.SplitterDistance = 90;
            split.SplitterWidth = 6;

            var tb = doc.AddItem(DesignItemKind.TextBox);
            tb.Name = "passwordBox";
            tb.Left = 20; tb.Top = 220; tb.Width = 200; tb.Height = 60;
            tb.Text = "secret\nline2";
            tb.Multiline = true;
            tb.ReadOnly = true;
            tb.PasswordChar = "*";
            tb.MaxLength = 32;

            var lv = doc.AddItem(DesignItemKind.ListView);
            lv.Name = "listView1";
            lv.Left = 20; lv.Top = 300; lv.Width = 240; lv.Height = 120;
            lv.Columns = "A;B";
            lv.Text = "x|1;y|2";
            lv.ListCheckBoxes = true;
            lv.SelectedIndex = 1;

            var grid = doc.AddItem(DesignItemKind.DataGridView);
            grid.Name = "dataGridView1";
            grid.Left = 280; grid.Top = 260; grid.Width = 260; grid.Height = 160;
            grid.Columns = "C;D";
            grid.Text = "1|2";
            grid.ReadOnly = true;

            // 右键菜单组件放在按钮之后，验证绑定语句在所有控件创建后生成。
            var menu = doc.AddItem(DesignItemKind.ContextMenuStrip);
            menu.Name = "contextMenuStrip1";
            menu.Text = "Cut\tCtrl+X;Copy\tCtrl+C;-;Paste";
            menu.SelectedIndex = -1;
            btn.ContextMenuName = "contextMenuStrip1";

            var code = DesignCodec.Write(doc);
            Assert.StartsWith(Cocoa.CodeAnalysis.CocoaBranding.CommentBlock, code);
            Assert.Contains("flowLayoutPanel1.FlowDirection = FlowDirection.TopDown", code);
            Assert.Contains("flowLayoutPanel1.WrapContents = false", code);
            Assert.Contains("flowLayoutPanel1.Children.Add(flowButton1)", code);
            Assert.Contains("splitContainer1.Orientation = Orientation.Horizontal", code);
            Assert.Contains("splitContainer1.SplitterDistance = f32(90", code);
            Assert.Contains("splitContainer1.SplitterWidth = f32(6", code);
            Assert.Contains("passwordBox.Text = \"secret\\nline2\"", code);
            Assert.Contains("passwordBox.Multiline = true", code);
            Assert.Contains("passwordBox.ReadOnly = true", code);
            Assert.Contains("passwordBox.PasswordChar = '*'", code);
            Assert.Contains("passwordBox.MaxLength = 32", code);
            Assert.Contains("listView1.CheckBoxes = true", code);
            Assert.Contains("dataGridView1.ReadOnly = true", code);
            Assert.Contains("contextMenuStrip1.Items = SplitItems(\"Cut\\tCtrl+X;Copy\\tCtrl+C;-;Paste\")", code);
            Assert.DoesNotContain("canvas.Children.Add(contextMenuStrip1)", code);
            // 绑定必须出现在 contextMenuStrip1 创建之后。
            var menuCreate = code.IndexOf("contextMenuStrip1 = new ContextMenuStrip()", StringComparison.Ordinal);
            var menuBind = code.IndexOf("button1.ContextMenuStrip = contextMenuStrip1", StringComparison.Ordinal);
            Assert.True(menuCreate >= 0 && menuBind > menuCreate, code);

            var back = DesignCodec.Read(code);
            Assert.Equal("FormR915", back.ClassName);
            Assert.Equal("R915 Demo", back.Title);
            Assert.Equal(8, back.Count);
            Assert.Equal(DesignItemKind.FlowLayoutPanel, back[1].Kind);
            Assert.Equal(DesignFlowDirection.TopDown, back[1].FlowDirection);
            Assert.False(back[1].WrapContents);
            Assert.Single(back.ChildrenOf(back[1]));
            Assert.Equal("flowButton1", back[2].Name);
            Assert.Same(back[1], back[2].Parent);
            Assert.Equal(DesignItemKind.SplitContainer, back[3].Kind);
            Assert.False(back[3].SplitVertical);
            Assert.Equal(90, back[3].SplitterDistance);
            Assert.Equal(6, back[3].SplitterWidth);
            Assert.Equal(DesignItemKind.TextBox, back[4].Kind);
            Assert.Equal("secret\nline2", back[4].Text);
            Assert.True(back[4].Multiline);
            Assert.True(back[4].ReadOnly);
            Assert.Equal("*", back[4].PasswordChar);
            Assert.Equal(32, back[4].MaxLength);
            Assert.Equal(DesignItemKind.ListView, back[5].Kind);
            Assert.True(back[5].ListCheckBoxes);
            Assert.Equal(DesignItemKind.DataGridView, back[6].Kind);
            Assert.True(back[6].ReadOnly);
            Assert.Equal(DesignItemKind.ContextMenuStrip, back[7].Kind);
            Assert.Equal("Cut\tCtrl+X;Copy\tCtrl+C;-;Paste", back[7].Text);
            Assert.Equal("contextMenuStrip1", back[0].ContextMenuName);
            Assert.Equal(code, DesignCodec.Write(back));
        }

        [Fact]
        public void R915_EventCode_SyncStubAndHistorySnapshot()
        {
            Assert.True(DesignEventCode.IsValidIdentifier("Button_Click"));
            Assert.True(DesignEventCode.IsValidIdentifier("_on1"));
            Assert.False(DesignEventCode.IsValidIdentifier("1bad"));
            Assert.False(DesignEventCode.IsValidIdentifier("a b"));
            Assert.False(DesignEventCode.IsValidIdentifier(""));

            const string code = "namespace Demo\n{\n    public partial class Form12\n    {\n    }\n\n" +
                                "    public partial class Form1\n    {\n" +
                                "        private field s: string\n" +
                                "        private field t: string\n" +
                                "        // } 注释里的大括号不应影响类体结束定位\n" +
                                "        /* { } 块注释 */\n" +
                                "    }\n}\n";
            Assert.True(DesignEventCode.AddHandlerStub(code, "Form1", "button1_Click", out var updated));
            Assert.Contains("private function button1_Click(sender: Object, e: System.UI.EventArgs): void", updated);
            Assert.True(DesignEventCode.HasHandler(updated, "button1_Click"));
            Assert.False(DesignEventCode.AddHandlerStub(updated, "Form1", "button1_Click", out _));
            Assert.False(DesignEventCode.AddHandlerStub(code, "Form1", "bad name", out _));
            Assert.False(DesignEventCode.AddHandlerStub(code, "Missing", "Ok", out _));
            var form1 = updated.IndexOf("public partial class Form1", StringComparison.Ordinal);
            var stub = updated.IndexOf("button1_Click", StringComparison.Ordinal);
            Assert.True(stub > form1);
            // 插入点在 Form1 类体的最后（第二个类的右花括号之前），Form12 保持原样。
            Assert.StartsWith("namespace Demo\n{\n    public partial class Form12\n    {\n    }\n",
                updated);
            Assert.EndsWith("    {\n    }\n    }\n}\n", updated);

            var doc = new DesignDocument();
            var flow = doc.AddItem(DesignItemKind.FlowLayoutPanel);
            flow.WrapContents = true;
            var history = new DesignHistory();
            var snapshot = doc.Clone();
            flow.WrapContents = false;
            history.RecordSnapshot(snapshot);
            Assert.True(history.CanUndo);
            var prev = history.Undo(doc);
            Assert.NotNull(prev);
            Assert.True(prev![0].WrapContents);
            Assert.False(doc[0].WrapContents);
            Assert.True(history.CanRedo);
            var next = history.Redo(prev);
            Assert.NotNull(next);
            Assert.False(next![0].WrapContents);
        }

        private const string R915UserCode = @"
using System
using System.UI
using System.UI.Controls

public partial class FormR915 extends Window
{
    public constructor()
    {
        InitializeComponent()
    }
}";

        private const string R915Consumer = @"
using System
using System.UI
using System.UI.Controls

function Main(): i32
{
    var f = new FormR915()
    Console.WriteLine(f.Title + ""|"" + i32(f.Width).ToString())
    f.SetClientSize(720, 520)
    var dl = new ImGuiDrawList(2048)
    f.RenderTo(dl)
    Console.WriteLine(f.Content.Children.Count.ToString())
    let flow = f.Content.Children[1] as FlowLayoutPanel
    Console.WriteLine((flow.FlowDirection == FlowDirection.TopDown).ToString() + ""|"" + flow.WrapContents.ToString() + ""|"" + flow.Children.Count.ToString())
    let split = f.Content.Children[2] as SplitContainer
    Console.WriteLine((split.Orientation == Orientation.Horizontal).ToString() + ""|"" + i32(split.SplitterDistance).ToString() + ""|"" + i32(split.SplitterWidth).ToString())
    let tb = f.Content.Children[3] as TextBox
    Console.WriteLine(tb.Multiline.ToString() + ""|"" + tb.ReadOnly.ToString() + ""|"" + (tb.PasswordChar == '*').ToString() + ""|"" + tb.MaxLength.ToString())
    let lv = f.Content.Children[4] as ListView
    Console.WriteLine(lv.CheckBoxes.ToString() + ""|"" + lv.IsItemChecked(0).ToString())
    let grid = f.Content.Children[5] as DataGridView
    Console.WriteLine(grid.ReadOnly.ToString())
    let btn = f.Content.Children[0] as Button
    Console.WriteLine((btn.ContextMenuStrip != null).ToString())
    let menu = f.Content.Children[0] as Button
    Console.WriteLine(menu.ContextMenuStrip.Item(0))
    return 0
}";

        [Fact]
        public void R915_GeneratedCode_CompilesAndRuns()
        {
            var doc = new DesignDocument
            {
                Namespace = "R915Demo",
                ClassName = "FormR915",
                Title = "R915 Demo",
                Width = 720,
                Height = 520,
            };
            var btn = doc.AddItem(DesignItemKind.Button);
            btn.Name = "button1";
            btn.Left = 20; btn.Top = 20; btn.Width = 100; btn.Height = 28; btn.Text = "Open";

            var flow = doc.AddItem(DesignItemKind.FlowLayoutPanel);
            flow.Name = "flowLayoutPanel1";
            flow.Left = 20; flow.Top = 80; flow.Width = 300; flow.Height = 120;
            flow.FlowDirection = DesignFlowDirection.TopDown;
            flow.WrapContents = false;
            var flowChild = doc.AddItem(DesignItemKind.Button, flow);
            flowChild.Name = "flowButton1";
            flowChild.Left = 30; flowChild.Top = 90; flowChild.Width = 90; flowChild.Height = 28;
            flowChild.Text = "InFlow";

            var split = doc.AddItem(DesignItemKind.SplitContainer);
            split.Name = "splitContainer1";
            split.Left = 340; split.Top = 80; split.Width = 300; split.Height = 160;
            split.SplitVertical = false;
            split.SplitterDistance = 90;
            split.SplitterWidth = 6;

            var tb = doc.AddItem(DesignItemKind.TextBox);
            tb.Name = "passwordBox";
            tb.Left = 20; tb.Top = 220; tb.Width = 200; tb.Height = 60;
            tb.Text = "secret";
            tb.Multiline = true;
            tb.ReadOnly = true;
            tb.PasswordChar = "*";
            tb.MaxLength = 32;

            var lv = doc.AddItem(DesignItemKind.ListView);
            lv.Name = "listView1";
            lv.Left = 20; lv.Top = 300; lv.Width = 240; lv.Height = 120;
            lv.Columns = "A;B";
            lv.Text = "x|1;y|2";
            lv.ListCheckBoxes = true;
            lv.SelectedIndex = 1;

            var grid = doc.AddItem(DesignItemKind.DataGridView);
            grid.Name = "dataGridView1";
            grid.Left = 280; grid.Top = 260; grid.Width = 260; grid.Height = 160;
            grid.Columns = "C;D";
            grid.Text = "1|2";
            grid.ReadOnly = true;

            var menu = doc.AddItem(DesignItemKind.ContextMenuStrip);
            menu.Name = "contextMenuStrip1";
            menu.Text = "Cut\tCtrl+X;Copy\tCtrl+C;-;Paste";
            menu.SelectedIndex = -1;
            btn.ContextMenuName = "contextMenuStrip1";

            var designCode = DesignCodec.Write(doc);
            var trees = CoreSources().Select(p => SyntaxTree.Parse(File.ReadAllText(p))).ToList();
            trees.Add(SyntaxTree.Parse(designCode));
            trees.Add(SyntaxTree.Parse(R915UserCode));
            trees.Add(SyntaxTree.Parse(R915Consumer));

            var expected = "R915 Demo|720\n6\nTrue|False|1\nTrue|90|6\nTrue|True|True|32\nTrue|False\nTrue\nTrue\nCut\tCtrl+X\n";
            Assert.Equal(expected, Run(trees));
        }
    }
}
