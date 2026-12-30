using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yuc.Ir;

/// <summary>UI IR 与相关 JSON 的显式读写，保证 Native AOT 下不依赖反射序列化。</summary>
public static class IrJson {
    public static readonly JsonSerializerOptions PrettyOptions = new() {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly JsonSerializerOptions CompactOptions = new() {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string ToPretty(JsonNode? node)
    {
        return (node?.ToJsonString(PrettyOptions) ?? "null") + "\n";
    }

    public static string ToCompact(JsonNode? node)
    {
        return node?.ToJsonString(CompactOptions) ?? "null";
    }

    public static void AddNode(JsonArray array, JsonNode? node)
    {
        array.Add(node);
    }

    public static JsonObject SerializeIr(UIIR ir)
    {
        var obj = new JsonObject {
            ["formatVersion"] = ir.FormatVersion,
            ["build"] = ir.Build,
            ["root"] = ir.Root
        };

        var blocks = new JsonObject();
        foreach ((string id, var block) in ir.Blocks) {
            blocks[id] = SerializeBlock(block);
        }

        obj["blocks"] = blocks;
        // 预览进程可能只知道框架的安装路径，随首帧发送合并后的应用动作与初值。
        if (ir.PreviewModules.Count > 0) {
            var modules = new JsonObject();
            foreach ((string moduleName, var module) in ir.PreviewModules) {
                var exports = new JsonObject();
                foreach ((string name, var info) in module.Exports) {
                    if (!info.HasPreviewInitial && info.PreviewActions is null) continue;
                    var preview = new JsonObject();
                    if (info.HasPreviewInitial) {
                        preview["initial"] = ValueNode(info.PreviewInitial);
                    }

                    if (info.PreviewActions is not null) {
                        preview["actions"] = new JsonArray(info.PreviewActions.Select(action => (JsonNode)new JsonObject {
                            ["type"] = action.Type, ["name"] = action.Name, ["value"] = ValueNode(action.Value)
                        }).ToArray());
                    }

                    exports[name] = new JsonObject { ["type"] = info.Type, ["preview"] = preview };
                }

                if (exports.Count == 0) continue;
                modules[moduleName] = new JsonObject { ["exports"] = exports };
            }

            obj["previewMetadata"] = new JsonObject { ["modules"] = modules };
        }
        return obj;
    }

    public static JsonObject SerializeBlock(IrBlock block)
    {
        var obj = new JsonObject {
            ["name"] = block.Name,
            ["id"] = block.Id,
            ["moduleName"] = block.ModuleName,
            ["namespace"] = block.Namespace,
            ["className"] = block.ClassName,
            ["props"] = SerializeProps(block.Props),
            ["emits"] = SerializeEmits(block.Emits),
            ["states"] = SerializeStates(block.States),
            ["functions"] = SerializeFunctions(block.Functions),
            ["root"] = SerializeNode(block.Root),
            ["styleRules"] = SerializeStyleRules(block.StyleRules)
        };

        if (block.Preview is not null) {
            obj["preview"] = SerializePreview(block.Preview);
        }

        obj["imports"] = new JsonArray(block.Imports.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        obj["sourceFile"] = block.SourceFile;
        return obj;
    }

    private static JsonArray SerializeProps(List<PropDecl> props)
    {
        var array = new JsonArray();
        foreach (var prop in props) {
            AddNode(array, new JsonObject {
                ["name"] = prop.Name,
                ["type"] = SerializeType(prop.Type),
                ["required"] = prop.Required
            });
        }

        return array;
    }

    private static JsonArray SerializeEmits(List<EmitDecl> emits)
    {
        var array = new JsonArray();
        foreach (var emit in emits) {
            AddNode(array, new JsonObject {
                ["name"] = emit.Name,
                ["args"] = new JsonArray(emit.Args.Select(a => (JsonNode?)SerializeType(a)).ToArray())
            });
        }

        return array;
    }

    private static JsonArray SerializeStates(List<StateDecl> states)
    {
        var array = new JsonArray();
        foreach (var state in states) {
            AddNode(array, new JsonObject {
                ["name"] = state.Name,
                ["type"] = SerializeType(state.Type),
                ["initial"] = SerializeExpr(state.Initial),
                ["writable"] = state.Writable
            });
        }

        return array;
    }

    private static JsonArray SerializeFunctions(List<FunctionDecl> functions)
    {
        var array = new JsonArray();
        foreach (var fn in functions) {
            AddNode(array, new JsonObject {
                ["name"] = fn.Name,
                ["params"] = new JsonArray(fn.Params.Select(p => (JsonNode?)new JsonObject {
                    ["name"] = p.Name,
                    ["type"] = SerializeType(p.Type)
                }).ToArray()),
                ["returns"] = SerializeType(fn.Returns),
                ["body"] = new JsonArray(fn.Body.Select(s => (JsonNode?)SerializeStmt(s)).ToArray()),
                ["loc"] = SerializeLoc(fn.Loc)
            });
        }

        return array;
    }

    private static JsonArray SerializeStyleRules(List<IrStyleRule> rules)
    {
        var array = new JsonArray();
        foreach (var rule in rules) {
            var declarations = new JsonObject();
            foreach ((string key, object? value) in rule.Declarations) {
                declarations[key] = ValueNode(value);
            }

            AddNode(array, new JsonObject {
                ["className"] = rule.ClassName,
                ["layer"] = rule.Layer,
                ["order"] = rule.Order,
                ["declarations"] = declarations
            });
        }

        return array;
    }

    private static JsonObject SerializePreview(PreviewData preview)
    {
        var obj = new JsonObject();
        if (preview.Width.HasValue) {
            obj["width"] = preview.Width.Value;
        }

        if (preview.Height.HasValue) {
            obj["height"] = preview.Height.Value;
        }

        if (preview.Props is not null) {
            var props = new JsonObject();
            foreach ((string key, object? value) in preview.Props) {
                props[key] = ValueNode(value);
            }

            obj["props"] = props;
        }

        if (preview.Title is not null) {
            obj["title"] = preview.Title;
        }

        return obj;
    }

    public static JsonNode? SerializeLoc(SourceLoc? loc)
    {
        if (loc is null) {
            return null;
        }

        var obj = new JsonObject {
            ["file"] = loc.File,
            ["line"] = loc.Line,
            ["column"] = loc.Column
        };

        if (loc.EndLine.HasValue) {
            obj["endLine"] = loc.EndLine.Value;
        }

        if (loc.EndColumn.HasValue) {
            obj["endColumn"] = loc.EndColumn.Value;
        }

        if (loc.Offset.HasValue) {
            obj["offset"] = loc.Offset.Value;
        }

        return obj;
    }

    public static JsonNode SerializeType(TsType type)
    {
        var obj = new JsonObject();
        switch (type.Kind) {
            case TypeKind.Number: obj["kind"] = "number"; break;
            case TypeKind.String: obj["kind"] = "string"; break;
            case TypeKind.Boolean: obj["kind"] = "boolean"; break;
            case TypeKind.Void: obj["kind"] = "void"; break;
            case TypeKind.Any: obj["kind"] = "any"; break;
            case TypeKind.Null: obj["kind"] = "null"; break;
            case TypeKind.Array:
                obj["kind"] = "array";
                obj["element"] = SerializeType(type.Element ?? TsType.Any());
            break;
            case TypeKind.Object:
                obj["kind"] = "object";
                var fields = new JsonObject();
                if (type.Fields is not null) {
                    foreach ((string key, var value) in type.Fields) {
                        fields[key] = SerializeType(value);
                    }
                }

                obj["fields"] = fields;
                if (type.Name is not null) {
                    obj["name"] = type.Name;
                }

            break;
            case TypeKind.Ref:
                obj["kind"] = "ref";
                obj["element"] = SerializeType(type.Element ?? TsType.Any());
                obj["readonly"] = type.Readonly;
                obj["source"] = type.Source;
            break;
            case TypeKind.Function:
                obj["kind"] = "function";
                obj["params"] = new JsonArray((type.Params ?? new List<TsType>())
                    .Select(p => (JsonNode?)SerializeType(p)).ToArray());

                obj["returns"] = SerializeType(type.Returns ?? TsType.Void());
            break;
        }

        return obj;
    }

    public static JsonNode SerializeExpr(Expr expr)
    {
        var obj = new JsonObject { ["k"] = expr.K };
        switch (expr) {
            case LiteralExpr literal:
                obj["value"] = ValueNode(literal.Value);
            break;
            case RefExpr r:
                obj["name"] = r.Name;
            break;
            case PropRefExpr p:
                obj["name"] = p.Name;
            break;
            case AppStateExpr a:
                obj["module"] = a.Module;
                obj["name"] = a.Name;
            break;
            case LocalExpr local:
                obj["name"] = local.Name;
            break;
            case MemberExpr member:
                obj["object"] = SerializeExpr(member.Object);
                obj["property"] = member.Property;
            break;
            case IndexExpr index:
                obj["object"] = SerializeExpr(index.Object);
                obj["index"] = SerializeExpr(index.Index);
            break;
            case UnaryExpr unary:
                obj["op"] = unary.Op;
                obj["arg"] = SerializeExpr(unary.Arg);
            break;
            case BinaryExpr binary:
                obj["op"] = binary.Op;
                obj["left"] = SerializeExpr(binary.Left);
                obj["right"] = SerializeExpr(binary.Right);
            break;
            case LogicalExpr logical:
                obj["op"] = logical.Op;
                obj["left"] = SerializeExpr(logical.Left);
                obj["right"] = SerializeExpr(logical.Right);
            break;
            case CondExpr cond:
                obj["test"] = SerializeExpr(cond.Test);
                obj["then"] = SerializeExpr(cond.Then);
                obj["else"] = SerializeExpr(cond.Else);
            break;
            case TemplateExpr template:
                var parts = new JsonArray();
                foreach (object part in template.Parts) {
                    parts.Add(part is string s ? JsonValue.Create(s) : SerializeExpr((Expr)part));
                }

                obj["parts"] = parts;
            break;
            case CallExpr call:
                var callInfo = new JsonObject {
                    ["kind"] = call.Call.Kind,
                    ["name"] = call.Call.Name
                };

                if (call.Call.Module is not null) {
                    callInfo["module"] = call.Call.Module;
                }

                if (call.Call.EmitName is not null) {
                    callInfo["emitName"] = call.Call.EmitName;
                }

                obj["call"] = callInfo;
                obj["args"] = new JsonArray(call.Args.Select(a => (JsonNode?)SerializeExpr(a)).ToArray());
            break;
            case ObjectExpr objExpr:
                var fields = new JsonArray();
                foreach (var field in objExpr.Fields) {
                    AddNode(fields, new JsonObject { ["key"] = field.Key, ["value"] = SerializeExpr(field.Value) });
                }

                obj["fields"] = fields;
                if (objExpr.Spread is not null) {
                    obj["spread"] = SerializeExpr(objExpr.Spread);
                }

            break;
            case ArrayExpr arrayExpr:
                obj["items"] = new JsonArray(arrayExpr.Items.Select(i => (JsonNode?)SerializeExpr(i)).ToArray());
            break;
            case MapExpr map:
                obj["source"] = SerializeExpr(map.Source);
                obj["param"] = map.Param;
                obj["paramType"] = SerializeType(map.ParamType);
                obj["body"] = SerializeExpr(map.Body);
            break;
        }

        obj["type"] = SerializeType(expr.Type);
        if (expr.Loc is not null) {
            obj["loc"] = SerializeLoc(expr.Loc);
        }

        return obj;
    }

    public static JsonNode SerializeStmt(Stmt stmt)
    {
        var obj = new JsonObject { ["k"] = stmt.K };
        switch (stmt) {
            case SetRefStmt set:
                obj["target"] = SerializeRefTarget(set.Target);
                obj["value"] = SerializeExpr(set.Value);
            break;
            case UpdateRefStmt update:
                obj["target"] = SerializeRefTarget(update.Target);
                obj["delta"] = update.Delta;
            break;
            case ExprStmt exprStmt:
                obj["value"] = SerializeExpr(exprStmt.Value);
            break;
            case IfStmt ifStmt:
                obj["test"] = SerializeExpr(ifStmt.Test);
                obj["then"] = new JsonArray(ifStmt.Then.Select(s => (JsonNode?)SerializeStmt(s)).ToArray());
                if (ifStmt.Else is not null) {
                    obj["else"] = new JsonArray(ifStmt.Else.Select(s => (JsonNode?)SerializeStmt(s)).ToArray());
                }

            break;
            case ReturnStmt ret:
                if (ret.Value is not null) {
                    obj["value"] = SerializeExpr(ret.Value);
                }

            break;
            case LocalConstStmt local:
                obj["name"] = local.Name;
                obj["type"] = SerializeType(local.Type);
                obj["value"] = SerializeExpr(local.Value);
            break;
        }

        if (stmt.Loc is not null) {
            obj["loc"] = SerializeLoc(stmt.Loc);
        }

        return obj;
    }

    public static JsonObject SerializeRefTarget(RefTarget target)
    {
        return target switch {
            RefTargetRef r => new JsonObject { ["kind"] = "ref", ["name"] = r.Name },
            RefTargetPropRef p => new JsonObject { ["kind"] = "propRef", ["name"] = p.Name },
            RefTargetAppState a => new JsonObject { ["kind"] = "appState", ["module"] = a.Module, ["name"] = a.Name },
            _ => new JsonObject()
        };
    }

    public static JsonObject SerializeNode(IrNode node)
    {
        var obj = new JsonObject {
            ["id"] = node.Id,
            ["kind"] = node.Kind,
            ["sourceTag"] = node.SourceTag,
            ["source"] = SerializeLoc(node.Source),
            ["style"] = SerializeStyle(node.Style),
            ["attrs"] = SerializeAttrs(node.Attrs)
        };

        var events = new JsonObject();
        foreach ((string name, var expr) in node.Events) {
            events[name] = SerializeExpr(expr);
        }

        obj["events"] = events;
        obj["children"] = new JsonArray(node.Children.Select(c => (JsonNode?)SerializeNode(c)).ToArray());
        if (node.Text is not null) {
            var text = new JsonObject();
            if (node.Text.StaticText is not null) {
                text["staticText"] = node.Text.StaticText;
            }

            if (node.Text.Expr is not null) {
                text["expr"] = SerializeExpr(node.Text.Expr);
            }

            obj["text"] = text;
        }

        if (node.NeedsBorder.HasValue) {
            obj["needsBorder"] = node.NeedsBorder.Value;
        }

        if (node.Direction is not null) {
            obj["direction"] = node.Direction;
        }

        if (node.Show is not null) {
            obj["show"] = SerializeExpr(node.Show);
        }

        if (node.Branch is not null) {
            var branch = new JsonObject {
                ["cases"] = new JsonArray(node.Branch.Cases.Select(c => (JsonNode?)new JsonObject {
                    ["test"] = SerializeExpr(c.Test),
                    ["node"] = SerializeNode(c.Node)
                }).ToArray())
            };

            if (node.Branch.Otherwise is not null) {
                branch["otherwise"] = SerializeNode(node.Branch.Otherwise);
            }

            obj["branch"] = branch;
        }

        if (node.List is not null) {
            obj["list"] = new JsonObject {
                ["source"] = SerializeExpr(node.List.Source),
                ["itemName"] = node.List.ItemName,
                ["itemType"] = SerializeType(node.List.ItemType),
                ["key"] = SerializeExpr(node.List.Key),
                ["body"] = SerializeNode(node.List.Body)
            };
        }

        if (node.Component is not null) {
            obj["component"] = SerializeComponentInfo(node.Component);
        }

        if (node.ComponentProps is not null) {
            var props = new JsonObject();
            foreach ((string name, var binding) in node.ComponentProps) {
                var prop = new JsonObject();
                if (binding.Expr is not null) {
                    prop["expr"] = SerializeExpr(binding.Expr);
                }

                if (binding.HasLiteral) {
                    prop["literal"] = ValueNode(binding.Literal);
                }

                prop["type"] = SerializeType(binding.Type);
                props[name] = prop;
            }

            obj["componentProps"] = props;
        }

        if (node.ComponentEvents is not null) {
            var componentEvents = new JsonObject();
            foreach ((string name, var expr) in node.ComponentEvents) {
                componentEvents[name] = SerializeExpr(expr);
            }

            obj["componentEvents"] = componentEvents;
        }

        return obj;
    }

    public static JsonObject SerializeComponentInfo(ComponentRefInfo info)
    {
        return new JsonObject {
            ["sourceFile"] = info.SourceFile,
            ["moduleName"] = info.ModuleName,
            ["namespace"] = info.Namespace,
            ["className"] = info.ClassName,
            ["props"] = SerializeProps(info.Props),
            ["emits"] = SerializeEmits(info.Emits)
        };
    }

    private static JsonObject SerializeAttrs(Dictionary<string, AttrBinding> attrs)
    {
        var obj = new JsonObject();
        foreach ((string name, var attr) in attrs) {
            var node = new JsonObject();
            if (attr.HasStatic) {
                node["static"] = ValueNode(attr.Static);
            }

            if (attr.Expr is not null) {
                node["expr"] = SerializeExpr(attr.Expr);
            }

            node["type"] = attr.Type;
            obj[name] = node;
        }

        return obj;
    }

    public static JsonObject SerializeStyle(ResolvedStyle style)
    {
        var dynamic = new JsonObject();
        foreach ((string key, var rules) in style.Dynamic) {
            if (rules.Count == 0) {
                continue;
            }

            var array = new JsonArray();
            foreach (var rule in rules) {
                AddNode(array, new JsonObject {
                    ["when"] = SerializeExpr(rule.When),
                    ["value"] = ValueNode(rule.Value),
                    ["priority"] = rule.Priority
                });
            }

            dynamic[key] = array;
        }

        return new JsonObject {
            ["base"] = SerializeStyleValues(style.Base),
            ["dynamic"] = dynamic,
            ["classes"] = new JsonArray(style.Classes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
            ["dynamicClasses"] =
                new JsonArray(style.DynamicClasses.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray())
        };
    }

    public static JsonObject SerializeStyleValues(StyleValues values)
    {
        var obj = new JsonObject();
        if (values.Background.HasValue) {
            obj["background"] = values.Background.Value;
        }

        if (values.Color.HasValue) {
            obj["color"] = values.Color.Value;
        }

        if (values.FontSize.HasValue) {
            obj["fontSize"] = NumberNode(values.FontSize.Value);
        }

        if (values.Gap.HasValue) {
            obj["gap"] = NumberNode(values.Gap.Value);
        }

        if (values.Padding is not null) {
            obj["padding"] = NumberArray(values.Padding);
        }

        if (values.Margin is not null) {
            obj["margin"] = NumberArray(values.Margin);
        }

        if (values.Width.HasValue) {
            obj["width"] = NumberNode(values.Width.Value);
        }

        if (values.Height.HasValue) {
            obj["height"] = NumberNode(values.Height.Value);
        }

        if (values.MinWidth.HasValue) {
            obj["minWidth"] = NumberNode(values.MinWidth.Value);
        }

        if (values.MaxWidth.HasValue) {
            obj["maxWidth"] = NumberNode(values.MaxWidth.Value);
        }

        if (values.MinHeight.HasValue) {
            obj["minHeight"] = NumberNode(values.MinHeight.Value);
        }

        if (values.MaxHeight.HasValue) {
            obj["maxHeight"] = NumberNode(values.MaxHeight.Value);
        }

        if (values.Radius.HasValue) {
            obj["radius"] = NumberNode(values.Radius.Value);
        }

        if (values.Display is not null) {
            obj["display"] = values.Display;
        }

        if (values.Direction is not null) {
            obj["direction"] = values.Direction;
        }

        if (values.AlignItems is not null) {
            obj["alignItems"] = values.AlignItems;
        }

        if (values.JustifyContent is not null) {
            obj["justifyContent"] = values.JustifyContent;
        }

        if (values.Flex.HasValue) {
            obj["flex"] = NumberNode(values.Flex.Value);
        }

        if (values.FontWeight is not null) {
            obj["fontWeight"] = values.FontWeight;
        }

        return obj;
    }

    private static JsonNode NumberNode(double value)
    {
        // JSON 中整数保持整数写法，与旧编译器一致
        if (Math.Abs(value) < 9e15 && Math.Truncate(value) == value && !double.IsNegativeInfinity(value)) {
            return JsonValue.Create((long)value);
        }

        return JsonValue.Create(value);
    }

    private static JsonArray NumberArray(double[] values)
    {
        return new JsonArray(values.Select(v => NumberNode(v)).ToArray());
    }

    public static JsonNode? ValueNode(object? value)
    {
        return value switch {
            null => null,
            string s => JsonValue.Create(s),
            bool b => JsonValue.Create(b),
            int i => JsonValue.Create(i),
            long l => JsonValue.Create(l),
            uint u => JsonValue.Create(u),
            float f => NumberNode(f),
            double d => NumberNode(d),
            JsonNode node => node.DeepClone(),
            double[] numbers => NumberArray(numbers),
            IEnumerable<object?> list => new JsonArray(list.Select(ValueNode).ToArray()),
            _ => JsonValue.Create(value.ToString())
        };
    }

    public static JsonNode? SerializePlanModule(
        string id,
        string file,
        string output,
        string moduleName,
        string ns,
        string className,
        List<string> imports,
        List<string> depends
    )
    {
        return new JsonObject {
            ["id"] = id,
            ["file"] = file,
            ["output"] = output,
            ["moduleName"] = moduleName,
            ["namespace"] = ns,
            ["className"] = className,
            ["imports"] = new JsonArray(imports.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray()),
            ["depends"] = new JsonArray(depends.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray())
        };
    }
}
