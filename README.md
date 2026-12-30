# yuc —— Yuri UI 的 Vue 单文件组件编译器

`yuc` 把 `.vue` 单文件组件（`<template>`、`<script setup lang="ts">`、`<style scoped>`）
校验并编译成原生 C++23 Modules，由 `pixel-journey` 的 UI 框架直接编译运行。运行时不包含
JavaScript 引擎、虚拟 DOM 或 IR 解释器；样式静态部分在编译期解析为原生 `yuri.ui.style::Style`
构造调用。

编译器源码在本仓库，框架与元数据在 `pixel-journey`（通过应用的 `CMakeLists.txt` 与依赖目录自动定位，或用 `--metadata` 指定）。
编译器的唯一发布形态是 Native AOT 可执行文件，应用构建不依赖 .NET / Node / TypeScript。

## 构建与发布

```bash
dotnet build Yuc.csproj -c Release
dotnet run --project tests/Yuc.Tests.csproj -c Release
```

运行编译器测试需要指定框架仓库（测试使用内置 fixture，不依赖框架的 `examples/`）：

```bash
PIXEL_JOURNEY_ROOT=/path/to/pixel-journey dotnet run --project tests/Yuc.Tests.csproj -c Release
```

发布 Native AOT 可执行文件：

```bash
dotnet publish Yuc.csproj -c Release -r win-x64 -o publish
# Windows 也可直接运行 publish-aot.bat
```

Linux 使用对应 RID 发布。发布目录中的 `yuc` / `yuc.exe` 可单独使用；预览器
`yuri-ui-preview` 从框架仓库构建后放在 `yuc` 同目录或在 PATH 中即可配合调试命令使用。

## 命令

```text
yuc check <file.vue...> [--root dir] [--metadata file] [--shorthand]
yuc types [--out <dir>] [--metadata file] [--check]
yuc build <file.vue...> --out <dir> [--root dir] [--single] [--depfile file]
yuc ir <file.vue...> [--out file.json] [--root dir]
yuc plan <file.vue...> --out <dir> [--root dir]
yuc watch <file.vue...> [--preview] [--out dir] [--root dir] [--port n]
yuc snapshot <file.vue...> --out <file.png> [--root dir] [--component id]
    [--state normal|hover|active|disabled] [--states s1,s2,...] [--time-ms ms]
    [--width n] [--height n] [--dump-tree] [--list-components] [--preview exe]
yuc create <name> [--output dir] [--libs-dir dir] [--repo url-or-path] [--ref tag-or-commit] [--copy]
```

- `check`：解析并校验模板、脚本、样式、导入组件与 `<preview>` 数据，带 `文件:行:列` 与错误码。
- `build`：生成 C++23 模块与 `manifest.json`；内容未变化时保持文件时间戳。
- `ir`：输出经过校验的版本化 UI IR JSON。
- `plan`：输出 CMake 需要的模块依赖图。
- `watch`：监听源文件变化并增量重建；`--preview` 通过 TCP 连接/启动交互预览器。
- `create`：新建项目。`--repo` / `--framework-dir` 指向本地框架目录且未传 `--ref` 时，
  默认创建**目录链接**（Windows 为目录联接，其它平台为符号链接），修改框架源码无需重新同步；
  显式传 `--copy` 才复制工作区快照。传 `--ref` 时按 Git 检出指定版本。
- `snapshot`：**无窗口**离屏渲染组件快照，用于样式、状态和动画调试（见下文）。

## 新项目的构建与预览

在桌面平台上，`yuc create` 生成的项目可以直接构建框架提供的预览器。只构建应用时可以跳过最后两步。

```bash
yuc create demo
cd demo
cmake -S . -B build -G Ninja
cmake --build build --target demo
yuc check src/app.vue
cmake --build build --target yuri-ui-preview
yuc watch src/app.vue --preview
```

`watch` 和 `snapshot` 都能从项目的 `build/preview/` 找到预览器。修改 Vue 文件后无需重新构建预览器。

如果旧项目提示找不到 `yuri-ui-preview` 目标，且框架包含 `preview/CMakeLists.txt`，可在项目的
`CMakeLists.txt` 引入框架的 `add_subdirectory` 之后加入以下内容，再重新运行配置和预览器构建命令。

```cmake
if(NOT ANDROID AND NOT TARGET yuri-ui-preview)
  add_subdirectory("${YURI_SOURCE_DIR}/preview" preview EXCLUDE_FROM_ALL)
endif()
```

## 无窗口调试（推荐）

验证 CSS 状态、伪元素、渐变、阴影、过渡和关键帧时，不需要打开窗口或在真实界面里模拟鼠标点击。
`yuc snapshot` 会编译 IR 并调用 `yuri-ui-preview` 的离屏快照模式，整个流程不创建平台窗口、
不经过交换链，直接输出 PNG / 控件树文本：

```bash
# 一次输出 normal / hover / active / disabled 四张状态图
yuc snapshot src/views/hello.vue --out build/hello.png --states normal,hover,active,disabled

# 只验证悬停状态，并把关键帧推进到 750ms
yuc snapshot src/views/hello.vue --out build/hello-hover.png --state hover --time-ms 750

# 列出 IR 中的组件，定位局部组件预览目标
yuc snapshot src/app.vue --list-components

# 离屏渲染后打印控件树类型、几何与可见性，核对布局尺寸
yuc snapshot src/views/hello.vue --out build/hello.png --state hover --dump-tree

# 指定预览器可执行文件（或设置 YURI_PREVIEW_EXECUTABLE / 放到 PATH 中）
yuc snapshot src/views/hello.vue --out build/hello.png \
  --preview /path/to/pixel-journey/build/preview/yuri-ui-preview
```

`snapshot` 依次检查 `--preview <path>`、环境变量 `YURI_PREVIEW_EXECUTABLE` 或 `YURI_PREVIEW_EXE`、
`yuc` 同目录、项目和框架的常用构建目录、`PATH`，最后扫描当前目录下其他以 `build` 开头的目录。
也可以在框架仓库根目录独立构建预览器。

```bash
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build build --target yuri-ui-preview
```

`yuc snapshot` 支持的参数：

| 参数 | 作用 |
|---|---|
| `--out <file.png>` | 输出快照路径；父目录会自动创建 |
| `--component <id-or-class>` | 预览 IR 中指定子组件，默认入口根组件 |
| `--state <state>` | 强制所有 `StyleBox` 使用 `normal`、`hover`、`active` 或 `disabled` |
| `--states a,b,c` | 一次生成多张快照，文件名插入状态后缀，例如 `hello.hover.png` |
| `--time-ms <n>` | 快照前虚拟推进动画/关键帧时间（毫秒），不等待真实时间 |
| `--width n` / `--height n` | 覆盖 `<preview>` 的尺寸 |
| `--dump-tree` | 输出控件树（类型、几何尺寸、可见性） |
| `--list-components` | 列出 IR 组件 id 与类名；可单独使用 |

也可以直接调用预览器达到同样效果：

```bash
yuri-ui-preview --ir build/app.ir.json --snapshot build/app.png \
  --states normal,hover,active --time-ms 750 --dump-tree
yuri-ui-preview --ir build/app.ir.json --list-components
```

### 调试约定与实现

- 设置 `YURI_REDUCED_MOTION=1` 可让 `yuc snapshot` / `yuri-ui-preview` 以“减少动态效果”模式出图，
  验证 `@media (prefers-reduced-motion: reduce)` 规则；不设置时 Windows 读取系统动画设置。
- 强制状态由 `ui::style::DebugState` 注入，不依赖真实鼠标事件；在构建控件树前生效，
  因此不会触发状态切换过渡，直接得到目标状态的外观。`--time-ms` 通过
  `ui::seek_animations(host, ms)` 虚拟推进 `frame_clock` 并采样宿主动画，适合检查关键帧中间帧。
- C++ 侧同样可用：`ui::style::set_style_debug_state(...)`、`ui::style::refresh_style_debug_state(root)`
  以及离屏截图模块 `yuri.ui.capture`（`seek_animations` / `capture` / `save_capture`）。
- 框架的 `mouse_dispatch_test --case style_runtime` 在无窗口、无 GPU 条件下验证状态、过渡、
  关键帧暂停和减少动态效果；`graphics_test` 验证线性渐变、斜切仿射与图片着色。
- 调试样式问题时优先顺序：`yuc check` → `yuc snapshot --states ... --dump-tree` →
  需要交互/热更新时再使用 `yuc watch --preview` 打开真实窗口。

## 生成与校验类型

在框架根目录运行 `yuc types`，将 `types/yuri-ui.d.ts`、`types/raw.d.ts` 和 `web-types.json`
随框架提交。运行 `yuc types --check` 可只读校验这三个文件，缺失或过期时返回非零退出码。
框架的 `generated/types/` 是本地缓存，不参与校验。

在应用根目录运行 `yuc types`，只扫描应用与框架 `src/` 下的手写 C++ 模块。
`yuc types --check` 在应用中只读校验这些声明。Vue 组件、事件、样式和 SDK 使用框架的元数据。
C++ 接口无需在 `metadata/yuri-ui.json` 中登记。

| C++ 模块声明 | Vue 导入路径 | 项目根目录下的声明文件 |
|---|---|---|
| `export module test_export;` | `@app/test_export` | `generated/types/app-test_export.d.ts` |
| `export module demo.support;` | `@app/demo.support` | `generated/types/app-demo.support.d.ts` |
| `export module yuri.platform;`（框架） | `@yuri/platform` | `generated/types/yuri-platform.d.ts` |

`yuc build src/app.vue --root src` 与 `yuri_add_views` 默认将 Vue 编译结果写入 `generated/cppm/`，
同时生成 `generated/types/`。`generated/` 不参与接口扫描。C++ 导出按模块合并分区，
保留函数名称、重载和默认参数，公开的 `class` 和 `struct` 均生成 TypeScript 类声明。
例如 `export void test() {}` 可在 Vue 中以 `import { test } from '@app/test_export'` 导入。
预览器不会直接执行原生代码。复制文本的函数可以用块注释 `@preview copyText` 指定模拟行为。

扫描器读取源码中的显式声明，不展开预处理宏。无法映射的类型显示为 `unknown`。
编辑器中的类声明用于提示，Vue 脚本调用仍受支持的脚本语法和参数类型限制。
`yuc` 在 `.cache/yuc/` 记录源文件时间戳、长度和导出信息，按模块更新声明。
组件、文本资源、依赖、导入的 C++ 签名或编译选项变化时重新生成相关视图。
相同内容保留时间戳，未修改过的过期声明会自动清理。`generated/` 和 `.cache/` 均无需提交。

`sdk.exports` 的 `signature` 填写同名 TypeScript 函数签名，省略 `export declare` 前缀。
可选的 `overloads` 数组按顺序列出额外签名，`description` 用于编辑器文档提示。

## 样式与元数据

`metadata/yuri-ui.json` 是控件、属性、事件、SDK 导出和 CSS 属性表的唯一来源。
`styles.properties` 的每一项由 `type`（值解析器类别）、`key`（样式字段名）和可选 `side`
描述；新增同类型 CSS 属性只需增加元数据条目，`Styles.cs` 与预览器会按类型统一解析：

- 状态/伪元素规则：`.class:hover`、`:active`、`:focus`、`:disabled`、`::before`、`::after`
- at-rule：`@keyframes`、`@media (prefers-reduced-motion: reduce)`
- 视觉属性：`linear-gradient`、多层 `box-shadow`、`transform`、`filter: brightness`、
  `transition`、`animation`、`content`、`opacity`、`border`、`cursor`、`overflow`
- 生成代码只在节点使用扩展样式时包裹 `StyleBox`；纯 C++ 控件与既有动画路径不增加开销

Vue、CSS 和 Tailwind 的用法与交互示例见 [hello-yuri-ui 的 README](https://github.com/love-yuri/hello-yuri-ui#readme)。
