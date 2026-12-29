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
}

public static class Styles {
    private static readonly string[] TailwindCategoryOrder = [
        "display", "direction", "alignItems", "justifyContent", "flex", "gap", "padding",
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

    public static List<CssRule> ParseScopedCss(
        string css,
        int startOffset,
        SourceMap fullSource,
        Metadata meta,
        DiagnosticBag diagnostics
    )
    {
        var rules = new List<CssRule>();

        void Report(int offset, int endOffset, string message, string? suggestion = null)
        {
            var start = fullSource.LineColumn(offset);
            var end = fullSource.LineColumn(endOffset);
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

        var i = 0;
        var order = 0;
        while (i < css.Length) {
            while (i < css.Length) {
                if (char.IsWhiteSpace(css[i])) {
                    i++;
                } else if (i + 1 < css.Length && css[i] == '/' && css[i + 1] == '*') {
                    int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? css.Length : end + 2;
                } else {
                    break;
                }
            }

            if (i >= css.Length) {
                break;
            }

            int ruleStart = i;
            int brace = css.IndexOf('{', i);
            if (brace < 0) {
                Report(startOffset + i, startOffset + css.Length, "CSS 规则缺少 { ... }");
                break;
            }

            string selectorText = css.Substring(i, brace - i).Trim();
            int close = css.IndexOf('}', brace + 1);
            if (close < 0) {
                Report(startOffset + i, startOffset + css.Length, "CSS 规则缺少右花括号");
                break;
            }

            string bodyText = css.Substring(brace + 1, close - brace - 1);
            if (selectorText.StartsWith('@')) {
                Report(
                    startOffset + i,
                    startOffset + brace,
                    $"暂不支持 CSS at-rule {selectorText}",
                    "请在构建工具中处理或拆分为单类选择器"
                );
            } else {
                string[] selectors = selectorText.Split(',').Select(s => s.Trim()).ToArray();
                var classes = new List<string>();
                var valid = true;
                foreach (string selector in selectors) {
                    var m = Regex.Match(selector, @"^\.([A-Za-z_][A-Za-z0-9_-]*)$");
                    if (!m.Success) {
                        valid = false;
                        Report(
                            startOffset + i,
                            startOffset + brace,
                            $"暂不支持选择器 \"{selector}\"",
                            "首版只支持单类选择器，例如 .title { color: #172033; }"
                        );

                        break;
                    }

                    classes.Add(m.Groups[1].Value);
                }

                var declarations = ParseDeclarations(
                    bodyText,
                    brace + 1,
                    startOffset,
                    meta,
                    Report
                );

                if (valid) {
                    foreach (string className in classes) {
                        rules.Add(new CssRule {
                            ClassName = className,
                            Declarations = declarations,
                            Order = order++,
                            Offset = startOffset + ruleStart
                        });
                    }
                }
            }

            i = close + 1;
        }

        return rules;
    }

    private static List<CssDecl> ParseDeclarations(
        string body,
        int bodyStart,
        int cssStart,
        Metadata meta,
        Action<int, int, string, string?> report
    )
    {
        var decls = new List<CssDecl>();
        var i = 0;
        while (i < body.Length) {
            while (i < body.Length && (char.IsWhiteSpace(body[i]) || body[i] == ';')) {
                i++;
            }

            if (i >= body.Length) {
                break;
            }

            int declStart = i;
            int colon = body.IndexOf(':', i);
            if (colon < 0) {
                report(cssStart + bodyStart + i, cssStart + bodyStart + body.Length, "CSS 声明缺少冒号", null);
                break;
            }

            string property = body.Substring(i, colon - i).Trim().ToLowerInvariant();
            int end = body.IndexOf(';', colon + 1);
            if (end < 0) {
                end = body.Length;
            }

            string value = body.Substring(colon + 1, end - colon - 1).Trim();
            if (!meta.Styles.Properties.TryGetValue(property, out var metaProp)) {
                int loc = cssStart + bodyStart + declStart;
                report(
                    loc,
                    cssStart + bodyStart + end,
                    $"不支持的 CSS 属性 \"{property}\"",
                    "首版支持间距、尺寸、圆角、字号、颜色、横纵排列和对齐；可改用显式控件属性"
                );
            } else if (!ValidateCssValue(property, value, meta)) {
                int loc = cssStart + bodyStart + declStart;
                report(
                    loc,
                    cssStart + bodyStart + end,
                    $"CSS 属性 \"{property}\" 的值 \"{value}\" 无效或暂不支持",
                    "请使用 px / rem / calc() 乘法，或受支持的关键字"
                );
            } else {
                decls.Add(new CssDecl {
                    Property = property,
                    Value = value,
                    Offset = cssStart + bodyStart + declStart
                });
            }

            i = end + 1;
        }

        return decls;
    }

    private static bool ValidateCssValue(string property, string value, Metadata meta)
    {
        if (!meta.Styles.Properties.TryGetValue(property, out var def)) {
            return false;
        }

        return def.Type switch {
            "color" => ParseColor(value) is not null,
            "length" => ParseLength(value, meta.Styles.Tailwind.RootFontSize) is not null,
            "keyword" => def.Values is not null && def.Values.Contains(value.Trim().ToLowerInvariant()),
            "flex" => ParseFlexShorthand(value) is not null,
            _ => false
        };
    }

    public static Dictionary<string, object?>? DeclarationToStyle(string property, string rawValue, Metadata meta)
    {
        string value = rawValue.Trim();
        string lower = value.ToLowerInvariant();
        double root = meta.Styles.Tailwind.RootFontSize;

        double? Length()
        {
            return ParseLength(value, root);
        }

        switch (property) {
            case "background-color":
            case "background": {
                uint? c = ParseColor(value);
                if (c is null) {
                    return null;
                }

                return new Dictionary<string, object?> { ["background"] = c.Value };
            }
            case "color": {
                uint? c = ParseColor(value);
                if (c is null) {
                    return null;
                }

                return new Dictionary<string, object?> { ["color"] = c.Value };
            }
            case "font-size": {
                double? n = Length();
                if (n is null) {
                    return null;
                }

                return new Dictionary<string, object?> { ["fontSize"] = n.Value };
            }
            case "gap":
            case "row-gap":
            case "column-gap": {
                double? n = Length();
                if (n is null) {
                    return null;
                }

                return new Dictionary<string, object?> { ["gap"] = n.Value };
            }
            case "padding": {
                double[]? box = ParseBoxShorthand(value, root);
                if (box is null) {
                    return null;
                }

                return new Dictionary<string, object?> { ["padding"] = box };
            }
            case "padding-left":
            case "padding-right":
            case "padding-top":
            case "padding-bottom": {
                double? n = Length();
                if (n is null) {
                    return null;
                }

                int index = property switch {
                    "padding-left" => 0,
                    "padding-top" => 1,
                    "padding-right" => 2,
                    _ => 3
                };

                var box = new double[4];
                box[index] = n.Value;
                return new Dictionary<string, object?> { ["padding"] = box };
            }
            case "margin": {
                double[]? box = ParseBoxShorthand(value, root);
                if (box is null) {
                    return null;
                }

                return new Dictionary<string, object?> { ["margin"] = box };
            }
            case "margin-left":
            case "margin-right":
            case "margin-top":
            case "margin-bottom": {
                double? n = Length();
                if (n is null) {
                    return null;
                }

                int index = property switch {
                    "margin-left" => 0,
                    "margin-top" => 1,
                    "margin-right" => 2,
                    _ => 3
                };

                var box = new double[4];
                box[index] = n.Value;
                return new Dictionary<string, object?> { ["margin"] = box };
            }
            case "width":
            case "height":
            case "min-width":
            case "max-width":
            case "min-height":
            case "max-height": {
                double? n = Length();
                if (n is null || n < 0) {
                    return null;
                }

                string key = property switch {
                    "width" => "width",
                    "height" => "height",
                    "min-width" => "minWidth",
                    "max-width" => "maxWidth",
                    "min-height" => "minHeight",
                    _ => "maxHeight"
                };

                return new Dictionary<string, object?> { [key] = n.Value };
            }
            case "border-radius": {
                double? n = Length();
                if (n is null || n < 0) {
                    return null;
                }

                return new Dictionary<string, object?> { ["radius"] = n.Value };
            }
            case "display": {
                if (lower is not ("flex" or "block" or "none")) {
                    return null;
                }

                return new Dictionary<string, object?> { ["display"] = lower };
            }
            case "flex-direction": {
                if (lower is not ("row" or "column")) {
                    return null;
                }

                return new Dictionary<string, object?> { ["direction"] = lower };
            }
            case "align-items": {
                if (lower is not ("stretch" or "flex-start" or "center" or "flex-end")) {
                    return null;
                }

                return new Dictionary<string, object?> { ["alignItems"] = lower };
            }
            case "justify-content": {
                if (lower is not ("flex-start" or "center" or "flex-end" or "space-between")) {
                    return null;
                }

                return new Dictionary<string, object?> { ["justifyContent"] = lower };
            }
            case "flex": {
                double? n = ParseFlexShorthand(value);
                if (n is null) {
                    return null;
                }

                return new Dictionary<string, object?> { ["flex"] = n.Value };
            }
            case "font-weight": {
                if (lower == "bold") {
                    return new Dictionary<string, object?> { ["fontWeight"] = "bold" };
                }

                if (double.TryParse(lower, NumberStyles.Float, CultureInfo.InvariantCulture, out double weight)) {
                    return new Dictionary<string, object?> { ["fontWeight"] = weight >= 600 ? "bold" : "normal" };
                }

                if (lower == "normal") {
                    return new Dictionary<string, object?> { ["fontWeight"] = "normal" };
                }

                return null;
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
        Metadata meta
    )
    {
        var known = new Dictionary<string, Dictionary<string, Entry>>();

        void AddDecl(string className, string key, object? value, int priority, int? mask)
        {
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

        foreach (string cls in allClasses) {
            var tw = ResolveTailwindClass(cls, meta);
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

                AddDecl(cls, key, value, priority, mask);
            }
        }

        for (var index = 0; index < scopedRules.Count; index++) {
            var rule = scopedRules[index];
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
                        rule.ClassName,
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
        foreach (var dyn in dynamicClasses) {
            if (!known.TryGetValue(dyn.Key, out var map)) {
                MarkUnknown(dyn.Key);
                continue;
            }

            if (dyn.When is LiteralExpr lit) {
                if (Truthy(lit.Value)) {
                    foreach ((string key, var entry) in map) {
                        if (basePriority.TryGetValue(key, out int prev) && entry.Priority < prev) {
                            continue;
                        }

                        baseValues[key] = entry.Value;
                        basePriority[key] = entry.Priority;
                    }
                }

                continue;
            }

            foreach ((string key, var entry) in map) {
                int basePrio = basePriority.TryGetValue(key, out int p) ? p : -1;
                if (entry.Priority <= basePrio) {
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

                if (!dynamic.TryGetValue(key, out var list)) {
                    list = new List<DynamicStyleRule>();
                    dynamic[key] = list;
                }

                list.Add(new DynamicStyleRule { When = dyn.When, Value = value, Priority = entry.Priority });
            }
        }

        foreach (string key in dynamic.Keys.ToList()) {
            var list = dynamic[key];
            var sorted = list.OrderBy(r => r.Priority).ToList();
            var deduped = new List<DynamicStyleRule>();
            foreach (var rule in sorted) {
                if (deduped.Count > 0 && deduped[^1].Priority == rule.Priority) {
                    deduped[^1] = rule;
                } else {
                    deduped.Add(rule);
                }
            }

            dynamic[key] = deduped;
        }

        var style = new ResolvedStyle {
            Base = ToStyleValues(baseValues),
            Dynamic = dynamic,
            Classes = new List<string>(staticClasses),
            DynamicClasses = dynamicClasses.Select(d => d.Key).ToList()
        };

        return new ResolvedClassesResult { Style = style, UnknownClasses = unknownOrder };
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
            case "color": style.Color = ToUInt(value); break;
            case "fontSize": style.FontSize = ToDouble(value); break;
            case "gap": style.Gap = ToDouble(value); break;
            case "padding": style.Padding = ToDoubleArray(value); break;
            case "margin": style.Margin = ToDoubleArray(value); break;
            case "width": style.Width = ToDouble(value); break;
            case "height": style.Height = ToDouble(value); break;
            case "minWidth": style.MinWidth = ToDouble(value); break;
            case "maxWidth": style.MaxWidth = ToDouble(value); break;
            case "minHeight": style.MinHeight = ToDouble(value); break;
            case "maxHeight": style.MaxHeight = ToDouble(value); break;
            case "radius": style.Radius = ToDouble(value); break;
            case "display": style.Display = value.ToString(); break;
            case "direction": style.Direction = value.ToString(); break;
            case "alignItems": style.AlignItems = value.ToString(); break;
            case "justifyContent": style.JustifyContent = value.ToString(); break;
            case "flex": style.Flex = ToDouble(value); break;
            case "fontWeight": style.FontWeight = value.ToString(); break;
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
