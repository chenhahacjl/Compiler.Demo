using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Avalonia.Media;
using Cocoa.CodeAnalysis;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.IDE.LanguageServices;
using Cocoa.IDE.Services;
using System.Xml;

namespace Cocoa.IDE.Controls;

public partial class EditorView : UserControl
{
    private TextEditor TextEditor => this.FindControl<TextEditor>("AvaloniaEdit")!;

    /// <summary>暴露给语义服务（补全弹窗等）。</summary>
    public TextEditor Editor => TextEditor;

    private static readonly Dictionary<string, IHighlightingDefinition> HighlightingCache = new();

    private readonly SquiggleRenderer _squiggles = new();
    private readonly DebugMarkerRenderer _debugMarkers;
    private readonly BreakpointMargin _breakpointMargin;
    private readonly SemanticColorizer _colorizer = new();
    private readonly BracketHighlightRenderer _bracketRenderer;
    private readonly FoldingManager _foldingManager;
    private BracketMatch? _bracketMatch;
    private readonly HashSet<int> _breakpoints = new();
    private readonly HashSet<int> _disabledBreakpoints = new();
    private readonly HashSet<int> _bookmarks = new();
    private int? _currentDebugLine;
    private bool _isLoading;
    private string? _currentFilePath;

    public event EventHandler? TextChanged;
    public event EventHandler? CaretChanged;

    /// <summary>用户在断点边距点击某行（切换断点）。</summary>
    public event Action<int>? BreakpointToggled;

    public EditorView()
    {
        InitializeComponent();
        // 通过代码配置 AXAML 中不支持的属性
        TextEditor.WordWrap = false;
        TextEditor.ShowLineNumbers = true;

        // M6：应用设置中的编辑器字体/字号
        ApplyEditorFont();
        SettingsService.Current.EditorFontChanged += ApplyEditorFont;

        TextEditor.Document.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                TextChanged?.Invoke(this, EventArgs.Empty);
                // R9.31：文本变化后刷新折叠区域与括号匹配
                UpdateFolding();
                UpdateBracketMatch();
            }
        };
        TextEditor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            UpdateBracketMatch();
            CaretChanged?.Invoke(this, EventArgs.Empty);
        };

        TextEditor.TextArea.TextView.BackgroundRenderers.Add(_squiggles);

        // M6a3：语义着色（编译器 Classifier），随主题重建调色板
        TextEditor.TextArea.TextView.LineTransformers.Add(_colorizer);
        if (Application.Current is { } app)
        {
            app.ActualThemeVariantChanged += (_, _) =>
            {
                _colorizer.InvalidatePalette();
                TextEditor.TextArea.TextView.Redraw();
            };
        }

        // M7：当前调试行高亮 + 断点边距
        _debugMarkers = new DebugMarkerRenderer(this);
        TextEditor.TextArea.TextView.BackgroundRenderers.Add(_debugMarkers);
        _breakpointMargin = new BreakpointMargin(this);
        TextEditor.TextArea.LeftMargins.Insert(0, _breakpointMargin);

        // R9.31：代码折叠（折叠边距随 FoldingManager.Install 安装）+ 括号匹配高亮层
        _foldingManager = FoldingManager.Install(TextEditor.TextArea);
        ConfigureFoldingMargin();
        _bracketRenderer = new BracketHighlightRenderer(this);
        TextEditor.TextArea.TextView.BackgroundRenderers.Add(_bracketRenderer);

        // F14：在文本视图左侧的整条行号/断点槽（含行号边距）点击均可切换断点
        TextEditor.AddHandler(PointerPressedEvent, OnGutterPointerPressed, RoutingStrategies.Bubble);

        // F11：滚动/换行变化时，边距与背景层按视图坐标重绘（VisualTop 是文档坐标）
        TextEditor.TextArea.TextView.VisualLinesChanged += (_, _) =>
        {
            _breakpointMargin.Invalidate();
            TextEditor.TextArea.TextView.InvalidateVisual();
        };
    }

    /// <summary>行号槽任意位置点击 → 切换该行断点（文本视图坐标 X&lt;0 即位于左侧边距）。</summary>
    private void OnGutterPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(TextEditor).Properties.IsLeftButtonPressed) return;

        var textView = TextEditor.TextArea.TextView;
        var p = e.GetPosition(textView);
        if (p.X >= 0) return; // 文本区而非左侧边距

        var position = textView.GetPositionFloor(new Point(0, p.Y));
        if (position is { } vp)
            BreakpointToggled?.Invoke(vp.Line);

        e.Handled = true;
    }

    public IReadOnlyCollection<int> Breakpoints => _breakpoints;
    public IReadOnlyCollection<int> DisabledBreakpoints => _disabledBreakpoints;
    public IReadOnlyCollection<int> Bookmarks => _bookmarks;
    public int? CurrentDebugLine => _currentDebugLine;

    /// <summary>R9.31：当前光标处匹配到的括号对（无匹配为 null），供括号高亮层绘制。</summary>
    public BracketMatch? CurrentBracketMatch => _bracketMatch;

    private void ConfigureFoldingMargin()
    {
        foreach (var margin in TextEditor.TextArea.LeftMargins.OfType<FoldingMargin>())
        {
            margin.FoldingMarkerBrush = ThemeBrushes.Brush("SubtleTextBrush");
            margin.FoldingMarkerBackgroundBrush = ThemeBrushes.Brush("PanelBrush");
            margin.SelectedFoldingMarkerBrush = ThemeBrushes.Brush("TextBrush");
            margin.SelectedFoldingMarkerBackgroundBrush = ThemeBrushes.Brush("InspectorSelectedBrush");
        }
    }

    /// <summary>R9.31：按当前文本重建折叠区域（跨行花括号块）。</summary>
    private void UpdateFolding()
    {
        if (_foldingManager == null) return;
        var regions = CodeFolding.Compute(TextEditor.Text ?? "");
        var foldings = new List<NewFolding>(regions.Count);
        foreach (var region in regions)
            foldings.Add(new NewFolding(region.StartOffset, region.EndOffset) { Name = region.Name });
        _foldingManager.UpdateFoldings(foldings, -1);
    }

    /// <summary>R9.31：按光标位置重算括号匹配并重绘高亮层。</summary>
    private void UpdateBracketMatch()
    {
        var document = TextEditor.Document;
        if (document == null || _isLoading)
        {
            _bracketMatch = null;
            return;
        }

        var text = TextEditor.Text ?? "";
        var offset = Math.Clamp(TextEditor.TextArea.Caret.Offset, 0, text.Length);
        var match = BracketMatcher.Find(text, offset);
        if (Equals(match, _bracketMatch)) return;
        _bracketMatch = match;
        TextEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    public void CollapseAllFoldings()
    {
        if (_foldingManager == null) return;
        foreach (var folding in _foldingManager.AllFoldings)
            folding.IsFolded = true;
    }

    public void ExpandAllFoldings()
    {
        if (_foldingManager == null) return;
        foreach (var folding in _foldingManager.AllFoldings)
            folding.IsFolded = false;
    }

    /// <summary>设置当前文件的断点行集（可选禁用断点行，空心圆展示）。</summary>
    public void SetBreakpoints(IEnumerable<int> lines, IEnumerable<int>? disabledLines = null)
    {
        _breakpoints.Clear();
        foreach (var line in lines) _breakpoints.Add(line);
        _disabledBreakpoints.Clear();
        if (disabledLines != null)
            foreach (var line in disabledLines) _disabledBreakpoints.Add(line);
        _breakpointMargin.Invalidate();
        TextEditor.TextArea.TextView.InvalidateVisual();
    }

    /// <summary>设置当前文件的书签行集（边距显示蓝色书签标记）。</summary>
    public void SetBookmarks(IEnumerable<int> lines)
    {
        _bookmarks.Clear();
        foreach (var line in lines) _bookmarks.Add(line);
        _breakpointMargin.Invalidate();
        TextEditor.TextArea.TextView.InvalidateVisual();
    }

    /// <summary>设置当前调试暂停行（黄色高亮）；null 清除。</summary>
    public void SetCurrentDebugLine(int? line)
    {
        _currentDebugLine = line;
        TextEditor.TextArea.TextView.Redraw();
    }

    /// <summary>F9：在光标行切换断点。</summary>
    public void ToggleBreakpointAtCaret() => BreakpointToggled?.Invoke(TextEditor.TextArea.Caret.Line);

    public string? CurrentFilePath => _currentFilePath;

    /// <summary>M6：应用设置中的编辑器字体/字号（选项页保存后调用）。</summary>
    public void ApplyEditorFont()
    {
        var settings = SettingsService.Current.Settings;
        var family = string.IsNullOrWhiteSpace(settings.EditorFontFamily)
            ? "Cascadia Code, Consolas, Courier New"
            : settings.EditorFontFamily;
        TextEditor.FontFamily = new FontFamily(family);
        TextEditor.FontSize = settings.EditorFontSize > 1 ? settings.EditorFontSize : 14;
    }

    /// <summary>设置当前文件的诊断（波浪线）。诊断位置必须落在当前 Document 范围内。</summary>
    public void SetDiagnostics(IEnumerable<Diagnostic> diagnostics)
    {
        _squiggles.SetDiagnostics(diagnostics);
        TextEditor.TextArea.TextView.Redraw();
    }

    /// <summary>M6a3：设置当前文件语法树，用于语义着色（null 清除着色）。</summary>
    public void SetSyntaxTree(SyntaxTree? tree)
    {
        _colorizer.SetTree(tree);
        TextEditor.TextArea.TextView.Redraw();
    }

    public void LoadFile(string filePath)
    {
        if (!File.Exists(filePath)) return;

        var text = File.ReadAllText(filePath);
        LoadText(text, filePath);
        TextEditor.Focus();
    }

    public void LoadText(string text, string? filePath = null, string? highlightingName = null)
    {
        _isLoading = true;
        try
        {
            _currentFilePath = filePath;
            TextEditor.Text = text ?? "";

            // M6a3：改用编译器语义着色，停用 xshd 静态高亮
            TextEditor.SyntaxHighlighting = null;

            TextEditor.IsReadOnly = GetIsReadOnly(filePath);
        }
        finally
        {
            _isLoading = false;
        }

        // 切换文件后清理旧诊断，并刷新折叠与括号匹配
        _squiggles.SetDiagnostics(Array.Empty<Diagnostic>());
        UpdateFolding();
        UpdateBracketMatch();
        TextEditor.TextArea.TextView.Redraw();
    }

    public string GetText() => TextEditor.Text ?? "";

    /// <summary>替换整个文档文本（保留当前光标行列近似位置；记入撤销栈）。</summary>
    public void ReplaceDocumentText(string text)
    {
        var document = TextEditor.Document;
        if (document == null) return;
        var line = GetCaretLine();
        var col = GetCaretColumn();
        document.BeginUpdate();
        try
        {
            document.Replace(0, document.TextLength, text ?? "");
        }
        finally
        {
            document.EndUpdate();
        }
        SetCaret(line, col);
        TextEditor.Focus();
    }

    /// <summary>替换指定范围文本并定位光标（代码片段展开/快速修复用）。</summary>
    public void ReplaceRange(int offset, int length, string replacement, int caretOffset)
    {
        var document = TextEditor.Document;
        if (document == null) return;
        var start = Math.Clamp(offset, 0, document.TextLength);
        var count = Math.Clamp(length, 0, document.TextLength - start);
        document.BeginUpdate();
        try
        {
            document.Replace(start, count, replacement ?? "");
        }
        finally
        {
            document.EndUpdate();
        }
        TextEditor.TextArea.Caret.Offset = Math.Clamp(caretOffset, 0, document.TextLength);
        TextEditor.TextArea.Caret.BringCaretToView();
        TextEditor.Focus();
    }

    private SearchPanel? _searchPanel;

    /// <summary>打开文件内查找面板（Ctrl+F）。</summary>
    public void ShowFind()
    {
        _searchPanel ??= SearchPanel.Install(TextEditor);
        _searchPanel.Open();
        TextEditor.Focus();
    }

    public int GetCaretLine() => TextEditor.TextArea.Caret.Line;

    public int GetCaretColumn() => TextEditor.TextArea.Caret.Column;

    public void SetCaret(int line, int column)
    {
        TextEditor.TextArea.Caret.Line = Math.Clamp(line, 1, TextEditor.Document.LineCount);
        TextEditor.TextArea.Caret.Column = Math.Clamp(column, 1, TextEditor.Document.GetLineByNumber(TextEditor.TextArea.Caret.Line).Length + 1);
        TextEditor.ScrollToLine(TextEditor.TextArea.Caret.Line);
        TextEditor.TextArea.Caret.BringCaretToView();
    }

    // ─── 编辑操作（菜单/工具栏）───

    public bool CanUndo => TextEditor.CanUndo;
    public bool CanRedo => TextEditor.CanRedo;
    public bool CanCopy => TextEditor.CanCopy;
    public bool CanCut => TextEditor.CanCut;
    public bool CanPaste => TextEditor.CanPaste;

    public void Undo() => TextEditor.Undo();
    public void Redo() => TextEditor.Redo();
    public void Copy() => TextEditor.Copy();
    public void Cut() => TextEditor.Cut();
    public void Paste() => TextEditor.Paste();
    public void SelectAll() => TextEditor.SelectAll();

    /// <summary>注释选中行（无选区则当前行）：行首插入 "// "。</summary>
    public void CommentSelection() => TransformSelectedLines(comment: true);

    /// <summary>取消注释选中行（无选区则当前行）：去掉行首缩进后的 "// " 或 "//"。</summary>
    public void UncommentSelection() => TransformSelectedLines(comment: false);

    private void TransformSelectedLines(bool comment)
    {
        var document = TextEditor.Document;
        if (document == null) return;
        var selectionStart = TextEditor.SelectionStart;
        var selectionLength = TextEditor.SelectionLength;
        var startOffset = Math.Clamp(selectionStart, 0, document.TextLength);
        var endOffset = Math.Clamp(selectionStart + selectionLength, 0, document.TextLength);
        var firstLine = document.GetLineByOffset(startOffset).LineNumber;
        var lastLine = document.GetLineByOffset(endOffset).LineNumber;
        if (selectionLength > 0 && endOffset == document.GetLineByOffset(endOffset).Offset && lastLine > firstLine)
            lastLine--;

        document.BeginUpdate();
        try
        {
            // 从后往前改，前面行的偏移不受影响。
            for (var lineNumber = lastLine; lineNumber >= firstLine; lineNumber--)
            {
                var line = document.GetLineByNumber(lineNumber);
                var text = document.GetText(line.Offset, line.Length);
                var indent = 0;
                while (indent < text.Length && (text[indent] == ' ' || text[indent] == '\t')) indent++;
                if (comment)
                {
                    document.Insert(line.Offset, "// ");
                }
                else if (indent + 1 < text.Length && text[indent] == '/' && text[indent + 1] == '/')
                {
                    var remove = 2;
                    if (indent + 2 < text.Length && text[indent + 2] == ' ') remove = 3;
                    document.Remove(line.Offset + indent, remove);
                }
            }
        }
        finally
        {
            document.EndUpdate();
        }

        // 尽量选中被修改的行范围，便于连续操作。
        if (firstLine >= 1 && lastLine <= document.LineCount)
        {
            var first = document.GetLineByNumber(firstLine);
            var last = document.GetLineByNumber(Math.Min(lastLine, document.LineCount));
            TextEditor.Select(first.Offset, last.Offset + last.Length - first.Offset);
        }
        TextEditor.Focus();
    }

    private static string? GetHighlightingName(string? filePath)
    {
        if (filePath == null) return null;
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".co" => "Cocoa",
            _     => null, // 非源码不着色
        };
    }

    private static bool GetIsReadOnly(string? filePath)
    {
        if (filePath == null) return true;
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext is not (".co" or ".txt" or ".coproj" or ".cosln");
    }

    private static IHighlightingDefinition? GetHighlighting(string name)
    {
        if (HighlightingCache.TryGetValue(name, out var cached))
            return cached;

        try
        {
            var assembly = typeof(EditorView).Assembly;
            var resourceName = $"Cocoa.IDE.Themes.{name}.xshd";

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                using var reader = new XmlTextReader(stream);
                var definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                if (definition != null)
                {
                    HighlightingCache[name] = definition;
                    HighlightingManager.Instance.RegisterHighlighting(name, new[] { ".co" }, definition);
                    return definition;
                }
            }
        }
        catch { /* 资源不存在时退化 */ }

        return null;
    }
}

/// <summary>把编译器诊断画成下划线（错误红 / 警告绿），叠在文本下层。</summary>
public sealed class SquiggleRenderer : IBackgroundRenderer
{
    private sealed class Segment : ISegment
    {
        public int Offset { get; set; }
        public int Length { get; set; }
        public int EndOffset => Offset + Length;
        public bool IsError { get; init; }
    }

    private readonly List<Segment> _segments = new();
    private static readonly IPen ErrorPen = CreatePen(0xFFE51400);
    private static readonly IPen WarningPen = CreatePen(0xFF7CB342);

    public KnownLayer Layer => KnownLayer.Selection;

    private static IPen CreatePen(uint argb)
    {
        var brush = new SolidColorBrush(argb);
        return new Pen(brush, 1.5);
    }

    public void SetDiagnostics(IEnumerable<Diagnostic> diagnostics)
    {
        _segments.Clear();
        foreach (var d in diagnostics)
        {
            var span = d.Location.Span;
            var length = Math.Max(1, span.Length);
            _segments.Add(new Segment { Offset = span.Start, Length = length, IsError = d.IsError });
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_segments.Count == 0) return;

        foreach (var seg in _segments)
        {
            var builder = new BackgroundGeometryBuilder
            {
                AlignToWholePixels = true,
                BorderThickness = 1.0,
                CornerRadius = 0,
            };
            builder.AddSegment(textView, seg);
            builder.CloseFigure();

            // 单段矩形 → 沿底部画锯齿波浪线
            var g = builder.CreateGeometry();
            if (g == null || IsEmptyGeometry(g)) continue;

            DrawSquiggle(drawingContext, g.Bounds, seg.IsError ? ErrorPen : WarningPen);
        }
    }

    /// <summary>沿矩形底线画 3px 步进的锯齿波浪线（类 VS 诊断下划线）。</summary>
    private static void DrawSquiggle(DrawingContext drawingContext, Rect rect, IPen pen)
    {
        const double step = 3.0;
        const double amplitude = 2.0;

        var baseline = rect.Y + rect.Height - 1;
        var x = rect.X;
        var points = new List<Point>();
        var index = 0;
        while (x <= rect.Right + step)
        {
            var y = baseline + ((index % 2 == 0) ? -amplitude : amplitude);
            points.Add(new Point(x, y));
            x += step;
            index++;
        }
        if (points.Count < 2) return;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(points[0], false);
            for (var i = 1; i < points.Count; i++)
                ctx.LineTo(points[i]);
            ctx.EndFigure(false);
        }

        drawingContext.DrawGeometry(null, pen, geometry);
    }

    private static bool IsEmptyGeometry(Geometry geometry)
        => geometry.Bounds.Width <= 0 || geometry.Bounds.Height <= 0;
}

/// <summary>R9.31：括号匹配高亮（在匹配的左右括号字符背景绘制方框）。</summary>
public sealed class BracketHighlightRenderer : IBackgroundRenderer
{
    private readonly EditorView _owner;
    private static readonly IBrush MatchFill = new SolidColorBrush(Color.Parse("#553A9EFF"));
    private static readonly IPen MatchBorder = new Pen(new SolidColorBrush(Color.Parse("#AA3A9EFF")), 1);

    public BracketHighlightRenderer(EditorView owner) => _owner = owner;

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (textView.Document == null) return;
        if (_owner.CurrentBracketMatch is not { } match) return;
        DrawBracket(textView, drawingContext, match.OpenOffset);
        DrawBracket(textView, drawingContext, match.CloseOffset);
    }

    private static void DrawBracket(TextView textView, DrawingContext drawingContext, int offset)
    {
        if (textView.Document == null || offset < 0 || offset >= textView.Document.TextLength) return;
        var builder = new BackgroundGeometryBuilder
        {
            AlignToWholePixels = true,
            BorderThickness = 1.0,
            CornerRadius = 2,
        };
        builder.AddSegment(textView, new SimpleSegment(offset, 1));
        var geometry = builder.CreateGeometry();
        if (geometry == null) return;
        drawingContext.DrawGeometry(MatchFill, MatchBorder, geometry);
    }
}

/// <summary>M7：调试暂停行黄色高亮（背景层）。</summary>
public sealed class DebugMarkerRenderer : IBackgroundRenderer
{
    private readonly EditorView _owner;
    private static readonly IBrush CurrentLineBrush = new SolidColorBrush(Color.Parse("#40FFE066"));

    public DebugMarkerRenderer(EditorView owner) => _owner = owner;

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (textView.Document == null) return;
        if (_owner.CurrentDebugLine is not int line) return;

        foreach (var visualLine in textView.VisualLines)
        {
            if (visualLine.FirstDocumentLine.LineNumber == line)
            {
                // VisualTop 是文档绝对坐标；背景层用视图坐标，需扣除纵向滚动偏移
                drawingContext.FillRectangle(
                    CurrentLineBrush,
                    new Rect(0, visualLine.VisualTop - textView.VerticalOffset, textView.Bounds.Width, visualLine.Height));
                break;
            }
        }
    }
}

/// <summary>M7：断点边距（红点绘制 + 点击切换）。</summary>
public sealed class BreakpointMargin : AbstractMargin
{
    private readonly EditorView _owner;
    private static readonly IBrush BreakpointBrush = new SolidColorBrush(Color.Parse("#E51400"));
    private static readonly IBrush BookmarkBrush = new SolidColorBrush(Color.Parse("#3B82F6"));
    private static readonly IPen DisabledBreakpointPen = new Pen(BreakpointBrush, 1.5);

    public BreakpointMargin(EditorView owner)
    {
        _owner = owner;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    protected override Size MeasureOverride(Size availableSize) => new Size(16, 0);

    public void Invalidate() => InvalidateVisual();

    public override void Render(DrawingContext drawingContext)
    {
        var textView = TextView;
        if (textView?.Document == null) return;

        foreach (var visualLine in textView.VisualLines)
        {
            var line = visualLine.FirstDocumentLine.LineNumber;
            var centerY = visualLine.VisualTop - textView.VerticalOffset + visualLine.Height / 2;
            if (_owner.Bookmarks.Contains(line))
            {
                drawingContext.FillRectangle(BookmarkBrush, new Rect(1, centerY - 5, 3.5, 10));
            }

            if (_owner.Breakpoints.Contains(line))
            {
                // 边距同样在视图坐标绘制：扣除纵向滚动偏移
                var center = new Point(8.5, centerY);
                if (_owner.DisabledBreakpoints.Contains(line))
                    drawingContext.DrawEllipse(null, DisabledBreakpointPen, center, 4, 4);
                else
                    drawingContext.DrawEllipse(BreakpointBrush, null, center, 4.5, 4.5);
            }
        }
    }
}
