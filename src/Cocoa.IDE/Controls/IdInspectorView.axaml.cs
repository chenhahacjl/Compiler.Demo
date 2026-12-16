using System;
using Avalonia.Controls;
using Cocoa.IDE.ViewModels;

namespace Cocoa.IDE.Controls;

/// <summary>IDE 普通标签页右侧检查器：当前选中项属性 + 文档代码符号大纲。</summary>
public partial class IdInspectorView : UserControl
{
    /// <summary>大纲节点被选中时请求宿主跳转到对应代码行。</summary>
    public event Action<DocumentOutlineNode>? OutlineNavigateRequested;

    public IdInspectorView()
    {
        InitializeComponent();
    }

    private void OnOutlineSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is DocumentOutlineNode node)
            OutlineNavigateRequested?.Invoke(node);
    }
}
