using System.Text.Json;
using System.Text.Json.Nodes;
using Yuc.Ir;

namespace Yuc.CodeGen;

/** 按入口记录视图和传递依赖的指纹，单个组件变化时跳过无关模块。 */
internal sealed class ViewCache {
    private readonly string _path;
    private readonly string _version;
    private readonly Dictionary<string, IrBlock> _blocks;
    private readonly Dictionary<string, string> _keys = new();
    private readonly JsonObject _previous = new();
    private readonly JsonObject _next = new();

    public ViewCache(string directory, IEnumerable<string> entries, IEnumerable<IrBlock> blocks,
        Metadata meta, string metadataPath, bool shorthand, bool single)
    {
        _blocks = blocks.ToDictionary(b => b.Id, StringComparer.Ordinal);
        string target = NativeProject.Hash(string.Join('\n', entries) + single)[..16];
        _path = Path.Combine(directory, $".yuc-{target}.json");
        if (File.Exists(_path)) {
            try {
                _previous = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject ?? new();
            } catch (JsonException) {
                // 缓存损坏时重新生成。
            }
        }

        var metadata = meta.ExtraFiles.Prepend(metadataPath).Select(File.ReadAllText);
        _version = NativeProject.Hash(NativeProject.Version + shorthand + string.Join("\n", metadata));
    }

    private string Key(IrBlock block)
    {
        if (_keys.TryGetValue(block.Id, out var key)) return key;
        string content = string.Join('\n', block.TextFiles.Prepend(block.SourceFile)
            .Select(f => NativeProject.Hash(File.ReadAllText(f))));
        string dependencies = string.Join('\n', block.Imports.Select(id => Key(_blocks[id])));
        return _keys[block.Id] = NativeProject.Hash(_version + block.Id + block.NativeBindings + content + dependencies);
    }

    public bool Generate(IrBlock block, Metadata metadata, string output)
    {
        string key = Key(block);
        string? hash = File.Exists(output) ? NativeProject.Hash(File.ReadAllText(output)) : null;
        if (hash is not null && _previous[block.Id]?.ToString() == key + hash) {
            _next[block.Id] = key + hash;
            return false;
        }

        string content = CppGenerator.GenerateModule(block, metadata);
        Cli.WriteIfChanged(output, content);
        _next[block.Id] = key + NativeProject.Hash(content);
        return true;
    }

    public void Save()
    {
        Cli.WriteIfChanged(_path, IrJson.ToCompact(_next));
    }
}
