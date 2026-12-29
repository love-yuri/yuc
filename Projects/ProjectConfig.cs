using System.Text.Json;
using System.Text.Json.Nodes;
using Yuc.Ir;
using Yuc.Projects;

namespace Yuc;

/// <summary>新项目根目录 yuc.json 的读写与路径解析。</summary>
public sealed class ProjectConfig {
    public string Entry = "src/app.vue";
    public List<string> ExtraMetadata = new();
    public int FormatVersion = 1;
    public string? FrameworkCommit;
    public string? FrameworkRef;
    public string? FrameworkRepo;
    public string LibsDir = "libs/yuri-ui";
    public string Name = "";
    public string ProjectRoot = "";

    public string FrameworkDir => Path.GetFullPath(Path.Combine(ProjectRoot, LibsDir));
    public string EntryPath => Path.GetFullPath(Path.Combine(ProjectRoot, Entry));

    public static string? FindProjectRoot(string startDirectory)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (dir is not null) {
            if (File.Exists(Path.Combine(dir.FullName, "yuc.json"))) {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    public static ProjectConfig? TryLoadFromDirectory(string directory)
    {
        string? root = FindProjectRoot(directory);
        return root is null ? null : TryLoad(root);
    }

    public static ProjectConfig? TryLoad(string projectRoot)
    {
        string file = Path.Combine(projectRoot, "yuc.json");
        if (!File.Exists(file)) {
            return null;
        }

        try {
            var node = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
            if (node is null) {
                return null;
            }

            var config = new ProjectConfig {
                ProjectRoot = Path.GetFullPath(projectRoot),
                FormatVersion = (int)(MetadataLoader.GetDouble(node, "formatVersion") ?? 1),
                Name = MetadataLoader.GetString(node, "name") ?? Path.GetFileName(projectRoot),
                Entry = MetadataLoader.GetString(node, "entry") ?? "src/app.vue",
                LibsDir = (MetadataLoader.GetString(node, "libsDir") ?? "libs/yuri-ui").Replace('\\', '/')
            };

            if (node["framework"] is JsonObject framework) {
                config.FrameworkRepo = MetadataLoader.GetString(framework, "repo");
                config.FrameworkRef = MetadataLoader.GetString(framework, "ref");
                config.FrameworkCommit = MetadataLoader.GetString(framework, "commit");
            }

            if (node["metadata"] is JsonValue metadataValue && metadataValue.TryGetValue<string>(out string? single)) {
                if (!string.IsNullOrWhiteSpace(single)) {
                    config.ExtraMetadata.Add(single);
                }
            } else if (node["metadata"] is JsonArray metadataArray) {
                foreach (var item in metadataArray) {
                    if (item is JsonValue iv && iv.TryGetValue<string>(out string? value) &&
                        !string.IsNullOrWhiteSpace(value)) {
                        config.ExtraMetadata.Add(value);
                    }
                }
            }

            return config;
        } catch (JsonException) {
            return null;
        }
    }

    public bool TryGetFrameworkMetadataPath(string? projectRoot, out string path)
    {
        string root = string.IsNullOrEmpty(projectRoot) ? ProjectRoot : projectRoot;
        string dir = Path.GetFullPath(Path.Combine(root, LibsDir));
        string candidate = Path.Combine(dir, "metadata", "yuri-ui.json");
        path = candidate;
        return true;
    }

    public string? GetFrameworkMetadataPath(string? projectRoot = null)
    {
        string root = string.IsNullOrEmpty(projectRoot) ? ProjectRoot : projectRoot;
        string dir = Path.GetFullPath(Path.Combine(root, LibsDir));
        return Path.Combine(dir, "metadata", "yuri-ui.json");
    }

    public static List<string> FindExtraMetadataFiles(string projectRoot)
    {
        var result = new List<string>();
        var config = TryLoad(projectRoot);
        if (config is not null) {
            foreach (string rel in config.ExtraMetadata) {
                string path = Path.GetFullPath(Path.Combine(projectRoot, rel));
                if (File.Exists(path)) {
                    result.Add(path);
                }
            }

            string frameworkMeta =
                Path.GetFullPath(Path.Combine(projectRoot, config.LibsDir, "metadata", "yuri-ui.json"));

            string projectMeta = Path.Combine(projectRoot, "metadata", "yuri-ui.json");
            if (File.Exists(projectMeta) &&
                !string.Equals(Path.GetFullPath(projectMeta), frameworkMeta, StringComparison.OrdinalIgnoreCase)) {
                result.Add(Path.GetFullPath(projectMeta));
            }
        }

        return result;
    }

    public void Save()
    {
        var framework = new JsonObject {
            ["repo"] = FrameworkRepo ?? NewProjectCommand.DefaultRepo,
            ["ref"] = FrameworkRef ?? "",
            ["commit"] = FrameworkCommit ?? ""
        };

        var root = new JsonObject {
            ["formatVersion"] = FormatVersion,
            ["name"] = Name,
            ["entry"] = Entry,
            ["libsDir"] = LibsDir,
            ["framework"] = framework
        };

        if (ExtraMetadata.Count > 0) {
            root["metadata"] = ExtraMetadata.Count == 1
                ? JsonValue.Create(ExtraMetadata[0])
                : new JsonArray(ExtraMetadata.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray());
        }

        Directory.CreateDirectory(ProjectRoot);
        File.WriteAllText(
            Path.Combine(ProjectRoot, "yuc.json"),
            IrJson.ToPretty(root)
        );
    }
}
