using System.Globalization;
using System.Text;

namespace Yuc.Parsing;

/// <summary>单文件组件中的一个顶层块。</summary>
public sealed class SfcBlock {
    public Dictionary<string, string?> Attrs = new(StringComparer.Ordinal);
    public int BlockEnd;
    public int BlockStart;
    public string Content = "";
    public int ContentEnd;
    public int ContentStart;
    public string Tag = "";

    public string? Lang => Attrs.TryGetValue("lang", out string? value) ? value : null;
    public bool Scoped => Attrs.ContainsKey("scoped");
    public bool Setup => Attrs.ContainsKey("setup");

    public bool HasAttr(string name)
    {
        return Attrs.ContainsKey(name);
    }
}

public sealed class SfcDescriptor {
    public List<SfcBlock> CustomBlocks = new();
    public List<(int Offset, int EndOffset, string Message)> Errors = new();
    public SfcBlock? Script;
    public SfcBlock? ScriptSetup;
    public List<SfcBlock> Styles = new();
    public SfcBlock? Template;
}

public static class SfcParser {
    public static SfcDescriptor Parse(string source)
    {
        var descriptor = new SfcDescriptor();
        var i = 0;
        int len = source.Length;
        while (i < len) {
            // 顶层只关心标签块，忽略空白与注释
            if (source[i] != '<') {
                i++;
                continue;
            }

            if (StartsWith(source, i, "<!--")) {
                int commentEnd = source.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = commentEnd < 0 ? len : commentEnd + 3;
                continue;
            }

            if (i + 1 >= len || source[i + 1] == '!' || source[i + 1] == '?') {
                int skip = FindTagEnd(source, i + 1);
                i = skip < 0 ? len : skip + 1;
                continue;
            }

            if (source[i + 1] == '/') {
                int skip = FindTagEnd(source, i + 2);
                i = skip < 0 ? len : skip + 1;
                continue;
            }

            if (!IsTagNameStart(source[i + 1])) {
                i++;
                continue;
            }

            int tagStart = i;
            int nameStart = i + 1;
            int nameEnd = nameStart;
            while (nameEnd < len && IsTagNameChar(source[nameEnd])) {
                nameEnd++;
            }

            string tagName = source.Substring(nameStart, nameEnd - nameStart);
            var attrs = ParseAttrs(source, nameEnd, out int openTagEnd, out bool selfClosing);
            if (openTagEnd < 0) {
                descriptor.Errors.Add((tagStart, len, $"标签 <{tagName}> 缺少结束的 >"));
                break;
            }

            if (selfClosing) {
                AddBlock(descriptor, tagName, attrs, "", openTagEnd, openTagEnd, tagStart, openTagEnd);
                i = openTagEnd;
                continue;
            }

            int contentStart = openTagEnd;
            int closeStart;
            int blockEnd;
            if (string.Equals(tagName, "template", StringComparison.OrdinalIgnoreCase)) {
                (closeStart, blockEnd) = FindTemplateClose(source, contentStart);
            } else {
                closeStart = FindBlockClose(source, contentStart, tagName);
                blockEnd = closeStart < 0 ? len : FindTagEnd(source, closeStart + 2 + tagName.Length) + 1;
                if (blockEnd <= 0) {
                    blockEnd = len;
                }
            }

            if (closeStart < 0) {
                descriptor.Errors.Add((tagStart, openTagEnd, $"<{tagName}> 缺少对应的 </{tagName}>"));
                closeStart = len;
                blockEnd = len;
            }

            string content = source.Substring(contentStart, closeStart - contentStart);
            AddBlock(descriptor, tagName, attrs, content, contentStart, closeStart, tagStart, blockEnd);
            i = Math.Max(blockEnd, openTagEnd);
        }

        return descriptor;
    }

    private static void AddBlock(
        SfcDescriptor descriptor,
        string tagName,
        Dictionary<string, string?> attrs,
        string content,
        int contentStart,
        int contentEnd,
        int blockStart,
        int blockEnd
    )
    {
        var block = new SfcBlock {
            Tag = tagName,
            Attrs = attrs,
            Content = content,
            ContentStart = contentStart,
            ContentEnd = contentEnd,
            BlockStart = blockStart,
            BlockEnd = blockEnd
        };

        switch (tagName.ToLowerInvariant()) {
            case "script":
                if (block.Setup) {
                    if (descriptor.ScriptSetup is null) {
                        descriptor.ScriptSetup = block;
                    } else {
                        descriptor.Errors.Add((blockStart, blockEnd, "只能包含一个 <script setup> 块"));
                    }
                } else {
                    if (descriptor.Script is null) {
                        descriptor.Script = block;
                    } else {
                        descriptor.Errors.Add((blockStart, blockEnd, "只能包含一个 <script> 块"));
                    }
                }

            break;
            case "template":
                if (descriptor.Template is null) {
                    descriptor.Template = block;
                } else {
                    descriptor.Errors.Add((blockStart, blockEnd, "只能包含一个 <template> 块"));
                }

            break;
            case "style":
                descriptor.Styles.Add(block);
            break;
            default:
                descriptor.CustomBlocks.Add(block);
            break;
        }
    }

    private static Dictionary<string, string?> ParseAttrs(string source, int pos, out int end, out bool selfClosing)
    {
        var attrs = new Dictionary<string, string?>(StringComparer.Ordinal);
        end = -1;
        selfClosing = false;
        int len = source.Length;
        while (pos < len) {
            while (pos < len && char.IsWhiteSpace(source[pos])) {
                pos++;
            }

            if (pos >= len) {
                return attrs;
            }

            if (source[pos] == '>') {
                end = pos + 1;
                return attrs;
            }

            if (source[pos] == '/' && pos + 1 < len && source[pos + 1] == '>') {
                selfClosing = true;
                end = pos + 2;
                return attrs;
            }

            int nameStart = pos;
            while (pos < len && !char.IsWhiteSpace(source[pos]) && source[pos] != '=' && source[pos] != '>' &&
                   source[pos] != '/') {
                pos++;
            }

            string name = source.Substring(nameStart, pos - nameStart);
            if (name.Length == 0) {
                pos++;
                continue;
            }

            while (pos < len && char.IsWhiteSpace(source[pos])) {
                pos++;
            }

            if (pos < len && source[pos] == '=') {
                pos++;
                while (pos < len && char.IsWhiteSpace(source[pos])) {
                    pos++;
                }

                if (pos < len && (source[pos] == '"' || source[pos] == '\'')) {
                    char quote = source[pos++];
                    int valueStart = pos;
                    while (pos < len && source[pos] != quote) {
                        pos++;
                    }

                    string raw = source.Substring(valueStart, pos - valueStart);
                    attrs[name] = DecodeEntities(raw);
                    if (pos < len) {
                        pos++;
                    }
                } else {
                    int valueStart = pos;
                    while (pos < len && !char.IsWhiteSpace(source[pos]) && source[pos] != '>') {
                        pos++;
                    }

                    attrs[name] = DecodeEntities(source.Substring(valueStart, pos - valueStart));
                }
            } else {
                attrs[name] = null;
            }
        }

        return attrs;
    }

    private static int FindTagEnd(string source, int pos)
    {
        int len = source.Length;
        var quote = '\0';
        for (int i = pos; i < len; i++) {
            char ch = source[i];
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

    private static int FindBlockClose(string source, int start, string tagName)
    {
        int len = source.Length;
        string needle = "</" + tagName;
        int pos = start;
        while (pos < len) {
            int idx = source.IndexOf(needle, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) {
                return -1;
            }

            int after = idx + needle.Length;
            if (after >= len || char.IsWhiteSpace(source[after]) || source[after] == '>') {
                return idx;
            }

            pos = idx + 1;
        }

        return -1;
    }

    private static (int CloseStart, int BlockEnd) FindTemplateClose(string source, int start)
    {
        int len = source.Length;
        var depth = 1;
        int i = start;
        while (i < len) {
            if (StartsWith(source, i, "<!--")) {
                int end = source.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? len : end + 3;
                continue;
            }

            if (StartsWith(source, i, "{{")) {
                int end = source.IndexOf("}}", i + 2, StringComparison.Ordinal);
                i = end < 0 ? len : end + 2;
                continue;
            }

            if (source[i] != '<') {
                i++;
                continue;
            }

            if (i + 1 >= len) {
                i++;
                continue;
            }

            char next = source[i + 1];
            if (!(char.IsAsciiLetter(next) || next == '/' || next == '!' || next == '?')) {
                i++;
                continue;
            }

            int tagEnd = FindTagEnd(source, i + 1);
            if (tagEnd < 0) {
                break;
            }

            bool closing = i + 1 < len && source[i + 1] == '/';
            int nameStart = closing ? i + 2 : i + 1;
            int nameEnd = nameStart;
            while (nameEnd < len && IsTagNameChar(source[nameEnd])) {
                nameEnd++;
            }

            string name = source.Substring(nameStart, nameEnd - nameStart);
            if (string.Equals(name, "template", StringComparison.OrdinalIgnoreCase)) {
                var selfClosing = false;
                for (int k = tagEnd - 1; k > i; k--) {
                    if (char.IsWhiteSpace(source[k])) {
                        continue;
                    }

                    selfClosing = source[k] == '/';
                    break;
                }

                if (closing) {
                    depth--;
                    if (depth == 0) {
                        return (i, tagEnd + 1);
                    }
                } else if (!selfClosing) {
                    depth++;
                }
            }

            i = tagEnd + 1;
        }

        return (-1, len);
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

    public static string DecodeEntities(string input)
    {
        if (!input.Contains('&')) {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++) {
            if (input[i] != '&') {
                sb.Append(input[i]);
                continue;
            }

            int semi = input.IndexOf(';', i + 1);
            if (semi < 0 || semi - i > 10) {
                sb.Append('&');
                continue;
            }

            string entity = input.Substring(i + 1, semi - i - 1);
            string? decoded = entity switch {
                "amp" => "&",
                "lt" => "<",
                "gt" => ">",
                "quot" => "\"",
                "apos" => "'",
                "nbsp" => " ",
                _ => null
            };

            if (decoded is null && entity.StartsWith("#x", StringComparison.OrdinalIgnoreCase)) {
                if (int.TryParse(entity.AsSpan(2), NumberStyles.HexNumber, null, out int code)) {
                    decoded = char.ConvertFromUtf32(Math.Clamp(code, 0, 0x10FFFF));
                }
            } else if (decoded is null && entity.StartsWith('#')) {
                if (int.TryParse(entity.AsSpan(1), out int code)) {
                    decoded = char.ConvertFromUtf32(Math.Clamp(code, 1, 0x10FFFF));
                }
            }

            if (decoded is not null) {
                sb.Append(decoded);
                i = semi;
            } else {
                sb.Append('&');
            }
        }

        return sb.ToString();
    }
}
