using System;
using System.Linq;
using Cocoa.IDE.Design;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.22 设计器进阶：对齐/分布/统一尺寸跳过锁定控件、控件锁定模型与设计文件往返、
    /// 属性分类与搜索规则、事件绑定向导辅助（已有函数扫描/签名预览）。
    /// </summary>
    public class RetainedR922DesignerTests
    {
        private static DesignItem Item(string name, int left, int top, int width, int height, DesignItemKind kind = DesignItemKind.Button)
            => new()
            {
                Name = name,
                Kind = kind,
                Left = left,
                Top = top,
                Width = width,
                Height = height,
            };

        [Fact]
        public void R922_LayoutTools_AlignDistributeSameSizeSkipLocked()
        {
            var doc = new DesignDocument();
            var a = Item("a", 10, 20, 100, 28);
            var locked = Item("b", 50, 60, 80, 40);
            locked.IsLocked = true;
            var c = Item("c", 100, 10, 60, 30);
            doc.Add(a);
            doc.Add(locked);
            doc.Add(c);

            Assert.Equal(new[] { 0, 2 }, DesignLayoutTools.EditableSelection(doc, new[] { 0, 1, 2 }));
            Assert.True(DesignLayoutTools.HasLockedSelection(doc, new[] { 0, 1, 2 }));
            Assert.Equal(2, DesignLayoutTools.Align(doc, new[] { 0, 1, 2 }, 0)); // 左对齐
            Assert.Equal(10, a.Left);
            Assert.Equal(10, c.Left);
            Assert.Equal(50, locked.Left); // 锁定项不动

            // 垂直居中：仅未锁定的 a/c 参与；b 不动。
            a.Top = 10; c.Top = 50; // 中心 = (10 + 80) / 2 = 45（a 高 28 -> 31；c 高 30 -> 30）
            Assert.Equal(2, DesignLayoutTools.Align(doc, new[] { 0, 1, 2 }, 5));
            Assert.Equal(31, a.Top);
            Assert.Equal(30, c.Top);
            Assert.Equal(60, locked.Top);

            // 同宽/同高/同尺寸以主选参考项为准（锁定主选回退到首个未锁定项）。
            Assert.Equal(2, DesignLayoutTools.MakeSameWidth(doc, new[] { 0, 1, 2 }, primary: 1));
            Assert.Equal(100, a.Width);
            Assert.Equal(100, c.Width);
            Assert.Equal(80, locked.Width);

            Assert.Equal(2, DesignLayoutTools.MakeSameHeight(doc, new[] { 0, 1, 2 }, primary: 0));
            Assert.Equal(28, a.Height);
            Assert.Equal(28, c.Height);
            Assert.Equal(40, locked.Height);

            c.Width = 70; c.Height = 30;
            Assert.Equal(2, DesignLayoutTools.MakeSameSize(doc, new[] { 0, 1, 2 }, primary: 0));
            Assert.Equal((100, 28), (a.Width, a.Height));
            Assert.Equal((100, 28), (c.Width, c.Height));
            Assert.Equal((80, 40), (locked.Width, locked.Height));

            // 分布：选区内至少 3 个未锁定项才生效。
            var even = new DesignDocument();
            var e1 = Item("e1", 0, 0, 10, 10);
            var e2 = Item("e2", 15, 0, 10, 10);
            var e3 = Item("e3", 60, 0, 10, 10);
            even.Add(e1); even.Add(e2); even.Add(e3);
            Assert.Equal(3, DesignLayoutTools.SpaceEvenly(even, new[] { 0, 1, 2 }, horizontal: true));
            Assert.Equal(new[] { 0, 30, 60 }, new[] { e1.Left, e2.Left, e3.Left });
            Assert.Equal(0, DesignLayoutTools.SpaceEvenly(even, new[] { 0, 1 }, horizontal: true));

            // 锁定某个分布项后仅剩 2 个可编辑控件 -> 不执行。
            e2.IsLocked = true;
            e2.Left = 17;
            Assert.Equal(0, DesignLayoutTools.SpaceEvenly(even, new[] { 0, 1, 2 }, horizontal: true));
            Assert.Equal(17, e2.Left);

            // 子树包含锁定子项。
            var container = Item("container", 0, 0, 200, 100, DesignItemKind.Panel);
            var child = Item("child", 5, 5, 30, 20);
            child.Parent = container;
            child.IsLocked = true;
            doc.Add(container);
            doc.Add(child);
            Assert.True(DesignLayoutTools.SubtreeContainsLocked(doc, container));
            Assert.False(DesignLayoutTools.SubtreeContainsLocked(doc, a));
        }

        [Fact]
        public void R922_DesignerLock_CloneAndCodecRoundTrip()
        {
            var doc = new DesignDocument { ClassName = "LockForm", Title = "LockForm" };
            var locked = Item("btnLocked", 10, 20, 90, 30);
            locked.IsLocked = true;
            var free = Item("btnFree", 120, 20, 90, 30);
            doc.Add(locked);
            doc.Add(free);

            Assert.True(locked.Clone().IsLocked);
            Assert.False(free.Clone().IsLocked);

            var text = DesignCodec.Write(doc);
            Assert.Contains("// designer-lock", text);
            Assert.Equal(1, text.Split('\n').Count(l => l.Trim() == "// designer-lock"));
            Assert.DoesNotContain(".Locked", text); // 锁定仅设计期注释，不生成无效运行时属性

            var loaded = DesignCodec.Read(text);
            Assert.Equal(2, loaded.Count);
            Assert.True(loaded[0].IsLocked);
            Assert.False(loaded[1].IsLocked);
            Assert.Equal("btnLocked", loaded[0].Name);
            Assert.Equal("btnFree", loaded[1].Name);

            // 未锁定文档不写锁定注释。
            var plain = new DesignDocument();
            plain.Add(Item("btn", 0, 0, 80, 24));
            Assert.DoesNotContain("// designer-lock", DesignCodec.Write(plain));
        }

        [Fact]
        public void R922_PropertyCatalog_CategoriesSearchAndSortModes()
        {
            Assert.Equal("设计", DesignPropertyCatalog.GetCategory("(Name)"));
            Assert.Equal("设计", DesignPropertyCatalog.GetCategory("Locked"));
            Assert.Equal("布局", DesignPropertyCatalog.GetCategory("Left"));
            Assert.Equal("布局", DesignPropertyCatalog.GetCategory("Margin"));
            Assert.Equal("外观", DesignPropertyCatalog.GetCategory("Background"));
            Assert.Equal("外观", DesignPropertyCatalog.GetCategory("FontSize"));
            Assert.Equal("行为", DesignPropertyCatalog.GetCategory("Visible"));
            Assert.Equal("行为", DesignPropertyCatalog.GetCategory("ContextMenu"));
            Assert.Equal("数据", DesignPropertyCatalog.GetCategory("Items"));
            Assert.Equal("数据", DesignPropertyCatalog.GetCategory("SelectedIndex"));
            Assert.Equal("其他", DesignPropertyCatalog.GetCategory("UnknownProp"));

            Assert.True(DesignPropertyCatalog.Matches("Locked", "锁定控件", ""));
            Assert.True(DesignPropertyCatalog.Matches("Background", "背景色", "back"));
            Assert.True(DesignPropertyCatalog.Matches("Locked", "锁定控件：禁止拖动", "锁定"));
            Assert.True(DesignPropertyCatalog.Matches("Left", "", "布局"));
            Assert.False(DesignPropertyCatalog.Matches("Left", "左边距", "颜色"));

            Assert.Equal(DesignPropertySortMode.Category, DesignPropertySortMode.Category);
            Assert.Equal("分类", DesignPropertyCatalog.ModeLabel(DesignPropertySortMode.Category));
            Assert.Equal("A-Z", DesignPropertyCatalog.ModeLabel(DesignPropertySortMode.Alphabetical));
            Assert.Equal("原序", DesignPropertyCatalog.ModeLabel(DesignPropertySortMode.Original));
            Assert.Equal(DesignPropertySortMode.Alphabetical, DesignPropertyCatalog.NextMode(DesignPropertySortMode.Category));
            Assert.Equal(DesignPropertySortMode.Original, DesignPropertyCatalog.NextMode(DesignPropertySortMode.Alphabetical));
            Assert.Equal(DesignPropertySortMode.Category, DesignPropertyCatalog.NextMode(DesignPropertySortMode.Original));
        }

        [Fact]
        public void R922_EventCode_ExtractHandlersAndSignaturePreview()
        {
            const string code =
                "public partial class Form1\n" +
                "{\n" +
                "    private field name: string\n" +
                "    // function Commented(): void\n" +
                "    /* function Blocked(): void */\n" +
                "    private function Btn_Click(sender: Object, e: System.UI.EventArgs): void\n" +
                "    {\n" +
                "        var s = \"function Fake(): void\"\n" +
                "        var c = 'f'\n" +
                "    }\n" +
                "    function Helper(): i32 { return 1 }\n" +
                "    private function Btn_Click(sender: Object, e: System.UI.EventArgs): void { }\n" +
                "}\n";

            var handlers = DesignEventCode.ExtractHandlerNames(code);
            Assert.Equal(new[] { "Btn_Click", "Helper" }, handlers.ToArray());
            Assert.True(DesignEventCode.HasHandler(code, "Btn_Click"));
            Assert.False(DesignEventCode.HasHandler(code, "Commented"));

            var signature = DesignEventCode.HandlerSignature("Btn_Click");
            Assert.Contains("private function Btn_Click(sender: Object, e: System.UI.EventArgs): void", signature);

            Assert.True(DesignEventCode.AddHandlerStub(code, "Form1", "Btn_Click2", out var updated));
            Assert.True(DesignEventCode.HasHandler(updated, "Btn_Click2"));
            Assert.Empty(DesignEventCode.ExtractHandlerNames(null));
        }
    }
}
