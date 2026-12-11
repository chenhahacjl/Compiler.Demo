using System;
using System.Globalization;
using System.Text;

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
        s.Append("using System\n");
        s.Append("using System.UI\n");
        s.Append("using System.UI.Controls\n");
        s.Append('\n');
        s.Append("// 本文件由窗体设计器生成（").Append(doc.ClassName).Append(".Design.co）；手写请改 ")
            .Append(doc.ClassName).Append(".co。\n");
        s.Append('\n');
        s.Append("public partial class ").Append(doc.ClassName).Append('\n');
        s.Append("{\n");

        var index = 0;
        foreach (var item in doc.Items)
        {
            s.Append("    private field ").Append(FieldName(item, index)).Append(": ")
                .Append(item.TypeName).Append('\n');
            index++;
        }

        s.Append('\n');
        s.Append("    private function InitializeComponent(): void\n");
        s.Append("    {\n");
        s.Append("        SuspendLayout()\n");
        s.Append('\n');
        s.Append("        Title = ").Append(Quote(doc.Title)).Append('\n');
        s.Append("        Width = ").Append(doc.Width.ToString(CultureInfo.InvariantCulture)).Append('\n');
        s.Append("        Height = ").Append(doc.Height.ToString(CultureInfo.InvariantCulture)).Append('\n');
        s.Append("        Padding = f32(0.0)\n");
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
        index = 0;
        foreach (var item in doc.Items)
        {
            var name = FieldName(item, index);
            index++;

            s.Append('\n');
            s.Append("        ").Append(name).Append(" = new ").Append(item.TypeName).Append("()\n");
            s.Append("        ").Append(name).Append(".Name = ").Append(Quote(item.Name)).Append('\n');
            s.Append("        ").Append(name).Append(".Left = ").Append(F32(item.Left)).Append('\n');
            s.Append("        ").Append(name).Append(".Top = ").Append(F32(item.Top)).Append('\n');
            s.Append("        ").Append(name).Append(".Width = ").Append(F32(item.Width)).Append('\n');
            s.Append("        ").Append(name).Append(".Height = ").Append(F32(item.Height)).Append('\n');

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
                default:
                    s.Append("        ").Append(name).Append(".Content = ").Append(Quote(item.Text)).Append('\n');
                    break;
            }

            if (!item.Focusable)
                s.Append("        ").Append(name).Append(".Focusable = false\n");

            // 设计期属性：只写非默认值，保持生成文件干净（与 WinForms 设计器一致）。
            if (!item.Visible)
                s.Append("        ").Append(name).Append(".Visible = false\n");
            if (!item.Enabled && item.Kind != DesignItemKind.TextBlock)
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

            s.Append("        canvas.Children.Add(").Append(name).Append(")\n");
        }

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

    public static DesignDocument Read(string text)
    {
        var doc = new DesignDocument();
        var lines = text.Split('\n');
        var inInit = false;
        DesignItem? current = null;
        var currentName = "";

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
            else if (line.Contains(" = new ") && line.EndsWith("()"))
            {
                var type = Between(line, " = new ", "()");
                if (type != "Canvas")
                {
                    var name = line.StartsWith("var ")
                        ? Between(line, "var ", " = new ")
                        : BeforeToken(line, " = new ");
                    var item = new DesignItem
                    {
                        Name = name,
                        Kind = KindOf(type),
                        Width = 120,
                        Height = 28,
                    };
                    doc.Add(item);
                    current = item;
                    currentName = name;
                }
            }
            else if (current != null && line.StartsWith(currentName + "."))
            {
                if (line.Contains(".Name = "))
                {
                    current.Name = Unquote(AfterEquals(line));
                }
                else if (line.Contains(".Items = SplitItems("))
                {
                    current.Text = StringArg(line);
                }
                else if (line.Contains(".Content = MakeLabel("))
                {
                    current.Text = StringArg(line);
                }
                else if (line.Contains(".Content = ") || line.Contains(".Text = "))
                {
                    current.Text = Unquote(AfterEquals(line));
                }
                else if (line.Contains(".SelectedIndex = "))
                {
                    current.SelectedIndex = ParseInt(AfterEquals(line));
                }
                else if (line.Contains(".Focusable = "))
                {
                    current.Focusable = !string.Equals(AfterEquals(line), "false", StringComparison.OrdinalIgnoreCase);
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
        _ => DesignItemKind.Button,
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

    private static string F32(int value) => "f32(" + value.ToString(CultureInfo.InvariantCulture) + ".0)";

    private static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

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

    private static string Unquote(string text)
    {
        var t = text.Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
        {
            t = t.Substring(1, t.Length - 2);
        }
        return t.Replace("\\\\", "\\").Replace("\\\"", "\"");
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
