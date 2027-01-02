using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yuc.Ir;

namespace Yuc.Projects;

/// <summary>yuc create：复制或克隆框架、生成项目配置。</summary>
public static class NewProjectCommand {
    public const string DefaultRepo = "https://github.com/love-yuri/yuri-ui.git";

    public static async Task<int> RunAsync(
        ParsedArgs args,
        TextWriter stdout,
        TextWriter stderr,
        bool legacyNewCommand = false
    )
    {
        try {
            string name;
            if (legacyNewCommand) {
                if (args.Positional.Count < 2 || args.Positional[0] != "project") {
                    stderr.WriteLine(
                        "用法：yuc new project <name> [--output <dir>] [--libs-dir <dir>] [--repo <url-or-path>] [--ref <tag-or-commit>] [--copy]"
                    );

                    return 1;
                }

                if (args.Positional.Count > 2) {
                    stderr.WriteLine(
                        $"yuc new project 只接受一个项目名，多余参数：{string.Join(" ", args.Positional.Skip(2))}");
                    return 1;
                }

                name = args.Positional[1];
            } else {
                if (args.Positional.Count < 1) {
                    stderr.WriteLine(
                        "用法：yuc create <name> [--output <dir>] [--libs-dir <dir>] [--repo <url-or-path>] [--ref <tag-or-commit>] [--copy]"
                    );

                    return 1;
                }

                if (args.Positional.Count > 1) {
                    stderr.WriteLine($"yuc create 只接受一个项目名，多余参数：{string.Join(" ", args.Positional.Skip(1))}");
                    return 1;
                }

                name = args.Positional[0];
            }
            if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_-]*$")) {
                stderr.WriteLine($"项目名 \"{name}\" 无效：需要以字母或下划线开头，只包含字母、数字、下划线和连字符");
                return 1;
            }

            string cwd = Environment.CurrentDirectory;
            string projectRoot = args.Options.TryGetValue("output", out string? outputOption) &&
                                 !string.IsNullOrWhiteSpace(outputOption)
                ? Path.GetFullPath(outputOption, cwd)
                : Path.Combine(cwd, name);

            if (File.Exists(projectRoot)) {
                stderr.WriteLine($"目标路径已存在且不是目录：{projectRoot}");
                stderr.WriteLine("恢复建议：用 --output 指定空目录或不存在的目录");
                return 1;
            }

            if (Directory.Exists(projectRoot) && Directory.EnumerateFileSystemEntries(projectRoot).Any()) {
                stderr.WriteLine($"目标目录不是空目录，拒绝覆盖：{projectRoot}");
                stderr.WriteLine("恢复建议：选择空目录或删除该目录后重试");
                return 1;
            }

            string libsOption = args.Options.TryGetValue("libs-dir", out string? libsValue) &&
                                !string.IsNullOrWhiteSpace(libsValue)
                ? libsValue
                : "libs";

            libsOption = libsOption.Replace('\\', '/').Trim('/');
            if (libsOption.Length == 0 || Path.IsPathRooted(libsOption) ||
                libsOption.Split('/').Any(segment => segment is ".." or ".")) {
                stderr.WriteLine($"依赖路径 \"{libsOption}\" 无效：必须是项目内的相对目录");
                stderr.WriteLine("恢复建议：使用 libs 或 third_party 等相对目录");
                return 1;
            }

            string frameworkRel = libsOption + "/yuri-ui";
            string frameworkPath = Path.GetFullPath(Path.Combine(projectRoot, frameworkRel));
            string projectPrefix = Path.GetFullPath(projectRoot) + Path.DirectorySeparatorChar;
            if (!frameworkPath.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase)) {
                stderr.WriteLine($"依赖路径 \"{libsOption}\" 会写到项目外，已拒绝");
                return 1;
            }

            string? repoOption = null;
            if (args.Options.TryGetValue("repo", out string? repoValue) && !string.IsNullOrWhiteSpace(repoValue)) {
                repoOption = repoValue;
            } else if (args.Options.TryGetValue("framework-dir", out string? dirValue) &&
                       !string.IsNullOrWhiteSpace(dirValue)) {
                repoOption = dirValue;
            }

            args.Options.TryGetValue("ref", out string? explicitRef);
            bool hasExplicitRef = !string.IsNullOrWhiteSpace(explicitRef);
            if (repoOption is null && !hasExplicitRef &&
                ProjectLayout.SharedFrameworkRoot is { } shared && !string.IsNullOrWhiteSpace(shared)) {
                if (!Path.IsPathFullyQualified(shared) || !Directory.Exists(shared)) {
                    stderr.WriteLine($"YURI_UI_ROOT 必须指向现有的绝对目录：{shared}");
                    stderr.WriteLine("恢复建议：修正或清除 YURI_UI_ROOT，或使用 --repo 指定框架来源");
                    return 1;
                }
                repoOption = shared;
            }

            string repoUrl = repoOption ?? DefaultRepo;
            string? localRepoPath = null;
            if (repoOption is not null) {
                string candidate = Path.GetFullPath(repoOption, cwd);
                if (Directory.Exists(candidate)) {
                    localRepoPath = candidate;
                }
            }

            string? requestedRef = hasExplicitRef ? explicitRef!.Trim() : ResolveCompanionRef();
            // 指定本地框架目录且未显式指定 ref 时默认创建目录链接，显式 --copy 才复制工作区。
            bool useWorkingTree = localRepoPath is not null && !hasExplicitRef;
            bool copyWorkingTree = useWorkingTree && IsCopyRequested(args);
            bool linkWorkingTree = useWorkingTree && !copyWorkingTree;

            bool projectRootExisted = Directory.Exists(projectRoot);
            string? parentDirectory =
                Path.GetDirectoryName(projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            if (string.IsNullOrEmpty(parentDirectory)) {
                stderr.WriteLine($"无法确定目标目录的父目录：{projectRoot}");
                return 1;
            }

            Directory.CreateDirectory(parentDirectory);
            string? stage = linkWorkingTree
                ? null
                : Path.Combine(
                    parentDirectory,
                    $".{Path.GetFileName(projectRoot)}.yuc-tmp-{Guid.NewGuid():N}"
                );

            try {
                string commit;
                string frameworkVersion;
                string validationRoot;
                if (linkWorkingTree) {
                    // 1. 直接链接本地框架工作区，保留未提交修改和图审同步能力
                    validationRoot = localRepoPath!;
                    var commitResult = RunGit(["rev-parse", "HEAD"], localRepoPath!);
                    commit = commitResult.Code == 0 && !string.IsNullOrWhiteSpace(commitResult.Stdout)
                        ? commitResult.Stdout.Trim()
                        : "working-tree";
                    var describeResult = RunGit(["describe", "--tags", "--always"], localRepoPath!);
                    frameworkVersion =
                        describeResult.Code == 0 && !string.IsNullOrWhiteSpace(describeResult.Stdout)
                            ? describeResult.Stdout.Trim()
                            : commit.Length > 7 ? commit.Substring(0, 7) : commit;
                    if (commit == "working-tree") {
                        frameworkVersion = "working-tree";
                    }
                } else if (copyWorkingTree) {
                    // 1. 显式 --copy 时复制本地框架工作区到暂存目录
                    validationRoot = stage!;
                    try {
                        CopyWorkingTree(localRepoPath!, stage!);
                    } catch (Exception ex) {
                        return FailClone(stderr, localRepoPath!, ex.Message);
                    }

                    var commitResult = RunGit(["rev-parse", "HEAD"], localRepoPath!);
                    commit = commitResult.Code == 0 && !string.IsNullOrWhiteSpace(commitResult.Stdout)
                        ? commitResult.Stdout.Trim()
                        : "working-tree";
                    var describeResult = RunGit(["describe", "--tags", "--always"], localRepoPath!);
                    frameworkVersion =
                        describeResult.Code == 0 && !string.IsNullOrWhiteSpace(describeResult.Stdout)
                            ? describeResult.Stdout.Trim()
                            : commit.Length > 7 ? commit.Substring(0, 7) : commit;
                    if (commit == "working-tree") {
                        frameworkVersion = "working-tree";
                    }
                } else {
                    // 1. 克隆到临时目录并检查版本
                    validationRoot = stage!;
                    var cloneResult =
                        RunGit(["clone", "--quiet", "--", localRepoPath ?? repoUrl, stage!], parentDirectory);
                    if (cloneResult.Code != 0) {
                        return FailClone(stderr, $"{repoUrl}", cloneResult.Stderr);
                    }

                    if (!string.IsNullOrEmpty(requestedRef)) {
                        var checkoutResult = RunGit(["checkout", "--quiet", requestedRef], stage!);
                        if (checkoutResult.Code != 0) {
                            return FailClone(stderr, $"{repoUrl} @ {requestedRef}", checkoutResult.Stderr);
                        }
                    }

                    var commitResult = RunGit(["rev-parse", "HEAD"], stage!);
                    if (commitResult.Code != 0) {
                        return FailClone(stderr, repoUrl, commitResult.Stderr);
                    }

                    commit = commitResult.Stdout.Trim();
                    var describeResult = RunGit(["describe", "--tags", "--always"], stage!);
                    frameworkVersion =
                        describeResult.Code == 0 && !string.IsNullOrWhiteSpace(describeResult.Stdout)
                            ? describeResult.Stdout.Trim()
                            : commit.Length >= 7 ? commit.Substring(0, 7) : commit;
                }

                foreach (string required in new[] {
                             "cmake/toolchain.cmake",
                             "cmake/cxx_modules.cmake",
                             "cmake/yuri-ui-views.cmake",
                             "metadata/yuri-ui.json",
                             "tsconfig.json",
                             "types/yuri-ui.d.ts",
                             "web-types.json"
                         }) {
                    if (!File.Exists(Path.Combine(validationRoot, required))) {
                        return FailClone(stderr, repoUrl, $"框架仓库缺少必需文件 {required}");
                    }
                }

                Metadata metadata;
                try {
                    metadata = MetadataLoader.LoadFile(Path.Combine(validationRoot, "metadata", "yuri-ui.json"));
                } catch (Exception ex) {
                    return FailClone(stderr, repoUrl, $"元数据检查失败：{ex.Message}");
                }

                if (metadata.Version > 1 || metadata.Version <= 0) {
                    return FailClone(stderr, repoUrl, $"不兼容的元数据版本 {metadata.Version}（当前支持版本 1）");
                }

                // 2. 落位框架目录
                Directory.CreateDirectory(projectRoot);
                string frameworkParent = Path.GetDirectoryName(frameworkPath)!;
                Directory.CreateDirectory(frameworkParent);
                if (linkWorkingTree) {
                    try {
                        CreateDirectoryLink(frameworkPath, localRepoPath!);
                    } catch (Exception ex) {
                        return FailClone(stderr, localRepoPath!, $"创建目录链接失败：{ex.Message}");
                    }
                } else {
                    Directory.Move(stage!, frameworkPath);
                }

                // 3. 生成项目文件
                WriteProjectFiles(projectRoot, name, frameworkRel);

                // 框架自带 Vue 声明，C++ 导出在首次打开项目时也应能直接补全。
                var native = NativeProject.Discover(projectRoot);
                native.Generate(native.TypeDirectory);
                stdout.WriteLine($"已创建项目：{projectRoot}");
                stdout.WriteLine($"框架版本：{frameworkVersion}");
                stdout.WriteLine(
                    linkWorkingTree
                        ? $"依赖目录：{frameworkRel}（链接 -> {localRepoPath}）"
                        : $"依赖目录：{frameworkRel}");
                stdout.WriteLine("进入项目目录并构建：");
                string directory = string.IsNullOrWhiteSpace(outputOption) ? name : QuoteDirectory(projectRoot);
                stdout.WriteLine($"  cd {directory}");
                stdout.WriteLine("  cmake -S . -B build -G Ninja");
                stdout.WriteLine($"  cmake --build build --target {name}");
                stdout.WriteLine("检查与预览：");
                stdout.WriteLine("  yuc check src/app.vue");
                if (name != "yuri-ui-preview" && File.Exists(Path.Combine(frameworkPath, "preview", "CMakeLists.txt"))) {
                    stdout.WriteLine("  cmake --build build --target yuri-ui-preview");
                } else {
                    stdout.WriteLine("  请先将预编译的 yuri-ui-preview 放到 yuc 同目录或加入 PATH。");
                }
                stdout.WriteLine("  yuc watch src/app.vue --preview");
                return 0;
            } catch (Exception ex) {
                stderr.WriteLine($"yuc 创建项目失败：{ex.Message}");
                stderr.WriteLine("恢复建议：检查目标目录、框架目录和 Git 环境后重试；已有文件不会被覆盖");
                return 1;
            } finally {
                if (stage is not null && Directory.Exists(stage)) {
                    try {
                        Directory.Delete(stage, true);
                    } catch {
                        /* 忽略清理失败 */
                    }
                }

                if (!projectRootExisted && Directory.Exists(projectRoot) &&
                    !Directory.EnumerateFileSystemEntries(projectRoot).Any()) {
                    // 空目录保留不影响用户；若失败期间未写入内容则无需额外操作
                }
            }
        } catch (Exception ex) {
            stderr.WriteLine($"yuc 错误：{ex.Message}");
            return 1;
        }
    }

    private static string QuoteDirectory(string path)
    {
        // 防止 PowerShell 和 POSIX shell 展开路径中的变量或命令。
        if (OperatingSystem.IsWindows()) {
            return "\"" + path.Replace("`", "``").Replace("$", "`$") + "\"";
        }

        return "'" + path.Replace("'", "'\\''") + "'";
    }

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase) {
        ".git", ".idea", ".vs", ".zcode", ".cache", "node_modules", "artifacts", "generated", "tools", "yuc"
    };

    private static bool ShouldSkipDirectory(string name)
    {
        return SkippedDirectories.Contains(name) ||
               name.StartsWith("build", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("-build-", StringComparison.OrdinalIgnoreCase);
    }

    /** 是否显式要求复制本地框架工作区（--copy 或 --copy=true）。 */
    private static bool IsCopyRequested(ParsedArgs args)
    {
        if (args.Flags.Contains("copy")) {
            return true;
        }

        return args.Options.TryGetValue("copy", out string? value) &&
               !value.Equals("false", StringComparison.OrdinalIgnoreCase) &&
               value != "0";
    }

    /** 创建目录链接：Windows 使用无需管理员权限的目录联接，其他平台使用符号链接。 */
    private static void CreateDirectoryLink(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows()) {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return;
        }

        var startInfo = new ProcessStartInfo {
            FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe",
            Arguments =
                $"/d /c mklink /J \"{linkPath.Replace('"', ' ')}\" \"{targetPath.Replace('"', ' ')}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ??
                            throw new IOException("无法启动 cmd.exe 创建目录链接");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(linkPath)) {
            throw new IOException(
                string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim());
        }
    }

    /** 复制本地框架工作区到暂存目录，跳过版本库、构建目录与 IDE/缓存目录。 */
    private static void CopyWorkingTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string dir in Directory.EnumerateDirectories(source)) {
            string name = Path.GetFileName(dir);
            if (ShouldSkipDirectory(name)) continue;
            var info = new DirectoryInfo(dir);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            CopyWorkingTree(dir, Path.Combine(destination, name));
        }

        foreach (string file in Directory.EnumerateFiles(source)) {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".tsbuildinfo", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(destination, name), true);
        }
    }

    private static int FailClone(TextWriter stderr, string target, string reason)
    {
        stderr.WriteLine($"yuc 创建项目失败：无法获取框架 {target}");
        if (!string.IsNullOrWhiteSpace(reason)) {
            stderr.WriteLine(reason.Trim());
        }

        stderr.WriteLine("恢复建议：检查框架目录、仓库地址、网络或 --ref 参数；目标目录保持原状");
        return 1;
    }

    private static string? ResolveCompanionRef()
    {
        string? env = Environment.GetEnvironmentVariable("YUC_FRAMEWORK_REF");
        if (!string.IsNullOrWhiteSpace(env)) {
            return env.Trim();
        }

        string[] candidates = new[] {
            Path.Combine(AppContext.BaseDirectory, "framework-ref.txt"),
            Path.Combine(AppContext.BaseDirectory, "yuc-framework-ref.txt"),
            Path.Combine(AppContext.BaseDirectory, "..", "share", "yuc", "framework-ref.txt")
        };

        foreach (string candidate in candidates) {
            try {
                if (File.Exists(candidate)) {
                    string text = File.ReadAllText(candidate).Trim();
                    if (text.Length > 0) {
                        return text;
                    }
                }
            } catch {
                // 忽略读取失败
            }
        }

        return null;
    }

    private static void WriteProjectFiles(string projectRoot, string name, string frameworkRel)
    {
        void Write(string relative, string content)
        {
            string path = Path.Combine(projectRoot, relative);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        Write("CMakeLists.txt",
            "cmake_minimum_required(VERSION 4.0)\n" +
            "\n" +
            "# 在 project() 初始化 MSVC 的默认 Debug 配置之前设置构建类型。\n" +
            "get_property(is_multi_config GLOBAL PROPERTY GENERATOR_IS_MULTI_CONFIG)\n" +
            "if(NOT is_multi_config AND NOT DEFINED ENV{CMAKE_BUILD_TYPE})\n" +
            "  if(NOT CMAKE_CONFIGURATION_TYPES AND NOT CMAKE_BUILD_TYPE)\n" +
            "    set(CMAKE_BUILD_TYPE Release CACHE STRING \"Build type\" FORCE)\n" +
            "  endif()\n" +
            "endif()\n" +
            "\n" +
            "# 禁用import std的dev提示\n" +
            "if(COMMAND cmake_diagnostic)\n" +
            "  cmake_diagnostic(SET CMD_EXPERIMENTAL IGNORE)\n" +
            "endif()\n" +
            "\n" +
            $"set(YURI_SOURCE_DIR \"${{CMAKE_CURRENT_SOURCE_DIR}}/{frameworkRel}\")\n" +
            "\n" +
            "include(\"${YURI_SOURCE_DIR}/cmake/toolchain.cmake\")\n" +
            "include(\"${YURI_SOURCE_DIR}/cmake/cxx_modules.cmake\")\n" +
            "include(\"${YURI_SOURCE_DIR}/cmake/yuri-ui-views.cmake\")\n" +
            "\n" +
            $"project({name} LANGUAGES CXX)\n" +
            "\n" +
            "add_subdirectory(\"${YURI_SOURCE_DIR}\" yuri-ui EXCLUDE_FROM_ALL)\n" +
            "\n" +
            $"add_executable({name} src/main.cpp)\n" +
            "file(GLOB_RECURSE app_modules CONFIGURE_DEPENDS src/*.cppm)\n" +
            "list(FILTER app_modules EXCLUDE REGEX \"/generated/\")\n" +
            "if(app_modules)\n" +
            $"  target_sources({name} PRIVATE FILE_SET app_modules TYPE CXX_MODULES BASE_DIRS src FILES ${{app_modules}})\n" +
            "endif()\n" +
            $"target_link_libraries({name} PRIVATE yuri_lib)\n" +
            "\n" +
            "# 框架作为子项目时默认跳过预览器，按需单独构建。\n" +
            "if(NOT ANDROID AND NOT TARGET yuri-ui-preview AND EXISTS \"${YURI_SOURCE_DIR}/preview/CMakeLists.txt\")\n" +
            "  add_subdirectory(\"${YURI_SOURCE_DIR}/preview\" preview EXCLUDE_FROM_ALL)\n" +
            "endif()\n" +
            "\n" +
            $"yuri_add_views({name}\n" +
            "  FILES src/app.vue\n" +
            "  ROOT \"${CMAKE_CURRENT_SOURCE_DIR}/src\"\n" +
            "  METADATA \"${YURI_SOURCE_DIR}/metadata/yuri-ui.json\"\n" +
            ")\n"
        );

        Write(".gitignore", "build/\nbuild-*/\n*.user\n.vs/\n.idea/\n.cache/\ngenerated/\n");
        Write("tsconfig.json", TypesTsconfigSupport.DefaultTsconfig(false, frameworkRel));
        Write("package.json", BuildProjectPackageJson(name, frameworkRel));
        Write("src/main.cpp",
            "import yuri.ui;\n" +
            "import yuri.application;\n" +
            "import yuri.views.app;\n" +
            "\n" +
            "using namespace yuri;\n" +
            "\n" +
            "/** 打开应用窗口并挂载生成的根组件。 */\n" +
            "void run_app(const Application &app) {\n" +
            $"  ui::Window window(720, 480, \"{EscapeCppString(name)}\");\n" +
            "  window.content().set_layout(new ui::layout::LayersLayout());\n" +
            "  ui::dsl::mount_into(window.content(), views::app::create_app());\n" +
            "  window.show();\n" +
            "  app.run();\n" +
            "}\n" +
            "\n" +
            "int main() {\n" +
            "  Application::create(run_app);\n" +
            "  return 0;\n" +
            "}\n"
        );

        Write("src/app.vue",
            "<script setup lang=\"ts\">\n" +
            "import { ref } from 'yuri-ui';\n" +
            "\n" +
            "const count = ref(0);\n" +
            "\n" +
            "function add(): void {\n" +
            "  count.value++;\n" +
            "}\n" +
            "\n" +
            "function reset(): void {\n" +
            "  count.value = 0;\n" +
            "}\n" +
            "</script>\n" +
            "\n" +
            "<template>\n" +
            "  <VBox class=\"gap-3 p-4\">\n" +
            "    <Label class=\"total\">已点击 {{ count }} 次</Label>\n" +
            "    <HBox class=\"gap-2\">\n" +
            "      <Button @click=\"add\">加一</Button>\n" +
            "      <Button :enabled=\"count > 0\" @click=\"reset\">重置</Button>\n" +
            "    </HBox>\n" +
            "  </VBox>\n" +
            "</template>\n" +
            "\n" +
            "<style scoped>\n" +
            ".total {\n" +
            "  font-size: 20px;\n" +
            "  color: #e85579;\n" +
            "}\n" +
            "</style>\n" +
            "\n" +
            "<preview lang=\"json\">\n" +
            "{\n" +
            "  \"width\": 420,\n" +
            "  \"height\": 180,\n" +
            $"  \"title\": \"{EscapeJsonString(name)}\"\n" +
            "}\n" +
            "</preview>\n"
        );
    }

    private static string BuildProjectPackageJson(string name, string frameworkRel)
    {
        var obj = new JsonObject {
            ["name"] = name,
            ["private"] = true,
            ["web-types"] = "./" + frameworkRel + "/web-types.json"
        };

        return IrJson.ToPretty(obj);
    }

    private static string EscapeCppString(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static string EscapeJsonString(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static (int Code, string Stdout, string Stderr) RunGit(List<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (!string.IsNullOrEmpty(workingDirectory)) {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (string arg in arguments) {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        try {
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
        } catch (Exception ex) {
            return (1, "", ex.Message);
        }
    }
}
