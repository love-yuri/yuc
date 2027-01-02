using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yuc.CodeGen;
using Yuc.Ir;
using Yuc.Preview;
using Yuc.Projects;
using Yuc.Semantics;

namespace Yuc;

public sealed class ParsedArgs {
    public HashSet<string> Flags = new(StringComparer.Ordinal);
    public Dictionary<string, string> Options = new(StringComparer.Ordinal);
    public List<string> Positional = new();
}

public static class Cli {
    private static readonly HashSet<string> OptionNames = new(StringComparer.Ordinal) {
        "out", "root", "metadata", "depfile", "port", "css", "host",
        "output", "libs-dir", "repo", "ref", "framework-dir",
        "component", "state", "states", "time-ms", "preview", "width", "height"
    };

    public static ParsedArgs ParseArgs(string[] argv, string? command = null)
    {
        var result = new ParsedArgs();
        for (var i = 0; i < argv.Length; i++) {
            string arg = argv[i];
            if (arg == "--") {
                for (int j = i + 1; j < argv.Length; j++) {
                    result.Positional.Add(argv[j]);
                }

                break;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal)) {
                int eq = arg.IndexOf('=');
                string name;
                if (eq > 0) {
                    name = arg.Substring(2, eq - 2);
                    result.Options[name] = arg.Substring(eq + 1);
                } else {
                    name = arg.Substring(2);
                    if (OptionNames.Contains(name) && !(command == "watch" && name == "preview")) {
                        if (i + 1 >= argv.Length) {
                            throw new InvalidOperationException($"选项 --{name} 缺少参数");
                        }

                        result.Options[name] = argv[++i];
                    } else {
                        result.Flags.Add(name);
                    }
                }
            } else if (arg == "-h") {
                result.Flags.Add("help");
            } else if (arg == "-o") {
                if (i + 1 >= argv.Length) {
                    throw new InvalidOperationException("选项 -o 缺少参数");
                }

                result.Options["out"] = argv[++i];
            } else {
                result.Positional.Add(arg);
            }
        }

        return result;
    }

    public static string Usage()
    {
        return """
               用法：
                 yuc check <file.vue...> [--root dir] [--metadata file] [--shorthand]
                 yuc types [--out <dir>] [--metadata file] [--check]
                 yuc build <file.vue...> [--out <dir>] [--root dir] [--single] [--no-main] [--depfile file]
                 yuc ir <file.vue...> [--out file.json] [--root dir]
                 yuc plan <file.vue...> [--out <dir>] [--root dir] [--no-main]
                 yuc watch <file.vue...> [--preview] [--out dir] [--root dir] [--no-main] [--port n]
                 yuc snapshot <file.vue...> --out <file.png> [--root dir] [--component id]
                     [--state normal|hover|active|disabled] [--states s1,s2,...] [--time-ms ms]
                     [--width n] [--height n] [--dump-tree] [--list-components] [--preview exe]
                 yuc create <name> [--output dir] [--libs-dir dir] [--repo url-or-path] [--ref tag-or-commit] [--copy]

               说明：
                 check       校验单文件组件、导入组件与样式，失败时返回非零状态；--shorthand 仅启用 void 函数声明写法
                 types       从 C++ 源码生成模块声明，框架另生成 Vue 类型和 Web Types，--check 只检查是否同步
                 build       生成 C++23 模块和 manifest.json；显式传入 app.vue 时同时生成 main.cpp
                             --no-main 或 --single 跳过入口生成，内容未变时保留文件时间戳
                 ir          输出经过校验的共享 UI IR（JSON），供预览器读取
                 plan        以 JSON 输出生成文件与依赖，供 CMake 配置阶段使用
                 watch       监听源文件变化并增量重建；--preview 时连接或启动 yuri-ui-preview
                 snapshot    无窗口离屏渲染组件快照，按状态与时间调试样式/交互/关键帧，无需打开窗口模拟点击
                 create      从框架仓库或本地工作目录创建可构建的新项目（本地 --repo 目录默认创建目录链接，--copy 显式复制工作区）
                             未指定 --repo、--framework-dir 或 --ref 时，优先链接 YURI_UI_ROOT 指定的框架目录
               """;
    }

    public static async Task<int> RunAsync(string[] argv, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        stdout ??= Console.Out;
        stderr ??= Console.Error;
        try {
            if (argv.Length == 0 || argv[0] == "--help" || argv[0] == "-h") {
                stdout.WriteLine(Usage());
                return argv.Length == 0 ? 1 : 0;
            }

            string command = argv[0];
            var args = ParseArgs(argv.Skip(1).ToArray(), command);
            if (args.Flags.Contains("help")) {
                stdout.WriteLine(Usage());
                return 0;
            }

            switch (command) {
                case "check":
                    return CommandCheck(args, stdout, stderr);
                case "types":
                    return CommandTypes(args, stdout, stderr);
                case "build":
                    return CommandBuild(args, stdout, stderr);
                case "ir":
                    return CommandIr(args, stdout, stderr);
                case "plan":
                    return CommandPlan(args, stdout, stderr);
                case "watch":
                    return await WatchCommand.RunAsync(args, stdout, stderr);
                case "snapshot":
                    return await CommandSnapshotAsync(args, stdout, stderr);
                case "create":
                    return await NewProjectCommand.RunAsync(args, stdout, stderr, false);
                case "new":
                    return await NewProjectCommand.RunAsync(args, stdout, stderr, true);
                default:
                    stderr.WriteLine($"未知命令 \"{command}\"");
                    stderr.WriteLine(Usage());
                    return 1;
            }
        } catch (Exception ex) {
            stderr.WriteLine($"yuc 错误：{ex.Message}");
            return 1;
        }
    }

    public static void PrintDiagnostics(IEnumerable<Diagnostic> diagnostics, TextWriter stderr)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var diag in diagnostics) {
            var key = $"{diag.File}:{diag.Line}:{diag.Column}:{diag.Code}:{diag.Message}";
            if (!seen.Add(key)) {
                continue;
            }

            stderr.WriteLine($"{diag.File}:{diag.Line}:{diag.Column}: {diag.Severity} [{diag.Code}]: {diag.Message}");
            if (!string.IsNullOrEmpty(diag.Suggestion)) {
                stderr.WriteLine($"  提示：{diag.Suggestion}");
            }
        }
    }

    public static string ResolveRoot(ParsedArgs args)
    {
        return args.Options.TryGetValue("root", out string? root)
            ? Path.GetFullPath(root)
            : Environment.CurrentDirectory;
    }

    public static List<string> ResolveFiles(ParsedArgs args)
    {
        if (args.Positional.Count == 0) {
            throw new InvalidOperationException("缺少 .vue 文件参数");
        }

        return args.Positional.Select(p => Path.GetFullPath(p)).ToList();
    }

    public static Metadata LoadMetadataFor(ParsedArgs args, string? cwd = null)
    {
        cwd ??= Environment.CurrentDirectory;
        args.Options.TryGetValue("metadata", out string? explicitPath);
        return MetadataLoader.Load(explicitPath, cwd);
    }

    public static string ResolveMetadataPathFor(ParsedArgs args, string? cwd = null)
    {
        cwd ??= Environment.CurrentDirectory;
        args.Options.TryGetValue("metadata", out string? explicitPath);
        return MetadataLoader.ResolveMetadataPath(explicitPath, cwd);
    }

    public static bool WriteIfChanged(string file, string content)
    {
        if (File.Exists(file) && File.ReadAllText(file) == content) {
            return false;
        }

        string? dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(file, content, new UTF8Encoding(false));
        return true;
    }

    public static string OutputFor(string rootOut, string id)
    {
        string rel = Regex.Replace(id, @"\.vue$", ".cppm", RegexOptions.IgnoreCase);
        if (Path.IsPathRooted(rel) || rel.Split('/').Contains("..")) {
            throw new InvalidOperationException($"组件 {id} 位于 --root 之外，请指定共同的源码根目录");
        }
        return Path.GetFullPath(Path.Combine(rootOut, rel.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static int CommandCheck(ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        string root = ResolveRoot(args);
        var files = ResolveFiles(args);
        var meta = LoadMetadataFor(args);
        var compiler = new Compiler(new CompilerOptions {
            Root = root,
            Metadata = meta,
            BuildNumber = 1,
            Shorthand = args.Flags.Contains("shorthand")
        });

        foreach (string file in files) {
            compiler.CompileEntry(file);
        }

        PrintDiagnostics(compiler.Diagnostics, stderr);
        return compiler.Diagnostics.Any(d => d.Severity == "error") ? 1 : 0;
    }

    private static int CommandTypes(ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        string cwd = Environment.CurrentDirectory;
        bool frameworkRoot = ProjectLayout.IsFrameworkRoot(cwd) &&
            File.Exists(Path.Combine(cwd, "metadata", "yuri-ui.json"));
        bool checkOnly = args.Flags.Contains("check");
        var native = NativeProject.Discover(cwd);
        bool libraryMode = frameworkRoot || (ProjectLayout.FindProjectRoot(cwd) is null &&
            !Directory.Exists(Path.Combine(cwd, "src")) && native.Inputs.Count == 0 &&
            (args.Options.ContainsKey("metadata") || args.Options.ContainsKey("out")));
        string defaultDir = libraryMode ? "types" : native.TypeDirectory;
        string outDir = Path.GetFullPath(args.Options.GetValueOrDefault("out", defaultDir), cwd);
        if (libraryMode) {
            var ui = MetadataLoader.LoadFile(ResolveMetadataPathFor(args));
            TypesGenerator.GenerateTypes(ui, outDir, Path.Combine(cwd, "web-types.json"), checkOnly);
        }

        var files = libraryMode && checkOnly ? [] : native.Generate(libraryMode ? native.TypeDirectory : outDir, checkOnly);
        stdout.WriteLine(checkOnly ? "类型声明已同步" :
            $"类型声明已更新：{Compiler.ToPosixPath(outDir)}，C++ 模块 {files.Count} 个，解析 {native.Parsed} 个源文件");

        if (!checkOnly && (libraryMode || ProjectLayout.FindProjectRoot(cwd) is not null)) {
            TypesTsconfigSupport.EnsureProjectTsconfig(cwd, stdout, stderr);
        }

        return 0;
    }

    private static int CommandBuild(ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        string cwd = Environment.CurrentDirectory;
        string root = ResolveRoot(args);
        var files = ResolveFiles(args);
        string outDir =
            args.Options.TryGetValue("out", out string? outValue) ? Path.GetFullPath(outValue, cwd)
                : Path.Combine(ProjectLayout.FindProjectRoot(cwd) ?? cwd, "generated", "cppm");

        var meta = LoadMetadataFor(args);
        // 即使已有 Vue 调用因签名变化而报错，编辑器仍须拿到最新 C++ 声明。
        var native = meta.Native!;
        List<string> typeFiles = !args.Options.ContainsKey("out") || ProjectLayout.FindProjectRoot(cwd) is not null ||
            ProjectLayout.IsFrameworkRoot(cwd) || Directory.Exists(Path.Combine(cwd, "src"))
            ? native.Generate(native.TypeDirectory) : [];
        var compiler = new Compiler(new CompilerOptions {
            Root = root,
            Metadata = meta,
            BuildNumber = 1,
            Shorthand = args.Flags.Contains("shorthand")
        });

        foreach (string file in files) {
            compiler.CompileFile(file);
        }

        PrintDiagnostics(compiler.Diagnostics, stderr);
        if (compiler.Diagnostics.Any(d => d.Severity == "error")) {
            return 1;
        }

        var allBlocks = compiler.GetAllBlocks();
        var entryBlocks = files
            .Select(f => compiler.GetBlock(f))
            .Where(b => b is not null)
            .Cast<IrBlock>()
            .ToList();

        bool single = args.Flags.Contains("single");
        var emitBlocks = single ? entryBlocks : allBlocks;
        var main = MainGenerator.Resolve(args, compiler, outDir);
        var views = new ViewCache(outDir, files, allBlocks, meta, ResolveMetadataPathFor(args), args.Flags.Contains("shorthand"), single);
        int generated = 0;
        var emittedOutputs = new List<string>();
        var modules = new JsonArray();
        foreach (var block in emitBlocks) {
            string output = OutputFor(outDir, block.Id);
            if (views.Generate(block, meta, output)) generated++;
            emittedOutputs.Add(output);
            IrJson.AddNode(modules, new JsonObject {
                ["id"] = block.Id,
                ["file"] = block.SourceFile,
                ["output"] = output,
                ["moduleName"] = block.ModuleName,
                ["namespace"] = block.Namespace,
                ["className"] = block.ClassName,
                ["imports"] = new JsonArray(block.Imports.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray())
            });
        }

        if (main is not null) {
            main.Write();
            emittedOutputs.Add(main.Output);
        }

        views.Save();
        var manifest = new JsonObject {
            ["formatVersion"] = 1,
            ["root"] = entryBlocks.Count > 0 ? entryBlocks[0].Id : "",
            ["modules"] = modules,
            ["nativeSources"] = new JsonArray(native.Inputs.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
            ["typeFiles"] = new JsonArray(typeFiles.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
            ["textFiles"] = new JsonArray(allBlocks.SelectMany(b => b.TextFiles).Concat(meta.ExtraFiles).Distinct()
                .Select(path => (JsonNode?)JsonValue.Create(path)).ToArray())
        };

        if (main is not null) {
            manifest["main"] = main.Output;
        }

        WriteIfChanged(Path.Combine(outDir, "manifest.json"), IrJson.ToPretty(manifest));

        if (args.Options.TryGetValue("depfile", out string? depfile) && !string.IsNullOrEmpty(depfile)) {
            var deps = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var block in allBlocks) {
                foreach (string path in block.TextFiles.Prepend(block.SourceFile)) {
                    if (seen.Add(path)) {
                        deps.Add(path);
                    }
                }
            }

            string metadataFile = ResolveMetadataPathFor(args, cwd);
            if (seen.Add(metadataFile)) {
                deps.Add(metadataFile);
            }

            foreach (string path in native.Inputs.Concat(meta.ExtraFiles)) {
                if (seen.Add(path)) deps.Add(path);
            }

            string escapedOutputs = string.Join(" ", emittedOutputs.Select(EscapeDep));
            string escapedDeps = string.Join(" ", deps.Select(EscapeDep));
            var line = $"{escapedOutputs}: {escapedDeps}\n";
            WriteIfChanged(Path.GetFullPath(depfile, cwd), line);
        }

        string entryInfo = main is null ? "" : "，入口 main.cpp";
        stdout.WriteLine($"生成 {generated}/{emitBlocks.Count} 个视图模块{entryInfo}，解析 {native.Parsed} 个 C++ 文件，输出到 {Compiler.ToPosixPath(outDir)}");
        return 0;
    }

    private static string EscapeDep(string text)
    {
        return Regex.Replace(text, @"([ #\\])", m => "\\" + m.Groups[1].Value);
    }

    public static CompileAllResult CompileAll(
        List<string> files,
        string root,
        Metadata meta,
        int buildNumber,
        bool shorthand,
        TextWriter? stderr = null
    )
    {
        var compiler = new Compiler(new CompilerOptions {
            Root = root,
            Metadata = meta,
            BuildNumber = buildNumber,
            Shorthand = shorthand
        });

        foreach (string file in files) {
            compiler.CompileEntry(file);
        }

        var allLoaded = new Dictionary<string, IrBlock>(StringComparer.Ordinal);
        foreach (var block in compiler.GetAllBlocks()) {
            allLoaded[block.Id] = block;
        }

        var rootBlock = allLoaded.Values.FirstOrDefault();
        foreach (string file in files) {
            var block = compiler.GetBlock(file);
            if (block is not null) {
                rootBlock = block;
                break;
            }
        }

        var ir = new UIIR {
            FormatVersion = 1,
            PreviewModules = meta.Modules,
            Build = buildNumber,
            Root = rootBlock?.Id ?? "",
            Blocks = allLoaded
        };

        return new CompileAllResult { Compiler = compiler, Ir = ir };
    }

    private static int CommandIr(ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        string cwd = Environment.CurrentDirectory;
        string root = ResolveRoot(args);
        var files = ResolveFiles(args);
        var meta = LoadMetadataFor(args);
        var result = CompileAll(files, root, meta, 1, args.Flags.Contains("shorthand"), stderr);
        PrintDiagnostics(result.Compiler.Diagnostics, stderr);
        if (result.Compiler.Diagnostics.Any(d => d.Severity == "error")) {
            return 1;
        }

        string text = IrJson.ToPretty(IrJson.SerializeIr(result.Ir));
        string? outOption = args.Options.TryGetValue("out", out string? outValue) ? outValue : null;
        if (string.IsNullOrEmpty(outOption) || outOption == "-") {
            stdout.Write(text);
        } else {
            string file = Path.GetFullPath(outOption, cwd);
            WriteIfChanged(file, text);
            stdout.WriteLine($"已写入 UI IR：{Compiler.ToPosixPath(file)}");
        }

        return 0;
    }

    private static async Task<int> CommandSnapshotAsync(ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        string cwd = Environment.CurrentDirectory;
        string root = ResolveRoot(args);
        var files = ResolveFiles(args);
        var meta = LoadMetadataFor(args);
        var result = CompileAll(files, root, meta, 1, args.Flags.Contains("shorthand"), stderr);
        PrintDiagnostics(result.Compiler.Diagnostics, stderr);
        if (result.Compiler.Diagnostics.Any(d => d.Severity == "error")) {
            return 1;
        }

        bool listComponents = args.Flags.Contains("list-components");
        args.Options.TryGetValue("out", out string? outOption);
        if (string.IsNullOrWhiteSpace(outOption) && !listComponents) {
            stderr.WriteLine("yuc snapshot 需要 --out <file.png>（仅列出组件时可加 --list-components）");
            return 1;
        }

        string? previewer;
        try {
            previewer = ResolvePreviewExecutable(args, cwd);
        } catch (Exception ex) {
            stderr.WriteLine($"无法找到 yuri-ui-preview：{ex.Message}");
            stderr.WriteLine("提示：使用 --preview <path>、设置 YURI_PREVIEW_EXECUTABLE，或把 yuri-ui-preview 放进 PATH/与 yuc 同目录");
            return 1;
        }

        string tempIr = Path.Combine(Path.GetTempPath(), $"yuc-snapshot-{Guid.NewGuid():N}.ir.json");
        try {
            File.WriteAllText(tempIr, IrJson.ToPretty(IrJson.SerializeIr(result.Ir)), new UTF8Encoding(false));
            string metadataPath = ResolveMetadataPathFor(args, cwd);
            var procArgs = new List<string> {
                "--ir", tempIr,
                "--metadata", metadataPath,
            };
            if (args.Options.TryGetValue("component", out string? component) && !string.IsNullOrWhiteSpace(component)) {
                procArgs.Add("--component");
                procArgs.Add(component);
            }

            if (!string.IsNullOrWhiteSpace(outOption)) {
                string outPath = Path.GetFullPath(outOption, cwd);
                string? parent = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(parent)) {
                    Directory.CreateDirectory(parent);
                }

                procArgs.Add("--snapshot");
                procArgs.Add(outPath);
            }

            if (args.Options.TryGetValue("state", out string? state) && !string.IsNullOrWhiteSpace(state)) {
                procArgs.Add("--state");
                procArgs.Add(state);
            }

            if (args.Options.TryGetValue("states", out string? states) && !string.IsNullOrWhiteSpace(states)) {
                procArgs.Add("--states");
                procArgs.Add(states);
            }

            if (args.Options.TryGetValue("time-ms", out string? timeMs) && !string.IsNullOrWhiteSpace(timeMs)) {
                procArgs.Add("--time-ms");
                procArgs.Add(timeMs);
            }

            if (args.Options.TryGetValue("width", out string? width) && !string.IsNullOrWhiteSpace(width)) {
                procArgs.Add("--width");
                procArgs.Add(width);
            }

            if (args.Options.TryGetValue("height", out string? height) && !string.IsNullOrWhiteSpace(height)) {
                procArgs.Add("--height");
                procArgs.Add(height);
            }

            if (listComponents) {
                procArgs.Add("--list-components");
            }

            if (args.Flags.Contains("dump-tree")) {
                procArgs.Add("--dump-tree");
            }

            if (args.Flags.Contains("verbose")) {
                procArgs.Add("--verbose");
            }

            var startInfo = new ProcessStartInfo {
                FileName = previewer,
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in procArgs) {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null) {
                stderr.WriteLine("无法启动 yuri-ui-preview");
                return 1;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            stdout.Write(await stdoutTask);
            stderr.Write(await stderrTask);
            return process.ExitCode == 0 ? 0 : 1;
        } finally {
            try {
                if (File.Exists(tempIr)) {
                    File.Delete(tempIr);
                }
            } catch {
                // 忽略临时文件清理失败
            }
        }
    }

    private static string ResolvePreviewExecutable(ParsedArgs args, string cwd)
    {
        string exeName = OperatingSystem.IsWindows() ? "yuri-ui-preview.exe" : "yuri-ui-preview";
        string? explicitPath = null;
        if (args.Options.TryGetValue("preview", out string? given) && !string.IsNullOrWhiteSpace(given)) {
            explicitPath = given.Trim();
        } else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("YURI_PREVIEW_EXECUTABLE"))) {
            explicitPath = Environment.GetEnvironmentVariable("YURI_PREVIEW_EXECUTABLE")!.Trim();
        }

        if (explicitPath is not null) {
            string candidate = Path.IsPathRooted(explicitPath)
                ? explicitPath
                : Path.GetFullPath(explicitPath, cwd);
            if (File.Exists(candidate)) {
                return candidate;
            }

            if (!explicitPath.Contains(Path.DirectorySeparatorChar) &&
                !explicitPath.Contains(Path.AltDirectorySeparatorChar)) {
                string? onPath = FindOnPath(explicitPath);
                if (onPath is not null) {
                    return onPath;
                }
            }

            throw new FileNotFoundException($"找不到预览器可执行文件 {explicitPath}");
        }

        return WatchCommand.FindPreviewExecutable(cwd)
            ?? throw new FileNotFoundException($"未在 yuc 同目录、框架构建目录或 PATH 中找到 {exeName}");
    }

    private static string? FindOnPath(string name)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) {
            return null;
        }

        foreach (string entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
            try {
                string candidate = Path.Combine(entry.Trim().Trim('"'), name);
                if (File.Exists(candidate)) {
                    return candidate;
                }
            } catch {
                // 忽略 PATH 中的非法路径
            }
        }

        return null;
    }

    private static List<string> CollectTransitiveDeps(Dictionary<string, IrBlock> blocks, string rootId)
    {
        var output = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string id)
        {
            if (!blocks.TryGetValue(id, out var block)) {
                return;
            }

            foreach (string path in block.TextFiles) {
                if (seen.Add(path)) {
                    output.Add(path);
                }
            }

            foreach (string dep in block.Imports) {
                if (!blocks.TryGetValue(dep, out var child)) {
                    continue;
                }

                if (!seen.Contains(child.SourceFile)) {
                    seen.Add(child.SourceFile);
                    output.Add(child.SourceFile);
                    Visit(dep);
                }
            }
        }

        Visit(rootId);
        return output;
    }

    private static int CommandPlan(ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        string cwd = Environment.CurrentDirectory;
        string root = ResolveRoot(args);
        var files = ResolveFiles(args);
        string outDir =
            args.Options.TryGetValue("out", out string? outValue) ? Path.GetFullPath(outValue, cwd)
                : Path.Combine(ProjectLayout.FindProjectRoot(cwd) ?? cwd, "generated", "cppm");

        var meta = LoadMetadataFor(args);
        var compiler = new Compiler(new CompilerOptions {
            Root = root,
            Metadata = meta,
            BuildNumber = 1,
            Shorthand = args.Flags.Contains("shorthand")
        });

        foreach (string file in files) {
            compiler.CompileFile(file);
        }

        PrintDiagnostics(compiler.Diagnostics, stderr);
        if (compiler.Diagnostics.Any(d => d.Severity == "error")) {
            return 1;
        }

        var allBlocks = new Dictionary<string, IrBlock>(StringComparer.Ordinal);
        foreach (var block in compiler.GetAllBlocks()) {
            allBlocks[block.Id] = block;
        }

        var modules = new JsonArray();
        foreach (var block in allBlocks.Values) {
            var importIds = new List<string>();
            var importSeen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string dep in block.Imports) {
                if (importSeen.Add(dep)) {
                    importIds.Add(dep);
                }
            }

            var names = Compiler.ModuleNamesFor(block.Id);
            modules.Add(IrJson.SerializePlanModule(
                block.Id,
                block.SourceFile,
                OutputFor(outDir, block.Id),
                names.ModuleName,
                block.Namespace,
                block.ClassName,
                importIds,
                CollectTransitiveDeps(allBlocks, block.Id)
            ));
        }

        string metadataFile = ResolveMetadataPathFor(args, cwd);
        var plan = new JsonObject {
            ["formatVersion"] = 1,
            ["root"] = root,
            ["out"] = outDir,
            ["metadata"] = metadataFile,
            ["nativeSources"] = new JsonArray(meta.Native!.Inputs.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
            ["typeFiles"] = new JsonArray(meta.Native.Modules.Values.Select(m =>
                (JsonNode?)JsonValue.Create(Path.Combine(meta.Native.TypeDirectory, m.FileName))).ToArray()),
            ["modules"] = modules
        };

        if (MainGenerator.Resolve(args, compiler, outDir) is { } main) {
            plan["main"] = main.Output;
        }

        stdout.Write(IrJson.ToPretty(plan));
        return 0;
    }

    public sealed class CompileAllResult {
        public Compiler Compiler = null!;
        public UIIR Ir = null!;
    }
}

public static class TypesTsconfigSupport {
    public static string DefaultTsconfig(bool frameworkRepo, string libsDir = "libs/yuri-ui")
    {
        libsDir = libsDir.Replace('\\', '/').Trim('/');
        if (frameworkRepo) {
            return """
                   {
                     "compilerOptions": {
                       "composite": true,
                       "target": "ESNext",
                       "module": "ESNext",
                       "moduleResolution": "Bundler",
                       "strict": true,
                       "noEmit": true,
                       "paths": {
                         "yuri-ui": ["./types/yuri-ui.d.ts"],
                         "@yuri/*": ["./generated/types/yuri-*", "../../generated/types/yuri-*"],
                         "@app/*": ["./generated/types/app-*", "../../generated/types/app-*"]
                       }
                     },
                     "vueCompilerOptions": {
                       "lib": "yuri-ui/vue",
                       "target": 3.5,
                       "globalTypesPath": "./.cache/vue-global-types.d.ts",
                       "checkUnknownProps": true,
                       "checkUnknownEvents": true
                     },
                     "include": [
                       "types/**/*.d.ts",
                       "generated/types/**/*.d.ts",
                       "examples/**/*.vue",
                       "test/fixtures/**/*.vue"
                     ]
                   }
                   """;
        }

        return $$"""
                 {
                   "extends": "./{{libsDir}}/tsconfig.json",
                   "compilerOptions": {
                     "composite": false,
                     "noEmit": true,
                     "paths": {
                       "yuri-ui": ["./{{libsDir}}/types/yuri-ui.d.ts"],
                       "@app/*": ["./generated/types/app-*"],
                       "@yuri/*": ["./generated/types/yuri-*"]
                     }
                   },
                   "vueCompilerOptions": {
                     "globalTypesPath": "./.cache/vue-global-types.d.ts"
                   },
                   "include": [
                     "src/**/*.vue",
                     "generated/types/**/*.d.ts",
                     "./{{libsDir}}/types/**/*.d.ts"
                   ]
                 }
                 """;
    }

    public static void EnsureProjectTsconfig(string cwd, TextWriter stdout, TextWriter stderr)
    {
        string? projectRoot = ProjectLayout.FindProjectRoot(cwd);
        if (projectRoot is null) {
            // 框架仓库：tsconfig 缺失时生成库配置；存在时保留用户编辑
            if (!File.Exists(Path.Combine(cwd, "tsconfig.json")) &&
                File.Exists(Path.Combine(cwd, "metadata", "yuri-ui.json"))) {
                Cli.WriteIfChanged(Path.Combine(cwd, "tsconfig.json"), DefaultTsconfig(true));
                stdout.WriteLine($"已生成 tsconfig.json：{cwd}");
            }

            return;
        }

        string libsDir = ProjectLayout.FindRelativeFrameworkDir(projectRoot) ?? "libs/yuri-ui";
        string configPath = Path.Combine(projectRoot, "tsconfig.json");
        if (!File.Exists(configPath)) {
            Cli.WriteIfChanged(configPath, DefaultTsconfig(false, libsDir));
            stdout.WriteLine($"已生成 tsconfig.json：{projectRoot}");
            return;
        }

        // 保留用户编辑过的配置，只提示路径差异
        try {
            var node = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
            var compilerOptions = node?["compilerOptions"] as JsonObject;
            var paths = compilerOptions?["paths"] as JsonObject;
            var expectedYuri = $"./{libsDir}/types/yuri-ui.d.ts";
            var expectedApp = "./generated/types/app-*";
            var warnings = new List<string>();
            var extendsValue = node?["extends"];
            var expectedExtends = $"./{libsDir}/tsconfig.json";
            var hasExtends = extendsValue is JsonValue ev && ev.TryGetValue<string>(out string? ext) &&
                             ext.Replace('\\', '/') == expectedExtends;
            if (paths is null && !hasExtends) {
                warnings.Add($"缺少 extends \"{expectedExtends}\" 或 compilerOptions.paths");
            }
            if (paths is not null) {
                if (paths["yuri-ui"] is not JsonArray yuriArray ||
                    !yuriArray.Any(v =>
                        v is JsonValue jv && jv.TryGetValue<string>(out string? value) && value == expectedYuri)) {
                    warnings.Add($"yuri-ui 路径与预期 \"{expectedYuri}\" 不一致");
                }

                if (paths["@app/*"] is not JsonArray appArray ||
                    !appArray.Any(v =>
                        v is JsonValue jv && jv.TryGetValue<string>(out string? value) && value == expectedApp)) {
                    warnings.Add($"@app/* 路径与预期 \"{expectedApp}\" 不一致");
                }
            }

            foreach (string warning in warnings) {
                stderr.WriteLine($"提示：tsconfig.json 与默认配置存在差异：{warning}");
            }
        } catch (JsonException ex) {
            stderr.WriteLine($"提示：tsconfig.json 解析失败：{ex.Message}");
        }
    }
}
