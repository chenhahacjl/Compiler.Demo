using System;
using Avalonia;
using Avalonia.Rendering;
using Cocoa.IDE.Design;
using Xunit;

namespace Cocoa.Tests.CodeAnalysis
{
    /// <summary>
    /// R9.18 设计器命中修复：预览整块矩形可命中（TextBlock 空白区/CheckBox 右侧/
    /// GroupBox 内容区等不再因 Avalonia 按绘制像素命中而点不中）。
    /// </summary>
    public class RetainedR918DesignerHitTests
    {
        [Fact]
        public void R918_PreviewHitTest_CoversWholePreviewBounds()
        {
            var doc = new DesignDocument();
            var item = doc.AddItem(DesignItemKind.TextBlock);
            item.Left = 20;
            item.Top = 20;
            item.Width = 296;
            item.Height = 24;
            item.Text = "0";

            var bounds = new Rect(0, 0, 296, 24);
            Assert.True(DesignItemPreview.HitTestBounds(bounds, new Point(0, 0)));
            Assert.True(DesignItemPreview.HitTestBounds(bounds, new Point(295, 23)));
            // 文本只有左侧少量像素，右侧空白区也必须命中。
            Assert.True(DesignItemPreview.HitTestBounds(bounds, new Point(280, 2)));
            Assert.False(DesignItemPreview.HitTestBounds(bounds, new Point(-1, 10)));
            Assert.False(DesignItemPreview.HitTestBounds(bounds, new Point(297, 10)));
            Assert.False(DesignItemPreview.HitTestBounds(bounds, new Point(10, 25)));

            var preview = new DesignItemPreview(item);
            Assert.IsAssignableFrom<ICustomHitTest>(preview);
            preview.Measure(new Size(296, 24));
            preview.Arrange(new Rect(0, 0, 296, 24));
            var custom = (ICustomHitTest)preview;
            Assert.True(custom.HitTest(new Point(280, 2)));
            Assert.True(custom.HitTest(new Point(0, 0)));
            Assert.False(custom.HitTest(new Point(300, 2)));
        }
    }
}
