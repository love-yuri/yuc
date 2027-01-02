using System.Globalization;
using System.Text.RegularExpressions;
using Yuc.Ir;
using Yuc.Parsing;

namespace Yuc.Semantics;

public sealed class ParsedBoundAttr {
    public Expr Expr = null!;
    public int ExprOffset;
    public string Name = "";
    public TemplateProp Prop = null!;
    public string Raw = "";
}

public sealed class ParsedStaticAttr {
    public string Name = "";
    public TemplateProp Prop = null!;
    public string Raw = "";
}

public sealed class ParsedEvent {
    public Expr Expr = null!;
    public string Name = "";
    public TemplateProp Prop = null!;
}

public sealed class ParsedDynamicClass {
    public string Key = "";
    public TemplateProp Prop = null!;
    public Expr When = null!;
}

public sealed class ParsedModel {
    public string Arg = "";
    public TemplateProp Prop = null!;
    public Expr ReadExpr = null!;
    public RefTarget Target = null!;
    public TsType Type = TsType.Any();
}

public sealed class ParsedProps {
    public List<ParsedBoundAttr> BoundAttrs = new();
    public bool DirectiveErrors;
    public List<ParsedDynamicClass> DynamicClasses = new();
    public List<ParsedEvent> Events = new();
    public List<ParsedModel> Models = new();
    public bool HasKey;
    public Expr? KeyExpr;
    public TemplateProp? KeyProp;
    public Expr? Show;
    public List<ParsedStaticAttr> StaticAttrs = new();
    public List<string> StaticClasses = new();
}

public sealed class ElementMeta {
    public ComponentRefInfo? Component;
    public string? DefaultDirection;
    public string? DefaultLabelRole;
    public string Kind = "markup"; // native | markup | component
    public string? MarkupRole;
    public MetadataComponent? Native;
}

public sealed class TemplateHost {
    public ScriptAnalyzer Analyzer = null!;
    public DiagnosticBag Diagnostics = null!;
    public string File = "";
    public SourceMap FullSource = null!;
    public Metadata Meta = null!;
    public Func<int, int, string, string?, string, bool> ReportFn = null!;
    public List<CssRule> ScopedRules = new();
    public Dictionary<string, List<KeyframeBlock>> ScopedKeyframes = new();
    public int TemplateStart;
    private int _nodeCounter;

    public void Report(int startOffset, int endOffset, string message, string? suggestion = null,
        string code = "VUE_ERROR")
    {
        ReportFn(startOffset, endOffset, message, suggestion, code);
    }

    public int NextId()
    {
        return ++_nodeCounter;
    }
}

public sealed class TemplateCompiler {
    private static readonly Dictionary<string, TsType> CommonPropTypes = new() {
        ["title"] = TsType.String(),
        ["width"] = TsType.Number(),
        ["height"] = TsType.Number(),
        ["min-width"] = TsType.Number(),
        ["max-width"] = TsType.Number(),
        ["min-height"] = TsType.Number(),
        ["max-height"] = TsType.Number(),
        ["flex"] = TsType.Number(),
        ["enabled"] = TsType.Boolean(),
        ["visible"] = TsType.Boolean()
    };

    private readonly TemplateHost _host;

    public TemplateCompiler(TemplateHost host)
    {
        _host = host;
    }

    public IrNode? CompileTemplate(string templateContent)
    {
        var parsed = TemplateParser.Parse(templateContent);
        foreach ((int offset, int endOffset, string message) in parsed.Errors) {
            _host.Report(_host.TemplateStart + offset, _host.TemplateStart + endOffset, $"模板解析错误：{message}", null,
                "TEMPLATE_PARSE_ERROR");
        }

        var rootChildren = parsed.Children.Where(n => n is not TemplateComment).ToList();
        var elements = rootChildren.Where(n => {
            if (n is TemplateText text) {
                return text.Content.Trim().Length != 0;
            }

            return true;
        }).ToList();

        if (elements.Count != 1 || elements[0] is not TemplateElement) {
            _host.Report(
                _host.TemplateStart,
                _host.TemplateStart + templateContent.Length,
                "模板必须有且只有一个根元素",
                "用一个 <div> 或 <VBox>/<HBox> 包裹全部内容"
            );

            if (elements.Count == 0) {
                return null;
            }
        }

        var rootElement = elements.OfType<TemplateElement>().FirstOrDefault();
        if (rootElement is null) {
            return null;
        }

        var scope = _host.Analyzer.CreateTemplateScope();
        var nodes = CompileElementAsSiblings(new List<TemplateNode> { rootElement }, scope);
        if (nodes.Count > 0) {
            return nodes[0];
        }

        return null;
    }

    private List<IrNode> CompileElementAsSiblings(List<TemplateNode> elements, Scope scope)
    {
        var output = new List<IrNode>();
        var i = 0;
        while (i < elements.Count) {
            if (elements[i] is not TemplateElement el) {
                i++;
                continue;
            }

            var directives = GetDirectives(el);
            var ifDir = directives.FirstOrDefault(d => d.Name == "if");
            if (ifDir is not null) {
                var cases = new List<BranchCase>();
                int branchEnd = i + 1;
                var first = CompileSingleElement(el, scope, new[] { "if" });
                if (first is null) {
                    i++;
                    continue;
                }

                var firstTest = ParseCondition(ifDir, scope);
                if (firstTest is not null) {
                    cases.Add(new BranchCase { Test = firstTest, Node = first });
                }

                IrNode? otherwise = null;
                while (branchEnd < elements.Count) {
                    if (elements[branchEnd] is not TemplateElement next) {
                        branchEnd++;
                        continue;
                    }

                    var nextDirs = GetDirectives(next);
                    var elseIf = nextDirs.FirstOrDefault(d => d.Name == "else-if");
                    var elseDir = nextDirs.FirstOrDefault(d => d.Name == "else");
                    if (elseIf is not null) {
                        var test = ParseCondition(elseIf, scope);
                        var node = CompileSingleElement(next, scope, new[] { "else-if" });
                        if (test is not null && node is not null) {
                            cases.Add(new BranchCase { Test = test, Node = node });
                        }

                        branchEnd++;
                        continue;
                    }

                    if (elseDir is not null) {
                        otherwise = CompileSingleElement(next, scope, new[] { "else" });
                        branchEnd++;
                    }

                    break;
                }

                var last = branchEnd - 1 < elements.Count && branchEnd - 1 >= 0
                    ? elements[branchEnd - 1]
                    : el;

                var loc = _host.FullSource.Loc(
                    _host.TemplateStart + el.Start,
                    _host.TemplateStart + last.End
                );

                output.Add(new IrNode {
                    Id = _host.NextId(),
                    Kind = "branch",
                    SourceTag = "#branch",
                    Source = loc,
                    Style = new ResolvedStyle(),
                    Attrs = new Dictionary<string, AttrBinding>(),
                    Events = new Dictionary<string, Expr>(),
                    Children = new List<IrNode>(),
                    Branch = new BranchData { Cases = cases, Otherwise = otherwise }
                });

                i = branchEnd;
                continue;
            }

            if (directives.Any(d => d.Name is "else" or "else-if")) {
                _host.Report(
                    _host.TemplateStart + el.Start,
                    _host.TemplateStart + el.Start + 3,
                    "v-else / v-else-if 前面缺少相邻的 v-if",
                    "把 v-if 放在同一个父容器下的前一个兄弟元素上"
                );

                i++;
                continue;
            }

            var compiled = CompileSingleElement(el, scope, Array.Empty<string>());
            if (compiled is not null) {
                output.Add(compiled);
            }

            i++;
        }

        return output;
    }

    private static List<TemplateProp> GetDirectives(TemplateElement el)
    {
        return el.Props.Where(p => p.IsDirective).ToList();
    }

    private Expr? ParseCondition(TemplateProp dir, Scope scope)
    {
        if (string.IsNullOrWhiteSpace(dir.ExpContent)) {
            _host.Report(
                _host.TemplateStart + dir.Start,
                _host.TemplateStart + dir.End,
                $"v-{dir.Name} 缺少条件表达式"
            );

            return null;
        }

        string code = dir.ExpContent!;
        int offset = _host.TemplateStart + dir.ExpStart;
        string trimmed = code.Trim();
        int leading = code.Length - code.TrimStart().Length;
        var lowered = _host.Analyzer.ParseTemplateExpression(
            trimmed,
            offset + leading,
            scope,
            LowerContextKind.TemplateRead
        );

        if (lowered is null) {
            return null;
        }

        if (!TypeOps.IsAssignable(lowered.Type, TsType.Boolean())) {
            _host.Report(
                offset,
                offset + code.Length,
                $"指令条件类型不匹配：需要 boolean，实际为 {TypeOps.TypeToString(lowered.Type)}",
                "条件表达式应返回 true 或 false，例如 count > 0"
            );

            return null;
        }

        return lowered.Expr;
    }

    private ElementMeta? ResolveElementMeta(string tag)
    {
        if (_host.Analyzer.Output.LocalComponents.TryGetValue(tag, out var component)) {
            return new ElementMeta { Kind = "component", Component = component };
        }

        var native = _host.Meta.Components.FirstOrDefault(c => c.Tag == tag);
        if (native is not null) {
            return new ElementMeta { Kind = "native", Native = native };
        }

        if (_host.Meta.Markup.TryGetValue(tag, out var markup)) {
            var markupNative = markup.Role switch {
                "text" => _host.Meta.Components.FirstOrDefault(c => c.Tag == "Label"),
                "button" => _host.Meta.Components.FirstOrDefault(c => c.Tag == "Button"),
                _ => null
            };

            return new ElementMeta {
                Kind = "markup",
                Native = markupNative,
                MarkupRole = markup.Role,
                DefaultDirection = markup.DefaultDirection,
                DefaultLabelRole = markup.LabelRole
            };
        }

        return null;
    }

    private IrNode? CompileSingleElement(TemplateElement el, Scope scope, string[] skipDirectives)
    {
        string tag = el.Tag;
        int locStart = _host.TemplateStart + el.Start;
        int locEnd = _host.TemplateStart + el.End;
        var skip = new HashSet<string>(skipDirectives, StringComparer.Ordinal);

        var vForDir = GetDirectives(el).FirstOrDefault(d => d.Name == "for");
        if (vForDir is not null && !skip.Contains("for")) {
            return CompileForElement(el, vForDir, scope);
        }

        var elementMeta = ResolveElementMeta(tag);
        if (elementMeta is null) {
            _host.Report(
                locStart,
                _host.TemplateStart + el.Start + tag.Length + 2,
                $"未知模板标签 <{tag}>",
                "首版支持 div、span、button、VBox、HBox、Label、Button 和局部导入组件",
                "UNKNOWN_TAG"
            );

            return null;
        }

        if (elementMeta.Native?.Kind == "popup") {
            PopupError(el, "<Popup> 必须是锚点容器的直接子项");
            return null;
        }
        if (elementMeta.Native?.Kind is "menu-item" or "menu-separator") {
            ReportMenuError(el, $"<{tag}> 只能放在容器的 <template #contextmenu> 中");
            return null;
        }

        var parsed = ParseElementProps(el, scope, elementMeta, skip);
        var statics = parsed.StaticClasses;
        var dynamic = parsed.DynamicClasses.Select(d => (d.Key, d.When)).ToList();
        var resolved = Styles.ResolveClasses(statics, dynamic, _host.ScopedRules, _host.Meta, _host.ScopedKeyframes);
        foreach (string unknown in resolved.UnknownClasses) {
            var dyn = parsed.DynamicClasses.FirstOrDefault(d => d.Key == unknown);
            int offset = dyn is not null
                ? _host.TemplateStart + dyn.Prop.Start
                : _host.TemplateStart + el.Start;

            _host.Report(
                offset,
                offset + Math.Max(unknown.Length, 1),
                $"未知或未实现的类名 \"{unknown}\"",
                "请在 <style scoped> 中定义单类规则，或使用文档列出的 Tailwind 工具类",
                "UNKNOWN_CLASS"
            );
        }

        var style = resolved.Style;
        if (style.Base.JustifyContent == "space-between") {
            _host.Report(
                locStart,
                _host.TemplateStart + el.Start + tag.Length + 2,
                "暂不支持 justify-content: space-between",
                "请用多个容器或固定间距布局",
                "UNSUPPORTED_STYLE"
            );
        }

        string[] unsupportedDynamic = ["direction", "alignItems", "justifyContent", "textAlign", "overflow", "overflowX", "overflowY"];
        foreach (string key in unsupportedDynamic) {
            if (style.Dynamic.TryGetValue(key, out var rules) && rules.Count > 0) {
                _host.Report(
                    locStart,
                    _host.TemplateStart + el.Start + tag.Length + 2,
                    $"动态 class 暂不支持切换 {key}",
                    "请用 v-if 切换不同容器，或只对颜色、间距、圆角和尺寸使用动态 class",
                    "UNSUPPORTED_DYNAMIC_STYLE"
                );
            }
        }

        // 显式布局属性覆盖同名 class 样式
        foreach (var attr in parsed.BoundAttrs) {
            if (attr.Expr is not LiteralExpr { Value: double number }) {
                continue;
            }

            string? key = CommonAttrToStyleKey(attr.Name);
            if (key is not null) {
                Styles.SetStyleValue(style.Base, key, number);
                style.Dynamic.Remove(key);
            }
        }

        foreach (var attr in parsed.StaticAttrs) {
            string? key = CommonAttrToStyleKey(attr.Name);
            if (key is null) {
                continue;
            }

            string raw = attr.Raw.Trim();
            if (raw.Length > 0 &&
                double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
                !double.IsNaN(number) && !double.IsInfinity(number)) {
                Styles.SetStyleValue(style.Base, key, number);
                style.Dynamic.Remove(key);
            }
        }

        string? direction = style.Base.Direction;
        if (elementMeta.Kind == "markup" && elementMeta.MarkupRole == "container") {
            if (direction is null) {
                direction = style.Base.Display == "flex"
                    ? "row"
                    : elementMeta.DefaultDirection ?? "column";
            }
        } else if (elementMeta.Native?.Direction is not null) {
            direction = style.Base.Direction ?? elementMeta.Native.Direction;
        }

        var node = new IrNode {
            Id = _host.NextId(),
            Kind = "container",
            SourceTag = tag,
            Source = _host.FullSource.Loc(locStart, locEnd),
            Style = style,
            Attrs = new Dictionary<string, AttrBinding>(),
            Events = new Dictionary<string, Expr>(),
            Children = new List<IrNode>()
        };

        if (parsed.Show is not null) {
            node.Show = parsed.Show;
        }

        if (elementMeta.Kind == "component" && elementMeta.Component is not null) {
            if (vForDir is null && parsed.KeyExpr is { } componentKey) {
                if (componentKey.Type.Kind is not (TypeKind.String or TypeKind.Number or TypeKind.Boolean)) {
                    _host.Report(locStart, locEnd, "组件 :key 需要字符串、数字或布尔值");
                } else {
                    node.ComponentKey = componentKey;
                }
            }
            return CompileComponentElement(el, scope, node, parsed, elementMeta.Component);
        }

        string? role = elementMeta.Native?.Kind ?? elementMeta.MarkupRole;
        bool scrollX = (style.Base.OverflowX ?? style.Base.Overflow) is "auto" or "scroll";
        bool scrollY = (style.Base.OverflowY ?? style.Base.Overflow) is "auto" or "scroll";
        if ((scrollX || scrollY) && role is not ("container" or "scroll")) {
            _host.Report(locStart, locEnd, "滚动样式只能用于容器", "请把内容放进 ScrollArea 或 div");
        }

        if (role is "container" or "scroll") {
            if (role == "scroll" && !scrollX && style.Base.OverflowY is null && style.Base.Overflow is null) {
                scrollY = true;
            }
            node.Scroll = scrollX ? (scrollY ? "both" : "x") : scrollY ? "y" : null;
            node.Kind = "container";
            node.Direction = direction ?? "column";
            node.NeedsBorder = ShouldUseBorder(style);
            ApplyCommonAttrs(node, elementMeta.Native, parsed);
            foreach (var ev in parsed.Events) {
                if (ev.Name == "click") node.Events[ev.Name] = ev.Expr;
                else _host.Report(_host.TemplateStart + ev.Prop.Start, _host.TemplateStart + ev.Prop.End,
                    $"<{tag}> 不支持事件 @{ev.Name}", "容器支持 @click", "UNKNOWN_EVENT");
            }
            CompileContainerChildren(el, scope, node, allowMenu: true);
            ApplyChildAlignment(node, style);
            return node;
        }

        if (role == "text") {
            node.Kind = "label";
            ApplyCommonAttrs(node, elementMeta.Native, parsed);
            if (elementMeta.DefaultLabelRole is not null && !node.Attrs.ContainsKey("role")) {
                node.Attrs["role"] = new AttrBinding {
                    HasStatic = true,
                    Static = elementMeta.DefaultLabelRole,
                    Type = "enum"
                };
            }

            ReportUnexpectedEvents(node, elementMeta.Native, parsed);
            var text = CompileTextChildren(el, scope);
            if (text is not null) {
                node.Text = text;
            }

            node.Text ??= new TextContent { StaticText = "" };
            CheckTextAttrConflict(node, el);
            return node;
        }

        if (role == "button") {
            node.Kind = "button";
            ApplyCommonAttrs(node, elementMeta.Native, parsed);
            var text = CompileTextChildren(el, scope);
            if (text is not null) {
                node.Text = text;
            }

            node.Text ??= new TextContent { StaticText = "" };
            CheckTextAttrConflict(node, el);
            foreach (var ev in parsed.Events) {
                if (elementMeta.Native is not null) {
                    ValidateNativeEvent(node, elementMeta.Native, ev);
                } else if (ev.Name == "click") {
                    node.Events[ev.Name] = ev.Expr;
                } else {
                    _host.Report(
                        _host.TemplateStart + ev.Prop.Start,
                        _host.TemplateStart + ev.Prop.End,
                        $"<{tag}> 不支持事件 @{ev.Name}",
                        "首版原生按钮只支持 @click",
                        "UNKNOWN_EVENT"
                    );
                }
            }

            return node;
        }

        if (role == "lazy" && elementMeta.Native is { } lazy) {
            ApplyCommonAttrs(node, lazy, parsed);
            foreach (var ev in parsed.Events) ValidateNativeEvent(node, lazy, ev);
            CompileContainerChildren(el, scope, node);
            if (node.Children.Count != 1 || node.Children[0].List is not { } rows) {
                _host.Report(locStart, locEnd, "LazyColumn 需要唯一一个带 v-for 和 :key 的直接子节点");
                return node;
            }
            if (!node.Attrs.TryGetValue("item-height", out var size) ||
                size.Static is not double height || height <= 0 || !double.IsFinite(height)) {
                _host.Report(locStart, locEnd, "LazyColumn 需要正数常量 item-height");
                return node;
            }
            rows.ItemHeight = height;
            // 虚拟列表只报告视口的期望高度，未指定高度时默认占用剩余空间。
            if (!node.Attrs.ContainsKey("flex") && !node.Attrs.ContainsKey("height") &&
                node.Style.Base.Height is null && !node.Style.Dynamic.ContainsKey("height")) {
                node.Style.Base.Flex ??= 1;
            }
            int RowCount(string name, int fallback)
            {
                if (!node.Attrs.TryGetValue(name, out var count)) return fallback;
                if (count.Static is double value && value >= 0 && value <= int.MaxValue && double.IsInteger(value)) {
                    return (int)value;
                }
                _host.Report(locStart, locEnd, $"{name} 必须是非负整数常量");
                return fallback;
            }

            rows.Overscan = RowCount("overscan", rows.Overscan);
            rows.Prefetch = RowCount("prefetch", 0);
            node.Kind = "list";
            node.List = rows;
            node.Children.Clear();
            return node;
        }

        if (role == "slider") {
            if (elementMeta.Native is null) {
                _host.Report(locStart, locEnd, $"<{tag}> 缺少原生控件元数据");
                return node;
            }

            node.Kind = "slider";
            ApplyNativeModel(el, parsed, elementMeta.Native);
            ApplyCommonAttrs(node, elementMeta.Native, parsed);
            foreach (var ev in parsed.Events) {
                ValidateNativeEvent(node, elementMeta.Native, ev);
            }

            foreach (var child in el.Children) {
                if (child is TemplateText text && text.Content.Trim().Length == 0) {
                    continue;
                }

                if (child is TemplateComment) {
                    continue;
                }

                _host.Report(
                    _host.TemplateStart + child.Start,
                    _host.TemplateStart + child.End,
                    $"<{tag}> 不支持子节点",
                    "Slider 是输入控件，不能包含子节点",
                    "INVALID_CHILD"
                );

                break;
            }

            return node;
        }

        _host.Report(locStart, locEnd, $"无法确定标签 <{tag}> 的控件类型");
        return node;
    }

    private void ApplyNativeModel(TemplateElement el, ParsedProps parsed, MetadataComponent native)
    {
        if (parsed.Models.Count == 0) {
            return;
        }

        if (parsed.Models.Count > 1) {
            var duplicate = parsed.Models[1];
            _host.Report(
                _host.TemplateStart + duplicate.Prop.Start,
                _host.TemplateStart + duplicate.Prop.End,
                $"<{native.Tag}> 只能使用一个 v-model",
                "原生输入控件只支持单个数据源",
                "DUPLICATE_BINDING"
            );
        }

        var model = parsed.Models[0];
        string propName = native.ModelProp!;
        string eventName = native.ModelEvent!;
        string normalizedProp = NormalizeAttrName(propName);
        bool propConflict =
            parsed.StaticAttrs.Any(a => NormalizeAttrName(a.Name) == normalizedProp) ||
            parsed.BoundAttrs.Any(a => NormalizeAttrName(a.Name) == normalizedProp);
        bool eventConflict = parsed.Events.Any(e => e.Name == eventName);
        if (propConflict || eventConflict) {
            _host.Report(
                _host.TemplateStart + model.Prop.Start,
                _host.TemplateStart + model.Prop.End,
                $"v-model 与显式的 :{propName} / @{eventName} 重复绑定",
                "只保留 v-model，或改用 :prop 与 @event 分开绑定",
                "DUPLICATE_BINDING"
            );

            return;
        }

        parsed.BoundAttrs.Add(new ParsedBoundAttr {
            Name = propName,
            Expr = model.ReadExpr,
            Raw = model.Prop.ExpContent ?? "",
            Prop = model.Prop,
            ExprOffset = _host.TemplateStart + model.Prop.ExpStart
        });

        parsed.Events.Add(new ParsedEvent {
            Name = eventName,
            Expr = new ModelUpdateExpr {
                Target = model.Target,
                TargetType = model.Type,
                ArgIndex = 0,
                Type = TsType.Void()
            },
            Prop = model.Prop
        });
    }

    private ParsedProps ParseElementProps(
        TemplateElement el,
        Scope scope,
        ElementMeta meta,
        HashSet<string> skipDirectives
    )
    {
        var result = new ParsedProps();
        foreach (var prop in el.Props) {
            int absStart = _host.TemplateStart + prop.Start;
            int absEnd = _host.TemplateStart + prop.End;
            if (!prop.IsDirective) {
                string name = prop.Name;
                string raw = prop.Value ?? "";
                if (name == "class") {
                    result.StaticClasses.AddRange(raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    continue;
                }

                if (name == "style") {
                    _host.Report(
                        absStart,
                        absEnd,
                        "暂不支持 style 内联属性",
                        "请改用 class 配合 <style scoped> 或 Tailwind 工具类",
                        "UNSUPPORTED_ATTRIBUTE"
                    );

                    continue;
                }

                if (name == "key") {
                    _host.Report(absStart, absEnd, "v-for 的 key 必须使用绑定写法 :key=\"...\"");
                    continue;
                }

                result.StaticAttrs.Add(new ParsedStaticAttr { Name = name, Raw = raw, Prop = prop });
                continue;
            }

            string dirName = prop.Name;
            if (skipDirectives.Contains(dirName)) {
                continue;
            }

            if (dirName is "if" or "else-if" or "else") {
                continue;
            }

            if (dirName == "show") {
                var expr = ParseCondition(prop, scope);
                if (expr is not null) {
                    result.Show = expr;
                }

                continue;
            }

            if (dirName == "for") {
                continue;
            }

            if (dirName == "bind") {
                if (prop.Modifiers.Count > 0) {
                    _host.Report(
                        absStart,
                        absEnd,
                        $"暂不支持 v-bind 修饰符 .{string.Join(".", prop.Modifiers)}"
                    );

                    result.DirectiveErrors = true;
                    continue;
                }

                string? argName = prop.Arg;
                if (string.IsNullOrEmpty(argName)) {
                    _host.Report(
                        absStart,
                        absEnd,
                        "v-bind 需要指定属性名",
                        "例如 :enabled=\"count > 0\""
                    );

                    result.DirectiveErrors = true;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(prop.ExpContent)) {
                    _host.Report(absStart, absEnd, $"绑定 :{argName} 缺少表达式");
                    result.DirectiveErrors = true;
                    continue;
                }

                string code = prop.ExpContent!;
                int expOffset = _host.TemplateStart + prop.ExpStart;
                string trimmed = code.Trim();
                int trimmedStart = expOffset + (code.Length - code.TrimStart().Length);
                if (argName == "class") {
                    var classes = _host.Analyzer.ParseClassBinding(trimmed, trimmedStart, scope);
                    if (classes is not null) {
                        foreach ((string key, var when) in classes) {
                            result.DynamicClasses.Add(new ParsedDynamicClass { Key = key, When = when, Prop = prop });
                        }
                    }

                    continue;
                }

                if (argName == "key") {
                    var lowered = _host.Analyzer.ParseTemplateExpression(
                        trimmed,
                        trimmedStart,
                        scope,
                        LowerContextKind.TemplateRead
                    );

                    if (lowered is not null) {
                        result.HasKey = true;
                        result.KeyExpr = lowered.Expr;
                        result.KeyProp = prop;
                    }

                    continue;
                }

                if (argName == "style") {
                    _host.Report(
                        absStart,
                        absEnd,
                        "暂不支持 :style 绑定",
                        "请使用 :class 与 scoped CSS"
                    );

                    result.DirectiveErrors = true;
                    continue;
                }

                var bound = _host.Analyzer.ParseTemplateExpression(
                    trimmed,
                    trimmedStart,
                    scope,
                    LowerContextKind.TemplateRead
                );

                if (bound is not null) {
                    result.BoundAttrs.Add(new ParsedBoundAttr {
                        Name = argName,
                        Expr = bound.Expr,
                        Raw = code,
                        Prop = prop,
                        ExprOffset = trimmedStart
                    });
                }

                continue;
            }

            if (dirName == "on") {
                if (prop.Modifiers.Count > 0) {
                    _host.Report(
                        absStart,
                        absEnd,
                        $"暂不支持事件修饰符 .{string.Join(".", prop.Modifiers)}",
                        "首版仅支持 @click，无修饰符"
                    );

                    result.DirectiveErrors = true;
                    continue;
                }

                string? eventName = prop.Arg;
                if (string.IsNullOrEmpty(eventName)) {
                    _host.Report(absStart, absEnd, "事件监听缺少事件名", "例如 @click=\"add\"");
                    result.DirectiveErrors = true;
                    continue;
                }

                if (meta.Kind == "component" && meta.Component is not null &&
                    !meta.Component.Emits.Any(e => e.Name == eventName)) {
                    _host.Report(
                        absStart,
                        absEnd,
                        $"子组件 <{el.Tag}> 没有声明事件 \"{eventName}\"",
                        $"已声明：{string.Join("、", meta.Component.Emits.Select(e => e.Name))}",
                        "UNKNOWN_EVENT"
                    );

                    continue;
                }

                if (string.IsNullOrWhiteSpace(prop.ExpContent)) {
                    _host.Report(absStart, absEnd, $"事件 @{eventName} 缺少处理函数");
                    result.DirectiveErrors = true;
                    continue;
                }

                string code = prop.ExpContent!;
                int expOffset = _host.TemplateStart + prop.ExpStart;
                string trimmed = code.Trim();
                int trimmedStart = expOffset + (code.Length - code.TrimStart().Length);
                var handler = _host.Analyzer.ParseTemplateEvent(trimmed, trimmedStart, scope);
                if (handler is not null) {
                    result.Events.Add(new ParsedEvent { Name = eventName, Expr = handler, Prop = prop });
                }

                continue;
            }

            if (dirName == "model") {
                if (prop.Modifiers.Count > 0) {
                    _host.Report(
                        absStart,
                        absEnd,
                        $"暂不支持 v-model 修饰符 .{string.Join(".", prop.Modifiers)}",
                        "v-model 会按目标类型自动处理布尔、数字和字符串",
                        "UNSUPPORTED_DIRECTIVE"
                    );

                    result.DirectiveErrors = true;
                    continue;
                }

                bool isComponent = meta.Kind == "component";
                bool isNativeModel = meta.Kind == "native" && meta.Native is not null &&
                                     !string.IsNullOrEmpty(meta.Native.ModelProp) &&
                                     !string.IsNullOrEmpty(meta.Native.ModelEvent);
                if (!isComponent && !isNativeModel) {
                    string targetTag = meta.Native?.Tag ?? el.Tag;
                    _host.Report(
                        absStart,
                        absEnd,
                        $"<{targetTag}> 不支持 v-model",
                        "v-model 只能用于带 model 声明的原生输入控件或局部组件",
                        "UNSUPPORTED_DIRECTIVE"
                    );

                    result.DirectiveErrors = true;
                    continue;
                }

                if (!isComponent && !string.IsNullOrEmpty(prop.Arg)) {
                    _host.Report(
                        absStart,
                        absEnd,
                        $"原生控件 <{meta.Native!.Tag}> 的 v-model 不支持参数 :{prop.Arg}",
                        "原生控件使用固定的模型属性",
                        "UNSUPPORTED_DIRECTIVE"
                    );

                    result.DirectiveErrors = true;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(prop.ExpContent)) {
                    _host.Report(absStart, absEnd, "v-model 缺少绑定表达式", "例如 v-model=\"count\"");
                    result.DirectiveErrors = true;
                    continue;
                }

                string code = prop.ExpContent!;
                int expOffset = _host.TemplateStart + prop.ExpStart;
                string trimmed = code.Trim();
                int trimmedStart = expOffset + (code.Length - code.TrimStart().Length);
                var target = _host.Analyzer.ParseTemplateModel(trimmed, trimmedStart, scope);
                if (target is null) {
                    result.DirectiveErrors = true;
                    continue;
                }

                result.Models.Add(new ParsedModel {
                    Arg = prop.Arg ?? "",
                    Prop = prop,
                    ReadExpr = target.ReadExpr,
                    Target = target.Target,
                    Type = target.Type
                });

                continue;
            }

            _host.Report(
                absStart,
                absEnd,
                $"暂不支持的指令 v-{dirName}",
                "首版支持 v-if、v-else-if、v-else、v-show、v-for、:prop、@event、v-model 和 :class",
                "UNSUPPORTED_DIRECTIVE"
            );

            result.DirectiveErrors = true;
        }

        return result;
    }

    private IrNode? CompileForElement(TemplateElement el, TemplateProp dir, Scope parentScope)
    {
        int locStart = _host.TemplateStart + el.Start;
        int locEnd = _host.TemplateStart + el.End;
        var conflict = GetDirectives(el).FirstOrDefault(d => d.Name is "if" or "else-if" or "else");
        if (conflict is not null) {
            _host.Report(
                locStart,
                locEnd,
                $"v-{conflict.Name} 不能与 v-for 写在同一个节点上",
                "把 v-for 放在外层容器，或在内部节点上使用 v-if",
                "UNSUPPORTED_DIRECTIVE"
            );

            return null;
        }

        string code = dir.ExpContent ?? "";
        var match = Regex.Match(
            code,
            @"^\s*(?:(?<open>\()\s*)?([A-Za-z_$][A-Za-z0-9_$]*)(?:\s*,\s*([A-Za-z_$][A-Za-z0-9_$]*))?(?(open)\s*\))\s+(?:in|of)\s+([\s\S]+?)\s*$"
        );

        if (!match.Success) {
            _host.Report(
                _host.TemplateStart + dir.Start,
                _host.TemplateStart + dir.End,
                "v-for 语法暂不支持",
                "例如 v-for=\"song in songs\" 或 v-for=\"(song, i) in songs\""
            );

            return null;
        }

        string itemName = match.Groups[1].Value;
        string? indexName = match.Groups[2].Success ? match.Groups[2].Value : null;
        if (indexName == itemName) {
            _host.Report(locStart, locEnd, "v-for 的行变量和下标不能同名");
            return null;
        }

        string sourceCode = match.Groups[3].Value;
        int codeStart = _host.TemplateStart + dir.ExpStart;
        int sourceOffset = codeStart + match.Groups[3].Index;
        string trimmedSource = sourceCode.Trim();
        int sourceAbs = sourceOffset + (sourceCode.Length - sourceCode.TrimStart().Length);
        var lowered = _host.Analyzer.ParseTemplateExpression(
            trimmedSource,
            sourceAbs,
            parentScope,
            LowerContextKind.TemplateRead
        );

        if (lowered is null) {
            return null;
        }

        if (lowered.Type.Kind != TypeKind.Array && lowered.Type.Kind != TypeKind.Any) {
            _host.Report(
                sourceOffset,
                sourceOffset + sourceCode.Length,
                $"v-for 数据源必须是数组，当前为 {TypeOps.TypeToString(lowered.Type)}",
                "列表数据请用 ref([...]) 声明数组"
            );

            return null;
        }

        var elementType = lowered.Type.Kind == TypeKind.Array
            ? lowered.Type.Element ?? TsType.Any()
            : TsType.Any();

        var rowScope = _host.Analyzer.CreateRowScope(parentScope, itemName, elementType,
            indexName is null ? null : (indexName, TsType.Number()));

        var keyDir = el.Props.FirstOrDefault(p =>
            p.IsDirective && p.Name == "bind" && p.Arg == "key");

        if (keyDir is null) {
            _host.Report(
                locStart,
                _host.TemplateStart + el.Start + 1,
                "v-for 缺少稳定的 :key 主键",
                "例如 :key=\"song.id\"，主键必须唯一且稳定"
            );
        }

        var body = CompileSingleElement(el, rowScope, new[] { "for" });
        if (body is null) {
            return null;
        }

        Expr keyExpr = new LiteralExpr { Value = 0.0, Type = TsType.Number() };
        if (!string.IsNullOrWhiteSpace(keyDir?.ExpContent)) {
            string keyCode = keyDir!.ExpContent!;
            int keyOffset = _host.TemplateStart + keyDir.ExpStart;
            string trimmedKey = keyCode.Trim();
            int keyStart = keyOffset + (keyCode.Length - keyCode.TrimStart().Length);
            var loweredKey = _host.Analyzer.ParseTemplateExpression(
                trimmedKey,
                keyStart,
                rowScope,
                LowerContextKind.TemplateRead
            );

            if (loweredKey is not null) {
                if (loweredKey.Type.Kind is not (TypeKind.Number or TypeKind.String or TypeKind.Boolean)) {
                    _host.Report(
                        keyOffset,
                        keyOffset + keyCode.Length,
                        ":key 必须是 number、string 或 boolean 标量，保证可哈希",
                        "例如 :key=\"song.id\""
                    );
                }

                keyExpr = loweredKey.Expr;
            }
        }

        return new IrNode {
            Id = _host.NextId(),
            Kind = "list",
            SourceTag = el.Tag,
            Source = _host.FullSource.Loc(locStart, locEnd),
            Style = new ResolvedStyle(),
            Attrs = new Dictionary<string, AttrBinding>(),
            Events = new Dictionary<string, Expr>(),
            Children = new List<IrNode>(),
            List = new ListData {
                Source = lowered.Expr,
                ItemName = itemName,
                IndexName = indexName,
                ItemType = elementType,
                Key = keyExpr,
                Body = body
            }
        };
    }

    private static bool ShouldUseBorder(ResolvedStyle style)
    {
        if (style.Base.Background.HasValue || style.Base.Radius.HasValue) {
            return true;
        }

        if (style.Dynamic.TryGetValue("background", out var bg) && bg.Count > 0) {
            return true;
        }

        if (style.Dynamic.TryGetValue("radius", out var radius) && radius.Count > 0) {
            return true;
        }

        if (style.Dynamic.TryGetValue("padding", out var padding) && padding.Count > 0) {
            return true;
        }

        return false;
    }

    private static string NormalizeAttrName(string name)
    {
        return Regex.Replace(name, "[A-Z]", m => "-" + m.Value.ToLowerInvariant());
    }

    private static string SerializeAttrName(string original, string normalized)
    {
        return original == normalized ? normalized : original;
    }

    private static TsType MetaPropType(string type)
    {
        return type switch {
            "number" => TsType.Number(),
            "string" => TsType.String(),
            "boolean" => TsType.Boolean(),
            "color" => TsType.String(),
            "enum" => TsType.String(),
            _ => TsType.Any()
        };
    }

    private TsType? ExpectedTypeForProp(MetadataComponent? component, string name)
    {
        string normalized = NormalizeAttrName(name);
        if (CommonPropTypes.TryGetValue(normalized, out var common)) {
            return common;
        }

        if (component is not null && component.Properties.TryGetValue(name, out var prop)) {
            return MetaPropType(prop.Type);
        }

        return null;
    }

    private MetadataProperty? FindMetaProp(MetadataComponent? native, string normalized)
    {
        if (native is not null) {
            if (native.Properties.TryGetValue(normalized, out var prop)) {
                return prop;
            }

            string camel = Regex.Replace(normalized, "-([a-z])", m => m.Groups[1].Value.ToUpperInvariant());
            if (native.Properties.TryGetValue(camel, out var camelProp)) {
                return camelProp;
            }
        }

        if (_host.Meta.CommonProperties.TryGetValue(normalized, out var common)) {
            return common;
        }

        return null;
    }

    private static string KindOfType(TsType type)
    {
        return type.Kind switch {
            TypeKind.Number => "number",
            TypeKind.String => "string",
            TypeKind.Boolean => "boolean",
            _ => "any"
        };
    }

    private static (bool Ok, object? Value) ParseStaticPrimitive(
        string type,
        string raw,
        List<string>? values,
        Action<string, string?> report
    )
    {
        switch (type) {
            case "number": {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0 ||
                    !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ||
                    double.IsNaN(n) || double.IsInfinity(n)) {
                    report($"属性需要数字，实际为 \"{raw}\"", "例如 height=\"68\" 或 :height=\"68\"");
                    return (false, null);
                }

                return (true, n);
            }
            case "boolean": {
                if (raw == "" || raw == "true") {
                    return (true, true);
                }

                if (raw == "false") {
                    return (true, false);
                }

                report($"布尔属性只接受 \"true\" 或 \"false\"，实际为 \"{raw}\"", "动态值请使用 :enabled=\"count > 0\"");
                return (false, null);
            }
            case "color": {
                if (Styles.ParseColor(raw) is null) {
                    report($"无法解析颜色 \"{raw}\"", "请使用 #rgb、#rrggbb、#rrggbbaa 或 rgb()");
                    return (false, null);
                }

                return (true, raw);
            }
            case "enum": {
                if (values is not null && !values.Contains(raw.Trim())) {
                    report($"属性值 \"{raw}\" 不在允许范围内", $"允许值：{string.Join("、", values)}");
                    return (false, null);
                }

                return (true, raw.Trim());
            }
            default:
                return (true, raw);
        }
    }

    private void ApplyCommonAttrs(IrNode node, MetadataComponent? native, ParsedProps parsed)
    {
        foreach (var attr in parsed.StaticAttrs) {
            string normalized = NormalizeAttrName(attr.Name);
            var expected = ExpectedTypeForProp(native, SerializeAttrName(attr.Name, normalized));
            if (expected is null) {
                if (native is not null) {
                    ReportUnknownAttr(attr.Prop, attr.Name, native);
                } else {
                    ReportUnknownMarkupAttr(attr.Prop, attr.Name);
                }

                continue;
            }

            var metaProp = FindMetaProp(native, normalized);
            (bool ok, object? value) = ParseStaticPrimitive(
                metaProp?.Type ?? KindOfType(expected),
                attr.Raw,
                metaProp?.Values,
                (message, suggestion) => {
                    _host.Report(
                        _host.TemplateStart + attr.Prop.Start,
                        _host.TemplateStart + attr.Prop.End,
                        $"{attr.Name}: {message}",
                        suggestion,
                        "INVALID_ATTRIBUTE"
                    );
                }
            );

            if (ok) {
                node.Attrs[normalized] = new AttrBinding {
                    HasStatic = true,
                    Static = value,
                    Type = metaProp?.Type ?? KindOfType(expected)
                };
            }
        }

        foreach (var attr in parsed.BoundAttrs) {
            string normalized = NormalizeAttrName(attr.Name);
            var expected = ExpectedTypeForProp(native, SerializeAttrName(attr.Name, normalized));
            if (expected is null) {
                if (native is not null) {
                    ReportUnknownAttr(attr.Prop, attr.Name, native);
                } else {
                    ReportUnknownMarkupAttr(attr.Prop, attr.Name);
                }

                continue;
            }

            var metaProp = FindMetaProp(native, normalized);
            if (metaProp is not null && !metaProp.Bindable) {
                _host.Report(
                    _host.TemplateStart + attr.Prop.Start,
                    _host.TemplateStart + attr.Prop.End,
                    $"属性 {attr.Name} 不支持动态绑定",
                    "请使用静态值"
                );

                continue;
            }

            if (!TypeOps.IsAssignable(attr.Expr.Type, expected)) {
                _host.Report(
                    attr.ExprOffset,
                    attr.ExprOffset + attr.Raw.Length,
                    $"属性 :{attr.Name} 的类型不匹配：需要 {TypeOps.TypeToString(expected)}，实际为 {TypeOps.TypeToString(attr.Expr.Type)}",
                    "检查 ref 初值或 props 类型",
                    "TYPE_MISMATCH"
                );

                continue;
            }

            if (metaProp?.Type == "color" && attr.Expr is not LiteralExpr) {
                _host.Report(
                    attr.ExprOffset,
                    attr.ExprOffset + attr.Raw.Length,
                    $"属性 :{attr.Name} 暂不支持动态颜色表达式",
                    "请使用 class 与 scoped CSS 或 Tailwind 颜色类，例如 :class=\"{ active }\"",
                    "UNSUPPORTED_ATTRIBUTE"
                );

                continue;
            }

            if (metaProp?.Type == "enum" && attr.Expr is LiteralExpr enumLiteral &&
                metaProp.Values is not null &&
                !metaProp.Values.Contains(LiteralToText(enumLiteral.Value))) {
                _host.Report(
                    attr.ExprOffset,
                    attr.ExprOffset + attr.Raw.Length,
                    $"属性 {attr.Name} 的值 \"{LiteralToText(enumLiteral.Value)}\" 不在允许范围内",
                    $"允许值：{string.Join("、", metaProp.Values)}"
                );

                continue;
            }

            if (metaProp?.Type == "color" && attr.Expr is LiteralExpr { Value: string colorText } &&
                Styles.ParseColor(colorText) is null) {
                _host.Report(
                    attr.ExprOffset,
                    attr.ExprOffset + attr.Raw.Length,
                    $"无法解析颜色 \"{colorText}\""
                );

                continue;
            }

            if (attr.Expr is LiteralExpr literal) {
                node.Attrs[normalized] = new AttrBinding {
                    HasStatic = true,
                    Static = literal.Value,
                    Type = metaProp?.Type ?? KindOfType(expected)
                };
            } else {
                node.Attrs[normalized] = new AttrBinding {
                    Expr = attr.Expr,
                    Type = metaProp?.Type ?? KindOfType(expected)
                };
            }
        }
    }

    private static string LiteralToText(object? value)
    {
        return value switch {
            null => "null",
            bool b => b ? "true" : "false",
            double d => TypeOps.FormatInvariant(d),
            _ => value.ToString() ?? ""
        };
    }

    private void ReportUnknownAttr(TemplateProp prop, string name, MetadataComponent native)
    {
        var allowed = native.Properties.Keys.Concat(_host.Meta.CommonProperties.Keys);
        _host.Report(
            _host.TemplateStart + prop.Start,
            _host.TemplateStart + prop.End,
            $"<{native.Tag}> 不支持属性 \"{name}\"",
            $"可用属性：{string.Join("、", allowed)}；样式请使用 class 与 <style scoped>",
            "UNKNOWN_ATTRIBUTE"
        );
    }

    private void ReportUnknownMarkupAttr(TemplateProp prop, string name)
    {
        _host.Report(
            _host.TemplateStart + prop.Start,
            _host.TemplateStart + prop.End,
            $"元素不支持属性 \"{name}\"",
            "首版只支持 class、:class、@click、v-if/v-show/v-for 和通用尺寸/启用属性",
            "UNKNOWN_ATTRIBUTE"
        );
    }

    private void ValidateNativeEvent(IrNode node, MetadataComponent native, ParsedEvent ev)
    {
        if (!native.Signals.ContainsKey(ev.Name)) {
            _host.Report(
                _host.TemplateStart + ev.Prop.Start,
                _host.TemplateStart + ev.Prop.End,
                $"<{native.Tag}> 不支持事件 @{ev.Name}",
                $"可用事件：{string.Join("、", native.Signals.Keys)}",
                "UNKNOWN_EVENT"
            );

            return;
        }

        node.Events[ev.Name] = ev.Expr;
    }

    private void ReportUnexpectedEvents(IrNode node, MetadataComponent? native, ParsedProps parsed)
    {
        foreach (var ev in parsed.Events) {
            _host.Report(
                _host.TemplateStart + ev.Prop.Start,
                _host.TemplateStart + ev.Prop.End,
                $"<{native?.Tag ?? node.SourceTag}> 不支持事件 @{ev.Name}",
                native is not null
                    ? $"可用事件：{string.Join("、", native.Signals.Keys)}"
                    : "容器和文本节点不接受事件，请写在 Button 上",
                "UNKNOWN_EVENT"
            );
        }
    }

    private void CheckTextAttrConflict(IrNode node, TemplateElement el)
    {
        if (!node.Attrs.ContainsKey("text")) {
            return;
        }

        bool hasChildrenText = !string.IsNullOrEmpty(node.Text?.StaticText) || node.Text?.Expr is not null;
        if (hasChildrenText) {
            _host.Report(
                _host.TemplateStart + el.Start,
                _host.TemplateStart + el.End,
                $"<{el.Tag}> 同时设置了 text 属性和子文本",
                "只保留其中一种写法",
                "INVALID_ATTRIBUTE"
            );
        }
    }

    private void ReportMenuError(TemplateNode target, string message)
    {
        _host.Report(_host.TemplateStart + target.Start, _host.TemplateStart + target.End, message,
            "在容器内使用 <template #contextmenu><MenuItem @click=\"action\">操作</MenuItem></template>",
            "INVALID_CONTEXT_MENU");
    }

    private static bool MenuWhitespace(TemplateNode child) =>
        child is TemplateComment || child is TemplateText t && string.IsNullOrWhiteSpace(t.Content);

    private void CompileContextMenu(TemplateElement slot, Scope scope, IrNode owner)
    {
        if (slot.Props is not [{ Name: "slot", Arg: "contextmenu", HasValue: false, Modifiers.Count: 0 }]) {
            ReportMenuError(slot, "只支持无参数的 #contextmenu 插槽");
            return;
        }
        if (owner.ContextMenu is not null) {
            ReportMenuError(slot, "同一容器只能声明一个 #contextmenu 插槽");
            return;
        }

        var entries = owner.ContextMenu = new List<ContextMenuEntry>();
        foreach (var child in slot.Children) {
            if (MenuWhitespace(child)) continue;
            if (child is not TemplateElement item ||
                ResolveElementMeta(item.Tag) is not { Native.Kind: "menu-item" or "menu-separator" } meta) {
                ReportMenuError(child, "#contextmenu 只能包含 MenuItem 和 MenuSeparator");
                continue;
            }
            if (meta.Native.Kind == "menu-separator") {
                if (item.Props.Count != 0 || !item.Children.All(MenuWhitespace) ||
                    entries.Count == 0 || entries[^1].Label is null) {
                    ReportMenuError(item, "空的 <MenuSeparator /> 只能用于两个菜单项之间");
                } else {
                    entries.Add(new ContextMenuEntry(null, null));
                }
                continue;
            }
            if (item.Props is not [{ IsDirective: true, Name: "on", Arg: "click" }]) {
                ReportMenuError(item, "MenuItem 需要且只接受一个 @click 事件");
                continue;
            }

            var parsed = ParseElementProps(item, scope, meta, new());
            var label = CompileTextChildren(item, scope);
            if (label is null) {
                ReportMenuError(item, "菜单项缺少标题");
            } else if (parsed.Events is [var click]) {
                entries.Add(new ContextMenuEntry(label, click.Expr));
            }
        }
        if (entries.Count == 0 && slot.Children.All(MenuWhitespace)) {
            ReportMenuError(slot, "右键菜单至少需要一个 MenuItem");
        } else if (entries.Count != 0 && entries[^1].Label is null) {
            ReportMenuError(slot, "右键菜单不能以分隔线结尾");
        }
    }

    private void PopupError(TemplateNode node, string message)
    {
        _host.Report(_host.TemplateStart + node.Start, _host.TemplateStart + node.End, message,
            "在锚点容器内放置 <Popup v-model=\"open\" placement=\"top\" gap=\"8\">…</Popup>",
            "INVALID_POPUP");
    }

    private void CompilePopup(TemplateElement element, Scope scope, IrNode owner, ElementMeta meta)
    {
        if (owner.Popup != null) {
            PopupError(element, "同一容器只能声明一个 Popup");
            return;
        }
        if (element.Props.Any(p => p.IsDirective ? p.Name != "model" : p.Name is not ("placement" or "gap"))) {
            PopupError(element, "Popup 只接受 v-model 以及静态 placement、gap 属性，其他样式请写在内容节点上");
            return;
        }
        var parsed = ParseElementProps(element, scope, meta, new());
        if (parsed.DirectiveErrors) return;
        if (parsed.Models is not [{ Type.Kind: TypeKind.Boolean } model]) {
            PopupError(element, "Popup 需要一个可写的布尔型 v-model");
            return;
        }
        var placement = parsed.StaticAttrs.FirstOrDefault(a => a.Name == "placement")?.Raw ?? "bottom";
        var gap = parsed.StaticAttrs.FirstOrDefault(a => a.Name == "gap")?.Raw ?? "0";
        if (parsed.StaticAttrs.GroupBy(a => a.Name).Any(g => g.Count() > 1) ||
            placement is not ("top" or "bottom" or "left" or "right") ||
            !double.TryParse(gap, NumberStyles.Float, CultureInfo.InvariantCulture, out double distance) ||
            !float.IsFinite((float)distance) || distance < 0) {
            PopupError(element, "placement 仅支持 top、bottom、left、right，gap 需要非负数，属性不可重复");
            return;
        }
        var body = new IrNode { SourceTag = "Popup" };
        CompileContainerChildren(element, scope, body);
        if (body.Children.Count != 1) {
            PopupError(element, "Popup 需要且只接受一个内容根节点");
            return;
        }
        owner.Popup = new PopupBinding(model.Target, model.ReadExpr, placement, distance, body.Children[0]);
    }

    private void CompileContainerChildren(TemplateElement el, Scope scope, IrNode node, bool allowMenu = false)
    {
        var childElements = new List<TemplateNode>();
        foreach (var child in el.Children) {
            if (child is TemplateComment) {
                continue;
            }

            if (child is TemplateElement popup && ResolveElementMeta(popup.Tag) is { Native.Kind: "popup" } meta) {
                if (allowMenu) CompilePopup(popup, scope, node, meta);
                else PopupError(popup, "请将 Popup 放在锚点容器内");
                continue;
            }

            if (child is TemplateElement { Tag: "template" } slot &&
                slot.Props.Any(p => p.IsDirective && p.Name == "slot")) {
                if (allowMenu) CompileContextMenu(slot, scope, node);
                else ReportMenuError(slot, "请将 #contextmenu 放在列表行的容器上");
                continue;
            }

            if (child is TemplateElement) {
                childElements.Add(child);
                continue;
            }

            if (child is TemplateText text) {
                if (text.Content.Trim().Length != 0) {
                    string preview = text.Content.Trim();
                    if (preview.Length > 16) {
                        preview = preview.Substring(0, 16);
                    }

                    _host.Report(
                        _host.TemplateStart + child.Start,
                        _host.TemplateStart + child.End,
                        $"容器 <{node.SourceTag}> 不能直接包含文本 \"{preview}\"",
                        "请用 <span> 或 <Label> 包裹文本",
                        "INVALID_CHILD"
                    );
                }

                continue;
            }

            if (child is TemplateInterpolation) {
                _host.Report(
                    _host.TemplateStart + child.Start,
                    _host.TemplateStart + child.End,
                    $"容器 <{node.SourceTag}> 不能直接包含插值",
                    "请把插值放进 <span> 或 <Label>",
                    "INVALID_CHILD"
                );
            }
        }

        node.Children.AddRange(CompileElementAsSiblings(childElements, scope));
    }

    private static void ApplyChildAlignment(IrNode node, ResolvedStyle style)
    {
        string? alignItems = style.Base.AlignItems;
        if (alignItems is null) {
            return;
        }

        foreach (var child in node.Children) {
            if (child.Kind is "branch" or "list") {
                continue;
            }

            if (node.Direction == "row") {
                string v = alignItems switch {
                    "center" => "center",
                    "flex-end" => "bottom",
                    "flex-start" => "top",
                    _ => "stretch"
                };

                child.Attrs["__valign"] = new AttrBinding { HasStatic = true, Static = v, Type = "__internal" };
            } else {
                string h = alignItems switch {
                    "center" => "center",
                    "flex-end" => "right",
                    "flex-start" => "left",
                    _ => "stretch"
                };

                child.Attrs["__halign"] = new AttrBinding { HasStatic = true, Static = h, Type = "__internal" };
            }
        }
    }

    private static string? CommonAttrToStyleKey(string name)
    {
        return NormalizeAttrName(name) switch {
            "width" => "width",
            "height" => "height",
            "min-width" => "minWidth",
            "max-width" => "maxWidth",
            "min-height" => "minHeight",
            "max-height" => "maxHeight",
            "flex" => "flex",
            _ => null
        };
    }

    private TextContent? CompileTextChildren(TemplateElement el, Scope scope)
    {
        var rawParts = new List<(bool IsExpr, string? Text, Expr? Expr, TsType? Type)>();
        foreach (var child in el.Children) {
            if (child is TemplateComment) {
                continue;
            }

            if (child is TemplateElement childElement) {
                _host.Report(
                    _host.TemplateStart + child.Start,
                    _host.TemplateStart + child.End,
                    $"<{el.Tag}> 不能包含子元素 <{childElement.Tag}>",
                    "文本控件只接受文本或 {{ }} 插值；需要复杂内容时在 button 内使用 DSL 或外层容器",
                    "INVALID_CHILD"
                );

                continue;
            }

            if (child is TemplateText textNode) {
                string content = textNode.Content;
                if (content.Contains('\n')) {
                    content = Regex.Replace(content, @"[ \t]*\n\s*", " ");
                }

                if (content.Trim().Length == 0) {
                    if (content == " " && rawParts.Count > 0) {
                        rawParts.Add((false, " ", null, null));
                    }

                    continue;
                }

                rawParts.Add((false, content, null, null));
                continue;
            }

            if (child is TemplateInterpolation interp) {
                string code = interp.Content;
                int baseOffset = _host.TemplateStart + interp.ContentStart;
                string trimmed = code.Trim();
                if (trimmed.Length == 0) {
                    _host.Report(
                        _host.TemplateStart + child.Start,
                        _host.TemplateStart + child.End,
                        "插值表达式为空"
                    );

                    continue;
                }

                int leading = code.Length - code.TrimStart().Length;
                var lowered = _host.Analyzer.ParseTemplateExpression(
                    trimmed,
                    baseOffset + leading,
                    scope,
                    LowerContextKind.TemplateRead
                );

                if (lowered is not null) {
                    rawParts.Add((true, null, lowered.Expr, lowered.Type));
                }
            }
        }

        // 去掉两端空白
        while (rawParts.Count > 0 && !rawParts[0].IsExpr) {
            string trimmed = (rawParts[0].Text ?? "").TrimStart();
            if (trimmed.Length == 0) {
                rawParts.RemoveAt(0);
            } else {
                rawParts[0] = (false, trimmed, null, null);
                break;
            }
        }

        while (rawParts.Count > 0 && !rawParts[^1].IsExpr) {
            string trimmed = (rawParts[^1].Text ?? "").TrimEnd();
            if (trimmed.Length == 0) {
                rawParts.RemoveAt(rawParts.Count - 1);
            } else {
                rawParts[^1] = (false, trimmed, null, null);
                break;
            }
        }

        if (rawParts.Count == 0) {
            return null;
        }

        var merged = new List<(bool IsExpr, string? Text, Expr? Expr, TsType? Type)>();
        foreach (var part in rawParts) {
            if (!part.IsExpr && merged.Count > 0 && !merged[^1].IsExpr) {
                merged[^1] = (false, (merged[^1].Text ?? "") + (part.Text ?? ""), null, null);
            } else {
                merged.Add(part);
            }
        }

        if (merged.Count == 1 && !merged[0].IsExpr) {
            return new TextContent { StaticText = merged[0].Text ?? "" };
        }

        if (merged.Count == 1 && merged[0].IsExpr && merged[0].Type?.Kind == TypeKind.String) {
            return new TextContent { Expr = merged[0].Expr };
        }

        var parts = new List<object>();
        foreach (var part in merged) {
            if (part.IsExpr) {
                parts.Add(part.Expr!);
            } else {
                parts.Add(part.Text ?? "");
            }
        }

        var templateExpr = new TemplateExpr {
            Parts = parts,
            Type = TsType.String(),
            Loc = _host.FullSource.Loc(_host.TemplateStart + el.Start, _host.TemplateStart + el.End)
        };

        return new TextContent { Expr = templateExpr };
    }

    private IrNode CompileComponentElement(
        TemplateElement el,
        Scope scope,
        IrNode node,
        ParsedProps parsed,
        ComponentRefInfo info
    )
    {
        node.Kind = "component";
        node.Component = info;
        node.ComponentProps = new Dictionary<string, ComponentPropBinding>();
        node.ComponentEvents = new Dictionary<string, Expr>();
        var propsByName = info.Props.ToDictionary(p => p.Name);
        var emitsByName = info.Emits.ToDictionary(e => e.Name);
        var seen = new HashSet<string>();
        foreach (var attr in parsed.StaticAttrs) {
            if (!propsByName.TryGetValue(attr.Name, out var prop)) {
                _host.Report(
                    _host.TemplateStart + attr.Prop.Start,
                    _host.TemplateStart + attr.Prop.End,
                    $"子组件 <{el.Tag}> 没有 prop \"{attr.Name}\"",
                    $"可用 props：{string.Join("、", info.Props.Select(p => p.Name))}",
                    "UNKNOWN_PROP"
                );

                continue;
            }

            (bool ok, object? primitive) = ParseStaticPrimitive(
                KindOfType(prop.Type),
                attr.Raw,
                null,
                (message, suggestion) => {
                    _host.Report(
                        _host.TemplateStart + attr.Prop.Start,
                        _host.TemplateStart + attr.Prop.End,
                        $"{attr.Name}: {message}",
                        suggestion,
                        "INVALID_PROP"
                    );
                }
            );

            if (ok) {
                node.ComponentProps[attr.Name] = new ComponentPropBinding {
                    HasLiteral = true,
                    Literal = primitive,
                    Type = prop.Type
                };

                seen.Add(attr.Name);
            }
        }

        foreach (var attr in parsed.BoundAttrs) {
            if (!propsByName.TryGetValue(attr.Name, out var prop)) {
                _host.Report(
                    _host.TemplateStart + attr.Prop.Start,
                    _host.TemplateStart + attr.Prop.End,
                    $"子组件 <{el.Tag}> 没有 prop \"{attr.Name}\"",
                    $"可用 props：{string.Join("、", info.Props.Select(p => p.Name))}",
                    "UNKNOWN_PROP"
                );

                continue;
            }

            if (!TypeOps.IsAssignable(attr.Expr.Type, prop.Type)) {
                _host.Report(
                    attr.ExprOffset,
                    attr.ExprOffset + attr.Raw.Length,
                    $"prop :{attr.Name} 类型不匹配：需要 {TypeOps.TypeToString(prop.Type)}，实际为 {TypeOps.TypeToString(attr.Expr.Type)}",
                    "检查父组件 ref 与子组件 defineProps 声明",
                    "TYPE_MISMATCH"
                );

                continue;
            }

            seen.Add(attr.Name);
            if (attr.Expr is LiteralExpr literal) {
                node.ComponentProps[attr.Name] = new ComponentPropBinding {
                    HasLiteral = true,
                    Literal = literal.Value,
                    Expr = attr.Expr,
                    Type = prop.Type
                };
            } else {
                node.ComponentProps[attr.Name] = new ComponentPropBinding {
                    Expr = attr.Expr,
                    Type = prop.Type
                };
            }
        }

        foreach (var model in parsed.Models) {
            string modelProp = string.IsNullOrEmpty(model.Arg) ? "modelValue" : model.Arg;
            string modelEvent = "update:" + modelProp;
            int modelStart = _host.TemplateStart + model.Prop.Start;
            int modelEnd = _host.TemplateStart + model.Prop.End;
            if (!propsByName.TryGetValue(modelProp, out var prop)) {
                _host.Report(
                    modelStart,
                    modelEnd,
                    $"子组件 <{el.Tag}> 没有 prop \"{modelProp}\"",
                    $"在 defineProps 中声明 {modelProp}，或使用 v-model:prop 指定已有 prop",
                    "UNKNOWN_PROP"
                );

                continue;
            }

            if (!emitsByName.TryGetValue(modelEvent, out var emit)) {
                _host.Report(
                    modelStart,
                    modelEnd,
                    $"子组件 <{el.Tag}> 没有声明事件 \"{modelEvent}\"",
                    $"在 defineEmits 中声明 '{modelEvent}': [参数类型]",
                    "UNKNOWN_EVENT"
                );

                continue;
            }

            if (node.ComponentProps.ContainsKey(modelProp) ||
                node.ComponentEvents.ContainsKey(modelEvent) ||
                parsed.Events.Any(e => e.Name == modelEvent)) {
                _host.Report(
                    modelStart,
                    modelEnd,
                    $"v-model 与显式的 :{modelProp} / @{modelEvent} 重复绑定",
                    "只保留 v-model，或改用 :prop 与 @event 分开绑定",
                    "DUPLICATE_BINDING"
                );

                continue;
            }

            if (emit.Args.Count != 1) {
                _host.Report(
                    modelStart,
                    modelEnd,
                    $"事件 \"{modelEvent}\" 需要且只能有 1 个参数，实际为 {emit.Args.Count} 个",
                    "让 update 事件只接收一个更新后的值",
                    "TYPE_MISMATCH"
                );

                continue;
            }

            if (!TypeOps.IsAssignable(model.Type, prop.Type)) {
                _host.Report(
                    modelStart,
                    modelEnd,
                    $"v-model 类型不匹配：prop \"{modelProp}\" 需要 {TypeOps.TypeToString(prop.Type)}，绑定值为 {TypeOps.TypeToString(model.Type)}",
                    "检查父组件 ref 类型与子组件 defineProps 声明",
                    "TYPE_MISMATCH"
                );

                continue;
            }

            if (!TypeOps.IsAssignable(emit.Args[0], model.Type)) {
                _host.Report(
                    modelStart,
                    modelEnd,
                    $"事件 \"{modelEvent}\" 的参数类型为 {TypeOps.TypeToString(emit.Args[0])}，无法写回 {TypeOps.TypeToString(model.Type)}",
                    "让 update 事件的参数类型与父组件 ref 一致",
                    "TYPE_MISMATCH"
                );

                continue;
            }

            seen.Add(modelProp);
            node.ComponentProps[modelProp] = new ComponentPropBinding {
                Expr = model.ReadExpr,
                Type = prop.Type
            };
            node.ComponentEvents[modelEvent] = new ModelUpdateExpr {
                Target = model.Target,
                TargetType = model.Type,
                ArgIndex = 0,
                Type = TsType.Void()
            };
        }

        foreach (var prop in info.Props) {
            if (prop.Required && !seen.Contains(prop.Name)) {
                _host.Report(
                    _host.TemplateStart + el.Start,
                    _host.TemplateStart + el.Start + el.Tag.Length + 2,
                    $"缺少必需的 prop \"{prop.Name}\"",
                    $"为 <{el.Tag}> 传入 :{prop.Name}=\"...\"",
                    "MISSING_PROP"
                );
            }
        }

        foreach (var ev in parsed.Events) {
            if (!emitsByName.ContainsKey(ev.Name)) {
                _host.Report(
                    _host.TemplateStart + ev.Prop.Start,
                    _host.TemplateStart + ev.Prop.End,
                    $"子组件 <{el.Tag}> 没有声明事件 \"{ev.Name}\"",
                    $"已声明：{string.Join("、", info.Emits.Select(e => e.Name))}",
                    "UNKNOWN_EVENT"
                );

                continue;
            }

            node.ComponentEvents[ev.Name] = ev.Expr;
        }

        if (parsed.StaticClasses.Count > 0 || parsed.DynamicClasses.Count > 0) {
            _host.Report(
                _host.TemplateStart + el.Start,
                _host.TemplateStart + el.Start + el.Tag.Length + 2,
                $"局部组件 <{el.Tag}> 暂不支持 class",
                "请把样式写在子组件模板内部，或用 <div> 包裹一层",
                "UNSUPPORTED_ATTRIBUTE"
            );
        }

        if (node.Show is not null) {
            _host.Report(
                _host.TemplateStart + el.Start,
                _host.TemplateStart + el.Start + el.Tag.Length + 2,
                $"局部组件 <{el.Tag}> 暂不支持 v-show",
                "请用 v-if 或包裹一层 <div>",
                "UNSUPPORTED_DIRECTIVE"
            );

            node.Show = null;
        }

        if (info.DefaultSlot) {
            CompileContainerChildren(el, scope, node);
            if (node.Children.Count != 1) {
                _host.Report(_host.TemplateStart + el.Start, _host.TemplateStart + el.End,
                    $"原生组件 <{el.Tag}> 的默认插槽需要一个根节点",
                    "请用 VBox、HBox 或 Layers 包裹内容", "INVALID_NATIVE_SLOT");
            }
            return node;
        }

        foreach (var child in el.Children) {
            if (child is TemplateText t && t.Content.Trim().Length == 0) {
                continue;
            }

            if (child is TemplateComment) {
                continue;
            }

            _host.Report(
                _host.TemplateStart + child.Start,
                _host.TemplateStart + child.End,
                $"局部组件 <{el.Tag}> 首版不支持子节点或插槽"
            );

            break;
        }

        return node;
    }
}
