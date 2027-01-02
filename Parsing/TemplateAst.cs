namespace Yuc.Parsing;

public abstract class TemplateNode {
    public int End;
    public int Start;
}

public sealed class TemplateElement : TemplateNode {
    public List<TemplateNode> Children = new();
    public List<TemplateProp> Props = new();
    public bool SelfClosing;
    public string Tag = "";
}

public sealed class TemplateText : TemplateNode {
    public string Content = "";
}

public sealed class TemplateInterpolation : TemplateNode {
    public string Content = "";
    public int ContentEnd;
    public int ContentStart;
}

public sealed class TemplateComment : TemplateNode { }

public sealed class TemplateProp {
    public string? Arg;
    public int ArgEnd;
    public int ArgStart;
    public int End;
    public string? ExpContent;
    public int ExpEnd;
    public int ExpStart;
    public bool HasValue;
    public bool IsDirective;
    public List<string> Modifiers = new();
    public string Name = "";
    public string RawName = "";
    public int Start;
    public string? Value;
    public int ValueEnd;
    public int ValueStart;
}

public sealed class TemplateAstResult {
    public List<TemplateNode> Children = new();
    public List<(int Offset, int EndOffset, string Message)> Errors = new();
}

/// <summary>Vue 模板子集解析器：元素、静态属性、指令、文本与插值。</summary>
public static class TemplateParser {
    public static TemplateAstResult Parse(string content)
    {
        var result = new TemplateAstResult();
        var pos = 0;
        result.Children = ParseNodes(content, ref pos, null, result.Errors, out _);
        return result;
    }

    private static List<TemplateNode> ParseNodes(
        string content,
        ref int pos,
        string? closingTag,
        List<(int, int, string)> errors,
        out int closeEnd
    )
    {
        var nodes = new List<TemplateNode>();
        closeEnd = -1;
        int len = content.Length;
        while (pos < len) {
            if (content[pos] == '<') {
                if (StartsWith(content, pos, "<!--")) {
                    int end = content.IndexOf("-->", pos + 4, StringComparison.Ordinal);
                    int nodeEnd = end < 0 ? len : end + 3;
                    nodes.Add(new TemplateComment { Start = pos, End = nodeEnd });
                    pos = nodeEnd;
                    continue;
                }

                if (StartsWith(content, pos, "</")) {
                    int tagEnd = FindTagEnd(content, pos + 2);
                    if (tagEnd < 0) {
                        errors.Add((pos, len, "结束标签缺少 >"));
                        pos = len;
                        break;
                    }

                    int nameStart = pos + 2;
                    while (nameStart < tagEnd && char.IsWhiteSpace(content[nameStart])) {
                        nameStart++;
                    }

                    int nameEnd = nameStart;
                    while (nameEnd < tagEnd && IsTagNameChar(content[nameEnd])) {
                        nameEnd++;
                    }

                    string name = content.Substring(nameStart, nameEnd - nameStart);
                    pos = tagEnd + 1;
                    if (closingTag is not null && string.Equals(name, closingTag, StringComparison.Ordinal)) {
                        closeEnd = pos;
                        return nodes;
                    }

                    // 多余的结束标签：报错并忽略
                    errors.Add((tagEnd + 1 - name.Length, tagEnd + 1, $"没有匹配的开始标签 </{name}>"));
                    continue;
                }

                if (!StartsWith(content, pos, "<!")) {
                    int nameEndCheck = pos + 1;
                    while (nameEndCheck < len && IsTagNameChar(content[nameEndCheck])) {
                        nameEndCheck++;
                    }

                    if (nameEndCheck > pos + 1) {
                        var element = ParseElement(content, ref pos, errors);
                        nodes.Add(element);
                        continue;
                    }
                }
                // 单独的 < 按文本处理
            }

            int textStart = pos;
            while (pos < len) {
                if (content[pos] == '<' && LooksLikeTagStart(content, pos)) {
                    break;
                }

                if (StartsWith(content, pos, "{{")) {
                    break;
                }

                pos++;
            }

            if (pos > textStart) {
                string raw = content.Substring(textStart, pos - textStart);
                nodes.Add(new TemplateText {
                    Start = textStart,
                    End = pos,
                    Content = SfcParser.DecodeEntities(raw)
                });

                continue;
            }

            if (StartsWith(content, pos, "{{")) {
                int close = content.IndexOf("}}", pos + 2, StringComparison.Ordinal);
                if (close >= 0) {
                    int contentStart = pos + 2;
                    int contentEnd = close;
                    nodes.Add(new TemplateInterpolation {
                        Start = pos,
                        End = close + 2,
                        Content = content.Substring(contentStart, contentEnd - contentStart),
                        ContentStart = contentStart,
                        ContentEnd = contentEnd
                    });

                    pos = close + 2;
                } else {
                    nodes.Add(new TemplateText {
                        Start = pos,
                        End = len,
                        Content = content.Substring(pos)
                    });

                    pos = len;
                }

                continue;
            }

            // 无法识别的字符，跳过防止死循环
            pos++;
        }

        if (closingTag is not null && closeEnd < 0) {
            // 调用者在 ParseElement 中已记录缺少结束标签
        }

        return nodes;
    }

    private static TemplateElement ParseElement(
        string content,
        ref int pos,
        List<(int, int, string)> errors
    )
    {
        int start = pos;
        int len = content.Length;
        pos++; // <
        int nameStart = pos;
        while (pos < len && IsTagNameChar(content[pos])) {
            pos++;
        }

        string tag = content.Substring(nameStart, pos - nameStart);
        var element = new TemplateElement { Tag = tag, Start = start };
        // 解析属性
        while (pos < len) {
            while (pos < len && char.IsWhiteSpace(content[pos])) {
                pos++;
            }

            if (pos >= len) {
                break;
            }

            if (content[pos] == '>') {
                pos++;
                break;
            }

            if (content[pos] == '/' && pos + 1 < len && content[pos + 1] == '>') {
                element.SelfClosing = true;
                pos += 2;
                break;
            }

            var prop = ParseProp(content, ref pos);
            if (prop is not null) {
                element.Props.Add(prop);
            }
        }

        element.End = pos;
        if (!element.SelfClosing) {
            int childStart = pos;
            var children = ParseNodes(content, ref pos, tag, errors, out int closeEnd);
            element.Children = children;
            if (closeEnd < 0) {
                errors.Add((start, start + tag.Length + 2, $"标签 <{tag}> 缺少对应的 </{tag}>"));
                element.End = pos;
            } else {
                element.End = closeEnd;
            }

            _ = childStart;
        }

        return element;
    }

    private static TemplateProp? ParseProp(string content, ref int pos)
    {
        int len = content.Length;
        int propStart = pos;
        int nameStart = pos;
        while (pos < len && !char.IsWhiteSpace(content[pos]) && content[pos] != '=' && content[pos] != '>' &&
               !(content[pos] == '/' && pos + 1 < len && content[pos + 1] == '>')) {
            pos++;
        }

        if (pos == nameStart) {
            pos++;
            return null;
        }

        string rawName = content.Substring(nameStart, pos - nameStart);
        var prop = new TemplateProp {
            RawName = rawName,
            Start = propStart,
            ValueStart = pos,
            ValueEnd = pos,
            ExpStart = pos,
            ExpEnd = pos
        };

        while (pos < len && char.IsWhiteSpace(content[pos])) {
            pos++;
        }

        if (pos < len && content[pos] == '=') {
            pos++;
            while (pos < len && char.IsWhiteSpace(content[pos])) {
                pos++;
            }

            if (pos < len && (content[pos] == '"' || content[pos] == '\'')) {
                char quote = content[pos++];
                int valueStart = pos;
                while (pos < len && content[pos] != quote) {
                    pos++;
                }

                int valueEnd = pos;
                if (pos < len) {
                    pos++;
                }

                prop.HasValue = true;
                prop.ValueStart = valueStart;
                prop.ValueEnd = valueEnd;
                prop.Value = SfcParser.DecodeEntities(content.Substring(valueStart, valueEnd - valueStart));
            } else {
                int valueStart = pos;
                while (pos < len && !char.IsWhiteSpace(content[pos]) && content[pos] != '>') {
                    pos++;
                }

                prop.HasValue = true;
                prop.ValueStart = valueStart;
                prop.ValueEnd = pos;
                prop.Value = SfcParser.DecodeEntities(content.Substring(valueStart, pos - valueStart));
            }
        }

        prop.End = pos;
        FillDirective(prop, content);
        return prop;
    }

    private static void FillDirective(TemplateProp prop, string content)
    {
        string raw = prop.RawName;
        int valueStart = prop.ValueStart;
        int valueEnd = prop.ValueEnd;
        if (raw.StartsWith(':')) {
            prop.IsDirective = true;
            prop.Name = "bind";
            string rest = raw.Substring(1);
            ParseDirectiveArgAndModifiers(prop, rest, 1);
        } else if (raw.StartsWith('@')) {
            prop.IsDirective = true;
            prop.Name = "on";
            string rest = raw.Substring(1);
            ParseDirectiveArgAndModifiers(prop, rest, 1);
        } else if (raw.StartsWith('#')) {
            prop.IsDirective = true;
            prop.Name = "slot";
            ParseDirectiveArgAndModifiers(prop, raw.Substring(1), 1);
        } else if (raw.StartsWith("v-")) {
            prop.IsDirective = true;
            string rest = raw.Substring(2);
            int dot = rest.IndexOf('.');
            string namePart = dot >= 0 ? rest.Substring(0, dot) : rest;
            if (dot >= 0) {
                prop.Modifiers.AddRange(rest.Substring(dot + 1).Split('.', StringSplitOptions.RemoveEmptyEntries));
            }

            int colon = namePart.IndexOf(':');
            if (colon >= 0) {
                prop.Name = namePart.Substring(0, colon);
                string arg = namePart.Substring(colon + 1);
                prop.Arg = arg;
                prop.ArgStart = prop.Start + 2 + colon + 1;
                prop.ArgEnd = prop.ArgStart + arg.Length;
            } else {
                prop.Name = namePart;
            }
        } else {
            prop.IsDirective = false;
            prop.Name = raw;
        }

        if (prop.IsDirective && prop.HasValue && prop.Value is not null) {
            prop.ExpContent = prop.Value;
            prop.ExpStart = valueStart;
            prop.ExpEnd = valueEnd;
        }
    }

    private static void ParseDirectiveArgAndModifiers(TemplateProp prop, string rest, int baseOffset)
    {
        int dot = rest.IndexOf('.');
        string argPart = dot >= 0 ? rest.Substring(0, dot) : rest;
        if (dot >= 0) {
            prop.Modifiers.AddRange(rest.Substring(dot + 1).Split('.', StringSplitOptions.RemoveEmptyEntries));
        }

        if (argPart.Length > 0) {
            prop.Arg = argPart;
            prop.ArgStart = prop.Start + baseOffset;
            prop.ArgEnd = prop.ArgStart + argPart.Length;
        }
    }

    private static bool LooksLikeTagStart(string content, int pos)
    {
        if (pos + 1 >= content.Length) {
            return false;
        }

        char next = content[pos + 1];
        if (next == '/' || next == '!') {
            return true;
        }

        return char.IsAsciiLetter(next) || next == '_';
    }

    private static int FindTagEnd(string content, int pos)
    {
        int len = content.Length;
        var quote = '\0';
        for (int i = pos; i < len; i++) {
            char ch = content[i];
            if (quote != '\0') {
                if (ch == quote) {
                    quote = '\0';
                }

                continue;
            }

            if (ch == '"' || ch == '\'') {
                quote = ch;
            } else if (ch == '>') {
                return i;
            }
        }

        return -1;
    }

    private static bool IsTagNameStart(char ch)
    {
        return char.IsAsciiLetter(ch) || ch == '_';
    }

    private static bool IsTagNameChar(char ch)
    {
        return char.IsAsciiLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == ':';
    }

    private static bool StartsWith(string source, int index, string value)
    {
        return index + value.Length <= source.Length &&
               string.CompareOrdinal(source, index, value, 0, value.Length) == 0;
    }
}
