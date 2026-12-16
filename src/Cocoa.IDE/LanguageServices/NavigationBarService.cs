using Cocoa.CodeAnalysis.Syntax;
using Cocoa.IDE.LanguageServices;
using Cocoa.Text;

namespace Cocoa.IDE.LanguageServices;

public sealed record NavigationMemberItem(string DisplayName, string Name, int Line, int Column, OutlineKind Kind);

public sealed record NavigationTypeItem(
    string DisplayName,
    string Name,
    int Line,
    int Column,
    OutlineKind Kind,
    IReadOnlyList<NavigationMemberItem> Members);

/// <summary>
/// 编辑器导航栏（类型/成员下拉）：从语法树大纲构建命名空间内类型（类/结构体/接口/枚举）
/// 与其成员；顶层/命名空间函数归入「（全局）」伪类型项。提供按光标行找当前类型/成员。
/// </summary>
public static class NavigationBarService
{
    public const string GlobalDisplayName = "（全局）";

    public static IReadOnlyList<NavigationTypeItem> Build(string? text, string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<NavigationTypeItem>();

        SyntaxTree tree;
        try
        {
            tree = SyntaxTree.Parse(SourceText.From(text!, filePath ?? ""));
        }
        catch
        {
            return Array.Empty<NavigationTypeItem>();
        }

        var items = DocumentOutlineProvider.Build(tree);
        var types = new List<NavigationTypeItem>();
        var globals = new List<NavigationMemberItem>();

        void Visit(IEnumerable<DocumentOutlineItem> children, string prefix)
        {
            foreach (var item in children)
            {
                switch (item.Kind)
                {
                    case OutlineKind.Namespace:
                        var nsPrefix = string.IsNullOrEmpty(prefix) ? item.Name : prefix + "." + item.Name;
                        if (item.Children != null) Visit(item.Children, nsPrefix);
                        break;

                    case OutlineKind.Class:
                    case OutlineKind.Struct:
                    case OutlineKind.Interface:
                    case OutlineKind.Enum:
                        var display = string.IsNullOrEmpty(prefix) ? item.Name : prefix + "." + item.Name;
                        var members = (item.Children ?? new List<DocumentOutlineItem>())
                            .Select(m => new NavigationMemberItem(m.Name, m.Name, m.Line, m.Column, m.Kind))
                            .ToList();
                        types.Add(new NavigationTypeItem(display, item.Name, item.Line, item.Column, item.Kind, members));
                        break;

                    case OutlineKind.Function:
                    case OutlineKind.Property:
                    case OutlineKind.Field:
                    case OutlineKind.Event:
                    case OutlineKind.Delegate:
                        globals.Add(new NavigationMemberItem(item.Name, item.Name, item.Line, item.Column, item.Kind));
                        break;
                }
            }
        }

        Visit(items, "");
        if (globals.Count > 0)
        {
            types.Add(new NavigationTypeItem(
                GlobalDisplayName,
                GlobalDisplayName,
                globals[0].Line,
                1,
                OutlineKind.Namespace,
                globals));
        }

        return types
            .OrderBy(t => t.Line)
            .ThenBy(t => t.DisplayName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>光标所在（或最近的声明于光标之前的）类型项；无匹配时返回首项。</summary>
    public static NavigationTypeItem? FindActiveType(IReadOnlyList<NavigationTypeItem> types, int line)
    {
        if (types.Count == 0) return null;
        NavigationTypeItem? best = null;
        foreach (var type in types)
        {
            if (type.Line > line) continue;
            if (best == null || type.Line >= best.Line) best = type;
        }
        return best ?? types[0];
    }

    /// <summary>光标所在（或最近声明于光标之前的）成员；无匹配返回 null。</summary>
    public static NavigationMemberItem? FindActiveMember(NavigationTypeItem? type, int line)
    {
        if (type == null || type.Members.Count == 0) return null;
        NavigationMemberItem? best = null;
        foreach (var member in type.Members)
        {
            if (member.Line > line) continue;
            if (best == null || member.Line >= best.Line) best = member;
        }
        return best;
    }
}
