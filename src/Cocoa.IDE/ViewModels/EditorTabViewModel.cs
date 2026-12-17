using System.Collections.Immutable;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cocoa.IDE.ViewModels;

public partial class EditorTabViewModel : ObservableObject
{
    private bool _suppressDirty;

    public string FilePath { get; }
    public string FileName => _displayName ?? System.IO.Path.GetFileName(FilePath);
    public string DirectoryPath => System.IO.Path.GetDirectoryName(FilePath) ?? "";

    private readonly string? _displayName;

    /// <summary>非 null 时为“项目属性”虚拟标签（中央区显示属性页而非编辑器）。</summary>
    public ProjectPropertiesViewModel? ProjectProperties { get; }

    public bool IsVirtual => ProjectProperties != null;

    /// <summary>设计器标签：内容由内嵌设计器视图承载，不参与文本编辑/保存。</summary>
    public bool IsDesigner { get; }

    public EditorTabViewModel(string filePath)
    {
        FilePath = filePath;

        if (System.IO.File.Exists(filePath))
        {
            _suppressDirty = true;
            Content = System.IO.File.ReadAllText(filePath);
            _suppressDirty = false;
        }
        else
        {
            Content = "";
        }
    }

    /// <summary>“项目属性”虚拟标签：不读文件、不参与诊断/保存。</summary>
    public EditorTabViewModel(ProjectPropertiesViewModel properties)
    {
        ProjectProperties = properties;
        FilePath = properties.ProjectFilePath + ".props";
        _displayName = properties.DisplayName;
        _suppressDirty = true;
        Content = "";
        IsModified = false;
    }

    /// <summary>设计器标签：FilePath 指向 `.Design.co`，内容由设计器视图承载。</summary>
    public EditorTabViewModel(string designFilePath, bool isDesigner)
    {
        IsDesigner = isDesigner;
        FilePath = designFilePath;
        _displayName = System.IO.Path.GetFileName(designFilePath) + " [设计]";
        _suppressDirty = true;
        Content = "";
        IsModified = false;
    }

    [ObservableProperty]
    private string _content = "";

    [ObservableProperty]
    private bool _isModified;

    [ObservableProperty]
    private int _cursorLine = 1;

    [ObservableProperty]
    private int _cursorColumn = 1;

    /// <summary>R9.28：预览标签（斜体显示；再次快速打开会替换它，编辑/保存/双击标签后固定为普通标签）。</summary>
    [ObservableProperty]
    private bool _isPreview;

    /// <summary>当前文件最新诊断（M3 实时诊断结果），供编辑器画波浪线。</summary>
    [ObservableProperty]
    private ImmutableArray<Diagnostic> _diagnostics = ImmutableArray<Diagnostic>.Empty;

    /// <summary>M6a3：最近一次实时诊断所用的语法树，供编辑器语义着色。</summary>
    public SyntaxTree? SyntaxTree { get; set; }

    /// <summary>方言：去 C# 方言后恒为 Cocoa（仅 `.co`）。</summary>
    public string Dialect => "Cocoa";

    partial void OnContentChanged(string value)
    {
        if (!_suppressDirty)
        {
            IsModified = true;
            // 预览标签一旦被编辑即固定为普通标签。
            if (IsPreview) IsPreview = false;
        }
    }

    public void MarkSaved()
    {
        IsModified = false;
        IsPreview = false;
        _suppressDirty = false;
    }
}