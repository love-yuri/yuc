using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yuc;

public sealed class MetadataProperty {
    public bool Bindable = true;
    public bool Optional;
    public string? Setter;
    public string Type = "any";
    public List<string>? Values;
}

public sealed class MetadataSignal {
    public List<string> Args = new();
}

public sealed class MetadataComponent {
    public string Children = "many";
    public string CppModule = "";
    public string CppType = "";
    public string CreateMethod = "";
    public string? Direction;
    public string Factory = "";
    public string Kind = "container";
    public string? ModelEvent;
    public string? ModelProp;
    public Dictionary<string, MetadataProperty> Properties = new();
    public Dictionary<string, MetadataSignal> Signals = new();
    public string Tag = "";
}

public sealed class MetadataModuleAction {
    public string Name = "";
    public string Type = "";
    public object? Value;
}

public sealed class MetadataModuleExport {
    public Ir.TsType? StateType;
    public Ir.ComponentRefInfo? Factory;
    public int RequiredArgs;
    public List<MetadataModuleExport> Overloads = new();
    public string? Cpp;
    public string? Getter;
    public bool HasPreviewInitial;
    public string Kind = "command";
    public List<(string Name, string Type)>? Params;
    public List<MetadataModuleAction>? PreviewActions;
    public object? PreviewInitial;
    public string? Returns;
    public string? Type;
    public bool Writable;
}

public sealed class MetadataModule {
    internal Func<string, Ir.TsType?>? ResolveRecord;
    public string CppModule = "";
    public string? Description;
    public Dictionary<string, MetadataModuleExport> Exports = new();
    public string? Namespace;
}

public sealed class MetadataSdkExport {
    public string? Description;
    public string Kind = "";
    public string Signature = "";
    public List<string> Overloads = new();
}

public sealed class MetadataMarkup {
    public string? DefaultDirection;
    public string? LabelRole;
    public string Role = "container";
}

public sealed class StylePropertyMeta {
    public string? Key;
    public string? Side;
    public bool Layout;
    public string Type = "";
    public List<string>? Values;
}

public sealed class TailwindMeta {
    public double RootFontSize = 16;
    public double SpacingUnit = 4;
    public List<string> Utilities = new();
}

public sealed class StylesMetadata {
    public Dictionary<string, StylePropertyMeta> Properties = new();
    public TailwindMeta Tailwind = new();
}

public sealed class Metadata {
    internal NativeProject? Native;
    internal List<string> ExtraFiles = [];
    public Dictionary<string, MetadataProperty> CommonProperties = new();
    public List<MetadataComponent> Components = new();
    public Dictionary<string, MetadataMarkup> Markup = new();
    public Dictionary<string, MetadataModule> Modules = new();
    public Dictionary<string, MetadataSdkExport> SdkExports = new();
    public string SdkPackage = "yuri-ui";
    public StylesMetadata Styles = new();
    public int Version;
}

public sealed class MetadataException : Exception {
    public MetadataException(string message) : base(message) { }
}

public static class MetadataLoader {
    public static readonly string[] SearchMetadataRelative = [
        "metadata/yuri-ui.json",
        "../../metadata/yuri-ui.json",
        "../metadata/yuri-ui.json"
    ];

    /**
     * 从给定路径解析或搜索元数据文件。
     */
    public static string ResolveMetadataPath(string? explicitPath, string? workingDirectory = null)
    {
        string cwd = workingDirectory ?? Environment.CurrentDirectory;
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(explicitPath)) {
            candidates.Add(Path.GetFullPath(explicitPath, cwd));
        }

        // 应用项目依赖目录中的框架元数据优先
        string? frameworkMetadata = ProjectLayout.FindFrameworkMetadataPath(cwd);
        if (!string.IsNullOrEmpty(frameworkMetadata)) {
            candidates.Add(frameworkMetadata);
        }

        string? envMetadata = Environment.GetEnvironmentVariable("YUC_METADATA");
        if (!string.IsNullOrEmpty(envMetadata)) {
            candidates.Add(Path.GetFullPath(envMetadata, cwd));
        }

        foreach (string rel in SearchMetadataRelative) {
            candidates.Add(Path.GetFullPath(rel, cwd));
        }

        var cwdDir = new DirectoryInfo(cwd);
        for (var i = 0; i < 6 && cwdDir is not null; i++, cwdDir = cwdDir.Parent) {
            candidates.Add(Path.Combine(cwdDir.FullName, "metadata", "yuri-ui.json"));
        }

        if (ProjectLayout.SharedFrameworkRoot is { } shared && Path.IsPathFullyQualified(shared)) {
            candidates.Add(Path.Combine(shared, "metadata", "yuri-ui.json"));
        }

        string exeDir = AppContext.BaseDirectory;
        var dir = new DirectoryInfo(exeDir);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent) {
            candidates.Add(Path.Combine(dir.FullName, "metadata", "yuri-ui.json"));
            // 开发布局：yuc 工程与框架仓库并排放在同一父目录
            candidates.Add(Path.Combine(dir.FullName, "yuri-ui", "metadata", "yuri-ui.json"));
            candidates.Add(Path.Combine(dir.FullName, "pixel-journey", "metadata", "yuri-ui.json"));
            candidates.Add(Path.Combine(dir.FullName, "pixel-journey-main", "metadata", "yuri-ui.json"));
        }

        foreach (string candidate in candidates) {
            if (File.Exists(candidate)) {
                return candidate;
            }
        }

        throw new MetadataException(
            $"找不到 yuri-ui 元数据文件，已尝试：{string.Join(", ", candidates.Distinct())}"
        );
    }

    public static Metadata Load(string? metadataPath, string? workingDirectory = null)
    {
        string cwd = workingDirectory ?? Environment.CurrentDirectory;
        string path = ResolveMetadataPath(metadataPath, cwd);
        var meta = LoadFile(path);
        // 应用项目根目录的扩展元数据合并到框架元数据，不修改框架源文件。
        // yuri_add_views 会显式传入框架元数据路径，因此这里不能依赖 metadataPath 是否为空。
        string? projectRoot = ProjectLayout.FindProjectRoot(cwd);
        if (projectRoot is not null) {
            foreach (string extra in ProjectLayout.FindExtraMetadataFiles(projectRoot, path)) {
                meta.ExtraFiles.Add(extra);
                MergeInto(meta, LoadPartialFile(extra));
            }
        }

        meta.Native = NativeProject.Discover(cwd, path);
        meta.Native.Bind(meta);
        return meta;
    }

    public static Metadata LoadFile(string path)
    {
        string text = File.ReadAllText(path);
        try {
            var node = JsonNode.Parse(text) ?? throw new MetadataException($"元数据文件为空：{path}");
            return ParseMetadata(node);
        } catch (JsonException ex) {
            throw new MetadataException($"元数据 JSON 解析失败：{path}：{ex.Message}");
        }
    }

    private static Metadata LoadPartialFile(string path)
    {
        string text = File.ReadAllText(path);
        try {
            var node = JsonNode.Parse(text) ?? new JsonObject();
            return ParseMetadata(node);
        } catch (JsonException ex) {
            throw new MetadataException($"元数据 JSON 解析失败：{path}：{ex.Message}");
        }
    }

    private static void MergeInto(Metadata target, Metadata extra)
    {
        foreach (var pair in extra.SdkExports) {
            target.SdkExports[pair.Key] = pair.Value;
        }

        foreach (var pair in extra.Markup) {
            target.Markup[pair.Key] = pair.Value;
        }

        foreach (var pair in extra.CommonProperties) {
            target.CommonProperties[pair.Key] = pair.Value;
        }

        foreach (var component in extra.Components) {
            int index = target.Components.FindIndex(c => c.Tag == component.Tag);
            if (index >= 0) {
                target.Components[index] = component;
            } else {
                target.Components.Add(component);
            }
        }

        foreach (var pair in extra.Styles.Properties) {
            target.Styles.Properties[pair.Key] = pair.Value;
        }
    }

    public static Metadata ParseMetadata(JsonNode node)
    {
        var obj = node.AsObject();
        var meta = new Metadata {
            Version = GetInt(obj, "version") ?? 0
        };

        if (obj["sdk"] is JsonObject sdk) {
            meta.SdkPackage = GetString(sdk, "package") ?? "yuri-ui";
            if (sdk["exports"] is JsonObject exports) {
                foreach ((string name, var value) in exports) {
                    var info = value as JsonObject ?? new JsonObject();
                    meta.SdkExports[name] = new MetadataSdkExport {
                        Kind = GetString(info, "kind") ?? "",
                        Signature = GetString(info, "signature") ?? "",
                        Overloads = ParseStringList(info["overloads"]),
                        Description = GetString(info, "description")
                    };
                }
            }
        }

        if (obj["components"] is JsonArray components) {
            foreach (var item in components) {
                if (item is not JsonObject c) {
                    continue;
                }

                var component = new MetadataComponent {
                    Tag = GetString(c, "tag") ?? "",
                    Kind = GetString(c, "kind") ?? "container",
                    Direction = GetString(c, "direction"),
                    CppModule = GetString(c, "cppModule") ?? "",
                    CppType = GetString(c, "cppType") ?? "",
                    Factory = GetString(c, "factory") ?? "",
                    CreateMethod = GetString(c, "createMethod") ?? "",
                    Children = GetString(c, "children") ?? "many"
                };

                if (c["model"] is JsonObject model) {
                    component.ModelProp = GetString(model, "prop");
                    component.ModelEvent = GetString(model, "event");
                }

                if (c["properties"] is JsonObject props) {
                    foreach ((string propName, var propNode) in props) {
                        if (propNode is JsonObject p) {
                            component.Properties[propName] = ParseProperty(p);
                        }
                    }
                }

                if (c["signals"] is JsonObject signals) {
                    foreach ((string signalName, var signalNode) in signals) {
                        var s = signalNode as JsonObject;
                        component.Signals[signalName] = new MetadataSignal {
                            Args = ParseStringList(s?["args"])
                        };
                    }
                }

                meta.Components.Add(component);
            }
        }

        if (obj["markup"] is JsonObject markup) {
            foreach ((string tag, var value) in markup) {
                if (value is JsonObject m) {
                    meta.Markup[tag] = new MetadataMarkup {
                        Role = GetString(m, "role") ?? "container",
                        DefaultDirection = GetString(m, "defaultDirection"),
                        LabelRole = GetString(m, "labelRole")
                    };
                }
            }
        }

        if (obj["commonProperties"] is JsonObject common) {
            foreach ((string name, var value) in common) {
                if (value is JsonObject p) {
                    meta.CommonProperties[name] = ParseProperty(p);
                }
            }
        }

        if (obj["styles"] is JsonObject styles) {
            if (styles["properties"] is JsonObject styleProps) {
                foreach ((string name, var value) in styleProps) {
                    if (value is JsonObject p) {
                        meta.Styles.Properties[name] = new StylePropertyMeta {
                            Key = GetString(p, "key"),
                            Side = GetString(p, "side"),
                            Type = GetString(p, "type") ?? "",
                            Values = ParseStringList(p["values"]),
                            Layout = GetBool(p, "layout") ?? false
                        };
                    }
                }
            }

            if (styles["tailwind"] is JsonObject tailwind) {
                meta.Styles.Tailwind.RootFontSize = GetDouble(tailwind, "rootFontSize") ?? 16;
                meta.Styles.Tailwind.SpacingUnit = GetDouble(tailwind, "spacingUnit") ?? 4;
                meta.Styles.Tailwind.Utilities = ParseStringList(tailwind["utilities"]);
            }
        }

        return meta;
    }

    private static MetadataProperty ParseProperty(JsonObject p)
    {
        return new MetadataProperty {
            Type = GetString(p, "type") ?? "any",
            Values = ParseStringList(p["values"]),
            Bindable = GetBool(p, "bindable") ?? true,
            Setter = GetString(p, "setter"),
            Optional = GetBool(p, "optional") ?? false
        };
    }

    private static List<string> ParseStringList(JsonNode? node)
    {
        var result = new List<string>();
        if (node is JsonArray array) {
            foreach (var item in array) {
                if (item is JsonValue value && value.TryGetValue<string>(out string? s)) {
                    result.Add(s);
                }
            }
        }

        return result;
    }

    public static string? GetString(JsonObject? obj, string key)
    {
        if (obj is null) {
            return null;
        }

        var node = obj[key];
        if (node is JsonValue value && value.TryGetValue<string>(out string? s)) {
            return s;
        }

        return null;
    }

    public static double? GetDouble(JsonObject? obj, string key)
    {
        if (obj is null) {
            return null;
        }

        var node = obj[key];
        if (node is JsonValue value) {
            if (value.TryGetValue<double>(out double d)) {
                return d;
            }

            if (value.TryGetValue<long>(out long l)) {
                return l;
            }

            if (value.TryGetValue<int>(out int i)) {
                return i;
            }
        }

        return null;
    }

    public static int? GetInt(JsonObject? obj, string key)
    {
        double? d = GetDouble(obj, key);
        return d.HasValue ? (int)Math.Truncate(d.Value) : null;
    }

    public static bool? GetBool(JsonObject? obj, string key)
    {
        if (obj is null) {
            return null;
        }

        var node = obj[key];
        if (node is JsonValue value && value.TryGetValue<bool>(out bool b)) {
            return b;
        }

        return null;
    }
}
