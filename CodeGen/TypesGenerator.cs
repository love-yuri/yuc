using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yuc.Ir;

namespace Yuc.CodeGen;

/// <summary>生成不依赖 vue/npm 的 IDE 声明与 Web Types。</summary>
public static class TypesGenerator {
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
        bool libraryMode = true,
        string? webTypesPath = null,
        string? modulesOutDir = null
    )
    {
        Directory.CreateDirectory(outDir);
        var written = new List<string>();

        void WriteTo(string file, string content)
        {
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) {
                Directory.CreateDirectory(dir);
            }

            if (!File.Exists(file) || File.ReadAllText(file) != content) {
                File.WriteAllText(file, content, new UTF8Encoding(false));
            }

            written.Add(file);
        }

        void Write(string name, string content) => WriteTo(Path.Combine(outDir, name), content);

        if (libraryMode) {
            Write("yuri-ui.d.ts", BuildYuriUiDeclaration(meta));
            WriteTo(webTypesPath ?? Path.Combine(outDir, "web-types.json"), IrJson.ToPretty(BuildWebTypes(meta)));
            if (modulesOutDir is not null) {
                WriteModuleDeclarations(meta, (name, content) => WriteTo(Path.Combine(modulesOutDir, name), content));
            }
            return written;
        }

        WriteModuleDeclarations(meta, Write);
        return written;
    }

    private static string BuildYuriUiDeclaration(Metadata meta)
    {
        var sb = new StringBuilder();
        sb.Append("// Yuri UI 的 TypeScript 声明，随 UI 库源码提交。\n");
        sb.Append("// 由 yuc types 从 metadata/yuri-ui.json 生成，请勿手工修改。\n\n");

        sb.Append("/** 可读写响应式引用；脚本读写 .value，模板自动解包。 */\n");
        sb.Append("export interface Ref<T> {\n  value: T;\n}\n\n");
        sb.Append("/** 只读响应式引用，用于 props 与只读原生状态。 */\n");
        sb.Append("export interface ReadonlyRef<T> {\n  readonly value: T;\n}\n\n");

        foreach ((string name, var info) in meta.SdkExports) {
            if (name == "ref") {
                continue;
            }

            if (name == "toRefs") {
                continue;
            }

            sb.Append($"/** {info.Description ?? info.Signature} */\n");
            sb.Append($"export declare const {name}: unknown;\n\n");
        }

        sb.Append("/** 创建组件实例内的响应式状态。 */\n");
        sb.Append("export declare function ref<T>(value: T): Ref<T>;\n");
        sb.Append("export declare function ref<T>(): Ref<T | undefined>;\n\n");
        sb.Append("/** 把 props 转为保持连接的只读 ref。 */\n");
        sb.Append(
            "export declare function toRefs<T extends object>(\n  props: T\n): { [K in keyof T]: ReadonlyRef<T[K]> };\n\n");

        sb.Append("/** Vue 模板中识别组件所需的构造签名。 */\n");
        sb.Append("export type DefineComponent<Props = Record<string, unknown>> = {\n");
        sb.Append("  new (...args: any[]): { $props: Props };\n");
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
            sb.Append($"export interface {component.Tag}Props extends CommonProps {{\n");
            foreach ((string propName, var prop) in component.Properties) {
                if (meta.CommonProperties.ContainsKey(propName)) {
                    continue;
                }

                if (propName == "enabled" || propName == "width" || propName == "height" ||
                    propName == "flex" || propName == "visible") {
                    continue;
                }

                sb.Append($"  {JsonEscape(propName)}?: {TsTypeForMeta(prop.Type, prop.Values)};\n");
            }

            foreach ((string signalName, var signal) in component.Signals) {
                string eventName = "on" + char.ToUpperInvariant(signalName[0]) + signalName.Substring(1);
                string parameters = string.Join(", ",
                    signal.Args.Select((type, index) => $"arg{index}: {TsTypeForMeta(type)}"));

                sb.Append($"  {JsonEscape(eventName)}?: ({parameters}) => void;\n");
            }

            sb.Append("}\n\n");
        }

        foreach (var component in meta.Components) {
            sb.Append($"export declare const {component.Tag}: DefineComponent<{component.Tag}Props>;\n");
        }

        if (meta.Components.Count > 0) {
            sb.Append('\n');
        }

        var markupTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string tag, var markup) in meta.Markup) {
            string typeName = PascalCase(tag) + "Props";
            if (tag == "button" && meta.Components.Any(c => c.Tag == "Button")) {
                markupTypeNames[tag] = "ButtonProps";
                continue;
            }

            if (markup.Role == "text" &&
                meta.Components.FirstOrDefault(c => c.Tag == "Label") is not null) {
                markupTypeNames[tag] = typeName;
                sb.Append($"export interface {typeName} extends LabelProps {{\n}}\n\n");
                continue;
            }

            if (markup.Role == "button") {
                markupTypeNames[tag] = typeName;
                sb.Append($"export interface {typeName} extends CommonProps {{\n");
                sb.Append("  \"onClick\"?: () => void;\n");
                sb.Append("}\n\n");
                continue;
            }

            markupTypeNames[tag] = typeName;
            sb.Append($"export interface {typeName} extends CommonProps {{\n}}\n\n");
        }

        sb.Append("declare module 'vue' {\n");
        sb.Append("  export interface GlobalComponents {\n");
        foreach (var component in meta.Components) {
            sb.Append($"    {component.Tag}: DefineComponent<{component.Tag}Props>;\n");
        }

        foreach ((string tag, string typeName) in markupTypeNames) {
            sb.Append($"    {tag}: DefineComponent<{typeName}>;\n");
        }

        sb.Append("  }\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static void WriteModuleDeclarations(Metadata meta, Action<string, string> write)
    {
        foreach ((string moduleName, var mod) in meta.Modules) {
            string fileBase = moduleName.TrimStart('@');
            fileBase = Regex.Replace(fileBase, "[^A-Za-z0-9]+", "-").Trim('-');
            var lines = new StringBuilder();
            lines.Append($"// 模块 {moduleName} 由 yuc types 从元数据生成。\n");
            bool needRef = mod.Exports.Values.Any(e => e.Kind == "state" && e.Writable);
            bool needReadonly = mod.Exports.Values.Any(e => e.Kind == "state" && !e.Writable);
            if (needRef || needReadonly) {
                var imports = new List<string>();
                if (needRef) {
                    imports.Add("Ref");
                }

                if (needReadonly) {
                    imports.Add("ReadonlyRef");
                }

                lines.Append($"import type {{ {string.Join(", ", imports)} }} from 'yuri-ui';\n");
            }

            lines.Append('\n');
            foreach ((string exportName, var info) in mod.Exports) {
                if (info.Kind == "state") {
                    string tsType = TsTypeForMeta(info.Type ?? "unknown");
                    string wrapper = info.Writable ? "Ref" : "ReadonlyRef";
                    lines.Append($"export declare const {exportName}: {wrapper}<{tsType}>;\n");
                } else {
                    string parameters = string.Join(", ", (info.Params ?? new List<(string Name, string Type)>())
                        .Select(p => $"{p.Name}: {TsTypeForMeta(p.Type)}"));

                    string returns = info.Returns is not null && info.Returns != "void"
                        ? TsTypeForMeta(info.Returns)
                        : "void";

                    lines.Append($"export declare function {exportName}({parameters}): {returns};\n");
                }
            }

            var fileName = $"{(fileBase.Length > 0 ? fileBase : "modules")}.d.ts";
            write(fileName, lines.ToString());
        }
    }

    private static JsonObject BuildWebTypes(Metadata meta)
    {
        var tags = new JsonArray();
        foreach (var component in meta.Components) {
            var attributes = new JsonArray();
            IrJson.AddNode(attributes, new JsonObject {
                ["name"] = "class",
                ["description"] = "静态或 Tailwind 工具类，可配合 :class 动态切换"
            });

            foreach ((string propName, var prop) in component.Properties) {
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

            foreach (string signalName in component.Signals.Keys) {
                IrJson.AddNode(attributes, new JsonObject {
                    ["name"] = $"@{signalName}",
                    ["description"] = $"事件 {signalName}"
                });
            }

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

            IrJson.AddNode(tags, new JsonObject {
                ["name"] = component.Tag,
                ["description"] = $"{component.Kind} 原生控件",
                ["attributes"] = attributes
            });
        }

        foreach ((string tag, var markup) in meta.Markup) {
            var attrList = new JsonArray();
            IrJson.AddNode(attrList, new JsonObject { ["name"] = "class", ["description"] = "静态 class" });
            IrJson.AddNode(attrList, new JsonObject { ["name"] = ":class", ["description"] = "动态 class 对象" });
            if (markup.Role == "button") {
                IrJson.AddNode(attrList, new JsonObject { ["name"] = "@click", ["description"] = "点击事件" });
            }

            IrJson.AddNode(tags, new JsonObject {
                ["name"] = tag,
                ["description"] = $"映射为 {markup.Role} 的受支持标签",
                ["attributes"] = attrList
            });
        }

        return new JsonObject {
            ["$schema"] = "https://json.schemastore.org/web-types",
            ["name"] = "yuri-ui",
            ["version"] = "1.0.0",
            ["description-markup"] = "markdown",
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
