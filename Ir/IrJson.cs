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
                ["state"] = rule.State,
                ["pseudo"] = rule.Pseudo,
                ["reducedMotion"] = rule.ReducedMotion,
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
            case ModelUpdateExpr update:
                obj["target"] = SerializeRefTarget(update.Target);
                obj["argIndex"] = update.ArgIndex;
                obj["targetType"] = SerializeType(update.TargetType);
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
        if (node.Popup is { } popup) {
            obj["popup"] = new JsonObject {
                ["target"] = SerializeRefTarget(popup.Target),
                ["placement"] = popup.Placement,
                ["gap"] = NumberNode(popup.Gap),
                ["content"] = SerializeNode(popup.Content)
            };
        }

        if (node.ContextMenu is { } menu) {
            var entries = new JsonArray();
            foreach (var entry in menu) {
                var item = new JsonObject();
                if (entry.Label is null) {
                    item["separator"] = true;
                } else {
                    if (entry.Label.Expr is { } expr) item["expr"] = SerializeExpr(expr);
                    else item["staticText"] = entry.Label.StaticText;
                    item["click"] = SerializeExpr(entry.Click!);
                }
                AddNode(entries, item);
            }
            obj["contextMenu"] = entries;
        }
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

        if (node.Scroll is not null) {
            obj["scroll"] = node.Scroll;
        }

        if (node.Direction is not null) {
            obj["direction"] = node.Direction;
        }

        if (node.ComponentKey is not null) obj["key"] = SerializeExpr(node.ComponentKey);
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
                ["itemHeight"] = node.List.ItemHeight,
                ["overscan"] = node.List.Overscan,
                ["prefetch"] = node.List.Prefetch,
                ["source"] = SerializeExpr(node.List.Source),
                ["itemName"] = node.List.ItemName,
                ["indexName"] = node.List.IndexName,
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

        var result = new JsonObject {
            ["base"] = SerializeStyleValues(style.Base),
            ["dynamic"] = dynamic,
            ["classes"] = new JsonArray(style.Classes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
            ["dynamicClasses"] =
                new JsonArray(style.DynamicClasses.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray())
        };

        if (style.States.Count > 0) {
            var states = new JsonObject();
            foreach ((string name, StyleValues values) in style.States) {
                states[name] = SerializeStyleValues(values);
            }

            result["states"] = states;
        }

        if (style.Transitions.Count > 0) {
            result["transitions"] = TransitionsNode(style.Transitions);
        }

        if (style.Animations.Count > 0) {
            var animations = new JsonArray();
            foreach (AnimationValue animation in style.Animations) {
                var frames = new JsonArray();
                foreach (KeyframeValue frame in animation.Frames) {
                    AddNode(frames, new JsonObject {
                        ["offset"] = NumberNode(frame.Offset),
                        ["style"] = SerializeStyleValues(frame.Style)
                    });
                }

                var easing = new JsonArray();
                AddNode(easing, NumberNode(animation.X1));
                AddNode(easing, NumberNode(animation.Y1));
                AddNode(easing, NumberNode(animation.X2));
                AddNode(easing, NumberNode(animation.Y2));
                AddNode(animations, new JsonObject {
                    ["name"] = animation.Name,
                    ["durationMs"] = NumberNode(animation.DurationMs),
                    ["delayMs"] = NumberNode(animation.DelayMs),
                    ["iterations"] = animation.Iterations,
                    ["easing"] = easing,
                    ["frames"] = frames
                });
            }

            result["animations"] = animations;
        }

        if (style.Before is not null) {
            result["before"] = SerializeDecoration(style.Before);
        }

        if (style.After is not null) {
            result["after"] = SerializeDecoration(style.After);
        }

        if (style.ReducedMotionDisableAnimation) {
            result["reducedMotionDisableAnimation"] = true;
        }

        if (style.ReducedMotionDisableTransition) {
            result["reducedMotionDisableTransition"] = true;
        }

        return result;
    }

    private static JsonObject SerializeDecoration(DecorationStyleValue decoration)
    {
        var states = new JsonObject();
        foreach ((string name, StyleValues values) in decoration.States) {
            states[name] = SerializeStyleValues(values);
        }

        return new JsonObject {
            ["present"] = decoration.Present,
            ["inheritRadius"] = decoration.InheritRadius,
            ["base"] = SerializeStyleValues(decoration.Base),
            ["states"] = states,
            ["transitions"] = TransitionsNode(decoration.Transitions)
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

        if (values.PointerEvents is not null) obj["pointerEvents"] = values.PointerEvents;
        if (values.TextAlign is not null) obj["textAlign"] = values.TextAlign;
        if (values.JustifyContent is not null) {
            obj["justifyContent"] = values.JustifyContent;
        }

        if (values.Flex.HasValue) {
            obj["flex"] = NumberNode(values.Flex.Value);
        }

        if (values.FontWeight is not null) {
            obj["fontWeight"] = values.FontWeight;
        }

        if (values.LetterSpacing.HasValue) {
            obj["letterSpacing"] = NumberNode(values.LetterSpacing.Value);
        }

        if (values.Gradient is not null) {
            obj["gradient"] = GradientNode(values.Gradient);
        }

        if (values.BoxShadows is not null) {
            obj["boxShadows"] = ShadowsNode(values.BoxShadows);
        }

        if (values.Transform is not null) {
            obj["transform"] = TransformNode(values.Transform);
        }

        if (values.Brightness.HasValue) {
            obj["brightness"] = NumberNode(values.Brightness.Value);
        }

        if (values.Opacity.HasValue) {
            obj["opacity"] = NumberNode(values.Opacity.Value);
        }

        if (values.BorderWidth.HasValue) {
            obj["borderWidth"] = NumberNode(values.BorderWidth.Value);
        }

        if (values.BorderColor.HasValue) {
            obj["borderColor"] = values.BorderColor.Value;
        }

        if (values.Position is not null) {
            obj["position"] = values.Position;
        }

        if (values.Overflow is not null) {
            obj["overflow"] = values.Overflow;
        }

        if (values.OverflowX is not null) {
            obj["overflowX"] = values.OverflowX;
        }

        if (values.OverflowY is not null) {
            obj["overflowY"] = values.OverflowY;
        }

        if (values.Cursor is not null) {
            obj["cursor"] = values.Cursor;
        }

        if (values.WidthLength is not null) {
            obj["widthLength"] = LengthNode(values.WidthLength);
        }

        if (values.HeightLength is not null) {
            obj["heightLength"] = LengthNode(values.HeightLength);
        }

        if (values.LeftValue is not null) {
            obj["left"] = LengthNode(values.LeftValue);
        }

        if (values.RightValue is not null) {
            obj["right"] = LengthNode(values.RightValue);
        }

        if (values.TopValue is not null) {
            obj["top"] = LengthNode(values.TopValue);
        }

        if (values.BottomValue is not null) {
            obj["bottom"] = LengthNode(values.BottomValue);
        }

        if (values.Transitions is not null) {
            obj["transitions"] = TransitionsNode(values.Transitions);
        }

        if (values.Animation is not null) {
            obj["animation"] = AnimationShorthandNode(values.Animation);
        }

        if (values.AnimationPlayState is not null) {
            obj["animationPlayState"] = values.AnimationPlayState;
        }

        if (values.TransitionDurationMs.HasValue) {
            obj["transitionDurationMs"] = NumberNode(values.TransitionDurationMs.Value);
        }

        if (values.TransitionDelayMs.HasValue) {
            obj["transitionDelayMs"] = NumberNode(values.TransitionDelayMs.Value);
        }

        if (values.ContentPresent.HasValue) {
            obj["contentPresent"] = values.ContentPresent.Value;
        }

        if (values.RadiusInherit.HasValue) {
            obj["radiusInherit"] = values.RadiusInherit.Value;
        }

        return obj;
    }

    private static JsonObject LengthNode(LengthValue length)
    {
        return new JsonObject {
            ["value"] = NumberNode(length.Value),
            ["percent"] = length.Percent
        };
    }

    private static JsonObject GradientNode(LinearGradientValue gradient)
    {
        var stops = new JsonArray();
        foreach (GradientStopValue stop in gradient.Stops) {
            AddNode(stops, new JsonObject {
                ["position"] = NumberNode(stop.Position),
                ["color"] = stop.Color
            });
        }

        return new JsonObject {
            ["angle"] = NumberNode(gradient.Angle),
            ["stops"] = stops
        };
    }

    private static JsonArray ShadowsNode(List<BoxShadowValue> shadows)
    {
        var array = new JsonArray();
        foreach (BoxShadowValue shadow in shadows) {
            AddNode(array, new JsonObject {
                ["x"] = NumberNode(shadow.OffsetX),
                ["y"] = NumberNode(shadow.OffsetY),
                ["blur"] = NumberNode(shadow.Blur),
                ["spread"] = NumberNode(shadow.Spread),
                ["color"] = shadow.Color
            });
        }

        return array;
    }

    private static JsonObject TransformNode(TransformValue transform)
    {
        return new JsonObject {
            ["translateX"] = NumberNode(transform.TranslateX),
            ["translateY"] = NumberNode(transform.TranslateY),
            ["scaleX"] = NumberNode(transform.ScaleX),
            ["scaleY"] = NumberNode(transform.ScaleY),
            ["rotate"] = NumberNode(transform.Rotate),
            ["skewX"] = NumberNode(transform.SkewX)
        };
    }

    private static JsonObject TransitionsNode(Dictionary<string, TransitionValue> transitions)
    {
        var obj = new JsonObject();
        foreach ((string property, TransitionValue timing) in transitions) {
            obj[property] = new JsonObject {
                ["durationMs"] = NumberNode(timing.DurationMs),
                ["delayMs"] = NumberNode(timing.DelayMs),
                ["x1"] = NumberNode(timing.X1),
                ["y1"] = NumberNode(timing.Y1),
                ["x2"] = NumberNode(timing.X2),
                ["y2"] = NumberNode(timing.Y2)
            };
        }

        return obj;
    }

    private static JsonObject AnimationShorthandNode(AnimationShorthandValue animation)
    {
        return new JsonObject {
            ["name"] = animation.Name,
            ["durationMs"] = NumberNode(animation.DurationMs),
            ["delayMs"] = NumberNode(animation.DelayMs),
            ["iterations"] = animation.Iterations,
            ["x1"] = NumberNode(animation.X1),
            ["y1"] = NumberNode(animation.Y1),
            ["x2"] = NumberNode(animation.X2),
            ["y2"] = NumberNode(animation.Y2)
        };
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
            LengthValue length => LengthNode(length),
            LinearGradientValue gradient => GradientNode(gradient),
            List<BoxShadowValue> shadows => ShadowsNode(shadows),
            TransformValue transform => TransformNode(transform),
            Dictionary<string, TransitionValue> transitions => TransitionsNode(transitions),
            AnimationShorthandValue animation => AnimationShorthandNode(animation),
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
