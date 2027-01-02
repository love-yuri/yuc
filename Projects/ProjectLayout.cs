using System.Text.RegularExpressions;

namespace Yuc;

/// <summary>从 CMakeLists.txt 与依赖目录发现应用项目及框架源码位置。</summary>
public static class ProjectLayout {
    /** 本机共享的框架工作区。Windows 已打开的终端也能读取新设置的用户变量。 */
    public static string? SharedFrameworkRoot =>
        Environment.GetEnvironmentVariable("YURI_UI_ROOT") ??
        (OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("YURI_UI_ROOT", EnvironmentVariableTarget.User) : null);

    private static readonly Regex FrameworkDirPattern = new(
        @"set\s*\(\s*YURI_SOURCE_DIR\s+""([^""]*)""\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly string[] ConventionalFrameworkDirs = [
        "libs/yuri-ui",
        "third_party/yuri-ui"
    ];

    /** 根据框架的 CMake 脚本和源码目录定位 C++ 模块，不要求存在 Vue 元数据。 */
    public static bool IsFrameworkRoot(string directory)
    {
        return File.Exists(Path.Combine(directory, "cmake", "yuri-ui-views.cmake")) &&
               (Directory.Exists(Path.Combine(directory, "src")) ||
                File.Exists(Path.Combine(directory, "metadata", "yuri-ui.json")));
    }

    /** 从起始目录向上查找应用项目根目录（CMakeLists.txt 引用 yuri_add_views 或存在依赖目录）。 */
    public static string? FindProjectRoot(string startDirectory)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (dir is not null) {
            // 从依赖目录内维护框架时，不能把外层应用的私有 API 合并到框架声明中。
            if (IsFrameworkRoot(dir.FullName)) {
                return null;
            }

            if (IsAppProjectRoot(dir.FullName)) {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static bool IsAppProjectRoot(string directory)
    {
        string cmake = Path.Combine(directory, "CMakeLists.txt");
        if (File.Exists(cmake)) {
            try {
                if (File.ReadAllText(cmake).Contains("yuri_add_views(", StringComparison.Ordinal)) {
                    return true;
                }
            } catch (IOException) {
                // 忽略读取失败
            } catch (UnauthorizedAccessException) {
                // 忽略无权限读取
            }
        }

        return TryFindFrameworkDir(directory, out _);
    }

    /** 查找应用项目的框架源码目录：优先 CMakeLists.txt 的 YURI_SOURCE_DIR，其次依赖目录约定与扫描。 */
    public static bool TryFindFrameworkDir(string projectRoot, out string frameworkDir)
    {
        frameworkDir = "";
        string cmake = Path.Combine(projectRoot, "CMakeLists.txt");
        if (File.Exists(cmake)) {
            try {
                var match = FrameworkDirPattern.Match(File.ReadAllText(cmake));
                if (match.Success) {
                    string raw = match.Groups[1].Value
                        .Replace("${CMAKE_CURRENT_SOURCE_DIR}", projectRoot)
                        .Replace("${CMAKE_SOURCE_DIR}", projectRoot)
                        .Replace("${PROJECT_SOURCE_DIR}", projectRoot)
                        .Replace('/', Path.DirectorySeparatorChar);
                    string candidate = Path.IsPathRooted(raw)
                        ? Path.GetFullPath(raw)
                        : Path.GetFullPath(Path.Combine(projectRoot, raw));
                    if (IsFrameworkRoot(candidate)) {
                        frameworkDir = candidate;
                        return true;
                    }
                }
            } catch (IOException) {
                // 忽略读取失败
            } catch (UnauthorizedAccessException) {
                // 忽略无权限读取
            }
        }

        foreach (string rel in ConventionalFrameworkDirs) {
            string candidate = Path.GetFullPath(Path.Combine(
                projectRoot,
                rel.Replace('/', Path.DirectorySeparatorChar)
            ));
            if (IsFrameworkRoot(candidate)) {
                frameworkDir = candidate;
                return true;
            }
        }

        // 向上寻找项目时避免枚举用户目录、临时目录等与项目无关的整棵目录。
        if (!File.Exists(cmake) && !File.Exists(Path.Combine(projectRoot, "tsconfig.json")) &&
            !Directory.Exists(Path.Combine(projectRoot, "src"))) return false;

        try {
            foreach (string subdir in Directory.EnumerateDirectories(projectRoot)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) {
                string name = Path.GetFileName(subdir);
                if (name.StartsWith('.') || name.Equals("build", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("build-", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("-build-", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }

                string candidate = Path.Combine(subdir, "yuri-ui");
                if (IsFrameworkRoot(candidate)) {
                    frameworkDir = candidate;
                    return true;
                }
            }
        } catch (IOException) {
            // 忽略目录枚举失败
        } catch (UnauthorizedAccessException) {
            // 忽略无权限读取
        }

        return false;
    }

    /** 在起始目录及其上级查找框架元数据：应用项目依赖目录优先，其次框架仓库自身。 */
    public static string? FindFrameworkMetadataPath(string startDirectory)
    {
        string? projectRoot = FindProjectRoot(startDirectory);
        if (projectRoot is not null && TryFindFrameworkDir(projectRoot, out string frameworkDir)) {
            string meta = Path.Combine(frameworkDir, "metadata", "yuri-ui.json");
            if (File.Exists(meta)) {
                return Path.GetFullPath(meta);
            }
        }

        var dir = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (dir is not null) {
            if (IsFrameworkRoot(dir.FullName)) {
                return Path.GetFullPath(Path.Combine(dir.FullName, "metadata", "yuri-ui.json"));
            }

            dir = dir.Parent;
        }

        return null;
    }

    /** 应用项目根目录中登记的扩展元数据文件，与框架元数据不同路径时返回。 */
    public static List<string> FindExtraMetadataFiles(string projectRoot, string frameworkMetadataPath)
    {
        var result = new List<string>();
        string projectMeta = Path.Combine(projectRoot, "metadata", "yuri-ui.json");
        if (File.Exists(projectMeta) &&
            !string.Equals(
                Path.GetFullPath(projectMeta),
                Path.GetFullPath(frameworkMetadataPath),
                StringComparison.OrdinalIgnoreCase
            )) {
            result.Add(Path.GetFullPath(projectMeta));
        }

        return result;
    }

    /** 框架源码目录相对项目根目录的路径（POSIX 分隔符），用于 tsconfig 检查。 */
    public static string? FindRelativeFrameworkDir(string projectRoot)
    {
        if (!TryFindFrameworkDir(projectRoot, out string frameworkDir)) {
            return null;
        }

        string relative = Path.GetRelativePath(projectRoot, frameworkDir).Replace('\\', '/').TrimEnd('/');
        if (relative.Length == 0 || relative.StartsWith("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative)) {
            return null;
        }

        return relative;
    }
}
