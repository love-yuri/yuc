using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yuc.Ir;
using Yuc.Parsing;

namespace Yuc.Semantics;

public sealed class CompilerOptions {
    public int BuildNumber = 1;
    public Metadata? Metadata;
    public string? MetadataPath;
    public string Root = "";
    public bool Shorthand;
}

public sealed class CompileResult {
    public Dictionary<string, IrBlock> Blocks = new();
    public List<Diagnostic> Diagnostics = new();
    public UIIR Ir = new();
}

public sealed class ModuleNames {
    public string ClassName = "";
    public string ModuleName = "";
    public string Namespace = "";
}

public sealed class Compiler {
    private static readonly HashSet<string> CppKeywords = new(StringComparer.Ordinal) {
        "alignas", "alignof", "and", "and_eq", "asm", "auto", "bitand", "bitor", "bool", "break",
        "case", "catch", "char", "char8_t", "char16_t", "char32_t", "class", "compl", "concept",
        "const", "consteval", "constexpr", "constinit", "const_cast", "continue", "co_await",
        "co_return", "co_yield", "decltype", "default", "delete", "do", "double", "dynamic_cast",
        "else", "enum", "explicit", "export", "extern", "false", "float", "for", "friend", "goto",
        "if", "inline", "int", "long", "mutable", "namespace", "new", "noexcept", "not", "not_eq",
        "nullptr", "operator", "or", "or_eq", "private", "protected", "public", "register",
        "reinterpret_cast", "requires", "return", "short", "signed", "sizeof", "static",
        "static_assert", "static_cast", "struct", "switch", "template", "this", "thread_local",
        "throw", "true", "try", "typedef", "typeid", "typename", "union", "unsigned", "using",
        "virtual", "void", "volatile", "wchar_t", "while", "xor", "xor_eq"
    };

    private readonly DiagnosticBag _diags = new();
    private readonly Dictionary<string, IrBlock?> _loaded = new(StringComparer.Ordinal);
    private readonly List<string> _loadedKeys = new();
    private readonly List<string> _loading = new();
    private readonly Metadata _meta;
    private readonly CompilerOptions _options;

    public Compiler(CompilerOptions options)
    {
        _options = options;
        _meta = options.Metadata ??
                MetadataLoader.Load(options.MetadataPath, Environment.CurrentDirectory);
    }

    public List<Diagnostic> Diagnostics => _diags.Items;

    public Metadata GetMetadata()
    {
        return _meta;
    }

    public static string ToPosixPath(string path)
    {
        return path.Replace('\\', '/');
    }

    public static string RelativeId(string file, string root)
    {
        string rel = ToPosixPath(Path.GetRelativePath(root, file));
        if (rel == "." || string.IsNullOrEmpty(rel)) {
            return Path.GetFileName(file);
        }

        return rel;
    }

    public static ModuleNames ModuleNamesFor(string id)
    {
        string withoutExt = Regex.Replace(id, @"\.vue$", "", RegexOptions.IgnoreCase);
        var segments = withoutExt
            .Split('/')
            .Where(s => s.Length > 0)
            .Select(seg => {
                string clean = Regex.Replace(seg, "[^A-Za-z0-9_]", "_");
                if (clean.Length > 0 && char.IsAsciiDigit(clean[0])) {
                    clean = "_" + clean;
                }

                if (clean.Length == 0) {
                    clean = "component";
                }

                if (CppKeywords.Contains(clean)) {
                    clean += "_";
                }

                return clean;
            })
            .ToList();

        string moduleName = "yuri.views." + string.Join(".", segments);
        string ns = "yuri::views::" + string.Join("::", segments);
        string baseName = segments.Count > 0 ? segments[^1] : "Component";
        var parts = Regex.Split(baseName, "[_-]+")
            .Where(p => p.Length > 0)
            .Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1))
            .ToList();

        string className = parts.Count > 0 ? string.Concat(parts) : "Component";
        return new ModuleNames { ModuleName = moduleName, Namespace = ns, ClassName = className };
    }

    public IrBlock? CompileFile(string file)
    {
        string abs = Path.GetFullPath(file);
        if (_loaded.TryGetValue(abs, out var existing)) {
            return existing;
        }

        if (_loading.Contains(abs)) {
            string chain = string.Join(" -> ", _loading.Append(abs));
            _diags.Items.Add(new Diagnostic {
                File = abs,
                Line = 1,
                Column = 1,
                Severity = "error",
                Code = "IMPORT_CYCLE",
                Message = $"组件循环导入：{chain}",
                Suggestion = "拆分共享组件或通过回调/事件打破循环"
            });

            return null;
        }

        _loading.Add(abs);
        try {
            var block = LoadBlock(abs);
            _loaded[abs] = block;
            _loadedKeys.Add(abs);
            return block;
        } finally {
            _loading.RemoveAt(_loading.Count - 1);
        }
    }

    public CompileResult CompileEntry(string file)
    {
        var block = CompileFile(file);
        var blocksMap = new Dictionary<string, IrBlock>(StringComparer.Ordinal);
        foreach (string abs in _loadedKeys) {
            var b = _loaded[abs];
            if (b is not null) {
                blocksMap[b.Id] = b;
            }
        }

        var rootBlock = block ?? blocksMap.Values.FirstOrDefault();
        var ir = new UIIR {
            FormatVersion = 1,
            PreviewModules = _meta.Modules,
            Build = _options.BuildNumber,
            Root = rootBlock?.Id ?? "",
            Blocks = blocksMap
        };

        return new CompileResult {
            Ir = ir,
            Blocks = new Dictionary<string, IrBlock>(blocksMap, StringComparer.Ordinal),
            Diagnostics = _diags.Items
        };
    }

    public IrBlock? GetBlock(string absFile)
    {
        return _loaded.TryGetValue(Path.GetFullPath(absFile), out var block) ? block : null;
    }

    public List<IrBlock> GetAllBlocks()
    {
        var output = new List<IrBlock>();
        foreach (string abs in _loadedKeys) {
            var block = _loaded[abs];
            if (block is not null) {
                output.Add(block);
            }
        }

        return output;
    }

    private IrBlock? LoadBlock(string absFile)
    {
        if (!File.Exists(absFile)) {
            ReportAt(absFile, 1, 1, $"找不到组件文件 \"{absFile}\"", "检查路径拼写", "FILE_NOT_FOUND");
            return null;
        }

        string source = File.ReadAllText(absFile);
        string id = RelativeId(absFile, _options.Root);
        if (id.StartsWith("../", StringComparison.Ordinal) || id.StartsWith("..\\", StringComparison.Ordinal)) {
            id = Path.GetFileName(absFile);
        }

        var names = ModuleNamesFor(id);
        var sourceMap = new SourceMap(absFile, source);
        var descriptor = SfcParser.Parse(source);
        foreach (var err in descriptor.Errors) {
            _diags.Items.Add(new Diagnostic {
                File = absFile,
                Line = 1,
                Column = 1,
                Severity = "error",
                Code = "SFC_PARSE_ERROR",
                Message = $"单文件组件解析错误：{err.Message}"
            });
        }

        void ReportAtOffsets(int startOffset, int endOffset, string message, string? suggestion,
            string code = "VUE_ERROR")
        {
            var loc = sourceMap.Loc(startOffset, endOffset);
            _diags.Add(loc, message, suggestion, code);
        }

        if (descriptor.Script is not null) {
            ReportAtOffsets(
                descriptor.Script.ContentStart,
                descriptor.Script.ContentEnd,
                "首版只支持 <script setup lang=\"ts\">，不支持普通 <script> 块",
                "把脚本移到 <script setup lang=\"ts\"> 中"
            );
        }

        if (descriptor.ScriptSetup is not null && descriptor.ScriptSetup.Lang != "ts") {
            ReportAtOffsets(
                descriptor.ScriptSetup.ContentStart,
                descriptor.ScriptSetup.ContentEnd,
                "<script setup> 需要 lang=\"ts\"",
                "改为 <script setup lang=\"ts\">"
            );
        }

        if (descriptor.Template is null) {
            ReportAtOffsets(
                0,
                Math.Min(source.Length, 1),
                "缺少 <template> 块",
                "单文件组件必须包含一个根 template"
            );

            return null;
        }

        var analyzer = new ScriptAnalyzer(
            _meta,
            absFile,
            sourceMap,
            descriptor.ScriptSetup?.ContentStart ?? 0,
            _diags,
            (specifier, loc) => ResolveComponentImport(absFile, specifier, loc),
            _options.Shorthand
        );

        analyzer.Analyze(descriptor.ScriptSetup?.Content ?? "");

        var scopedRules = new List<CssRule>();
        var scopedKeyframes = new Dictionary<string, List<KeyframeBlock>>();
        var paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var loadingCss = new HashSet<string>(paths);
        var cssFiles = new HashSet<string>(paths);

        // 样式导入只在当前组件内生效，编译期展开，运行时不需要加载 CSS 文件。
        void IncludeStyle(string specifier, SourceLoc loc)
        {
            if (string.IsNullOrWhiteSpace(specifier) || !specifier.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
                Path.IsPathRooted(specifier) || specifier.Contains(':')) {
                _diags.Add(loc, "样式导入需要相对路径和 .css 扩展名", "例如 ./theme.css", "INVALID_CSS_IMPORT");
                return;
            }
            try {
                string path = Path.GetFullPath(specifier, Path.GetDirectoryName(loc.File)!);
                if (!loadingCss.Add(path)) {
                    _diags.Add(loc, $"CSS 循环导入：{specifier}", "移除循环的 @import", "CSS_IMPORT_CYCLE");
                    return;
                }
                try {
                    if (cssFiles.Add(path)) analyzer.Output.TextFiles.Add(path);
                    string text = File.ReadAllText(path, new System.Text.UTF8Encoding(false, true));
                    ParseStyle(text, 0, new SourceMap(path, text));
                } finally {
                    loadingCss.Remove(path);
                }
            } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) {
                _diags.Add(loc, $"无法读取样式文件 {specifier}：{e.Message}", "检查文件路径和编码", "CSS_IMPORT_FAILED");
            }
        }

        void ParseStyle(string text, int offset, SourceMap map)
        {
            // 跳过开头的注释及空白后逐个解析 @import，保留原始偏移用于错误定位。
            var imports = new Regex("""\G(?:\s+|/\*[\s\S]*?\*/|@import\s+(?:url\(\s*)?(["'])([^"']+)\1\s*\)?\s*;)""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            int pos = 0;
            for (var match = imports.Match(text); match.Success; match = match.NextMatch()) {
                if (match.Groups[2].Success) {
                    IncludeStyle(match.Groups[2].Value, map.Loc(offset + match.Index, offset + match.Index + match.Length));
                }
                pos = match.Index + match.Length;
            }
            var sheet = Styles.ParseScopedCss(text[pos..], offset + pos, map, _meta, _diags);
            foreach (var rule in sheet.Rules) {
                rule.Order = scopedRules.Count;
                scopedRules.Add(rule);
            }
            foreach (var (name, frames) in sheet.Keyframes) scopedKeyframes[name] = frames;
        }

        foreach (var (path, loc) in analyzer.Output.CssImports) IncludeStyle(path, loc);
        foreach (var style in descriptor.Styles) {
            if (!style.Scoped) {
                ReportAtOffsets(
                    style.ContentStart,
                    style.ContentEnd,
                    "样式块需要 scoped",
                    "改为 <style scoped>，scoped 规则只匹配当前组件的节点",
                    "UNSCOPED_STYLE"
                );
            }

            if (style.Lang is not null && style.Lang != "css") {
                ReportAtOffsets(
                    style.ContentStart,
                    style.ContentEnd,
                    $"暂不支持 lang=\"{style.Lang}\" 的样式块",
                    "请使用普通 CSS 或 Tailwind 工具类"
                );
            }

            if (style.Attrs.TryGetValue("src", out string? src)) {
                if (!string.IsNullOrWhiteSpace(style.Content)) {
                    ReportAtOffsets(style.ContentStart, style.ContentEnd, "带 src 的样式块不允许同时书写内联样式", "拆成两个 style 块");
                }
                IncludeStyle(src ?? "", sourceMap.Loc(style.BlockStart, style.BlockEnd));
            } else {
                ParseStyle(style.Content, style.ContentStart, sourceMap);
            }
        }

        foreach (var state in analyzer.Output.States) {
            TypeOps.AssignStructNames(state.Type, state.Name);
        }

        UnifyObjectTypeNames(analyzer.Output);

        var host = new TemplateHost {
            File = absFile,
            FullSource = sourceMap,
            Meta = _meta,
            Diagnostics = _diags,
            TemplateStart = descriptor.Template.ContentStart,
            Analyzer = analyzer,
            ScopedRules = scopedRules,
            ScopedKeyframes = scopedKeyframes,
            ReportFn = (s, e, m, sug, code) => {
                ReportAtOffsets(s, e, m, sug, code);
                return true;
            }
        };

        var templateCompiler = new TemplateCompiler(host);
        var root = templateCompiler.CompileTemplate(descriptor.Template.Content);
        if (root is null) {
            ReportAtOffsets(
                descriptor.Template.ContentStart,
                descriptor.Template.ContentEnd,
                "模板无法生成有效界面节点",
                "检查根节点与语法"
            );

            return null;
        }

        AppOptions? app = null;
        PreviewData? preview = null;
        foreach (var block in descriptor.CustomBlocks) {
            if (block.Tag == "app") {
                try {
                    if (!IsAppFile(absFile) || app is not null || block.Lang != "json") {
                        throw new JsonException("只有 app.vue 可以声明一个 <app lang=\"json\"> 块");
                    }

                    app = ParseApp(block.Content);
                } catch (JsonException ex) {
                    ReportAtOffsets(block.BlockStart, block.BlockEnd, $"应用入口配置无效：{ex.Message}", null, "INVALID_APP");
                }

                continue;
            }

            if (block.Tag != "preview") {
                continue;
            }

            if (preview is not null) {
                ReportAtOffsets(block.ContentStart, block.ContentEnd, "只能包含一个 <preview> 块", null);
                continue;
            }

            if (block.Lang != "json") {
                ReportAtOffsets(block.ContentStart, block.ContentEnd, "<preview> 需要 lang=\"json\"",
                    "改为 <preview lang=\"json\">");

                continue;
            }

            preview = ParsePreview(block.Content, block.ContentStart, block.ContentEnd, analyzer.Output.Props,
                ReportAtOffsets);
        }

        var imports = new List<string>();
        var seenImports = new HashSet<string>();
        foreach (var component in analyzer.Output.LocalComponents.Values) {
            if (component.NativeModule is null && seenImports.Add(component.SourceFile)) {
                imports.Add(component.SourceFile);
            }
        }

        var styleRules = new List<IrStyleRule>();
        for (var index = 0; index < scopedRules.Count; index++) {
            var rule = scopedRules[index];
            var declarations = new Dictionary<string, object?>();
            foreach (var decl in rule.Declarations) {
                var patch = Styles.DeclarationToStyle(decl.Property, decl.Value, _meta);
                if (patch is null) {
                    continue;
                }

                foreach ((string key, object? value) in patch) {
                    declarations[key] = value;
                }
            }

            styleRules.Add(new IrStyleRule {
                ClassName = rule.ClassName,
                Layer = "scoped",
                State = rule.State,
                Pseudo = rule.Pseudo,
                ReducedMotion = rule.ReducedMotion,
                Order = index,
                Declarations = declarations
            });
        }

        return new IrBlock {
            Name = names.ClassName,
            Id = id,
            ModuleName = names.ModuleName,
            Namespace = names.Namespace,
            ClassName = names.ClassName,
            Props = analyzer.Output.Props,
            Emits = analyzer.Output.Emits,
            States = analyzer.Output.States,
            Functions = analyzer.Output.Functions,
            Root = root,
            StyleRules = styleRules,
            App = app,
            Preview = preview,
            Imports = imports,
            NativeBindings = string.Join("\n", analyzer.Output.AppImports.Values.SelectMany(import =>
                import.Info.Overloads.Prepend(import.Info).Select(e =>
                    $"{_meta.Modules[import.Module].CppModule}:{e.Cpp}:{e.Kind}:{e.StateType?.Name}:{e.StateType?.Element?.Name}:{e.Writable}:{e.Returns}:{string.Join(",", e.Params ?? [])}:{e.RequiredArgs}"))),
            TextFiles = analyzer.Output.TextFiles,
            SourceFile = absFile
        };
    }

    private ComponentRefInfo? ResolveComponentImport(string absFile, string specifier, SourceLoc loc)
    {
        string baseDir = Path.GetDirectoryName(absFile) ?? "";
        string resolved = Path.GetFullPath(Path.Combine(baseDir, specifier));
        string abs = File.Exists(resolved) ? resolved : resolved + ".vue";
        if (!File.Exists(abs)) {
            _diags.Items.Add(new Diagnostic {
                File = absFile,
                Line = loc.Line,
                Column = loc.Column,
                EndLine = loc.EndLine,
                EndColumn = loc.EndColumn,
                Severity = "error",
                Code = "COMPONENT_NOT_FOUND",
                Message = $"找不到组件 \"{specifier}\"（解析为 {abs}）",
                Suggestion = "检查相对路径是否指向存在的 .vue 文件"
            });

            return null;
        }

        var child = CompileFile(abs);
        if (child is null) {
            return null;
        }

        string id = RelativeId(abs, _options.Root);
        var names = ModuleNamesFor(id);
        return new ComponentRefInfo {
            SourceFile = id,
            ModuleName = names.ModuleName,
            Namespace = names.Namespace,
            ClassName = names.ClassName,
            Props = child.Props,
            Emits = child.Emits
        };
    }

    internal static bool IsAppFile(string path) =>
        Path.GetFileName(path).Equals("app.vue", StringComparison.OrdinalIgnoreCase);

    /** 只允许模块名和限定类型名出现在生成的 import、构造和服务调用中。 */
    private static AppOptions ParseApp(string content)
    {
        static bool Identifier(string name) =>
            Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z_0-9]*\z") && !CppKeywords.Contains(name);

        var app = JsonSerializer.Deserialize(content, AppJson.Default.AppOptions)
            ?? throw new JsonException("app 必须是 JSON 对象");
        if (app.Width is <= 0 || app.Height is <= 0) {
            throw new JsonException("width 和 height 必须是正整数");
        }

        if (app.Window is not null && (app.Width is not null || app.Height is not null || app.Title is not null)) {
            throw new JsonException("自定义窗口由原生构造函数设置标题和尺寸");
        }

        foreach (var item in app.NativeTypes()) {
            if (item is null || !item.Module.Split('.').All(Identifier) || !item.Type.Split("::").All(Identifier)) {
                throw new JsonException("window 和 services 需要有效的 C++ 模块名 module 和类型名 type");
            }
        }

        if (app.Services.DistinctBy(service => service.Type).Count() != app.Services.Count) {
            throw new JsonException("services 不能重复注册同一类型");
        }

        return app;
    }

    private PreviewData? ParsePreview(
        string content,
        int contentStart,
        int contentEnd,
        List<PropDecl> props,
        Action<int, int, string, string?, string> report
    )
    {
        JsonNode? rawNode;
        try {
            rawNode = JsonNode.Parse(content);
        } catch (JsonException ex) {
            report(contentStart, contentEnd, $"preview JSON 解析失败：{ex.Message}", "检查 JSON 引号和逗号", "VUE_ERROR");
            return null;
        }

        if (rawNode is not JsonObject data) {
            report(contentStart, contentEnd, "preview 必须是 JSON 对象", null, "VUE_ERROR");
            return null;
        }

        var result = new PreviewData();
        foreach ((string key, var _) in data) {
            if (key is not ("width" or "height" or "props" or "title")) {
                report(contentStart, contentEnd, $"preview 不支持字段 \"{key}\"", "支持 width、height、props、title",
                    "VUE_ERROR");
            }
        }

        foreach (string key in new[] { "width", "height" }) {
            if (data.TryGetPropertyValue(key, out var value) && value is not null) {
                double? number = null;
                if (value is JsonValue jsonValue && jsonValue.TryGetValue<double>(out double d)) {
                    number = d;
                }

                if (number is null || double.IsNaN(number.Value) || double.IsInfinity(number.Value) ||
                    number.Value <= 0) {
                    report(contentStart, contentEnd, $"preview.{key} 必须是有限正数", null, "VUE_ERROR");
                } else {
                    if (key == "width") {
                        result.Width = number.Value;
                    } else {
                        result.Height = number.Value;
                    }
                }
            }
        }

        if (data.TryGetPropertyValue("title", out var titleNode) && titleNode is not null) {
            if (titleNode is JsonValue tv && tv.TryGetValue<string>(out string? title)) {
                result.Title = title;
            } else {
                report(contentStart, contentEnd, "preview.title 必须是字符串", null, "VUE_ERROR");
            }
        }

        if (data.TryGetPropertyValue("props", out var propsNode) && propsNode is not null) {
            if (propsNode is not JsonObject propsObj) {
                report(contentStart, contentEnd, "preview.props 必须是对象", null, "VUE_ERROR");
            } else {
                result.Props = new Dictionary<string, object?>();
                var propMap = props.ToDictionary(p => p.Name);
                foreach ((string key, var valueNode) in propsObj) {
                    if (!propMap.TryGetValue(key, out var prop)) {
                        report(
                            contentStart,
                            contentEnd,
                            $"preview.props 包含未声明的 prop \"{key}\"",
                            $"可用 props：{string.Join("、", propMap.Keys)}",
                            "VUE_ERROR"
                        );

                        continue;
                    }

                    if (!MatchesPropValue(valueNode, prop.Type)) {
                        report(
                            contentStart,
                            contentEnd,
                            $"preview.props.{key} 类型应为 {TypeOps.TypeToString(prop.Type)}",
                            "检查 preview 模拟数据",
                            "VUE_ERROR"
                        );

                        continue;
                    }

                    result.Props[key] = ToPreviewValue(valueNode);
                }
            }
        }

        return result;
    }

    private static object? ToPreviewValue(JsonNode? node)
    {
        if (node is null) {
            return null;
        }

        if (node is JsonValue value) {
            if (value.TryGetValue<string>(out string? s)) {
                return s;
            }

            if (value.TryGetValue<bool>(out bool b)) {
                return b;
            }

            if (value.TryGetValue<double>(out double d)) {
                return d;
            }
        }

        return node.DeepClone();
    }

    private static bool MatchesPropValue(JsonNode? value, TsType type)
    {
        switch (type.Kind) {
            case TypeKind.Number:
                return value is JsonValue nv && nv.TryGetValue<double>(out double d) && !double.IsNaN(d) &&
                       !double.IsInfinity(d);
            case TypeKind.String:
                return value is JsonValue sv && sv.TryGetValue<string>(out _);
            case TypeKind.Boolean:
                return value is JsonValue bv && bv.TryGetValue<bool>(out _);
            case TypeKind.Null:
                return value is null;
            case TypeKind.Array:
                if (value is not JsonArray arr) {
                    return false;
                }

                return arr.All(item => MatchesPropValue(item, type.Element ?? TsType.Any()));
            case TypeKind.Object:
                if (value is not JsonObject obj) {
                    return false;
                }

                if (type.Fields is null) {
                    return true;
                }

                foreach ((string key, var fieldType) in type.Fields) {
                    if (!obj.TryGetPropertyValue(key, out var fieldNode)) {
                        return false;
                    }

                    if (!MatchesPropValue(fieldNode, fieldType)) {
                        return false;
                    }
                }

                return true;
            case TypeKind.Any:
                return true;
            default:
                return false;
        }
    }

    private void ReportAt(string file, int line, int column, string message, string? suggestion,
        string code = "VUE_ERROR")
    {
        _diags.Items.Add(new Diagnostic {
            File = file,
            Line = line,
            Column = column,
            Severity = "error",
            Code = code,
            Message = message,
            Suggestion = suggestion
        });
    }

    private static void UnifyObjectTypeNames(ScriptOutput output)
    {
        var named = new Dictionary<string, string>(StringComparer.Ordinal);

        void CollectNamed(TsType type, HashSet<TsType> seen)
        {
            if (!seen.Add(type)) {
                return;
            }

            if (type.Kind == TypeKind.Array) {
                CollectNamed(type.Element ?? TsType.Any(), seen);
            } else if (type.Kind == TypeKind.Object) {
                if (type.Name is not null && !type.Name.StartsWith("Anonymous", StringComparison.Ordinal)) {
                    named[TypeOps.TypeSignature(type)] = type.Name;
                }

                foreach (var field in (type.Fields ?? new Dictionary<string, TsType>()).Values) {
                    CollectNamed(field, seen);
                }
            }
        }

        var seenNamed = new HashSet<TsType>();
        foreach (var state in output.States) {
            CollectNamed(state.Type, seenNamed);
        }

        foreach (var prop in output.Props) {
            CollectNamed(prop.Type, seenNamed);
        }

        if (named.Count == 0) {
            return;
        }

        void FixType(TsType type, HashSet<TsType> seen)
        {
            if (!seen.Add(type)) {
                return;
            }

            if (type.Kind == TypeKind.Array) {
                FixType(type.Element ?? TsType.Any(), seen);
            } else if (type.Kind == TypeKind.Object) {
                if (named.TryGetValue(TypeOps.TypeSignature(type), out string? target) &&
                    (type.Name is null || type.Name.StartsWith("Anonymous", StringComparison.Ordinal))) {
                    type.Name = target;
                }

                foreach (var field in (type.Fields ?? new Dictionary<string, TsType>()).Values) {
                    FixType(field, seen);
                }
            }
        }

        var seenTypes = new HashSet<TsType>();
        var visitingExprs = new HashSet<Expr>();

        void VisitExpr(Expr? expr)
        {
            if (expr is null) {
                return;
            }

            if (!visitingExprs.Add(expr)) {
                return;
            }

            FixType(expr.Type, seenTypes);
            switch (expr) {
                case MemberExpr member:
                    VisitExpr(member.Object);
                break;
                case IndexExpr index:
                    VisitExpr(index.Object);
                    VisitExpr(index.Index);
                break;
                case UnaryExpr unary:
                    VisitExpr(unary.Arg);
                break;
                case BinaryExpr binary:
                    VisitExpr(binary.Left);
                    VisitExpr(binary.Right);
                break;
                case LogicalExpr logical:
                    VisitExpr(logical.Left);
                    VisitExpr(logical.Right);
                break;
                case CondExpr cond:
                    VisitExpr(cond.Test);
                    VisitExpr(cond.Then);
                    VisitExpr(cond.Else);
                break;
                case TemplateExpr template:
                    foreach (object part in template.Parts) {
                        if (part is Expr partExpr) {
                            VisitExpr(partExpr);
                        }
                    }

                break;
                case CallExpr call:
                    foreach (var arg in call.Args) {
                        VisitExpr(arg);
                    }

                break;
                case ObjectExpr obj:
                    VisitExpr(obj.Spread);
                    foreach (var field in obj.Fields) {
                        VisitExpr(field.Value);
                    }

                break;
                case ArrayExpr array:
                    foreach (var item in array.Items) {
                        VisitExpr(item);
                    }

                break;
                case MapExpr map:
                    VisitExpr(map.Source);
                    FixType(map.ParamType, seenTypes);
                    VisitExpr(map.Body);
                break;
            }
        }

        void VisitStmt(Stmt stmt)
        {
            switch (stmt) {
                case SetRefStmt set:
                    VisitExpr(set.Value);
                break;
                case ExprStmt exprStmt:
                    VisitExpr(exprStmt.Value);
                break;
                case IfStmt ifStmt:
                    VisitExpr(ifStmt.Test);
                    foreach (var s in ifStmt.Then) {
                        VisitStmt(s);
                    }

                    foreach (var s in ifStmt.Else ?? new List<Stmt>()) {
                        VisitStmt(s);
                    }

                break;
                case ReturnStmt ret:
                    VisitExpr(ret.Value);
                break;
                case LocalConstStmt local:
                    FixType(local.Type, seenTypes);
                    VisitExpr(local.Value);
                break;
            }
        }

        foreach (var state in output.States) {
            FixType(state.Type, seenTypes);
            VisitExpr(state.Initial);
        }

        foreach (var fn in output.Functions) {
            foreach (var param in fn.Params) {
                FixType(param.Type, seenTypes);
            }

            FixType(fn.Returns, seenTypes);
            foreach (var stmt in fn.Body) {
                VisitStmt(stmt);
            }
        }
    }
}
