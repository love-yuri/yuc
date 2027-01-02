using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yuc.Ir;

namespace Yuc.CodeGen;

/// <summary>生成不依赖 vue/npm 的 IDE 声明与 Web Types。</summary>
public static class TypesGenerator {
    private const string Header = "// 本文件由 yuc types 自动生成，请勿手动修改。\n";

    private static string TsTypeForMeta(string type, List<string>? values = null)
    {
        return type switch {
            "number" => "number",
            "string" => "string",
            "boolean" => "boolean",
            "color" => "string",
            "enum" => values is { Count: > 0 }
                ? string.Join(" | ", values.Select(v => $"'{v}'"))
                : "string",
            _ => "unknown"
        };
    }

    private static string JsonEscape(string name)
    {
        return "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static string PascalCase(string name)
    {
        if (string.IsNullOrEmpty(name)) {
            return "Component";
        }

        var sb = new StringBuilder();
        var upper = true;
        foreach (char ch in name) {
            if (char.IsLetterOrDigit(ch)) {
                sb.Append(upper ? char.ToUpperInvariant(ch) : ch);
                upper = false;
            } else {
                upper = true;
            }
        }

        return sb.Length == 0 ? "Component" : sb.ToString();
    }

    public static List<string> GenerateTypes(
        Metadata meta,
        string outDir,
        string? webTypesPath = null,
        bool checkOnly = false
    )
    {
        var written = new List<string>();

        void WriteTo(string file, string content)
        {
            if (checkOnly) {
                if (!File.Exists(file) || File.ReadAllText(file).ReplaceLineEndings() != content.ReplaceLineEndings()) {
                    throw new InvalidOperationException($"类型文件缺失或已过期：{file}，请重新运行 yuc types");
                }
            } else {
                Cli.WriteIfChanged(file, content);
            }

            written.Add(file);
        }

        void Write(string name, string content) => WriteTo(Path.Combine(outDir, name), content);

        Write("yuri-ui.d.ts", BuildYuriUiDeclaration(meta));
        // 通配模块声明必须位于没有顶层导出的声明文件中。
        Write("raw.d.ts", Header + "\ndeclare module '*.css' {}\ndeclare module '*?raw' {\n  const source: string\n  export default source\n}\n");
        var webTypes = IrJson.ToPretty(BuildWebTypes(meta)).ReplaceLineEndings("\n");
        WriteTo(webTypesPath ?? Path.Combine(outDir, "web-types.json"), webTypes);
        return written;
    }

    private static string SignalParameters(MetadataSignal signal)
    {
        return string.Join(", ", signal.Args.Select((type, i) => $"arg{i}: {TsTypeForMeta(type)}"));
    }

    private static string ComponentType(MetadataComponent component)
    {
        bool container = component.Kind is "container" or "scroll";
        string emits = component.Signals.Count > 0 ? $", {component.Tag}Emits" : container ? ", {}" : "";
        string slots = container ? ", ContainerSlots" : "";
        return $"DefineComponent<{component.Tag}Props{emits}{slots}>";
    }

    private static string BuildYuriUiDeclaration(Metadata meta)
    {
        var sb = new StringBuilder();
        sb.Append(Header);
        sb.Append("// 请修改框架的 metadata/yuri-ui.json，再运行 yuc types --out types。\n\n");

        sb.Append("/** 可读写响应式引用；脚本读写 .value，模板自动解包。 */\n");
        sb.Append("export interface Ref<T> {\n  value: T;\n}\n\n");
        sb.Append("/** 只读响应式引用，用于 props 与只读原生状态。 */\n");
        sb.Append("export interface ReadonlyRef<T> {\n  readonly value: T;\n}\n\n");

        foreach ((string name, var info) in meta.SdkExports) {
            if (!string.IsNullOrWhiteSpace(info.Description)) {
                sb.Append($"/** {info.Description.Replace("*/", "* /")} */\n");
            }

            if (string.IsNullOrWhiteSpace(info.Signature) && info.Overloads.Count == 0) {
                sb.Append($"export declare const {name}: unknown;\n\n");
                continue;
            }

            foreach (string declaration in info.Overloads.Prepend(info.Signature)) {
                string signature = declaration.Trim().TrimEnd(';');
                if (!Regex.IsMatch(signature, $@"^function\s+{Regex.Escape(name)}\s*[(<]")) {
                    throw new MetadataException($"sdk.exports.{name} 的签名必须声明同名函数：{declaration}");
                }

                sb.Append($"export declare {signature};\n");
            }

            sb.Append('\n');
        }

        sb.Append("export interface DefaultSlots {\n  default?: () => any;\n}\n\n");
        sb.Append("export interface ContainerSlots extends DefaultSlots {\n");
        sb.Append("  /** 右键时按需构建原生菜单，可包含 MenuItem 和 MenuSeparator。 */\n");
        sb.Append("  contextmenu?: () => any;\n}\n\n");
        sb.Append("/** Vue 模板中识别组件所需的构造签名。 */\n");
        sb.Append("export type DefineComponent<Props = Record<string, unknown>, Emit = {}, Slots = DefaultSlots> = {\n");
        sb.Append("  new (...args: any[]): { $props: Props; $emit: Emit; $slots: Slots };\n");
        sb.Append("  $props: Props;\n");
        sb.Append("};\n\n");

        sb.Append("/** 全部原生节点共享的通用布局属性。 */\n");
        sb.Append("export interface CommonProps {\n");
        sb.Append("  class?: string;\n");
        foreach ((string name, var prop) in meta.CommonProperties) {
            sb.Append($"  {JsonEscape(name)}?: {TsTypeForMeta(prop.Type, prop.Values)};\n");
        }

        sb.Append("}\n\n");

        foreach (var component in meta.Components) {
            bool menu = component.Kind is "menu-item" or "menu-separator";
            if (menu) sb.Append("/** 仅用于容器的 #contextmenu 插槽。 */\n");
            bool popup = component.Kind == "popup";
            if (popup) sb.Append("/** 锚点容器的弹窗，v-model 控制打开与关闭。 */\n");
            sb.Append($"export interface {component.Tag}Props{(menu || popup ? "" : " extends CommonProps")} {{\n");
            foreach ((string propName, var prop) in component.Properties) {
                if (popup && propName == component.ModelProp) continue;
                if (meta.CommonProperties.ContainsKey(propName)) {
                    continue;
                }

                if (propName == "enabled" || propName == "width" || propName == "height" ||
                    propName == "flex" || propName == "visible") {
                    continue;
                }

                sb.Append($"  {JsonEscape(propName)}?: {TsTypeForMeta(prop.Type, prop.Values)};\n");
            }

            if (component.ModelProp is not null && component.ModelEvent is not null &&
                component.Properties.TryGetValue(component.ModelProp, out var modelProp)) {
                string modelType = TsTypeForMeta(modelProp.Type, modelProp.Values);
                sb.Append($"  \"modelValue\"{(popup ? "" : "?")}: {modelType};\n");
                sb.Append($"  \"onUpdate:modelValue\"?: (value: {modelType}) => void;\n");
            }

            foreach ((string signalName, var signal) in component.Signals) {
                string eventName = "on" + char.ToUpperInvariant(signalName[0]) + signalName.Substring(1);
                sb.Append($"  /** 模板事件 @{signalName} 的处理函数。 */\n");
                string optional = component.Kind == "menu-item" && signalName == "click" ? "" : "?";
                sb.Append($"  {JsonEscape(eventName)}{optional}: ({SignalParameters(signal)}) => void;\n");
            }

            sb.Append("}\n\n");

            if (component.Signals.Count > 0) {
                sb.Append($"export interface {component.Tag}Emits {{\n");
                foreach ((string name, var signal) in component.Signals) {
                    string args = SignalParameters(signal);
                    string rest = args.Length == 0 ? "" : $", {args}";
                    sb.Append($"  (event: {JsonEscape(name)}{rest}): void;\n");
                    if (name == component.ModelEvent && component.ModelProp is not null) {
                        sb.Append($"  (event: \"update:modelValue\"{rest}): void;\n");
                    }
                }

                sb.Append("}\n\n");
            }
        }

        foreach (var component in meta.Components) {
            sb.Append($"export declare const {component.Tag}: {ComponentType(component)};\n");
        }

        if (meta.Components.Count > 0) {
            sb.Append('\n');
        }

        var markupTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string tag, var markup) in meta.Markup) {
            string typeName = PascalCase(tag) + "Props";
            if (markup.Role == "button" && meta.Components.FirstOrDefault(c => c.Tag == "Button") is { } button) {
                markupTypeNames[tag] = ComponentType(button);
                continue;
            }

            markupTypeNames[tag] = markup.Role == "container"
                ? $"DefineComponent<{typeName}, {{}}, ContainerSlots>"
                : $"DefineComponent<{typeName}>";
            if (markup.Role == "text" && meta.Components.Any(c => c.Tag == "Label")) {
                sb.Append($"export interface {typeName} extends LabelProps {{\n}}\n\n");
                continue;
            }

            if (markup.Role == "button") {
                sb.Append($"export interface {typeName} extends CommonProps {{\n");
                sb.Append("  \"onClick\"?: () => void;\n");
                sb.Append("}\n\n");
                continue;
            }

            sb.Append($"export interface {typeName} extends CommonProps {{\n}}\n\n");
        }

        sb.Append("export interface YuriComponents {\n");
        foreach (var component in meta.Components) {
            sb.Append($"  {component.Tag}: {ComponentType(component)};\n");
        }

        foreach ((string tag, string typeName) in markupTypeNames) {
            sb.Append($"  {tag}: {typeName};\n");
        }

        sb.Append("}\n\n");
        sb.Append("declare module 'vue' {\n");
        sb.Append("  export interface GlobalComponents extends YuriComponents {}\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static void AddWebEvents(JsonObject tag, JsonArray attributes, Dictionary<string, MetadataSignal> signals)
    {
        if (signals.Count == 0) {
            return;
        }

        var events = new JsonArray();
        foreach ((string name, var signal) in signals) {
            string handler = $"({SignalParameters(signal)}) => void";
            string description = $"模板事件 @{name}，回调签名为 `{handler}`。";
            IrJson.AddNode(events, new JsonObject { ["name"] = name, ["type"] = handler, ["description"] = description });
            IrJson.AddNode(attributes, new JsonObject {
                ["name"] = $"@{name}",
                ["description"] = description,
                ["value"] = new JsonObject { ["kind"] = "expression", ["type"] = handler, ["required"] = true }
            });
        }

        tag["js"] = new JsonObject { ["events"] = events };
    }

    private static void AddContextMenuSlot(JsonObject element)
    {
        element["vue-slots"] = new JsonArray(new JsonObject {
            ["name"] = "contextmenu",
            ["description"] = "右键时打开的原生菜单，支持 MenuItem 和 MenuSeparator"
        });
    }

    private static JsonObject BuildWebTypes(Metadata meta)
    {
        var tags = new JsonArray();
        foreach (var component in meta.Components) {
            var attributes = new JsonArray();
            bool menu = component.Kind is "menu-item" or "menu-separator";
            bool popup = component.Kind == "popup";
            if (popup) {
                IrJson.AddNode(attributes, new JsonObject {
                    ["name"] = "v-model",
                    ["required"] = true,
                    ["description"] = "浮层开关，需要可写布尔 ref"
                });
            } else if (!menu) {
                IrJson.AddNode(attributes, new JsonObject {
                    ["name"] = "class",
                    ["description"] = "静态或 Tailwind 工具类，可配合 :class 动态切换"
                });
            }

            foreach ((string propName, var prop) in component.Properties) {
                if (popup && propName == component.ModelProp) continue;
                var attr = new JsonObject {
                    ["name"] = propName,
                    ["description"] = prop.Setter is not null ? $"控件属性 {prop.Setter}" : ""
                };

                if (prop.Type == "enum" && prop.Values is not null) {
                    attr["value"] = new JsonObject {
                        ["type"] = "enum",
                        ["values"] = new JsonArray(prop.Values
                            .Select(v => (JsonNode?)new JsonObject { ["name"] = v }).ToArray())
                    };
                } else {
                    attr["value"] = new JsonObject { ["type"] = prop.Type };
                }

                IrJson.AddNode(attributes, attr);
                if (prop.Bindable) {
                    IrJson.AddNode(attributes, new JsonObject {
                        ["name"] = $":{propName}",
                        ["description"] = $"动态绑定 {propName}"
                    });
                }
            }

            if (!menu && !popup) {
                foreach ((string common, var prop) in meta.CommonProperties) {
                    IrJson.AddNode(attributes, new JsonObject {
                        ["name"] = common,
                        ["description"] = "通用布局属性",
                        ["value"] = new JsonObject { ["type"] = prop.Type }
                    });

                    IrJson.AddNode(attributes, new JsonObject {
                        ["name"] = $":{common}",
                        ["description"] = $"动态绑定 {common}"
                    });
                }
            }

            var element = new JsonObject {
                ["name"] = component.Tag,
                ["description"] = popup ? "锚定父容器的浮层，按 Esc 或点击外部时关闭" : menu ? "容器 #contextmenu 插槽的菜单项或分隔线" : $"{component.Kind} 原生控件",
                ["attributes"] = attributes
            };
            if (component.Kind is "container" or "scroll") AddContextMenuSlot(element);
            AddWebEvents(element, attributes, component.Signals);
            IrJson.AddNode(tags, element);
        }

        foreach ((string tag, var markup) in meta.Markup) {
            var attrList = new JsonArray();
            IrJson.AddNode(attrList, new JsonObject { ["name"] = "class", ["description"] = "静态 class" });
            IrJson.AddNode(attrList, new JsonObject { ["name"] = ":class", ["description"] = "动态 class 对象" });
            var element = new JsonObject {
                ["name"] = tag,
                ["description"] = $"映射为 {markup.Role} 的受支持标签",
                ["attributes"] = attrList
            };
            if (markup.Role == "container") AddContextMenuSlot(element);
            if (markup.Role == "button") {
                var button = meta.Components.FirstOrDefault(c => c.Tag == "Button");
                AddWebEvents(element, attrList, button?.Signals ?? new() { ["click"] = new MetadataSignal() });
            }

            IrJson.AddNode(tags, element);
        }

        return new JsonObject {
            ["$schema"] = "https://json.schemastore.org/web-types",
            ["name"] = "yuri-ui",
            ["version"] = "1.0.0",
            ["description-markup"] = "markdown",
            ["js-types-syntax"] = "typescript",
            ["contributions"] = new JsonObject {
                ["html"] = new JsonObject {
                    ["tags"] = tags,
                    ["vue-directives"] = MakeVueDirectives()
                }
            }
        };
    }

    private static JsonArray MakeVueDirectives()
    {
        var array = new JsonArray();
        IrJson.AddNode(array, new JsonObject { ["name"] = "if", ["description"] = "条件渲染，离开时销毁分支" });
        IrJson.AddNode(array, new JsonObject { ["name"] = "else-if", ["description"] = "条件分支" });
        IrJson.AddNode(array, new JsonObject { ["name"] = "else", ["description"] = "默认分支" });
        IrJson.AddNode(array, new JsonObject { ["name"] = "show", ["description"] = "保留实例并折叠隐藏" });
        IrJson.AddNode(array, new JsonObject { ["name"] = "for", ["description"] = "带稳定 :key 的列表渲染" });
        return array;
    }
}
