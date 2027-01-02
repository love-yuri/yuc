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
| `yuc build <file.vue>` | 生成 C++23 模块和 `manifest.json`，显式传入 `app.vue` 时还会生成 `main.cpp` |
| `yuc watch <file.vue> [--preview]` | 监听文件变化并增量构建，添加 `--preview` 开启实时预览 |
| `yuc snapshot <file.vue> --out <file.png>` | 将组件渲染为 PNG 快照 |
| `yuc types [--check]` | 生成类型声明，添加 `--check` 仅检查声明是否最新 |
| `yuc ir <file.vue>` | 输出 JSON 格式的 UI 中间表示 |
| `yuc plan <file.vue>` | 输出供 CMake 使用的生成文件列表和依赖关系 |

运行 `yuc --help` 查看完整参数。

## 应用入口

`yuc create` 生成的项目以 `src/app.vue` 为入口。执行 `yuc build src/app.vue --root src` 时，YUC 在 `generated/cppm/` 中生成 `app.cppm` 和 `main.cpp`。普通窗口会自动挂载根组件，默认尺寸为 720 × 480。可在 `app.vue` 中添加独立于 `<preview>` 的可选配置。

```vue
<app lang="json">
{ "title": "示例", "width": 960, "height": 640 }
</app>
```

使用原生窗口时，将上面的配置换成下面的形式。无参构造的窗口负责设置尺寸、标题并挂载视图。YUC 按声明顺序注册单例服务，在窗口销毁后逆序移除。每项的 `module` 指向 C++ 模块，`type` 是该模块导出的限定类型名。

```vue
<app lang="json">
{
  "window": { "module": "main_window", "type": "MainWindow" },
  "services": [
    { "module": "demo.store", "type": "demo::Store" }
  ]
}
</app>
```

在支持 `MAIN` 的 Yuri UI 中，`yuri_add_views(demo MAIN FILES src/app.vue ROOT "${CMAKE_CURRENT_SOURCE_DIR}/src")` 将入口作为普通 C++ 源文件链接。已有手写入口的目标可省略 `MAIN`。直接运行命令时，`build`、`plan` 和写入源码的 `watch` 都识别 `--no-main`。使用 `--single` 或仅间接导入 `app.vue` 时也会跳过入口。生成入口时，清单与 `plan` 的 `main` 字段记录输出路径，`modules` 仅包含视图模块。

## Vue 语法与示例

支持的 Vue、CSS 和 Tailwind 语法及完整示例见 [hello-yuri-ui](https://github.com/love-yuri/hello-yuri-ui#readme)。

### 外部样式与应用主题

样式仍按组件隔离。脚本中的 CSS 导入先展开，之后按源文件顺序处理 `<style scoped>`。共享文件也可以在开头用 `@import "./motion.css";` 或 `@import url("./motion.css");` 组合。路径相对当前文件解析。请使用 UTF-8 编码和相对路径，`src` 样式块内不要再写声明。

```vue
<script setup lang="ts">
import './shared.css'
</script>

<template>
  <Layers>
    <VBox class="bg-[#faf5f8] dark:bg-[#211c2f]" />
    <Label class="title">最近播放</Label>
  </Layers>
</template>

<style scoped src="./title.css" />
```

```css
/* title.css */
.title { color: #482037; font-size: 20px; }
@media (prefers-color-scheme: dark) {
  .title { color: #ffa990; }
}
```

- `@media (prefers-color-scheme: light)` 和 `dark` 读取 `ui::theme::set_theme` 设置的当前主题。用 `light_theme()`、`dark_theme()` 构造，定制主题也可以显式指定 `Theme::dark`。媒体查询内支持单类选择器的 `color`、`background` 和 `background-color` 颜色声明。Tailwind 的 `dark:text-*`、`dark:bg-*` 支持颜色值。
- 编译时会记录间接导入的 CSS 文件。`yuc build`、`watch` 和 CMake 增量构建能追踪它们，运行时无需解析 CSS。导入环会定位到发生循环的文件。

### 锚定弹层

```vue
<script setup lang="ts">
import { ref } from 'yuri-ui'
const open = ref(false)

function toggle(): void {
  open.value = !open.value
}
</script>

<template>
  <VBox width="48" height="44">
    <Button @click="toggle()">音量</Button>
    <Popup v-model="open" placement="top" gap="8">
      <VBox width="120" height="48"><Label>音量设置</Label></VBox>
    </Popup>
  </VBox>
</template>
```

弹层锚定到直接父容器，不占布局空间。`v-model` 使用可写的布尔 ref，`placement` 支持 `top`、`bottom`、`left`、`right`。外部按下、Esc 和失焦会关闭弹层并回写状态。动态类可改变 `transform`、`opacity` 和 `brightness`，状态变化时仅更新对应样式属性。

### 右键菜单

在 `HBox`、`VBox`、`Layers`、`ScrollArea` 等原生容器内使用 `#contextmenu` 命名插槽。和上例一样，`props.item` 是当前行的数据，`select` 是导入的操作。

```vue
<HBox @click="select(props.item.id)">
  <Label>{{ props.item.title }}</Label>
  <template #contextmenu>
    <MenuItem @click="select(props.item.id)">打开 {{ props.item.title }}</MenuItem>
  </template>
</HBox>
```

`v-slot:contextmenu` 是等价长写法。每个容器只接受一个菜单插槽，插槽中可放置多个 `MenuItem`，两项之间可以使用 `<MenuSeparator />`。标题支持文本和插值，点击事件使用模板已有的作用域和类型检查。给虚拟列表配置逐行操作时，将插槽放在行容器内。

编译器将插槽生成为 `context_menu` 与 `dsl::LazyMenu`。菜单不占布局空间，打开时读取标题，选中才执行 `@click`。同一锚点复用浮层，移除锚点会释放菜单。支持 Esc、失焦、外部点击和滚动列表时关闭。

## 许可证

本项目采用 [MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)。许可证第 2 条将 Anthropic、其关联方及为其利益运行的 Claude、Claude Code 等系统排除在授权范围外。第三方组件沿用各自的许可证。
