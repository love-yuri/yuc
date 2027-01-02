using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Yuc.Parsing;

namespace Yuc;

internal sealed record ParsedSource(long Time, long Length, CppUnit Unit);
internal sealed class ExportCache {
    public string Version { get; set; } = "";
    public Dictionary<string, ParsedSource> Files { get; set; } = new();
    public Dictionary<string, string> Outputs { get; set; } = new();
}

[JsonSerializable(typeof(ExportCache))]
internal partial class ExportJson : JsonSerializerContext { }

internal sealed class NativeModule(string name, string module) {
    public string Name { get; } = name;
    public string Module { get; } = module;
    public List<CppDecl> Items { get; } = [];
    public List<string> Reexports { get; } = [];
    public List<string> Sources { get; } = [];
    public string FileName => Name[1..].Replace('/', '-') + ".d.ts";
}

/** 一个项目共用一份 C++ 导出索引。编辑器类型、模板检查与 C++ 调用均从这里读取。 */
internal sealed class NativeProject {
    public Dictionary<string, NativeModule> Modules { get; } = new(StringComparer.Ordinal);
    public string Root { get; }
    public string TypeDirectory => Path.Combine(Root, "generated", "types");
    public List<string> Inputs { get; } = [];
    public List<string> SourceDirectories { get; } = [];
    public int Parsed { get; private set; }
    private readonly ExportCache _cache = new();
    private readonly string _cachePath;
    private readonly ExportCache _old;
    private readonly CodeGen.CppTypes _types;
    internal static readonly string Version = CompilerVersion();

    private static string CompilerVersion()
    {
        // 开发时由 dotnet 加载 yuc.dll，发布后的 Native AOT 使用 yuc 可执行文件。
        string assembly = Path.Combine(AppContext.BaseDirectory, "yuc.dll");
        var compiler = new FileInfo(File.Exists(assembly) ? assembly : Environment.ProcessPath!);
        return $"{compiler.Name}:{compiler.Length}:{compiler.LastWriteTimeUtc.Ticks}";
    }

    // 同一进程中的 check、预览和测试可共用最近一次读取的框架接口。
    private static Dictionary<string, ParsedSource> _frameworkFiles = new();

    public static NativeProject Discover(string cwd, string? metadataPath = null)
    {
        string? app = ProjectLayout.FindProjectRoot(cwd);
        string root = app ?? cwd;
        string? library = ProjectLayout.IsFrameworkRoot(root) ? root :
            app is not null && ProjectLayout.TryFindFrameworkDir(app, out var linked) ? linked :
            metadataPath is not null ? Directory.GetParent(Path.GetDirectoryName(metadataPath)!)?.FullName : null;
        return new NativeProject(root, library);
    }

    private NativeProject(string root, string? library)
    {
        Root = root;
        _cachePath = Path.Combine(root, ".cache", "yuc", "exports.json");
        try {
            if (File.Exists(_cachePath)) {
                _old = JsonSerializer.Deserialize(File.ReadAllText(_cachePath), ExportJson.Default.ExportCache)!;
            }
        } catch (JsonException) {
            // 缓存中断或版本不兼容时，按源码重建。
        }

        _old ??= new ExportCache();
        _cache.Version = Version;
        if (library is not null) Scan(library, true);
        if (!string.Equals(root, library, OperatingSystem.IsWindows() ?
            StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) Scan(root, false);
        _types = new CodeGen.CppTypes(Modules.Values);
    }

    private IEnumerable<string> SourceFiles(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        SourceDirectories.Add(directory);
        foreach (string path in Directory.EnumerateFiles(directory)) {
            if (Path.GetExtension(path) is ".cppm" or ".ixx" or ".mpp" or ".cpp" or ".cc" or ".cxx") yield return path;
        }

        foreach (string sub in Directory.EnumerateDirectories(directory)) {
            string name = Path.GetFileName(sub);
            if (name.StartsWith('.') || name is "generated" or "build" or "node_modules" or "libs" or "third_party" or "bin" or "obj" or "tests"
                || name.StartsWith("build-") || (File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
            foreach (string path in SourceFiles(sub)) yield return path;
        }
    }

    private void Scan(string root, bool library)
    {
        string src = Path.Combine(root, "src");
        var inputs = library || Directory.Exists(src) ? SourceFiles(src) : SourceFiles(root);
        var previous = _frameworkFiles;
        var shared = library ? new Dictionary<string, ParsedSource>() : null;
        foreach (string path in inputs.Order(StringComparer.Ordinal)) {
            Inputs.Add(path);
            var stat = new FileInfo(path);
            bool Current(ParsedSource? entry) => entry is not null &&
                entry.Time == stat.LastWriteTimeUtc.Ticks && entry.Length == stat.Length;
            ParsedSource? file = _old.Version == Version ? _old.Files.GetValueOrDefault(path) : null;
            if (!Current(file) && library) file = previous.GetValueOrDefault(path);
            if (file is null || !Current(file)) {
                var text = File.ReadAllText(path);
                var unit = text.StartsWith("// 本文件由 yuc 自动生成", StringComparison.Ordinal)
                    ? new CppUnit() : CppReader.Read(text);
                file = new ParsedSource(stat.LastWriteTimeUtc.Ticks, stat.Length, unit);
                Parsed++;
            }

            if (shared is not null) shared[path] = file;
            _cache.Files[path] = file;
            var data = file.Unit;
            string cppName = data.Module.Split(':')[0];
            if (cppName.Length == 0 || !cppName.Split('.').All(p => p.Length > 0 && p.All(c => char.IsLetterOrDigit(c) || c == '_'))) continue;
            string name = library
                ? "@yuri/" + (cppName.StartsWith("yuri.", StringComparison.Ordinal) ? cppName[5..] : cppName)
                : "@app/" + cppName;
            if (!Modules.TryGetValue(name, out var mod)) Modules[name] = mod = new NativeModule(name, cppName);
            mod.Items.AddRange(data.Declarations);
            mod.Sources.Add(path);
            mod.Reexports.AddRange(data.Reexports);
        }

        if (shared is not null) _frameworkFiles = shared;
    }

    public void Bind(Metadata meta)
    {
        foreach (var mod in Modules.Values) {
            var module = new MetadataModule {
                CppModule = mod.Module, Namespace = "",
                ResolveRecord = name => _types.StateValue(mod, name)
            };
            foreach (var fn in _types.Visible(mod).Where(d => d.Kind == "function")) {
                var export = new MetadataModuleExport {
                    Kind = "command", Cpp = fn.Namespace + "::" + fn.Name,
                    Returns = _types.ScriptType(fn.Type) ?? "unknown",
                    Params = fn.Args.Select(p => (p.Name, _types.ScriptType(p.Type) ?? "unknown")).ToList(),
                    RequiredArgs = fn.Args.Count(p => !p.Optional)
                };
                if (_types.State(mod, fn) is { } state) {
                    export.Kind = "state";
                    export.StateType = state;
                    export.Writable = !fn.Readonly;
                } else if (CodeGen.CppTypes.Factory(mod, fn) is { } factory) {
                    export.Kind = "component";
                    export.Factory = factory;
                }
                if (fn.CopyPreview) {
                    export.PreviewActions = [new MetadataModuleAction { Type = "copyText", Value = "arg0" }];
                }

                string name = CodeGen.CppTypes.Identifier(fn.Name);
                if (module.Exports.TryGetValue(name, out var first)) {
                    first.Overloads.Add(export);
                } else {
                    module.Exports[name] = export;
                }
            }

            meta.Modules[mod.Name] = module;
        }
    }

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public List<string> Generate(string directory, bool checkOnly = false)
    {
        bool standard = Path.GetFullPath(directory) == TypeDirectory;
        var output = new List<string>();
        foreach (var module in Modules.Values) {
            string file = Path.Combine(directory, module.FileName);
            output.Add(file);
            string key = _types.Fingerprint(module, _cache);
            if (!checkOnly && standard && _old.Outputs.TryGetValue(module.FileName, out string? previous) &&
                previous.StartsWith(key + ":", StringComparison.Ordinal) && File.Exists(file) &&
                previous == key + ":" + Hash(File.ReadAllText(file))) {
                _cache.Outputs[module.FileName] = previous;
                continue;
            }

            string text = _types.Declaration(module);
            if (checkOnly) {
                if (!File.Exists(file) || File.ReadAllText(file).ReplaceLineEndings("\n") != text) {
                    throw new InvalidOperationException($"C++ 类型缺失或过期：{file}，请运行 yuc types");
                }
            } else {
                Cli.WriteIfChanged(file, text);
            }

            _cache.Outputs[module.FileName] = key + ":" + Hash(text);
        }

        if (standard) {
            // 只清理上一次由本项目写出且内容未被改过的文件。
            foreach (var (name, previous) in _old.Outputs) {
                if (_cache.Outputs.ContainsKey(name) || Path.GetFileName(name) != name || !name.EndsWith(".d.ts")) continue;
                string file = Path.Combine(directory, name);
                if (!File.Exists(file)) continue;
                if (checkOnly) throw new InvalidOperationException($"多余的 C++ 类型：{file}");
                string content = File.ReadAllText(file);
                if (content.StartsWith(CodeGen.CppTypes.Header, StringComparison.Ordinal) &&
                    previous.EndsWith(":" + Hash(content), StringComparison.Ordinal)) File.Delete(file);
            }

            if (!checkOnly) {
                Cli.WriteIfChanged(_cachePath, JsonSerializer.Serialize(_cache, ExportJson.Default.ExportCache));
            }
        }

        return output;
    }
}
