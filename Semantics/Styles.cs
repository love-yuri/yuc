using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using Yuc.Ir;
using Yuc.Parsing;

namespace Yuc.Semantics;

public sealed class CssDecl {
    public int Offset;
    public string Property = "";
    public string Value = "";
}

public sealed class CssRule {
    public string ClassName = "";
    public List<CssDecl> Declarations = new();
    public int Offset;
    public int Order;
    public string State = "normal";
    public string Pseudo = "";
    public bool ReducedMotion;
    public bool? DarkScheme;
}

public sealed class KeyframeBlock {
    public List<double> Offsets = new();
    public List<CssDecl> Declarations = new();
    public int Offset;
}

public sealed class ScopedStyleSheet {
    public List<CssRule> Rules = new();
    public Dictionary<string, List<KeyframeBlock>> Keyframes = new();
}

public static class Styles {
    private static readonly string[] TailwindCategoryOrder = [
        "display", "direction", "alignItems", "justifyContent", "pointerEvents", "textAlign", "flex", "gap", "padding",
        "margin", "width", "height", "radius", "fontSize", "fontWeight", "color", "background"
    ];

    private static readonly int[] ShadeKeys = [50, 100, 200, 300, 400, 500, 600, 700, 800, 900, 950];

    private static readonly Dictionary<string, Dictionary<int, uint>> Palette = new() {
        ["white"] = new Dictionary<int, uint> { [0] = 0xffffffffu },
        ["black"] = new Dictionary<int, uint> { [0] = 0xff000000u },
        ["slate"] = Shade(0xfff8fafc, 0xfff1f5f9, 0xffe2e8f0, 0xffcbd5e1, 0xff94a3b8, 0xff64748b, 0xff475569,
            0xff334155, 0xff1e293b, 0xff0f172a, 0xff020617),
        ["gray"] = Shade(0xfff9fafb, 0xfff3f4f6, 0xffe5e7eb, 0xffd1d5db, 0xff9ca3af, 0xff6b7280, 0xff4b5563, 0xff374151,
            0xff1f2937, 0xff111827, 0xff030712),
        ["red"] = Shade(0xfffef2f2, 0xfffee2e2, 0xfffecaca, 0xfffca5a5, 0xfff87171, 0xffef4444, 0xffdc2626, 0xffb91c1c,
            0xff991b1b, 0xff7f1d1d, 0xff450a0a),
        ["rose"] = Shade(0xfffff1f2, 0xffffe4e6, 0xfffecdd3, 0xfffda4af, 0xfffb7185, 0xfff43f5e, 0xffe11d48, 0xffbe123c,
            0xff9f1239, 0xff881337, 0xff4c0519),
        ["pink"] = Shade(0xfffdf2f8, 0xfffce7f3, 0xfffbcfe8, 0xfff9a8d4, 0xfff472b6, 0xffec4899, 0xffdb2777, 0xffbe185d,
            0xff9d174d, 0xff831843, 0xff500724),
        ["blue"] = Shade(0xffeff6ff, 0xffdbeafe, 0xffbfdbfe, 0xff93c5fd, 0xff60a5fa, 0xff3b82f6, 0xff2563eb, 0xff1d4ed8,
            0xff1e40af, 0xff1e3a8a, 0xff172554),
        ["green"] = Shade(0xfff0fdf4, 0xffdcfce7, 0xffbbf7d0, 0xff86efac, 0xff4ade80, 0xff22c55e, 0xff16a34a,
            0xff15803d, 0xff166534, 0xff14532d, 0xff052e16),
        ["emerald"] = Shade(0xffecfdf5, 0xffd1fae5, 0xffa7f3d0, 0xff6ee7b7, 0xff34d399, 0xff10b981, 0xff059669,
            0xff047857, 0xff065f46, 0xff064e3b, 0xff022c22),
        ["amber"] = Shade(0xfffffbeb, 0xfffef3c7, 0xfffde68a, 0xfffcd34d, 0xfffbbf24, 0xfff59e0b, 0xffd97706,
            0xffb45309, 0xff92400e, 0xff78350f, 0xff451a03),
        ["yellow"] = Shade(0xfffefce8, 0xfffef9c3, 0xfffef08a, 0xfffde047, 0xfffacc15, 0xffeab308, 0xffca8a04,
            0xffa16207, 0xff854d0e, 0xff713f12, 0xff422006),
        ["violet"] = Shade(0xfff5f3ff, 0xffede9fe, 0xffddd6fe, 0xffc4b5fd, 0xffa78bfa, 0xff8b5cf6, 0xff7c3aed,
            0xff6d28d9, 0xff5b21b6, 0xff4c1d95, 0xff2e1065),
        ["purple"] = Shade(0xfffaf5ff, 0xfff3e8ff, 0xffe9d5ff, 0xffd8b4fe, 0xffc084fc, 0xffa855f7, 0xff9333ea,
            0xff7e22ce, 0xff6b21a8, 0xff581c87, 0xff3b0764),
        ["indigo"] = Shade(0xffeef2ff, 0xffe0e7ff, 0xffc7d2fe, 0xffa5b4fc, 0xff818cf8, 0xff6366f1, 0xff4f46e5,
            0xff4338ca, 0xff3730a3, 0xff312e81, 0xff1e1b4b),
        ["sky"] = Shade(0xfff0f9ff, 0xffe0f2fe, 0xffbae6fd, 0xff7dd3fc, 0xff38bdf8, 0xff0ea5e9, 0xff0284c7, 0xff0369a1,
            0xff075985, 0xff0c4a6e, 0xff082f49),
        ["teal"] = Shade(0xfff0fdfa, 0xffccfbf1, 0xff99f6e4, 0xff5eead4, 0xff2dd4bf, 0xff14b8a6, 0xff0d9488, 0xff0f766e,
            0xff115e59, 0xff134e4a, 0xff042f2e)
    };

    private static readonly Dictionary<string, double> RadiusScale = new() {
        ["none"] = 0,
        ["sm"] = 2,
        [""] = 4,
        ["md"] = 6,
        ["lg"] = 8,
        ["xl"] = 12,
        ["2xl"] = 16,
        ["3xl"] = 24,
        ["full"] = 9999
    };

    private static readonly Dictionary<string, double> FontSizeScale = new() {
        ["xs"] = 12,
        ["sm"] = 14,
        ["base"] = 16,
        ["lg"] = 18,
        ["xl"] = 20,
        ["2xl"] = 24,
        ["3xl"] = 30,
        ["4xl"] = 36,
        ["5xl"] = 48
    };

    private static readonly Dictionary<string, uint> NamedColors = new() {
        ["transparent"] = 0x00000000u,
        ["white"] = 0xffffffffu,
        ["black"] = 0xff000000u,
        ["red"] = 0xffff0000u,
        ["green"] = 0xff008000u,
        ["blue"] = 0xff0000ffu,
        ["gray"] = 0xff808080u,
        ["grey"] = 0xff808080u,
        ["yellow"] = 0xffffff00u,
        ["orange"] = 0xffffa500u,
        ["purple"] = 0xff800080u
    };

    private static Dictionary<int, uint> Shade(params uint[] values)
    {
        var map = new Dictionary<int, uint>();
        for (var i = 0; i < values.Length; i++) {
            map[ShadeKeys[i]] = values[i];
        }

        return map;
    }

    public static uint? ParseColor(string input)
    {
        string raw = input.Trim().ToLowerInvariant();
        if (NamedColors.TryGetValue(raw, out uint named)) {
            return named;
        }

        if (raw.StartsWith('#')) {
            string hex = raw.Substring(1);
            if (hex.Length == 3 && hex.All(Uri.IsHexDigit)) {
                char r = hex[0];
                char g = hex[1];
                char b = hex[2];
                return Convert.ToUInt32($"ff{r}{r}{g}{g}{b}{b}", 16);
            }

            if (hex.Length == 4 && hex.All(Uri.IsHexDigit)) {
                char r = hex[0];
                char g = hex[1];
                char b = hex[2];
                char a = hex[3];
                return Convert.ToUInt32($"{a}{a}{r}{r}{g}{g}{b}{b}", 16);
            }

            if (hex.Length == 6 && hex.All(Uri.IsHexDigit)) {
                return Convert.ToUInt32($"ff{hex}", 16);
            }

            if (hex.Length == 8 && hex.All(Uri.IsHexDigit)) {
                string r = hex.Substring(0, 2);
                string g = hex.Substring(2, 2);
                string b = hex.Substring(4, 2);
                string a = hex.Substring(6, 2);
                return Convert.ToUInt32($"{a}{r}{g}{b}", 16);
            }

            return null;
        }

        var rgb = Regex.Match(raw, @"^rgba?\(([^)]+)\)$");
        if (rgb.Success) {
            string[] parts = rgb.Groups[1].Value.Split(',').Select(p => p.Trim()).ToArray();
            if (parts.Length == 3 || parts.Length == 4) {
                int Channel(string v)
                {
                    double num = ParseDoublePrefix(v);
                    if (double.IsNaN(num)) {
                        return int.MinValue;
                    }

                    if (v.EndsWith('%')) {
                        num *= 2.55;
                    }

                    return (int)Math.Max(0, Math.Min(255, Math.Round(num)));
                }

                int r = Channel(parts[0]);
                int g = Channel(parts[1]);
                int b = Channel(parts[2]);
                int a = parts.Length > 3 ? (int)Math.Round(ParseDoublePrefix(parts[3]) * 255) : 255;
                if (r < 0 || g < 0 || b < 0 || (int.IsNegative(a) && double.IsNaN(ParseDoublePrefix(parts[3])))) {
                    if (double.IsNaN(ParseDoublePrefix(parts[0])) || double.IsNaN(ParseDoublePrefix(parts[1])) ||
                        double.IsNaN(ParseDoublePrefix(parts[2])) ||
                        (parts.Length > 3 && double.IsNaN(ParseDoublePrefix(parts[3])))) {
                        return null;
                    }
                }

                if (double.IsNaN(ParseDoublePrefix(parts[0])) || double.IsNaN(ParseDoublePrefix(parts[1])) ||
                    double.IsNaN(ParseDoublePrefix(parts[2])) ||
                    (parts.Length > 3 && double.IsNaN(ParseDoublePrefix(parts[3])))) {
                    return null;
                }

                var alpha = (uint)(a & 0xff);
                return (alpha << 24) | ((uint)(r & 0xff) << 16) | ((uint)(g & 0xff) << 8) | (uint)(b & 0xff);
            }
        }

        var varMatch = Regex.Match(raw, @"^var\(--color-([a-z]+)(?:-(\d+))?\)$");
        if (varMatch.Success) {
            string name = varMatch.Groups[1].Value;
            int shade = varMatch.Groups[2].Success
                ? int.Parse(varMatch.Groups[2].Value, CultureInfo.InvariantCulture)
                : 0;

            if (Palette.TryGetValue(name, out var palette) && palette.TryGetValue(shade, out uint value)) {
                return value;
            }
        }

        return null;
    }

    private static double ParseDoublePrefix(string value)
    {
        string span = value.Trim();
        var match = Regex.Match(span, @"^[+-]?(?:\d+\.?\d*|\.\d+)");
        if (!match.Success) {
            return double.NaN;
        }

        return double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double num)
            ? num
            : double.NaN;
    }

    public static double? ParseLength(string input, double rootFontSize = 16)
    {
        string raw = input.Trim().ToLowerInvariant();
        if (raw == "0") {
            return 0;
        }

        if (raw.StartsWith("calc(", StringComparison.Ordinal) && raw.EndsWith(')')) {
            return EvalCalc(raw.Substring(5, raw.Length - 6), rootFontSize);
        }

        var m = Regex.Match(raw, @"^(-?(?:\d+\.?\d*|\.\d+))(px|rem|em|pt)$");
        if (!m.Success) {
            return null;
        }

        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) {
            return null;
        }

        if (double.IsNaN(value) || double.IsInfinity(value)) {
            return null;
        }

        return m.Groups[2].Value switch {
            "rem" or "em" => value * rootFontSize,
            "pt" => value * (96.0 / 72.0),
            _ => value
        };
    }

    private static double? EvalCalc(string expression, double rootFontSize)
    {
        var pos = 0;

        void Skip()
        {
            while (pos < expression.Length && char.IsWhiteSpace(expression[pos])) {
                pos++;
            }
        }

        double? ParseExpression()
        {
            Skip();
            double? left = ParseTerm();
            if (left is null) {
                return null;
            }

            while (true) {
                Skip();
                if (pos >= expression.Length) {
                    break;
                }

                char ch = expression[pos];
                if (ch != '+' && ch != '-') {
                    break;
                }

                pos++;
                double? right = ParseTerm();
                if (right is null) {
                    return null;
                }

                left = ch == '+' ? left + right : left - right;
            }

            return left;
        }

        double? ParseTerm()
        {
            Skip();
            double? left = ParseFactor();
            if (left is null) {
                return null;
            }

            while (true) {
                Skip();
                if (pos >= expression.Length) {
                    break;
                }

                char ch = expression[pos];
                if (ch != '*' && ch != '/') {
                    break;
                }

                pos++;
                double? right = ParseFactor();
                if (right is null) {
                    return null;
                }

                if (ch == '/' && right == 0) {
                    return null;
                }

                left = ch == '*' ? left * right : left / right;
            }

            return left;
        }

        double? ParseFactor()
        {
            Skip();
            if (pos < expression.Length && expression[pos] == '(') {
                pos++;
                double? value = ParseExpression();
                Skip();
                if (pos >= expression.Length || expression[pos] != ')') {
                    return null;
                }

                pos++;
                return value;
            }

            if (pos < expression.Length && expression[pos] == '-') {
                pos++;
                double? value = ParseFactor();
                return value is null ? null : -value;
            }

            var m = Regex.Match(expression.Substring(pos), @"^(?:\d+\.?\d*|\.\d+)(?:px|rem|em|pt)?");
            if (!m.Success) {
                return null;
            }

            pos += m.Value.Length;
            return ParseLength(m.Value, rootFontSize);
        }

        double? result = ParseExpression();
        Skip();
        return pos == expression.Length ? result : null;
    }

    private static double? ParseFlexShorthand(string raw)
    {
        string[] parts = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) {
            return null;
        }

        if (parts[0] == "none") {
            return 0;
        }

        if (parts[0] == "auto") {
            return 1;
        }

        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double grow)) {
            return null;
        }

        if (double.IsNaN(grow) || double.IsInfinity(grow) || grow < 0) {
            return null;
        }

        return grow;
    }

    public static ScopedStyleSheet ParseScopedCss(
        string css,
        int startOffset,
        SourceMap fullSource,
        Metadata meta,
        DiagnosticBag diagnostics
    )
    {
        var sheet = new ScopedStyleSheet();
        var order = 0;

        void Report(int offset, int endOffset, string message, string? suggestion = null)
        {
            var start = fullSource.LineColumn(offset);
            var end = fullSource.LineColumn(Math.Max(offset, endOffset));
            diagnostics.Items.Add(new Diagnostic {
                File = fullSource.File,
                Line = start.Line,
                Column = start.Column,
                EndLine = end.Line,
                EndColumn = end.Column,
                Severity = "error",
                Code = "UNSUPPORTED_STYLE",
                Message = message,
                Suggestion = suggestion
            });
        }

        List<CssDecl> ParseDeclarations(int bodyStart, int bodyEnd)
        {
            var decls = new List<CssDecl>();
            var i = bodyStart;
            while (i < bodyEnd) {
                i = SkipCssTrivia(css, i, bodyEnd);
                while (i < bodyEnd && css[i] == ';') {
                    i++;
                }

                if (i >= bodyEnd) {
                    break;
                }

                int declStart = i;
                int colon = css.IndexOf(':', i, bodyEnd - i);
                if (colon < 0) {
                    Report(startOffset + i, startOffset + bodyEnd, "CSS 声明缺少冒号", null);
                    break;
                }

                string property = css.Substring(i, colon - i).Trim().ToLowerInvariant();
                int valueEnd = FindSemicolonTopLevel(css, colon + 1, bodyEnd);
                string value = css.Substring(colon + 1, valueEnd - colon - 1).Trim();
                if (!meta.Styles.Properties.TryGetValue(property, out var def)) {
                    Report(
                        startOffset + declStart,
                        startOffset + valueEnd,
                        $"不支持的 CSS 属性 \"{property}\"",
                        "请检查 metadata/yuri-ui.json 中登记的样式属性，或改用显式控件属性"
                    );
                } else if (string.IsNullOrWhiteSpace(value)) {
                    Report(
                        startOffset + declStart,
                        startOffset + valueEnd,
                        $"CSS 属性 \"{property}\" 缺少值",
                        null
                    );
                } else if (DeclarationToStyle(property, value, meta) is null) {
                    Report(
                        startOffset + declStart,
                        startOffset + valueEnd,
                        $"CSS 属性 \"{property}\" 的值 \"{value}\" 无效或暂不支持",
                        "请使用受支持的 CSS 值格式"
                    );
                } else {
                    decls.Add(new CssDecl {
                        Property = property,
                        Value = value,
                        Offset = startOffset + declStart
                    });
                }

                i = valueEnd < bodyEnd ? valueEnd + 1 : bodyEnd;
            }

            return decls;
        }

        void ParseKeyframes(string name, int bodyStart, int bodyEnd)
        {
            if (!sheet.Keyframes.TryGetValue(name, out var frames)) {
                frames = new List<KeyframeBlock>();
                sheet.Keyframes[name] = frames;
            }

            var i = bodyStart;
            while (i < bodyEnd) {
                i = SkipCssTrivia(css, i, bodyEnd);
                if (i >= bodyEnd) {
                    break;
                }

                int frameStart = i;
                int brace = css.IndexOf('{', i, bodyEnd - i);
                if (brace < 0) {
                    Report(startOffset + i, startOffset + bodyEnd, "@keyframes 缺少关键帧块");
                    break;
                }

                int close = FindMatchingBrace(css, brace, bodyEnd);
                if (close < 0) {
                    Report(startOffset + i, startOffset + bodyEnd, "@keyframes 缺少右花括号");
                    break;
                }

                string offsetText = css.Substring(i, brace - i).Trim();
                var offsets = new List<double>();
                var valid = offsetText.Length > 0;
                foreach (string raw in offsetText.Split(',')) {
                    string token = raw.Trim().ToLowerInvariant();
                    if (token == "from") {
                        offsets.Add(0);
                    } else if (token == "to") {
                        offsets.Add(1);
                    } else if (token.EndsWith('%') &&
                               double.TryParse(token[..^1], NumberStyles.Float, CultureInfo.InvariantCulture,
                                   out double percent) && percent >= 0 && percent <= 100) {
                        offsets.Add(percent / 100.0);
                    } else {
                        valid = false;
                        break;
                    }
                }

                if (!valid || offsets.Count == 0) {
                    Report(startOffset + frameStart, startOffset + brace, "关键帧偏移必须是 0%~100%、from 或 to");
                } else {
                    var declarations = ParseDeclarations(brace + 1, close);
                    frames.Add(new KeyframeBlock {
                        Offsets = offsets,
                        Declarations = declarations,
                        Offset = startOffset + frameStart
                    });
                }

                i = close + 1;
            }
        }

        void ParseRules(int rangeStart, int rangeEnd, bool reduced, bool? dark = null)
        {
            var i = rangeStart;
            while (i < rangeEnd) {
                i = SkipCssTrivia(css, i, rangeEnd);
                if (i >= rangeEnd) {
                    break;
                }

                int ruleStart = i;
                int brace = FindNextOpenBrace(css, i, rangeEnd);
                if (brace < 0) {
                    Report(startOffset + i, startOffset + rangeEnd, "CSS 规则缺少 { ... }");
                    break;
                }

                int close = FindMatchingBrace(css, brace, rangeEnd);
                if (close < 0) {
                    Report(startOffset + i, startOffset + rangeEnd, "CSS 规则缺少右花括号");
                    break;
                }

                string header = css.Substring(i, brace - i).Trim();
                if (header.StartsWith('@')) {
                    if (header.StartsWith("@media", StringComparison.OrdinalIgnoreCase)) {
                        string lower = header.ToLowerInvariant();
                        var scheme = Regex.Match(lower, @"^@media\s*\(\s*prefers-color-scheme\s*:\s*(dark|light)\s*\)$");
                        if (!reduced && dark is null && scheme.Success) {
                            ParseRules(brace + 1, close, false, scheme.Groups[1].Value == "dark");
                        } else if (dark is null && Regex.IsMatch(lower, @"^@media\s*\(\s*prefers-reduced-motion\s*:\s*reduce\s*\)$")) {
                            ParseRules(brace + 1, close, true);
                        } else {
                            Report(
                                startOffset + i,
                                startOffset + brace,
                                $"暂不支持 CSS at-rule \"{header}\"",
                                "支持 @keyframes、prefers-reduced-motion 和 prefers-color-scheme 媒体查询"
                            );
                        }
                    } else if (header.StartsWith("@keyframes", StringComparison.OrdinalIgnoreCase)) {
                        string name = header["@keyframes".Length..].Trim();
                        if (dark is not null) {
                            Report(startOffset + i, startOffset + brace, "主题媒体查询内只支持普通类的颜色声明");
                        } else if (name.Length == 0) {
                            Report(startOffset + i, startOffset + brace, "@keyframes 需要动画名称");
                        } else {
                            ParseKeyframes(name, brace + 1, close);
                        }
                    } else {
                        Report(
                            startOffset + i,
                            startOffset + brace,
                            $"暂不支持 CSS at-rule \"{header}\"",
                            "支持 @keyframes、prefers-reduced-motion 和 prefers-color-scheme 媒体查询"
                        );
                    }

                    i = close + 1;
                    continue;
                }

                var declarations = ParseDeclarations(brace + 1, close);
                bool selectorValid = true;
                foreach (string rawSelector in SplitTopLevel(header, ',')) {
                    string selector = rawSelector.Trim();
                    var match = Regex.Match(
                        selector,
                        @"^\.([A-Za-z_][A-Za-z0-9_-]*)(?::(hover|active|focus|disabled))?(?:::(before|after))?$"
                    );
                    if (!match.Success) {
                        selectorValid = false;
                        Report(
                            startOffset + ruleStart,
                            startOffset + brace,
                            $"暂不支持选择器 \"{selector}\"",
                            "支持单类选择器以及 :hover/:active/:focus/:disabled 和 ::before/::after"
                        );
                        break;
                    }

                    if (dark is not null && (match.Groups[2].Success || match.Groups[3].Success ||
                        declarations.Any(d => d.Property is not ("background-color" or "background" or "color")))) {
                        Report(startOffset + ruleStart, startOffset + close,
                            "主题媒体查询内支持普通类的 color、background 和 background-color");
                        break;
                    }
                    sheet.Rules.Add(new CssRule {
                        ClassName = match.Groups[1].Value,
                        DarkScheme = dark,
                        State = match.Groups[2].Success ? match.Groups[2].Value : "normal",
                        Pseudo = match.Groups[3].Success ? match.Groups[3].Value : "",
                        ReducedMotion = reduced,
                        Declarations = declarations,
                        Order = order++,
                        Offset = startOffset + ruleStart
                    });
                }

                _ = selectorValid;
                i = close + 1;
            }
        }

        ParseRules(0, css.Length, false);
        return sheet;
    }

    private static int SkipCssTrivia(string css, int index, int end)
    {
        var i = index;
        while (i < end) {
            if (char.IsWhiteSpace(css[i])) {
                i++;
                continue;
            }

            if (i + 1 < end && css[i] == '/' && css[i + 1] == '*') {
                int close = css.IndexOf("*/", i + 2, end - i - 2, StringComparison.Ordinal);
                i = close < 0 ? end : close + 2;
                continue;
            }

            break;
        }

        return i;
    }

    private static int FindNextOpenBrace(string css, int index, int end)
    {
        int depth = 0;
        char quote = '\0';
        for (int i = index; i < end; i++) {
            char ch = css[i];
            if (quote != '\0') {
                if (ch == '\\') {
                    i++;
                } else if (ch == quote) {
                    quote = '\0';
                }

                continue;
            }

            if (ch == '\'' || ch == '"') {
                quote = ch;
                continue;
            }

            if (ch == '/' && i + 1 < end && css[i + 1] == '*') {
                int close = css.IndexOf("*/", i + 2, end - i - 2, StringComparison.Ordinal);
                i = close < 0 ? end : close + 1;
                continue;
            }

            if (ch == '(') {
                depth++;
            } else if (ch == ')') {
                depth = Math.Max(0, depth - 1);
            } else if (ch == '{' && depth == 0) {
                return i;
            }
        }

        return -1;
    }

    private static int FindMatchingBrace(string css, int openIndex, int end)
    {
        int depth = 0;
        char quote = '\0';
        for (int i = openIndex; i < end; i++) {
            char ch = css[i];
            if (quote != '\0') {
                if (ch == '\\') {
                    i++;
                } else if (ch == quote) {
                    quote = '\0';
                }

                continue;
            }

            if (ch == '\'' || ch == '"') {
                quote = ch;
                continue;
            }

            if (ch == '/' && i + 1 < end && css[i + 1] == '*') {
                int close = css.IndexOf("*/", i + 2, end - i - 2, StringComparison.Ordinal);
                i = close < 0 ? end : close + 1;
                continue;
            }

            if (ch == '{') {
                depth++;
            } else if (ch == '}') {
                depth--;
                if (depth == 0) {
                    return i;
                }
            }
        }

        return -1;
    }

    private static int FindSemicolonTopLevel(string css, int index, int end)
    {
        int depth = 0;
        char quote = '\0';
        for (int i = index; i < end; i++) {
            char ch = css[i];
            if (quote != '\0') {
                if (ch == '\\') {
                    i++;
                } else if (ch == quote) {
                    quote = '\0';
                }

                continue;
            }

            if (ch == '\'' || ch == '"') {
                quote = ch;
                continue;
            }

            if (ch == '/' && i + 1 < end && css[i + 1] == '*') {
                int close = css.IndexOf("*/", i + 2, end - i - 2, StringComparison.Ordinal);
                i = close < 0 ? end : close + 1;
                continue;
            }

            if (ch == '(') {
                depth++;
            } else if (ch == ')') {
                depth = Math.Max(0, depth - 1);
            } else if (ch == ';' && depth == 0) {
                return i;
            }
        }

        return end;
    }

    private static List<string> SplitTopLevel(string value, char separator)
    {
        var result = new List<string>();
        int depth = 0;
        char quote = '\0';
        int start = 0;
        for (int i = 0; i < value.Length; i++) {
            char ch = value[i];
            if (quote != '\0') {
                if (ch == '\\') {
                    i++;
                } else if (ch == quote) {
                    quote = '\0';
                }

                continue;
            }

            if (ch == '\'' || ch == '"') {
                quote = ch;
            } else if (ch == '(') {
                depth++;
            } else if (ch == ')') {
                depth = Math.Max(0, depth - 1);
            } else if (ch == separator && depth == 0) {
                result.Add(value.Substring(start, i - start));
                start = i + 1;
            }
        }

        result.Add(value[start..]);
        return result;
    }

    private static List<string> TokenizeTopLevel(string value)
    {
        var tokens = new List<string>();
        int depth = 0;
        char quote = '\0';
        var current = new System.Text.StringBuilder();
        for (int i = 0; i < value.Length; i++) {
            char ch = value[i];
            if (quote != '\0') {
                current.Append(ch);
                if (ch == '\\' && i + 1 < value.Length) {
                    current.Append(value[++i]);
                } else if (ch == quote) {
                    quote = '\0';
                }

                continue;
            }

            if (ch == '\'' || ch == '"') {
                quote = ch;
                current.Append(ch);
            } else if (ch == '(') {
                depth++;
                current.Append(ch);
            } else if (ch == ')') {
                depth = Math.Max(0, depth - 1);
                current.Append(ch);
            } else if (char.IsWhiteSpace(ch) && depth == 0) {
                if (current.Length > 0) {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            } else {
                current.Append(ch);
            }
        }

        if (current.Length > 0) {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static LengthValue? ParseLengthOrPercent(string value, double root)
    {
        string raw = value.Trim().ToLowerInvariant();
        if (raw.EndsWith('%')) {
            if (double.TryParse(raw[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double percent) &&
                !double.IsNaN(percent) && !double.IsInfinity(percent)) {
                return new LengthValue { Value = percent, Percent = true };
            }

            return null;
        }

        double? length = ParseLength(raw, root);
        return length is null ? null : new LengthValue { Value = length.Value, Percent = false };
    }

    private static double? ParseTimeMs(string raw)
    {
        string value = raw.Trim().ToLowerInvariant();
        if (value == "0") {
            return 0;
        }

        var match = Regex.Match(value, @"^(\d+\.?\d*|\.\d+)(ms|s)$");
        if (!match.Success) {
            return null;
        }

        if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out double number)) {
            return null;
        }

        return match.Groups[2].Value == "s" ? number * 1000.0 : number;
    }

    private static (double X1, double Y1, double X2, double Y2)? ParseEasing(string token)
    {
        switch (token.Trim().ToLowerInvariant()) {
            case "linear": return (0, 0, 1, 1);
            case "ease": return (0.25, 0.1, 0.25, 1);
            case "ease-in": return (0.42, 0, 1, 1);
            case "ease-out": return (0, 0, 0.58, 1);
            case "ease-in-out": return (0.42, 0, 0.58, 1);
        }

        var match = Regex.Match(token.Trim().ToLowerInvariant(),
            @"^cubic-bezier\(\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\)$");
        if (!match.Success) {
            return null;
        }

        var nums = new double[4];
        for (int i = 0; i < 4; i++) {
            if (!double.TryParse(match.Groups[i + 1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out nums[i])) {
                return null;
            }
        }

        return (nums[0], nums[1], nums[2], nums[3]);
    }

    private static LinearGradientValue? ParseLinearGradient(string raw, double root)
    {
        string value = raw.Trim();
        int open = value.IndexOf('(');
        if (open < 0 || !value.EndsWith(')')) {
            return null;
        }

        string inner = value.Substring(open + 1, value.Length - open - 2);
        var parts = SplitTopLevel(inner, ',');
        if (parts.Count < 2) {
            return null;
        }

        var gradient = new LinearGradientValue();
        int index = 0;
        string first = parts[0].Trim().ToLowerInvariant();
        if (first.EndsWith("deg") &&
            double.TryParse(first[..^3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double angle)) {
            gradient.Angle = angle;
            index = 1;
        } else if (first.StartsWith("to ")) {
            gradient.Angle = first["to ".Length..].Trim() switch {
                "top" => 0,
                "right" => 90,
                "bottom" => 180,
                "left" => 270,
                _ => double.NaN
            };
            if (double.IsNaN(gradient.Angle)) {
                return null;
            }

            index = 1;
        }

        var positions = new List<double?>();
        for (; index < parts.Count; index++) {
            string part = parts[index].Trim();
            if (part.Length == 0) {
                continue;
            }

            string colorText;
            string rest;
            if (part.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase)) {
                int close = part.IndexOf(')');
                if (close < 0) {
                    return null;
                }

                colorText = part[..(close + 1)];
                rest = part[(close + 1)..].Trim();
            } else {
                int space = part.IndexOfAny([' ', '\t']);
                if (space < 0) {
                    colorText = part;
                    rest = "";
                } else {
                    colorText = part[..space];
                    rest = part[space..].Trim();
                }
            }

            uint? color = ParseColor(colorText);
            if (color is null) {
                return null;
            }

            double? position = null;
            if (rest.Length > 0) {
                if (rest.EndsWith('%') &&
                    double.TryParse(rest[..^1], NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double percent)) {
                    position = Math.Clamp(percent / 100.0, 0.0, 1.0);
                } else if (ParseLength(rest, root) is double px) {
                    position = Math.Clamp(px / 100.0, 0.0, 1.0);
                } else {
                    return null;
                }
            }

            gradient.Stops.Add(new GradientStopValue { Color = color.Value, Position = position ?? 0 });
            positions.Add(position);
        }

        if (gradient.Stops.Count < 1) {
            return null;
        }

        if (positions[0] is null) {
            positions[0] = 0.0;
        }

        if (positions[^1] is null) {
            positions[^1] = 1.0;
        }

        int cursor = 0;
        while (cursor < positions.Count) {
            if (positions[cursor] is not null) {
                cursor++;
                continue;
            }

            int runStart = cursor - 1;
            int runEnd = cursor;
            while (runEnd < positions.Count && positions[runEnd] is null) {
                runEnd++;
            }

            double start = positions[runStart]!.Value;
            double end = positions[runEnd] ?? 1.0;
            int count = runEnd - runStart;
            for (int k = 1; k < count && runStart + k < positions.Count; k++) {
                positions[runStart + k] = start + (end - start) * k / count;
            }

            cursor = runEnd + 1;
        }

        for (int i = 0; i < gradient.Stops.Count; i++) {
            gradient.Stops[i].Position = positions[i] ?? 0;
        }

        return gradient;
    }

    private static List<BoxShadowValue>? ParseShadowList(string raw, double root)
    {
        if (raw.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) {
            return new List<BoxShadowValue>();
        }

        var result = new List<BoxShadowValue>();
        foreach (string part in SplitTopLevel(raw, ',')) {
            string item = part.Trim();
            if (item.Length == 0) {
                return null;
            }

            var lengths = new List<double>();
            uint? color = null;
            foreach (string token in TokenizeTopLevel(item)) {
                if (token.Equals("inset", StringComparison.OrdinalIgnoreCase)) {
                    return null;
                }

                double? length = ParseLength(token, root);
                if (length is not null) {
                    lengths.Add(length.Value);
                    continue;
                }

                uint? parsedColor = ParseColor(token);
                if (parsedColor is not null && color is null) {
                    color = parsedColor;
                    continue;
                }

                return null;
            }

            if (lengths.Count < 2 || lengths.Count > 4) {
                return null;
            }

            double blur = lengths.Count > 2 ? lengths[2] : 0;
            if (blur < 0) {
                return null;
            }

            result.Add(new BoxShadowValue {
                OffsetX = lengths[0],
                OffsetY = lengths[1],
                Blur = blur,
                Spread = lengths.Count > 3 ? lengths[3] : 0,
                Color = color ?? 0xff000000u
            });
        }

        return result;
    }

    private static TransformValue? ParseTransform(string raw, double root)
    {
        string value = raw.Trim();
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) {
            return new TransformValue();
        }

        var transform = new TransformValue();
        int position = 0;
        var regex = new Regex(@"([A-Za-z]+)\s*\(([^()]*)\)");
        foreach (Match match in regex.Matches(value)) {
            if (!string.IsNullOrWhiteSpace(value[position..match.Index]) &&
                value[position..match.Index].Trim().Trim(',').Length > 0) {
                return null;
            }

            position = match.Index + match.Length;
            string name = match.Groups[1].Value.ToLowerInvariant();
            var args = match.Groups[2].Value.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim()).ToArray();
            if (args.Length == 0) {
                return null;
            }

            double? Number(int idx) => double.TryParse(args[idx], NumberStyles.Float, CultureInfo.InvariantCulture,
                out double parsed) ? parsed : null;

            double? Length(int idx) => ParseLength(args[idx], root);

            double? Angle(int idx)
            {
                string token = args[idx].ToLowerInvariant();
                if (token == "0") {
                    return 0;
                }

                if (token.EndsWith("deg") &&
                    double.TryParse(token[..^3], NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double deg)) {
                    return deg;
                }

                return null;
            }

            switch (name) {
                case "translate": {
                    double? x = Length(0);
                    double? y = args.Length > 1 ? Length(1) : 0;
                    if (x is null || y is null) {
                        return null;
                    }

                    transform.TranslateX += x.Value;
                    transform.TranslateY += y.Value;
                    break;
                }
                case "translatex": {
                    double? x = Length(0);
                    if (x is null) {
                        return null;
                    }

                    transform.TranslateX += x.Value;
                    break;
                }
                case "translatey": {
                    double? y = Length(0);
                    if (y is null) {
                        return null;
                    }

                    transform.TranslateY += y.Value;
                    break;
                }
                case "scale": {
                    double? x = Number(0);
                    double? y = args.Length > 1 ? Number(1) : x;
                    if (x is null || y is null) {
                        return null;
                    }

                    transform.ScaleX *= x.Value;
                    transform.ScaleY *= y.Value;
                    break;
                }
                case "scalex": {
                    double? x = Number(0);
                    if (x is null) {
                        return null;
                    }

                    transform.ScaleX *= x.Value;
                    break;
                }
                case "scaley": {
                    double? y = Number(0);
                    if (y is null) {
                        return null;
                    }

                    transform.ScaleY *= y.Value;
                    break;
                }
                case "rotate": {
                    double? deg = Angle(0);
                    if (deg is null) {
                        return null;
                    }

                    transform.Rotate += deg.Value;
                    break;
                }
                case "skewx": {
                    double? deg = Angle(0);
                    if (deg is null) {
                        return null;
                    }

                    transform.SkewX += deg.Value;
                    break;
                }
                default:
                    return null;
            }
        }

        if (!string.IsNullOrWhiteSpace(value[position..]))
        {
            return null;
        }

        return transform;
    }

    private static double? ParseFilter(string raw)
    {
        string value = raw.Trim().ToLowerInvariant();
        if (value == "none") {
            return 1;
        }

        var match = Regex.Match(value, @"^brightness\(\s*([\d.]+)\s*\)$");
        if (!match.Success ||
            !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out double brightness) || brightness < 0) {
            return null;
        }

        return brightness;
    }

    private static Dictionary<string, object?>? ParseBorder(string raw, double root)
    {
        string value = raw.Trim();
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) {
            return new Dictionary<string, object?> { ["borderWidth"] = 0.0 };
        }

        double? width = null;
        uint? color = null;
        bool styleOk = false;
        foreach (string token in TokenizeTopLevel(value)) {
            string lower = token.ToLowerInvariant();
            if (lower is "solid" or "none") {
                styleOk = true;
                if (lower == "none") {
                    width = 0;
                }

                continue;
            }

            double? length = ParseLength(token, root);
            if (length is not null && length >= 0) {
                width = length;
                continue;
            }

            uint? parsed = ParseColor(token);
            if (parsed is not null) {
                color = parsed;
                continue;
            }

            return null;
        }

        if (!styleOk || width is null) {
            return null;
        }

        var patch = new Dictionary<string, object?> { ["borderWidth"] = width.Value };
        if (color is not null) {
            patch["borderColor"] = color.Value;
        } else if (width.Value > 0) {
            patch["borderColor"] = 0xff000000u;
        }

        return patch;
    }

    private static Dictionary<string, TransitionValue>? ParseTransitionList(string raw)
    {
        if (raw.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) {
            return new Dictionary<string, TransitionValue>();
        }

        var result = new Dictionary<string, TransitionValue>();
        foreach (string part in SplitTopLevel(raw, ',')) {
            var tokens = TokenizeTopLevel(part);
            if (tokens.Count == 0) {
                return null;
            }

            string property = tokens[0].Trim().ToLowerInvariant();
            string key = property switch {
                "transform" => "transform",
                "box-shadow" => "box-shadow",
                "filter" => "filter",
                "background" or "background-color" => "background",
                "border-radius" => "radius",
                "border-color" => "border-color",
                "opacity" => "opacity",
                "left" => "left",
                "right" => "right",
                "top" => "top",
                "bottom" => "bottom",
                "width" => "width",
                "height" => "height",
                _ => ""
            };
            if (key.Length == 0) {
                return null;
            }

            double duration = 0;
            double delay = 0;
            var timeCount = 0;
            var easing = (X1: 0.25, Y1: 0.1, X2: 0.25, Y2: 1.0);
            bool easingSet = false;
            for (int i = 1; i < tokens.Count; i++) {
                double? time = ParseTimeMs(tokens[i]);
                if (time is not null) {
                    if (timeCount == 0) {
                        duration = time.Value;
                    } else if (timeCount == 1) {
                        delay = time.Value;
                    } else {
                        return null;
                    }

                    timeCount++;
                    continue;
                }

                var parsedEasing = ParseEasing(tokens[i]);
                if (parsedEasing is not null && !easingSet) {
                    easing = parsedEasing.Value;
                    easingSet = true;
                    continue;
                }

                return null;
            }

            result[key] = new TransitionValue {
                DurationMs = duration,
                DelayMs = delay,
                X1 = easing.X1,
                Y1 = easing.Y1,
                X2 = easing.X2,
                Y2 = easing.Y2
            };
        }

        return result;
    }

    private static AnimationShorthandValue? ParseAnimationShorthand(string raw)
    {
        if (raw.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) {
            return new AnimationShorthandValue { Name = "none" };
        }

        var tokens = TokenizeTopLevel(raw);
        if (tokens.Count == 0) {
            return null;
        }

        var result = new AnimationShorthandValue { Name = "" };
        var timeCount = 0;
        bool easingSet = false;
        bool iterationsSet = false;
        foreach (string token in tokens) {
            double? time = ParseTimeMs(token);
            if (time is not null) {
                if (timeCount == 0) {
                    result.DurationMs = time.Value;
                } else if (timeCount == 1) {
                    result.DelayMs = time.Value;
                } else {
                    return null;
                }

                timeCount++;
                continue;
            }

            var easing = ParseEasing(token);
            if (easing is not null && !easingSet) {
                result.X1 = easing.Value.X1;
                result.Y1 = easing.Value.Y1;
                result.X2 = easing.Value.X2;
                result.Y2 = easing.Value.Y2;
                easingSet = true;
                continue;
            }

            string lower = token.ToLowerInvariant();
            if (lower == "infinite") {
                result.Iterations = -1;
                iterationsSet = true;
                continue;
            }

            if (lower is "normal" or "forwards" or "backwards" or "both" or "none") {
                continue;
            }

            if (!iterationsSet && double.TryParse(lower, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out double iterations) && iterations > 0) {
                result.Iterations = (int)Math.Round(iterations);
                iterationsSet = true;
                continue;
            }

            if (result.Name.Length == 0 && Regex.IsMatch(token, @"^[A-Za-z_][A-Za-z0-9_-]*$")) {
                result.Name = token;
                continue;
            }

            return null;
        }

        return result.Name.Length == 0 ? null : result;
    }

    public static Dictionary<string, object?>? DeclarationToStyle(string property, string rawValue, Metadata meta)
    {
        if (!meta.Styles.Properties.TryGetValue(property, out var def)) {
            return null;
        }

        string value = rawValue.Trim();
        string lower = value.ToLowerInvariant();
        double root = meta.Styles.Tailwind.RootFontSize;
        string key = def.Key ?? property;

        switch (def.Type) {
            case "color": {
                uint? color = ParseColor(value);
                return color is null ? null : new Dictionary<string, object?> { [key] = color.Value };
            }
            case "background": {
                if (lower.StartsWith("linear-gradient(", StringComparison.Ordinal)) {
                    LinearGradientValue? gradient = ParseLinearGradient(value, root);
                    return gradient is null ? null : new Dictionary<string, object?> { ["gradient"] = gradient };
                }

                if (lower == "none") {
                    return new Dictionary<string, object?> { ["background"] = 0u };
                }

                uint? color = ParseColor(value);
                return color is null ? null : new Dictionary<string, object?> { [key] = color.Value };
            }
            case "length": {
                double? length = ParseLength(value, root);
                return length is null ? null : new Dictionary<string, object?> { [key] = length.Value };
            }
            case "length-size": {
                LengthValue? length = ParseLengthOrPercent(value, root);
                if (length is null) {
                    return null;
                }

                var patch = new Dictionary<string, object?> { [key + "Length"] = length };
                if (!length.Percent) {
                    patch[key] = length.Value;
                } else if (key is not ("width" or "height")) {
                    return null;
                }

                return patch;
            }
            case "length-position": {
                LengthValue? length = ParseLengthOrPercent(value, root);
                return length is null ? null : new Dictionary<string, object?> { [key] = length };
            }
            case "number": {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                    double.IsNaN(number) || double.IsInfinity(number)) {
                    return null;
                }

                if (property == "opacity" && (number < 0 || number > 1)) {
                    return null;
                }

                return new Dictionary<string, object?> { [key] = number };
            }
            case "flex": {
                double? flex = ParseFlexShorthand(value);
                return flex is null ? null : new Dictionary<string, object?> { [key] = flex.Value };
            }
            case "keyword": {
                if (def.Values is not null && !def.Values.Contains(lower)) {
                    return null;
                }

                return new Dictionary<string, object?> { [key] = lower };
            }
            case "font-weight": {
                if (lower == "bold") {
                    return new Dictionary<string, object?> { [key] = "bold" };
                }

                if (lower == "normal") {
                    return new Dictionary<string, object?> { [key] = "normal" };
                }

                if (double.TryParse(lower, NumberStyles.Float, CultureInfo.InvariantCulture, out double weight) &&
                    weight >= 1 && weight <= 1000) {
                    return new Dictionary<string, object?> { [key] = weight >= 600 ? "bold" : "normal" };
                }

                return null;
            }
            case "radius": {
                if (lower == "inherit") {
                    return new Dictionary<string, object?> { ["radiusInherit"] = true };
                }

                double? radius = ParseLength(value, root);
                return radius is null || radius < 0
                    ? null
                    : new Dictionary<string, object?> { [key] = radius.Value };
            }
            case "border": {
                return ParseBorder(value, root);
            }
            case "box": {
                double[]? box = ParseBoxShorthand(value, root);
                return box is null ? null : new Dictionary<string, object?> { [key] = box };
            }
            case "box-side": {
                double? length = ParseLength(value, root);
                if (length is null) {
                    return null;
                }

                int index = def.Side switch {
                    "left" => 0,
                    "top" => 1,
                    "right" => 2,
                    _ => 3
                };
                var box = new double[4];
                box[index] = length.Value;
                return new Dictionary<string, object?> { [key] = box };
            }
            case "box-length": {
                var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 1 || parts.Length > 4) {
                    return null;
                }

                var values = new LengthValue[parts.Length];
                for (int i = 0; i < parts.Length; i++) {
                    LengthValue? parsed = ParseLengthOrPercent(parts[i], root);
                    if (parsed is null) {
                        return null;
                    }

                    values[i] = parsed;
                }

                LengthValue top, right, bottom, left;
                switch (values.Length) {
                    case 1:
                        top = right = bottom = left = values[0];
                        break;
                    case 2:
                        top = bottom = values[0];
                        right = left = values[1];
                        break;
                    case 3:
                        top = values[0];
                        right = left = values[1];
                        bottom = values[2];
                        break;
                    default:
                        top = values[0];
                        right = values[1];
                        bottom = values[2];
                        left = values[3];
                        break;
                }

                return new Dictionary<string, object?> {
                    ["top"] = top,
                    ["right"] = right,
                    ["bottom"] = bottom,
                    ["left"] = left
                };
            }
            case "shadow-list": {
                List<BoxShadowValue>? list = ParseShadowList(value, root);
                return list is null ? null : new Dictionary<string, object?> { [key] = list };
            }
            case "transform": {
                TransformValue? transform = ParseTransform(value, root);
                return transform is null ? null : new Dictionary<string, object?> { [key] = transform };
            }
            case "filter": {
                double? brightness = ParseFilter(value);
                return brightness is null ? null : new Dictionary<string, object?> { ["brightness"] = brightness.Value };
            }
            case "time": {
                double? ms = ParseTimeMs(value);
                return ms is null ? null : new Dictionary<string, object?> { [key] = ms.Value };
            }
            case "content": {
                string trimmed = value.Trim();
                bool present;
                if (trimmed == "\"\"" || trimmed == "''") {
                    present = true;
                } else if (lower == "none" || lower == "normal") {
                    present = false;
                } else {
                    return null;
                }

                return new Dictionary<string, object?> { ["contentPresent"] = present };
            }
            case "transition-list": {
                var transitions = ParseTransitionList(value);
                return transitions is null ? null : new Dictionary<string, object?> { ["transitions"] = transitions };
            }
            case "animation": {
                AnimationShorthandValue? animation = ParseAnimationShorthand(value);
                return animation is null ? null : new Dictionary<string, object?> { ["animation"] = animation };
            }
            default:
                return null;
        }
    }

    private static double[]? ParseBoxShorthand(string value, double root)
    {
        string[] parts = value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 1 || parts.Length > 4) {
            return null;
        }

        var nums = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++) {
            double? n = ParseLength(parts[i], root);
            if (n is null) {
                return null;
            }

            nums[i] = n.Value;
        }

        double top, right, bottom, left;
        switch (nums.Length) {
            case 1:
                top = right = bottom = left = nums[0];
            break;
            case 2:
                top = bottom = nums[0];
                right = left = nums[1];
            break;
            case 3:
                top = nums[0];
                right = left = nums[1];
                bottom = nums[2];
            break;
            default:
                top = nums[0];
                right = nums[1];
                bottom = nums[2];
                left = nums[3];
            break;
        }

        return [left, top, right, bottom];
    }

    private static uint? ParseTailwindColor(string token, Metadata meta)
    {
        if (token.StartsWith('[') && token.EndsWith(']')) {
            return ParseColor(token.Substring(1, token.Length - 2));
        }

        if (token == "current") {
            return null;
        }

        var m = Regex.Match(token, @"^([a-z]+)(?:-(\d{2,3}))?$");
        if (m.Success && Palette.TryGetValue(m.Groups[1].Value, out var palette)) {
            int shade = m.Groups[2].Success
                ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)
                : 0;

            if (palette.TryGetValue(shade, out uint value)) {
                return value;
            }
        }

        return ParseColor(token);
    }

    public static Dictionary<string, object?>? ResolveTailwindClass(string className, Metadata meta)
    {
        double unit = meta.Styles.Tailwind.SpacingUnit;
        double root = meta.Styles.Tailwind.RootFontSize;

        double? Scale(string token)
        {
            if (token.StartsWith('[') && token.EndsWith(']')) {
                return ParseLength(token.Substring(1, token.Length - 2), root);
            }

            if (Regex.IsMatch(token, @"^\d+(?:\.\d+)?$")) {
                return double.Parse(token, CultureInfo.InvariantCulture) * unit;
            }

            if (token == "px") {
                return 1;
            }

            if (token == "0") {
                return 0;
            }

            return null;
        }

        switch (className) {
            case "overflow-auto" or "overflow-scroll" or "overflow-hidden" or "overflow-visible":
                return new Dictionary<string, object?> { ["overflow"] = className[9..] };
            case "overflow-x-auto" or "overflow-x-scroll" or "overflow-x-hidden" or "overflow-x-visible":
                return new Dictionary<string, object?> { ["overflowX"] = className[11..] };
            case "overflow-y-auto" or "overflow-y-scroll" or "overflow-y-hidden" or "overflow-y-visible":
                return new Dictionary<string, object?> { ["overflowY"] = className[11..] };
            case "flex": return new Dictionary<string, object?> { ["display"] = "flex", ["direction"] = "row" };
            case "flex-col": return new Dictionary<string, object?> { ["display"] = "flex", ["direction"] = "column" };
            case "flex-row": return new Dictionary<string, object?> { ["display"] = "flex", ["direction"] = "row" };
            case "block": return new Dictionary<string, object?> { ["display"] = "block" };
            case "hidden": return new Dictionary<string, object?> { ["display"] = "none" };
            case "flex-1":
            case "flex-auto":
                return new Dictionary<string, object?> { ["flex"] = 1.0 };
            case "flex-none": return new Dictionary<string, object?> { ["flex"] = 0.0 };
            case "items-center": return new Dictionary<string, object?> { ["alignItems"] = "center" };
            case "items-start": return new Dictionary<string, object?> { ["alignItems"] = "flex-start" };
            case "items-end": return new Dictionary<string, object?> { ["alignItems"] = "flex-end" };
            case "items-stretch": return new Dictionary<string, object?> { ["alignItems"] = "stretch" };
            case "pointer-events-none" or "pointer-events-auto":
                return new Dictionary<string, object?> { ["pointerEvents"] = className[15..] };
            case "text-center": return new Dictionary<string, object?> { ["textAlign"] = "center" };
            case "text-left": return new Dictionary<string, object?> { ["textAlign"] = "left" };
            case "text-right": return new Dictionary<string, object?> { ["textAlign"] = "right" };
            case "justify-center": return new Dictionary<string, object?> { ["justifyContent"] = "center" };
            case "justify-start": return new Dictionary<string, object?> { ["justifyContent"] = "flex-start" };
            case "justify-end": return new Dictionary<string, object?> { ["justifyContent"] = "flex-end" };
            case "justify-between": return new Dictionary<string, object?> { ["justifyContent"] = "space-between" };
        }

        Match m;
        if ((m = Regex.Match(className, @"^gap-(.+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null ? null : new Dictionary<string, object?> { ["gap"] = n.Value };
        }

        if ((m = Regex.Match(className, @"^p-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["padding"] = new[] { n.Value, n.Value, n.Value, n.Value } };
        }

        if ((m = Regex.Match(className, @"^px-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["padding"] = new[] { n.Value, 0.0, n.Value, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^py-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["padding"] = new[] { 0.0, n.Value, 0.0, n.Value } };
        }

        if ((m = Regex.Match(className, @"^pt-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["padding"] = new[] { 0.0, n.Value, 0.0, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^pr-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["padding"] = new[] { 0.0, 0.0, n.Value, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^pb-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["padding"] = new[] { 0.0, 0.0, 0.0, n.Value } };
        }

        if ((m = Regex.Match(className, @"^pl-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["padding"] = new[] { n.Value, 0.0, 0.0, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^m-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["margin"] = new[] { n.Value, n.Value, n.Value, n.Value } };
        }

        if ((m = Regex.Match(className, @"^mx-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["margin"] = new[] { n.Value, 0.0, n.Value, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^my-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null
                ? null
                : new Dictionary<string, object?> { ["margin"] = new[] { 0.0, n.Value, 0.0, n.Value } };
        }

        if ((m = Regex.Match(className, @"^mt-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null ? null : new Dictionary<string, object?> { ["margin"] = new[] { 0.0, n.Value, 0.0, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^ml-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null ? null : new Dictionary<string, object?> { ["margin"] = new[] { n.Value, 0.0, 0.0, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^mr-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null ? null : new Dictionary<string, object?> { ["margin"] = new[] { 0.0, 0.0, n.Value, 0.0 } };
        }

        if ((m = Regex.Match(className, @"^mb-([^-]+)$")).Success) {
            double? n = Scale(m.Groups[1].Value);
            return n is null ? null : new Dictionary<string, object?> { ["margin"] = new[] { 0.0, 0.0, 0.0, n.Value } };
        }

        if ((m = Regex.Match(className, @"^w-(.+)$")).Success) {
            string token = m.Groups[1].Value;
            if (token == "full") {
                return null;
            }

            double? n = Scale(token);
            return n is null ? null : new Dictionary<string, object?> { ["width"] = n.Value };
        }

        if ((m = Regex.Match(className, @"^h-(.+)$")).Success) {
            string token = m.Groups[1].Value;
            if (token == "full") {
                return null;
            }

            double? n = Scale(token);
            return n is null ? null : new Dictionary<string, object?> { ["height"] = n.Value };
        }

        if (className == "rounded") {
            return new Dictionary<string, object?> { ["radius"] = RadiusScale[""] };
        }

        if ((m = Regex.Match(className, @"^rounded-(.+)$")).Success) {
            string token = m.Groups[1].Value;
            if (token.StartsWith('[') && token.EndsWith(']')) {
                double? n = ParseLength(token.Substring(1, token.Length - 2), root);
                return n is null ? null : new Dictionary<string, object?> { ["radius"] = n.Value };
            }

            if (RadiusScale.TryGetValue(token, out double radius)) {
                return new Dictionary<string, object?> { ["radius"] = radius };
            }

            return null;
        }

        if ((m = Regex.Match(className, @"^text-(.+)$")).Success) {
            string token = m.Groups[1].Value;
            if (FontSizeScale.TryGetValue(token, out double fontSize)) {
                return new Dictionary<string, object?> { ["fontSize"] = fontSize };
            }

            if (token.StartsWith('[') && token.EndsWith(']')) {
                double? n = ParseLength(token.Substring(1, token.Length - 2), root);
                if (n is not null) {
                    return new Dictionary<string, object?> { ["fontSize"] = n.Value };
                }
            }

            uint? c = ParseTailwindColor(token, meta);
            return c is null ? null : new Dictionary<string, object?> { ["color"] = c.Value };
        }

        if ((m = Regex.Match(className, @"^bg-(.+)$")).Success) {
            uint? c = ParseTailwindColor(m.Groups[1].Value, meta);
            return c is null ? null : new Dictionary<string, object?> { ["background"] = c.Value };
        }

        return null;
    }

    private static int StyleCategoryPriority(string key)
    {
        int idx = Array.IndexOf(TailwindCategoryOrder, key);
        return idx < 0 ? 1000 : idx;
    }

    private static int? BoxMaskForUtility(string className)
    {
        if (Regex.IsMatch(className, @"^p-") || Regex.IsMatch(className, @"^m-")) {
            return 0b1111;
        }

        if (Regex.IsMatch(className, @"^px-") || Regex.IsMatch(className, @"^mx-")) {
            return 0b0101;
        }

        if (Regex.IsMatch(className, @"^py-") || Regex.IsMatch(className, @"^my-")) {
            return 0b1010;
        }

        if (Regex.IsMatch(className, @"^pt-") || Regex.IsMatch(className, @"^mt-")) {
            return 0b0010;
        }

        if (Regex.IsMatch(className, @"^pr-") || Regex.IsMatch(className, @"^mr-")) {
            return 0b0100;
        }

        if (Regex.IsMatch(className, @"^pb-") || Regex.IsMatch(className, @"^mb-")) {
            return 0b1000;
        }

        if (Regex.IsMatch(className, @"^pl-") || Regex.IsMatch(className, @"^ml-")) {
            return 0b0001;
        }

        return null;
    }

    private static int? BoxMaskForCssProperty(string property)
    {
        return property switch {
            "padding" or "margin" => 0b1111,
            "padding-left" or "margin-left" => 0b0001,
            "padding-top" or "margin-top" => 0b0010,
            "padding-right" or "margin-right" => 0b0100,
            "padding-bottom" or "margin-bottom" => 0b1000,
            _ => null
        };
    }

    public static ResolvedClassesResult ResolveClasses(
        List<string> staticClasses,
        List<(string Key, Expr When)> dynamicClasses,
        List<CssRule> scopedRules,
        Metadata meta,
        Dictionary<string, List<KeyframeBlock>>? keyframes = null
    )
    {
        var known = new Dictionary<string, Dictionary<string, Entry>>();

        void AddDecl(string className, string key, object? value, int priority, int? mask)
        {
            // 简写与分轴声明在同一层叠规则下比较，避免低优先级的单轴类盖过 scoped 简写。
            if (key == "overflow") {
                AddDecl(className, "overflowX", value, priority, mask);
                AddDecl(className, "overflowY", value, priority, mask);
            }

            if (!known.TryGetValue(className, out var map)) {
                map = new Dictionary<string, Entry>();
                known[className] = map;
            }

            if (map.TryGetValue(key, out var prev) && priority < prev.Priority) {
                return;
            }

            if ((key == "padding" || key == "margin") && value is double[] incoming && prev is not null &&
                prev.Value is double[] prevValue) {
                int incomingMask = mask ?? 0b1111;
                var merged = (double[])prevValue.Clone();
                for (var i = 0; i < 4; i++) {
                    if ((incomingMask & (1 << i)) != 0) {
                        merged[i] = incoming[i];
                    }
                }

                map[key] = new Entry {
                    Value = merged,
                    Priority = Math.Max(priority, prev.Priority),
                    Mask = (prev.Mask ?? 0b1111) | incomingMask
                };

                return;
            }

            map[key] = new Entry { Value = value, Priority = priority, Mask = mask };
        }

        var allClasses = new List<string>();
        var allSeen = new HashSet<string>();
        foreach (string cls in staticClasses) {
            if (allSeen.Add(cls)) {
                allClasses.Add(cls);
            }
        }

        foreach (var dyn in dynamicClasses) {
            if (allSeen.Add(dyn.Key)) {
                allClasses.Add(dyn.Key);
            }
        }

        // 颜色媒体查询和 dark: 复用动态样式的层叠、条件组合和订阅路径。
        var variants = new List<(string Key, Expr When)>();
        void AddScheme(string cls, string key, bool dark)
        {
            Expr when = new DarkSchemeExpr { Type = TsType.Boolean() };
            if (!dark) when = new UnaryExpr { Op = "!", Arg = when, Type = TsType.Boolean() };
            if (staticClasses.Contains(cls)) {
                variants.Add((key, when));
                return;
            }
            foreach (var dyn in dynamicClasses.Where(d => d.Key == cls)) {
                variants.Add((key, new BinaryExpr {
                    Left = dyn.When, Op = "&&", Right = when, Type = TsType.Boolean()
                }));
            }
        }

        foreach (string cls in allClasses) {
            bool dark = cls.StartsWith("dark:", StringComparison.Ordinal);
            var tw = ResolveTailwindClass(dark ? cls[5..] : cls, meta);
            if (dark && tw is not null) {
                if (tw.Keys.Any(k => k is not ("background" or "color"))) continue;
                known.TryAdd(cls, new());
                AddScheme(cls, "$" + cls, true);
            }
            if (tw is null) {
                continue;
            }

            foreach ((string key, object? value) in tw) {
                if (value is null) {
                    continue;
                }

                int priority = 100 + StyleCategoryPriority(key) * 10;
                int? mask = key is "padding" or "margin" ? BoxMaskForUtility(cls) : null;
                if (known.TryGetValue(cls, out var existingMap) &&
                    existingMap.TryGetValue(key, out var existing) &&
                    existing.Priority > priority) {
                    continue;
                }

                AddDecl(dark ? "$" + cls : cls, key, value, dark ? priority + 1 : priority, mask);
            }
        }

        for (var index = 0; index < scopedRules.Count; index++) {
            var rule = scopedRules[index];
            if (!known.ContainsKey(rule.ClassName)) {
                known[rule.ClassName] = new Dictionary<string, Entry>();
            }

            if (rule.State != "normal" || rule.Pseudo.Length > 0 || rule.ReducedMotion) {
                continue;
            }

            string target = rule.ClassName;
            if (rule.DarkScheme is { } dark) {
                if (!allSeen.Contains(rule.ClassName)) continue;
                target = $"$scheme{index}";
                known.TryAdd(target, new());
                AddScheme(rule.ClassName, target, dark);
            }
            foreach (var decl in rule.Declarations) {
                var patch = DeclarationToStyle(decl.Property, decl.Value, meta);
                if (patch is null) {
                    continue;
                }

                foreach ((string key, object? value) in patch) {
                    if (value is null) {
                        continue;
                    }

                    AddDecl(
                        target,
                        key,
                        value,
                        10000 + index * 10,
                        key is "padding" or "margin" ? BoxMaskForCssProperty(decl.Property) : null
                    );
                }
            }
        }

        var baseValues = new Dictionary<string, object?>();
        var basePriority = new Dictionary<string, int>();
        var unknown = new HashSet<string>();
        var unknownOrder = new List<string>();

        void MarkUnknown(string name)
        {
            if (unknown.Add(name)) {
                unknownOrder.Add(name);
            }
        }

        foreach (string cls in staticClasses) {
            if (!known.TryGetValue(cls, out var map)) {
                MarkUnknown(cls);
                continue;
            }

            foreach ((string key, var entry) in map) {
                if (basePriority.TryGetValue(key, out int prev) && entry.Priority < prev) {
                    continue;
                }

                if ((key == "padding" || key == "margin") && entry.Value is double[] incoming) {
                    double[] merged = baseValues.TryGetValue(key, out object? currentObj) &&
                                      currentObj is double[] current
                        ? (double[])current.Clone()
                        : new double[4];

                    int mask = entry.Mask ?? 0b1111;
                    for (var i = 0; i < 4; i++) {
                        if ((mask & (1 << i)) != 0) {
                            merged[i] = incoming[i];
                        }
                    }

                    baseValues[key] = merged;
                } else {
                    baseValues[key] = entry.Value;
                }

                basePriority[key] = entry.Priority;
            }
        }

        var dynamic = new Dictionary<string, List<DynamicStyleRule>>();
        foreach (var dyn in dynamicClasses.Concat(variants)) {
            if (!known.TryGetValue(dyn.Key, out var map)) {
                MarkUnknown(dyn.Key);
                continue;
            }

            if (dyn.When is LiteralExpr lit && !Truthy(lit.Value)) {
                continue;
            }

            foreach ((string key, var entry) in map) {
                int basePrio = basePriority.TryGetValue(key, out int p) ? p : -1;
                if (entry.Priority < basePrio) {
                    continue;
                }

                object? value = entry.Value;
                if ((key == "padding" || key == "margin") && entry.Value is double[] incoming) {
                    double[] merged = baseValues.TryGetValue(key, out object? currentObj) &&
                                      currentObj is double[] current
                        ? (double[])current.Clone()
                        : new double[4];

                    int mask = entry.Mask ?? 0b1111;
                    for (var i = 0; i < 4; i++) {
                        if ((mask & (1 << i)) != 0) {
                            merged[i] = incoming[i];
                        }
                    }

                    value = merged;
                }

                if (dyn.When is LiteralExpr) {
                    // 恒真分支可折叠为基值，同时清除其之前被覆盖的低优先级条件。
                    baseValues[key] = value;
                    basePriority[key] = entry.Priority;
                    if (dynamic.TryGetValue(key, out var previous)) {
                        previous.RemoveAll(rule => rule.Priority <= entry.Priority);
                        if (previous.Count == 0) {
                            dynamic.Remove(key);
                        }
                    }

                    continue;
                }

                if (!dynamic.TryGetValue(key, out var list)) {
                    list = new List<DynamicStyleRule>();
                    dynamic[key] = list;
                }

                list.Add(new DynamicStyleRule { When = dyn.When, Value = value, Priority = entry.Priority });
            }
        }

        foreach (string key in dynamic.Keys.ToList()) {
            // OrderBy 稳定排序。同级条件都要保留，运行时由最后一个命中的条件覆盖。
            dynamic[key] = dynamic[key].OrderBy(r => r.Priority).ToList();
        }

        var style = new ResolvedStyle {
            Base = ToStyleValues(baseValues),
            Dynamic = dynamic,
            Classes = new List<string>(staticClasses),
            DynamicClasses = dynamicClasses.Select(d => d.Key).ToList()
        };

        ResolveRichStyles(style, staticClasses, scopedRules, meta, keyframes);
        return new ResolvedClassesResult { Style = style, UnknownClasses = unknownOrder };
    }

    private static void ApplyDeclarationPatch(
        StyleValues target,
        Dictionary<string, object?> patch,
        DecorationStyleValue? decoration,
        Dictionary<string, TransitionValue>? transitionTarget,
        bool applyTransitions
    )
    {
        foreach ((string key, object? value) in patch) {
            if (value is null) {
                continue;
            }

            if (key == "contentPresent" && decoration is not null) {
                decoration.Present = value is bool present && present;
                continue;
            }

            if (key == "radiusInherit" && decoration is not null) {
                decoration.InheritRadius = true;
                continue;
            }

            if (key == "transitions") {
                if (applyTransitions && value is Dictionary<string, TransitionValue> transitions &&
                    transitionTarget is not null) {
                    foreach ((string property, TransitionValue timing) in transitions) {
                        transitionTarget[property] = timing;
                    }
                }

                continue;
            }

            SetStyleValue(target, key, value);
        }
    }

    private static void ResolveRichStyles(
        ResolvedStyle style,
        List<string> staticClasses,
        List<CssRule> scopedRules,
        Metadata meta,
        Dictionary<string, List<KeyframeBlock>>? keyframes
    )
    {
        var classSet = new HashSet<string>(staticClasses, StringComparer.Ordinal);
        foreach (var rule in scopedRules) {
            if (rule.DarkScheme is not null || !classSet.Contains(rule.ClassName)) {
                continue;
            }

            if (rule.ReducedMotion) {
                foreach (var decl in rule.Declarations) {
                    string value = decl.Value.Trim().ToLowerInvariant();
                    if (decl.Property == "animation" && value == "none") {
                        style.ReducedMotionDisableAnimation = true;
                    } else if (decl.Property == "transition" && value == "none") {
                        style.ReducedMotionDisableTransition = true;
                    }
                }

                continue;
            }

            if (rule.Pseudo is "before" or "after") {
                var decoration = rule.Pseudo == "before"
                    ? style.Before ??= new DecorationStyleValue()
                    : style.After ??= new DecorationStyleValue();
                var layer = rule.State == "normal"
                    ? decoration.Base
                    : decoration.States.TryGetValue(rule.State, out var existing)
                        ? existing
                        : decoration.States[rule.State] = new StyleValues();

                foreach (var decl in rule.Declarations) {
                    var patch = DeclarationToStyle(decl.Property, decl.Value, meta);
                    if (patch is null) {
                        continue;
                    }

                    ApplyDeclarationPatch(
                        layer,
                        patch,
                        decoration,
                        decoration.Transitions,
                        rule.State == "normal"
                    );
                }

                continue;
            }

            if (rule.State == "normal") {
                continue;
            }

            var stateStyle = style.States.TryGetValue(rule.State, out var current)
                ? current
                : style.States[rule.State] = new StyleValues();
            foreach (var decl in rule.Declarations) {
                var patch = DeclarationToStyle(decl.Property, decl.Value, meta);
                if (patch is null) {
                    continue;
                }

                ApplyDeclarationPatch(stateStyle, patch, null, null, false);
            }
        }

        if (style.Base.Transitions is not null) {
            foreach ((string property, TransitionValue timing) in style.Base.Transitions) {
                style.Transitions[property] = timing;
            }
        }

        if (style.Base.Animation is not null && style.Base.Animation.Name != "none" &&
            keyframes is not null && keyframes.TryGetValue(style.Base.Animation.Name, out var blocks)) {
            var frames = new List<KeyframeValue>();
            foreach (var block in blocks) {
                var frameStyle = new StyleValues();
                foreach (var decl in block.Declarations) {
                    var patch = DeclarationToStyle(decl.Property, decl.Value, meta);
                    if (patch is null) {
                        continue;
                    }

                    ApplyDeclarationPatch(frameStyle, patch, null, null, false);
                }

                foreach (double offset in block.Offsets) {
                    frames.Add(new KeyframeValue {
                        Offset = offset,
                        Style = frameStyle.Clone()
                    });
                }
            }

            frames.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            var shorthand = style.Base.Animation;
            style.Animations.Add(new AnimationValue {
                Name = shorthand.Name,
                DurationMs = shorthand.DurationMs,
                DelayMs = shorthand.DelayMs,
                X1 = shorthand.X1,
                Y1 = shorthand.Y1,
                X2 = shorthand.X2,
                Y2 = shorthand.Y2,
                Iterations = shorthand.Iterations,
                Frames = frames
            });
        }
    }

    private static bool Truthy(object? value)
    {
        return value switch {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            double d => d != 0 && !double.IsNaN(d),
            int i => i != 0,
            uint u => u != 0,
            _ => true
        };
    }

    public static StyleValues ToStyleValues(Dictionary<string, object?> values)
    {
        var style = new StyleValues();
        foreach ((string key, object? value) in values) {
            if (value is null) {
                continue;
            }

            SetStyleValue(style, key, value);
        }

        return style;
    }

    public static void SetStyleValue(StyleValues style, string key, object value)
    {
        switch (key) {
            case "background": style.Background = ToUInt(value); break;
            case "gradient": if (value is LinearGradientValue gradient) style.Gradient = gradient; break;
            case "color": style.Color = ToUInt(value); break;
            case "fontSize": style.FontSize = ToDouble(value); break;
            case "fontWeight": style.FontWeight = value.ToString(); break;
            case "letterSpacing": style.LetterSpacing = ToDouble(value); break;
            case "gap": style.Gap = ToDouble(value); break;
            case "padding": style.Padding = ToDoubleArray(value); break;
            case "margin": style.Margin = ToDoubleArray(value); break;
            case "width": style.Width = ToDouble(value); break;
            case "widthLength": if (value is LengthValue widthLength) style.WidthLength = widthLength; break;
            case "height": style.Height = ToDouble(value); break;
            case "heightLength": if (value is LengthValue heightLength) style.HeightLength = heightLength; break;
            case "minWidth": style.MinWidth = ToDouble(value); break;
            case "maxWidth": style.MaxWidth = ToDouble(value); break;
            case "minHeight": style.MinHeight = ToDouble(value); break;
            case "maxHeight": style.MaxHeight = ToDouble(value); break;
            case "radius": style.Radius = ToDouble(value); break;
            case "radiusInherit": style.RadiusInherit = value is bool inherit && inherit; break;
            case "display": style.Display = value.ToString(); break;
            case "direction": style.Direction = value.ToString(); break;
            case "alignItems": style.AlignItems = value.ToString(); break;
            case "pointerEvents": style.PointerEvents = value.ToString(); break;
            case "textAlign": style.TextAlign = value.ToString(); break;
            case "justifyContent": style.JustifyContent = value.ToString(); break;
            case "flex": style.Flex = ToDouble(value); break;
            case "position": style.Position = value.ToString(); break;
            case "overflow": style.Overflow = value.ToString(); break;
            case "overflowX": style.OverflowX = value.ToString(); break;
            case "overflowY": style.OverflowY = value.ToString(); break;
            case "cursor": style.Cursor = value.ToString(); break;
            case "borderWidth": style.BorderWidth = ToDouble(value); break;
            case "borderColor": style.BorderColor = ToUInt(value); break;
            case "boxShadows": if (value is List<BoxShadowValue> shadows) style.BoxShadows = shadows; break;
            case "transform": if (value is TransformValue transform) style.Transform = transform; break;
            case "brightness": style.Brightness = ToDouble(value); break;
            case "opacity": style.Opacity = ToDouble(value); break;
            case "left": if (value is LengthValue left) style.LeftValue = left; break;
            case "right": if (value is LengthValue right) style.RightValue = right; break;
            case "top": if (value is LengthValue top) style.TopValue = top; break;
            case "bottom": if (value is LengthValue bottom) style.BottomValue = bottom; break;
            case "transitions":
                if (value is Dictionary<string, TransitionValue> transitions) {
                    style.Transitions ??= new Dictionary<string, TransitionValue>();
                    foreach ((string property, TransitionValue timing) in transitions) {
                        style.Transitions[property] = timing;
                    }
                }

                break;
            case "animation":
                if (value is AnimationShorthandValue animation) style.Animation = animation;
                break;
            case "animationPlayState": style.AnimationPlayState = value.ToString(); break;
            case "transitionDurationMs": style.TransitionDurationMs = ToDouble(value); break;
            case "transitionDelayMs": style.TransitionDelayMs = ToDouble(value); break;
            case "contentPresent": style.ContentPresent = value is bool present && present; break;
        }
    }

    private static uint ToUInt(object value)
    {
        return value switch {
            uint u => u,
            int i => unchecked((uint)i),
            long l => unchecked((uint)l),
            double d => unchecked((uint)d),
            _ => 0
        };
    }

    private static double ToDouble(object value)
    {
        return value switch {
            double d => d,
            int i => i,
            uint u => u,
            long l => l,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => d,
            _ => 0
        };
    }

    private static double[] ToDoubleArray(object value)
    {
        if (value is double[] arr) {
            return arr;
        }

        if (value is IEnumerable list) {
            var result = new List<double>();
            foreach (object? item in list) {
                if (item is not null) {
                    result.Add(ToDouble(item));
                }
            }

            return result.ToArray();
        }

        return [ToDouble(value), ToDouble(value), ToDouble(value), ToDouble(value)];
    }

    public static string FormatColor(uint argb)
    {
        uint a = (argb >> 24) & 0xff;
        uint r = (argb >> 16) & 0xff;
        uint g = (argb >> 8) & 0xff;
        uint b = argb & 0xff;
        var hex = $"{r:x2}{g:x2}{b:x2}";
        return a == 0xff ? $"#{hex}" : $"#{hex}{a:x2}";
    }

    private sealed class Entry {
        public int? Mask;
        public int Priority;
        public object? Value;
    }

    public sealed class ResolvedClassesResult {
        public ResolvedStyle Style = new();
        public List<string> UnknownClasses = new();
    }
}
