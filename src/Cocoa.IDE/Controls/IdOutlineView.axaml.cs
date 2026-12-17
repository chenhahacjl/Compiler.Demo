using System;
using Avalonia.Controls;
using Cocoa.IDE.ViewModels;

namespace Cocoa.IDE.Controls;

/// <summary>IDE 普通标签页右侧大纲工具窗口：只显示文档代码符号大纲（与“属性”分开停靠）。</summary>
public partial class IdOutlineView : UserControl
{
    /// <summary>大纲节点被选中时请求宿主跳转到对应代码行。</summary>
    public event Action<DocumentOutlineNode>? OutlineNavigateRequested;

    public IdOutlineView()
    {
        InitializeComponent();
    }

    private void OnOutlineSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is DocumentOutlineNode node)
            OutlineNavigateRequested?.Invoke(node);
    }
}
