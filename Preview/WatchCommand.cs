using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Yuc.CodeGen;
using Yuc.Ir;
using Yuc.Semantics;

namespace Yuc.Preview;

public sealed class PreviewClient : IDisposable {
    private readonly string _host;
    private readonly int _port;
    private TcpClient? _client;
    private volatile bool _closed = true;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public PreviewClient(string host, int port)
    {
        _host = host;
        _port = port;
    }

    public bool Connected => _client is not null && !_closed;

    public void Dispose()
    {
        Close();
    }

    public async Task<bool> ConnectAsync(int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline) {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) {
                break;
            }

            var client = new TcpClient();
            try {
                using var cts = new CancellationTokenSource(remaining);
                await client.ConnectAsync(_host, _port, cts.Token);
                client.NoDelay = true;
                _client = client;
                var stream = client.GetStream();
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                _reader = new StreamReader(stream, new UTF8Encoding(false));
                _closed = false;
                _ = Task.Run(ReadLoop);
                return true;
            } catch (Exception) {
                client.Dispose();
                int wait = Math.Min(100, Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds));
                if (wait > 0) {
                    await Task.Delay(wait);
                }
            }
        }

        return false;
    }

    private async Task ReadLoop()
    {
        try {
            var buffer = new char[1024];
            while (!_closed && _reader is not null) {
                int read = await _reader.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (read <= 0) {
                    break;
                }
            }
        } catch {
            // 连接断开在下面统一标记
        }

        _closed = true;
    }

    public bool Send(JsonObject message)
    {
        if (!Connected || _writer is null) {
            return false;
        }

        try {
            _writer.WriteLine(IrJson.ToCompact(message));
            return true;
        } catch {
            _closed = true;
            return false;
        }
    }

    public void Close()
    {
        _closed = true;
        try {
            _writer?.Dispose();
        } catch { }

        try {
            _reader?.Dispose();
        } catch { }

        try {
            _client?.Dispose();
        } catch { }

        _writer = null;
        _reader = null;
        _client = null;
    }
}

public static class WatchCommand {
    public static async Task<int> RunAsync(ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        string cwd = Environment.CurrentDirectory;
        string root = Cli.ResolveRoot(args);
        var files = Cli.ResolveFiles(args);
        string metadataPath = Cli.ResolveMetadataPathFor(args, cwd);
        bool preview = args.Flags.Contains("preview");
        string host = args.Options.TryGetValue("host", out string? hostValue) && !string.IsNullOrEmpty(hostValue)
            ? hostValue
            : "127.0.0.1";

        var port = 37921;
        if (args.Options.TryGetValue("port", out string? portText)) {
            if (!int.TryParse(portText, out port) || port <= 0 || port > 65535) {
                stderr.WriteLine($"无效的端口：{portText}");
                return 2;
            }
        } else if (int.TryParse(Environment.GetEnvironmentVariable("YURI_PREVIEW_PORT"), out int envPort)) {
            port = envPort;
        }

        string? outDir = args.Options.TryGetValue("out", out string? outValue) && !string.IsNullOrEmpty(outValue)
            ? Path.GetFullPath(outValue, cwd)
            : preview ? null : Path.Combine(ProjectLayout.FindProjectRoot(cwd) ?? cwd, "generated", "cppm");

        bool shorthand = args.Flags.Contains("shorthand");

        PreviewClient? client = null;
        if (preview) {
            client = await ConnectPreviewAsync(root, host, port, true, stderr);
            if (client is null) {
                return 2;
            }
        }

        var buildNumber = 0;
        Cli.CompileAllResult? lastGood = null;
        var lastBlockJson = new Dictionary<string, string>(StringComparer.Ordinal);
        var lastDiagnosticSignature = "";
        var watched = new Dictionary<string, string>(StringComparer.Ordinal);
        var stopping = false;

        string StateOf(string file)
        {
            try {
                if (Directory.Exists(file)) return Directory.GetLastWriteTimeUtc(file).Ticks.ToString();
                var info = new FileInfo(file);
                if (!info.Exists) {
                    return "<missing>";
                }

                return $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
            } catch {
                return "<missing>";
            }
        }

        Dictionary<string, string> Snapshot()
        {
            var next = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in watched.Keys.ToList()) {
                next[file] = StateOf(file);
            }

            return next;
        }

        bool Cycle()
        {
            buildNumber++;
            var meta = Cli.LoadMetadataFor(args, cwd);
            var native = meta.Native!;
            native.Generate(native.TypeDirectory);
            foreach (string path in native.Inputs.Concat(native.SourceDirectories).Concat(meta.ExtraFiles).Append(metadataPath)) {
                watched[path] = StateOf(path);
            }
            var result = Cli.CompileAll(files, root, meta, buildNumber, shorthand, stderr);
            var errors = result.Compiler.Diagnostics.Where(d => d.Severity == "error").ToList();
            Cli.PrintDiagnostics(result.Compiler.Diagnostics, stderr);
            foreach (string file in files) {
                if (!watched.ContainsKey(file)) {
                    watched[file] = StateOf(file);
                }
            }

            foreach (var block in result.Ir.Blocks.Values) {
                foreach (string path in block.TextFiles.Prepend(block.SourceFile)) {
                    if (!watched.ContainsKey(path)) {
                        watched[path] = StateOf(path);
                    }
                }
            }

            if (errors.Count > 0) {
                string signature = string.Join("|", errors.Select(d => $"{d.File}:{d.Line}:{d.Column}:{d.Message}"));
                if (client is not null && signature != lastDiagnosticSignature) {
                    var errorArray = new JsonArray();
                    foreach (var diag in result.Compiler.Diagnostics) {
                        IrJson.AddNode(errorArray, DiagnosticToJson(diag));
                    }

                    client.Send(new JsonObject {
                        ["type"] = "diagnostics",
                        ["build"] = buildNumber,
                        ["errors"] = errorArray
                    });
                }

                lastDiagnosticSignature = signature;
                return true;
            }

            lastDiagnosticSignature = "";
            var currentBlockJson = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach ((string id, var block) in result.Ir.Blocks) {
                currentBlockJson[id] = IrJson.ToCompact(IrJson.SerializeBlock(block));
            }

            var changed = new JsonObject();
            var removed = new JsonArray();
            bool first = lastGood is null;
            if (lastGood is null) {
                foreach ((string id, var block) in result.Ir.Blocks) {
                    changed[id] = IrJson.SerializeBlock(block);
                }
            } else {
                foreach ((string id, var block) in result.Ir.Blocks) {
                    if (!lastBlockJson.TryGetValue(id, out string? prev) || prev != currentBlockJson[id]) {
                        changed[id] = IrJson.SerializeBlock(block);
                    }
                }

                foreach (string id in lastBlockJson.Keys) {
                    if (!currentBlockJson.ContainsKey(id)) {
                        IrJson.AddNode(removed, JsonValue.Create(id));
                    }
                }
            }

            lastGood = result;
            lastBlockJson = currentBlockJson;
            if (outDir is not null) {
                var currentMeta = result.Compiler.GetMetadata();
                var cache = new CodeGen.ViewCache(outDir, files, result.Ir.Blocks.Values, currentMeta, metadataPath, shorthand, false);
                foreach (var block in result.Ir.Blocks.Values) {
                    cache.Generate(block, currentMeta, Cli.OutputFor(outDir, block.Id));
                }
                CodeGen.MainGenerator.Resolve(args, result.Compiler, outDir)?.Write();
                cache.Save();
            }

            if (client is not null) {
                if (first) {
                    client.Send(new JsonObject {
                        ["type"] = "ir",
                        ["ir"] = IrJson.SerializeIr(result.Ir)
                    });
                } else {
                    client.Send(new JsonObject {
                        ["type"] = "update",
                        ["build"] = buildNumber,
                        ["root"] = result.Ir.Root,
                        ["blocks"] = changed,
                        ["removed"] = removed,
                        ["errors"] = new JsonArray()
                    });
                }

                if (!client.Connected) {
                    return true;
                }
            } else {
                var changedNames = changed.Select(pair => pair.Key).ToList();
                stdout.WriteLine(
                    $"已重新编译（构建 {buildNumber}），变更组件：{(changedNames.Count > 0 ? string.Join(", ", changedNames) : "无")}");
            }

            return true;
        }

        ConsoleCancelEventHandler cancelHandler = (_, e) => {
            stopping = true;
            e.Cancel = true;
            client?.Close();
        };

        Console.CancelKeyPress += cancelHandler;
        try {
            if (!Cycle()) {
                return 2;
            }

            foreach (string file in watched.Keys.ToList()) {
                watched[file] = StateOf(file);
            }

            stdout.WriteLine(
                $"正在监听 {string.Join(", ", files.Select(f => Compiler.ToPosixPath(Path.GetRelativePath(root, f))))}");

            while (!stopping) {
                await Task.Delay(250);
                if (client is not null && preview && !client.Connected) {
                    stderr.WriteLine("预览器连接已断开");
                    return 0;
                }

                var current = Snapshot();
                var changed = false;
                foreach ((string file, string state) in current) {
                    if (!watched.TryGetValue(file, out string? previous) || previous != state) {
                        watched[file] = state;
                        changed = true;
                    }
                }

                if (changed) {
                    if (!Cycle()) {
                        return 2;
                    }
                }
            }

            return 0;
        } finally {
            Console.CancelKeyPress -= cancelHandler;
            client?.Dispose();
        }
    }

    private static JsonObject DiagnosticToJson(Diagnostic diag)
    {
        var obj = new JsonObject {
            ["file"] = diag.File,
            ["line"] = diag.Line,
            ["column"] = diag.Column
        };

        if (diag.EndLine.HasValue) {
            obj["endLine"] = diag.EndLine.Value;
        }

        if (diag.EndColumn.HasValue) {
            obj["endColumn"] = diag.EndColumn.Value;
        }

        obj["severity"] = diag.Severity;
        obj["code"] = diag.Code;
        obj["message"] = diag.Message;
        if (!string.IsNullOrEmpty(diag.Suggestion)) {
            obj["suggestion"] = diag.Suggestion;
        }

        return obj;
    }

    private static string PreviewExecutableName()
    {
        return OperatingSystem.IsWindows() ? "yuri-ui-preview.exe" : "yuri-ui-preview";
    }

    internal static string? FindPreviewExecutable(string root)
    {
        string? env = Environment.GetEnvironmentVariable("YURI_PREVIEW_EXECUTABLE")
            ?? Environment.GetEnvironmentVariable("YURI_PREVIEW_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) {
            return env;
        }

        string exe = PreviewExecutableName();
        // 发布包提供 yuc 与 yuri-ui-preview 在同一目录
        string beside = Path.Combine(AppContext.BaseDirectory, exe);
        if (File.Exists(beside)) {
            return beside;
        }

        var candidates = new List<string> {
            Path.Combine(root, "build", "preview", exe),
            Path.Combine(root, "build", "preview", "Debug", exe),
            Path.Combine(root, "build", "preview", "Release", exe),
            Path.Combine(root, "build-win-dx11", "preview", exe),
            Path.Combine(root, "build-win-dx11", "preview", "Release", exe),
            Path.Combine(root, "build-win-dx11", "preview", "Debug", exe),
            Path.Combine(root, "build-rel", "preview", exe),
            Path.Combine(root, "build-rel", "preview", "Release", exe),
            Path.Combine(root, "build-rel", "preview", "Debug", exe)
        };

        string? project = ProjectLayout.FindProjectRoot(root);
        if (project is not null && ProjectLayout.TryFindFrameworkDir(project, out string framework)) {
            foreach (string build in new[] { "build", "build-win-dx11", "build-rel" }) {
                candidates.Add(Path.Combine(framework, build, "preview", exe));
            }
        }

        foreach (string candidate in candidates) {
            if (File.Exists(candidate)) {
                return candidate;
            }
        }

        // PATH 查找
        string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
            try {
                string candidate = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(candidate)) {
                    return candidate;
                }
            } catch {
                // 忽略无效 PATH 项
            }
        }

        try {
            foreach (string entry in Directory.EnumerateDirectories(root)) {
                string name = Path.GetFileName(entry);
                if (!name.StartsWith("build", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }

                foreach (string sub in new[]
                             { "preview", Path.Combine("preview", "Debug"), Path.Combine("preview", "Release") }) {
                    string candidate = Path.Combine(entry, sub, exe);
                    if (File.Exists(candidate)) {
                        return candidate;
                    }
                }
            }
        } catch {
            // 忽略目录扫描失败
        }

        return null;
    }

    private static async Task<PreviewClient?> ConnectPreviewAsync(
        string root,
        string host,
        int port,
        bool allowSpawn,
        TextWriter stderr
    )
    {
        var client = new PreviewClient(host, port);
        if (await client.ConnectAsync(400)) {
            return client;
        }

        if (allowSpawn) {
            string? exe = FindPreviewExecutable(root);
            if (exe is not null) {
                try {
                    var startInfo = new ProcessStartInfo {
                        FileName = exe,
                        WorkingDirectory = root,
                        UseShellExecute = false,
                        CreateNoWindow = false
                    };

                    startInfo.ArgumentList.Add("--host");
                    startInfo.ArgumentList.Add(host);
                    startInfo.ArgumentList.Add("--port");
                    startInfo.ArgumentList.Add(port.ToString());
                    Process.Start(startInfo);
                    if (await client.ConnectAsync(4000)) {
                        return client;
                    }
                } catch {
                    // 忽略启动失败，下面报告连接错误
                }
            }
        }

        await stderr.WriteLineAsync($"无法连接预览器 {host}:{port}；请先运行 yuri-ui-preview --port {port}");
        client.Dispose();
        return null;
    }
}
