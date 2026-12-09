using System;
using System.Globalization;
using System.Text;

namespace Cocoa.IDE.Design;

/// <summary>
/// `.Design.co` 编解码（与 Co 侧 DesignCodeWriter/DesignCodeReader 逐行兼容）。
/// 设计器直接读写代码文件，没有 sidecar 模型。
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
        s.Append("namespace ").Append(doc.Namespace).Append('\n');
        s.Append("{\n");
        s.Append("    public partial class ").Append(doc.ClassName).Append(" extends Window\n");
        s.Append("    {\n");
        s.Append("        public constructor()\n");
        s.Append("        {\n");
        s.Append("            InitializeComponent()\n");
        s.Append("        }\n");
        s.Append('\n');
        s.Append("        private function InitializeComponent(): void\n");
        s.Append("        {\n");
        s.Append("            Title = ").Append(Quote(doc.Title)).Append('\n');
        s.Append("            Width = ").Append(doc.Width.ToString(CultureInfo.InvariantCulture)).Append('\n');
        s.Append("            Height = ").Append(doc.Height.ToString(CultureInfo.InvariantCulture)).Append('\n');
        s.Append("            Padding = f32(0.0)\n");
        s.Append('\n');
        s.Append("            var canvas = new Canvas()\n");
        s.Append("            Content = canvas\n");

        var needSplit = false;
        var needLabel = false;
        foreach (var item in doc.Items)
        {
            s.Append('\n');
            s.Append("            var ").Append(item.Name).Append(" = new ").Append(item.TypeName).Append("()\n");
            s.Append("            ").Append(item.Name).Append(".Name = ").Append(Quote(item.Name)).Append('\n');
            s.Append("            ").Append(item.Name).Append(".Left = ").Append(F32(item.Left)).Append('\n');
            s.Append("            ").Append(item.Name).Append(".Top = ").Append(F32(item.Top)).Append('\n');
            s.Append("            ").Append(item.Name).Append(".Width = ").Append(F32(item.Width)).Append('\n');
            s.Append("            ").Append(item.Name).Append(".Height = ").Append(F32(item.Height)).Append('\n');

            switch (item.Kind)
            {
                case DesignItemKind.TextBlock:
                case DesignItemKind.TextBox:
                    s.Append("            ").Append(item.Name).Append(".Text = ").Append(Quote(item.Text)).Append('\n');
                    break;
                case DesignItemKind.ComboBox:
                    s.Append("            ").Append(item.Name).Append(".Items = SplitItems(").Append(Quote(item.Text)).Append(")\n");
                    s.Append("            ").Append(item.Name).Append(".SelectedIndex = ")
                        .Append(item.SelectedIndex.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    needSplit = true;
                    break;
                case DesignItemKind.ScrollViewer:
                    s.Append("            ").Append(item.Name).Append(".Content = MakeLabel(").Append(Quote(item.Text)).Append(")\n");
                    s.Append("            ").Append(item.Name).Append(".ViewportHeight = ").Append(F32(item.Height)).Append('\n');
                    needLabel = true;
                    break;
                default:
                    s.Append("            ").Append(item.Name).Append(".Content = ").Append(Quote(item.Text)).Append('\n');
                    break;
            }

            s.Append("            canvas.Children.Add(").Append(item.Name).Append(")\n");
        }

        s.Append("        }\n");

        if (needSplit)
        {
            s.Append('\n');
            s.Append("        private function SplitItems(text: string): string[]\n");
            s.Append("        {\n");
            s.Append("            return text.Split(';')\n");
            s.Append("        }\n");
        }

        if (needLabel)
        {
            s.Append('\n');
            s.Append("        private function MakeLabel(text: string): TextBlock\n");
            s.Append("        {\n");
            s.Append("            var label = new TextBlock()\n");
            s.Append("            label.Text = text\n");
            s.Append("            return label\n");
            s.Append("        }\n");
        }

        s.Append("    }\n");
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
            if (line.Contains("class ") && line.Contains(" extends "))
            {
                doc.ClassName = Between(line, "class ", " extends ");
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
            else if (line.StartsWith("Width = "))
            {
                doc.Width = ParseInt(AfterEquals(line));
            }
            else if (line.StartsWith("Height = "))
            {
                doc.Height = ParseInt(AfterEquals(line));
            }
            else if (line.StartsWith("var ") && line.Contains(" = new ") && line.EndsWith("()"))
            {
                var name = Between(line, "var ", " = new ");
                var type = Between(line, " = new ", "()");
                if (type != "Canvas")
                {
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
        _ => DesignItemKind.Button,
    };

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
