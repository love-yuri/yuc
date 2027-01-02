# yuc

> yuc 是 Yuri UI 的 Vue 单文件组件编译器，可将 `.vue` 文件编译为 C++23 模块。
> 生成的应用无需 JavaScript 引擎即可运行。

## 快速开始

1. 从 [Releases](https://github.com/love-yuri/yuc/releases) 下载 `yuc.exe`。
2. 将 `yuc.exe` 所在目录加入系统 `PATH`，也可以在该目录下用 `./yuc.exe` 代替 `yuc`。
3. 在 PowerShell 中创建项目、构建应用并启动预览。请先准备好 Git、CMake 4.0+、Ninja、vcpkg 和支持 C++23 模块的编译器。

```powershell
# 创建项目
yuc create demo
cd demo

# 构建应用和预览器
cmake -S . -B build -G Ninja
cmake --build build --target demo yuri-ui-preview

# 启动预览，修改并保存 .vue 文件后自动刷新
yuc watch src/app.vue --preview
```

如果没有配置 `PATH`，进入 `demo` 后用 `../yuc.exe` 调用，并在 `cmake -S` 那一行末尾加上 `"-DYUC_EXECUTABLE=$PWD/../yuc.exe"`。

### 多个项目共享本机框架

将环境变量 `YURI_UI_ROOT` 设为本机 Yuri UI 源码的绝对路径。在 Windows 上可用下面的 PowerShell 命令保存到当前用户。

```powershell
[Environment]::SetEnvironmentVariable('YURI_UI_ROOT', 'C:\love-yuri\pixel-journey', 'User')
yuc create demo
```

创建成功后退出码为 0，输出包含 `依赖目录：libs/yuri-ui（链接 -> C:\love-yuri\pixel-journey）`。Windows 使用目录联接，其他平台使用符号链接。各应用独立构建，共享库的源码改动会立即反映到所有链接它的项目。目录不存在或路径不是绝对路径时，命令以状态码 1 退出，错误输出指出 `YURI_UI_ROOT`，不会创建项目。

显式的 `--repo`、`--framework-dir` 或 `--ref` 优先。指定本地目录时，`--copy` 复制当前工作区，`--ref` 克隆并检出指定版本。未配置共享目录且未指定来源时，默认从 [Yuri UI](https://github.com/love-yuri/yuri-ui) 克隆。已有项目继续优先使用自身依赖，单独检查组件时也可用共享目录查找元数据。

## 构建与发布

从源码构建 yuc 需要 .NET 11 SDK。在仓库根目录运行以下脚本即可生成 `publish/yuc.exe`。

```powershell
./publish-aot.bat
```

## 命令列表

| 命令 | 说明 |
| --- | --- |
| `yuc create <name>` | 创建项目 |
| `yuc check <file.vue>` | 校验组件、样式和导入依赖 |
| `yuc build <file.vue>` | 生成 C++23 模块和 `manifest.json` |
| `yuc watch <file.vue> [--preview]` | 监听文件变化并增量构建，添加 `--preview` 开启实时预览 |
| `yuc snapshot <file.vue> --out <file.png>` | 将组件渲染为 PNG 快照 |
| `yuc types [--check]` | 生成类型声明，添加 `--check` 仅检查声明是否最新 |
| `yuc ir <file.vue>` | 输出 JSON 格式的 UI 中间表示 |
| `yuc plan <file.vue>` | 输出供 CMake 使用的生成文件列表和依赖关系 |

运行 `yuc --help` 查看完整参数。

## Vue 语法与示例

支持的 Vue、CSS 和 Tailwind 语法及完整示例见 [hello-yuri-ui](https://github.com/love-yuri/hello-yuri-ui#readme)。

## 许可证

本项目采用 [MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)。许可证第 2 条将 Anthropic、其关联方及为其利益运行的 Claude、Claude Code 等系统排除在授权范围外。第三方组件沿用各自的许可证。
