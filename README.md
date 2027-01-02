# yuc

> yuc 是 Yuri UI 的 Vue 单文件组件编译器，可将 `.vue` 文件编译为 C++23 模块。
> 生成的应用无需 JavaScript 引擎即可运行。

## 快速开始

1. 从 [最新 Release](https://github.com/love-yuri/yuc/releases/latest) 下载 Windows x64 版 [yuc.exe](https://github.com/love-yuri/yuc/releases/latest/download/yuc.exe)。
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

在 Windows 上从源码构建需要 .NET 11 SDK 和 Visual Studio 的“使用 C++ 的桌面开发”工作负载。在仓库根目录运行以下脚本即可生成 Release 配置的 Windows x64 Native AOT 可执行文件 `publish/yuc.exe` 和 `publish/LICENSE`。

```powershell
./publish-aot.bat
```

### 一键发布到 GitHub

维护者提交改动后，双击 [tools/release.bat](tools/release.bat) 即可构建并发布。请先准备 Python 3.10+、Git 和指向 GitHub 的 `origin`，确认当前分支可以推送。使用已登录的 GitHub CLI，或设置具有仓库 Contents 写权限的 `GH_TOKEN` 或 `GITHUB_TOKEN`。

| 在仓库根目录运行 | 行为 |
| --- | --- |
| `./tools/release.bat --preview` | 读取远端标签，打印仓库、版本、当前提交和发布说明。忽略未提交的改动，不构建、不推送。 |
| `./tools/release.bat --local-only` | 调用 `publish-aot.bat`，运行新生成的 `yuc.exe --help`，打印两个文件的路径、字节数和 SHA-256。无需 GitHub 凭据。 |
| `./tools/release.bat` | 执行上述构建和校验，原子推送当前分支和版本标签。仅将 `yuc.exe` 和 `LICENSE` 上传到草稿，核对大小和 SHA-256 后发布为 Latest，并输出 Release 地址。 |
| `./tools/release.bat --help` | 查看用法。 |

版本从 `1.0` 开始，按远端最大的两段式数字标签递增，次版本占一位，例如 `1.9` 后是 `2.0`。正式构建将版本写入 exe 的文件属性。发布说明从上个版本以来的 `feat`、`fix`、`perf` 提交标题提取更新，并附完整变更链接。

当前提交已是最新标签时沿用该版本。上传中断后可在同一提交重试，脚本只续传自己创建的草稿，不覆盖已发布的版本。

正式发布要求工作区干净，当前分支包含上次发布的提交。脚本不会自动提交改动。成功返回 0，构建或发布失败时向标准错误输出原因并返回 1，参数错误返回 2。`--preview` 和 `--local-only` 不能同时使用。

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
- `Layers` 按声明顺序叠放子控件，`pointer-events-none` 可用于装饰层。`title` 可提供悬停说明。`LazyColumn` 要求一个带 `v-for` 和稳定 `:key` 的直接子节点，`item-height` 为正数常量，`overscan` 为视口两侧额外挂载的行数。`prefetch` 是触发 `@reach-end` 的剩余行数，默认 0。两者均为非负整数常量。预取按视口和滚轮目标位置中较靠后的一处判断，不增加控件数量。短页追加后仍在阈值内时会继续请求，数据源负责检查是否正在加载、是否还有下一页。未指定高度或 `flex` 时默认占用剩余空间。

### 原生属性、组件和记录类型

原生模块中导出的零参函数可返回 `const ui::Property<T>&` 或 `ui::Property<T>&`。`yuc types` 分别生成 `ReadonlyRef<T>` 和 `Ref<T>`，模板自动取值，在脚本中使用 `.value`。列表可直接使用公开结构体字段。

```cpp
// src/catalog.cppm 中的接口示例，定义由应用提供
export module catalog;
import std;
import yuri.ui;

export namespace catalog {
  struct Entry {
    std::string id;
    std::string title;
    bool operator==(const Entry &) const = default;
  };
  const yuri::ui::Property<std::vector<Entry>> &entries();
  void more();
  void select(std::string id);
  yuri::ui::dsl::Create Cover(yuri::ui::Expression<std::string> src, std::function<void()> onClick);
}
```

```vue
<!-- src/app.vue -->
<script setup lang="ts">
import { entries, more } from '@app/catalog'
import Row from './row.vue'
</script>

<template>
  <LazyColumn item-height="60" overscan="3" prefetch="12" @reach-end="more()">
    <Row v-for="item in entries" :key="item.id" :item="item" />
  </LazyColumn>
</template>
```

```vue
<!-- src/row.vue -->
<script setup lang="ts">
import { type Entry, Cover, select } from '@app/catalog'
const props = defineProps<{ item: Entry }>()
</script>

<template>
  <HBox>
    <VBox width="48" flex="0">
      <Cover :src="props.item.id" @click="select(props.item.id)" />
    </VBox>
    <Label>{{ props.item.title }}</Label>
  </HBox>
</template>
```

`import type { Entry as RowData }` 也可用。记录型 props 通过只读表达式传入，固定行只在挂载时保存一份参数快照。记录字段支持普通字符串、数值和布尔值。可直接导入首字母大写、返回 `ui::dsl::Create` 的原生工厂。输入依次为 `Expression<std::string>`、`Expression<bool>` 或 `Expression<double>` 的任意组合，尾部 `std::function<void()> onXxx` 对应无参事件 `@xxx`。独立预览器不会装载应用的任意 C++ 实现。包含自定义绘制工厂的页面请在编译后的应用中验证。

普通列表中，若 Vue 子组件只接收整行原生记录作为 prop，且行本身没有额外的索引、事件或条件，`<Row v-for="entry in entries" :key="entry.id" :item="entry" />` 会按主键复用实例。内容变化通过只读表达式通知组件，排序时控件状态跟随主键。`LazyColumn` 仍只保留可视范围和 overscan 内的快照。

原生工厂最后还可以声明一个 `ui::dsl::Create content` 参数。示例签名为 `ui::dsl::Create LyricsSurface(std::function<void()> onToggle, ui::dsl::Create content)`。此时模板提供一个默认插槽根节点，由工厂在原生宿主中挂载。`yuc types` 也会声明组件的默认插槽和事件。

### 组件重置与文字对齐

在循环外可为导入的 Vue 组件和原生工厂绑定 `:key`，例如 `<Paw :key="round" />`。键支持字符串、数字和布尔值。键变化时重建组件，键未变时保留内部状态。

`VBox`、`HBox`、`Layers` 和 `ScrollArea` 可直接绑定 `@click`。`title` 支持固定文本和 `:title` 字符串绑定。装饰层可用 `pointer-events-none` 跳过命中测试，用 `pointer-events-auto` 恢复。标签内的文字可用静态 `text-align: left`、`center` 或 `right` 对齐，对应工具类为 `text-left`、`text-center`、`text-right`。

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
