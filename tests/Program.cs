using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Yuc;
using Yuc.Ir;

namespace YucTests;

public static class Program
{
    private static int _passed;
    private static int _failed;

    public static async Task<int> Main()
    {
        var suite = new Tests();
        await suite.RunAll();
        Console.WriteLine($"通过 {_passed}，失败 {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    private sealed class Tests
    {
        private readonly string _repoRoot = FindRepoRoot();
        private readonly string _fixtureRoot;

        public Tests()
        {
            _fixtureRoot = Path.Combine(FindYucRoot(), "tests", "fixtures");
            Environment.SetEnvironmentVariable("YUC_METADATA", Path.Combine(_repoRoot, "metadata", "yuri-ui.json"));
        }

        public async Task RunAll()
        {
            await Test("watch 的 --preview 是开关，snapshot 的 --preview 接受路径", () =>
            {
                var watch = Cli.ParseArgs(["--preview", "src/app.vue", "--port", "37922"], "watch");
                Require(watch.Flags.Contains("preview") && watch.Positional.Single() == "src/app.vue", "监听参数解析错误");
                var snapshot = Cli.ParseArgs(["src/app.vue", "--preview", "preview.exe"], "snapshot");
                Require(snapshot.Options["preview"] == "preview.exe", "快照参数解析错误");
                return Task.CompletedTask;
            });
            await Test("app.vue 生成普通入口并同步 plan、manifest、depfile，跳过传递导入", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "src/app.vue", """
                        <app lang="json">{ "title": "测试\"窗口", "width": 800, "height": 600 }</app>
                        <template><VBox/></template>
                        """);
                    WriteFile(dir, "src/page.vue", """
                        <script setup lang="ts">import App from './app.vue'</script>
                        <template><App/></template>
                        """);
                    var page = await Run(["build", "src/page.vue", "--out", "gen"], dir);
                    var main = Path.Combine(dir, "gen", "main.cpp");
                    Require(page.Code == 0 && !File.Exists(main), page.Stderr);
                    string[] args = ["src/app.vue", "--out", "gen"];
                    var plan = await Run(["plan", ..args], dir);
                    Require(plan.Code == 0 && JsonNode.Parse(plan.Stdout)!["main"]!.GetValue<string>() == main &&
                            !File.Exists(main), plan.Stderr);
                    var build = await Run(["build", ..args, "--depfile", "app.d"], dir);
                    Require(build.Code == 0, build.Stderr);
                    var cpp = File.ReadAllText(main);
                    Require(cpp.Contains("import yuri.views.src.app;") &&
                            cpp.Contains("window(800, 600, \"测试\\\"窗口\")") &&
                            cpp.Contains("yuri::views::src::app::create_app()"), cpp);
                    var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "gen", "manifest.json")))!;
                    Require(manifest["main"]!.GetValue<string>() == main && manifest["modules"]!.AsArray().Count == 1 &&
                            File.ReadAllText(Path.Combine(dir, "app.d")).Contains("main.cpp"), manifest.ToString());
                    File.SetLastWriteTimeUtc(main, DateTime.UtcNow.AddMinutes(-1));
                    var stamp = File.GetLastWriteTimeUtc(main);
                    build = await Run(["build", ..args], dir);
                    Require(build.Code == 0 && stamp == File.GetLastWriteTimeUtc(main), "重复构建改写了入口");
                    File.WriteAllText(main, "// 用户入口");
                    Require((await Run(["build", ..args], dir)).Code != 0 && File.ReadAllText(main) == "// 用户入口",
                        "不能覆盖手写入口");
                    foreach (string flag in new[] { "--no-main", "--single" }) {
                        var skip = await Run(["build", ..args, flag], dir);
                        Require(skip.Code == 0 && File.ReadAllText(main) == "// 用户入口", skip.Stderr);
                    }
                } finally { Cleanup(dir); }
            });
            await Test("不带配置的 App.vue 使用默认窗口，多个应用不能写入同一入口", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "App.vue", "<template><VBox/></template>");
                    WriteFile(dir, "other/app.vue", "<template><VBox/></template>");
                    var build = await Run(["build", "App.vue", "--out", "gen"], dir);
                    Require(build.Code == 0, build.Stderr);
                    var main = Path.Combine(dir, "gen", "main.cpp");
                    var cpp = File.ReadAllText(main);
                    Require(cpp.Contains("window(720, 480, \"App\")") && cpp.Contains("yuri::views::App::create_app()"), cpp);
                    build = await Run(["build", "App.vue", "other/app.vue", "--out", "gen"], dir);
                    Require(build.Code == 1 && build.Stderr.Contains("--no-main") && File.ReadAllText(main) == cpp, build.Stderr);
                } finally { Cleanup(dir); }
            });
            await Test("自定义窗口接管挂载，服务按逆序释放，错误配置在 check 阶段报告", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "app.vue", """
                        <app lang="json">
                        {
                          "window": { "module": "shell", "type": "MainWindow" },
                          "services": [
                            { "module": "store.data", "type": "store::Cache" },
                            { "module": "store.data", "type": "store::Model" }
                          ]
                        }
                        </app>
                        <template><VBox/></template>
                        """);
                    var build = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(build.Code == 0, build.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "main.cpp"));
                    Require(!cpp.Contains("mount_into") && cpp.Split("import store.data;").Length == 2, cpp);
                    int position = -1;
                    foreach (string part in new[] { "import shell;", "new store::Cache()", "new store::Model()",
                                 "MainWindow window;", "window.show();", "app.run();", "}",
                                 "remove_service<store::Model>()", "remove_service<store::Cache>()" }) {
                        position = cpp.IndexOf(part, position + 1, StringComparison.Ordinal);
                        Require(position >= 0, cpp);
                    }

                    foreach (var json in new[] { """{"width":0}""", """{"widht":2}""", """{"services":[null]}""",
                                 """{"window":{"module":"bad;","type":"X"}}""",
                                 """{"services":[{"module":"m","type":"T"},{"module":"m","type":"T"}]}""" }) {
                        WriteFile(dir, "app.vue", $"<app lang=\"json\">{json}</app><template><VBox/></template>");
                        var check = await Run(["check", "app.vue"], dir);
                        Require(check.Code == 1 && check.Stderr.Contains("INVALID_APP"), json + check.Stderr);
                    }
                } finally { Cleanup(dir); }
            });
            await Test("动态类变换和透明度编译为增量更新，保留过渡", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "app.vue", """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const selected = ref(false)
                        </script>
                        <template>
                          <VBox>
                            <VBox class="tab" :class="{ moved: selected }"/>
                            <VBox :class="{ pending: selected }"/>
                          </VBox>
                        </template>
                        <style scoped>
                        .tab { transition: transform 180ms ease-out; }
                        .moved { transform: translateX(96px); }
                        .pending { opacity: 0.55; }
                        </style>
                        """);
                    var result = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(result.Code == 0, result.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    Require(cpp.Contains("box.set_normal_transform(value)") && cpp.Contains(".translate_x = 96.0f") &&
                            cpp.Contains("box.set_normal_opacity(value)") && cpp.Contains("style.transitions.transform") &&
                            !cpp.Contains("box.set_style(spec)"), cpp);
                } finally { Cleanup(dir); }
            });
            await Test("Popup 使用布尔 ref 锚定父容器，不作为普通布局子项", async () =>
            {
                var dir = TempDir();
                try {
                    const string source = """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const open = ref(false)
                        </script>
                        <template>
                          <VBox>
                            <Label>音量</Label>
                            <Popup v-model="open" placement="top" gap="8"><VBox><Label>50%</Label></VBox></Popup>
                          </VBox>
                        </template>
                        """;
                    WriteFile(dir, "app.vue", source);
                    var result = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(result.Code == 0, result.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    Require(cpp.Contains("popup(yuri::ui::dsl::Popup(") && cpp.Contains("Placement::Top") &&
                            cpp.Contains(".dismiss_on_escape()") && cpp.Contains(".dismiss_on_focus_lost()"), cpp);
                    result = await Run(["ir", "app.vue", "--out", "app.json"], dir);
                    Require(result.Code == 0, result.Stderr);
                    var root = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "app.json")))!["blocks"]!["app.vue"]!["root"]!;
                    Require(root["children"]!.AsArray().Count == 1 && root["popup"]!["gap"]!.GetValue<double>() == 8,
                            "浮层内容不应参与锚点测量");
                    foreach (var invalid in new[] {
                            source.Replace("ref(false)", "ref(1)"),
                            source.Replace("gap=\"8\"", "gap=\"-1\""),
                            source.Replace("placement=\"top\"", "placement=\"invalid\""),
                            source.Replace("<Label>50%</Label></VBox>", "</VBox><VBox/>"),
                            source.Replace("v-model=\"open\"", ":open=\"open\"")
                    }) {
                        WriteFile(dir, "bad.vue", invalid);
                        result = await Run(["check", "bad.vue"], dir);
                        Require(result.Code == 1 && result.Stderr.Contains("INVALID_POPUP"), result.Stderr);
                    }
                } finally { Cleanup(dir); }
            });
            await Test("示例组件通过检查", async () =>
            {
                var r = await Run(["check", "examples/app.vue", "examples/counter.vue", "examples/example.vue", "examples/song_item.vue",
                    "test/fixtures/player_view.vue", "test/fixtures/hello_button.vue"], _fixtureRoot);
                Require(r.Code == 0, r.Stderr);
            });
            await Test("普通变量作为响应式数据源时指出声明位置并建议 ref", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "bad.vue",
                        "<script setup lang=\"ts\">\nlet count = 0;\n</script>\n<template>\n  <Label>{{ count }}</Label>\n</template>\n");
                    var r = await Run(["check", file], dir);
                    Require(r.Code == 1, "应为失败");
                    Require(System.Text.RegularExpressions.Regex.IsMatch(r.Stderr, @":2:\d+: error"), r.Stderr);
                    Require(r.Stderr.Contains("const count = ref(0)"), r.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("未知 API、错误类型和未知指令都给出源码位置", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "bad.vue",
                        "<script setup lang=\"ts\">\nimport { computed, ref } from 'yuri-ui';\nconst title = ref('x');\nfunction mark(): void {}\n</script>\n" +
                        "<template>\n  <VBox mystery=\"1\">\n    <Button :enabled=\"title\" @click=\"mark\" v-model=\"title\">按钮</Button>\n    <Label class=\"ghost\">文本</Label>\n    <Label v-show=\"title\">显示</Label>\n  </VBox>\n</template>\n" +
                        "<style scoped>\n.ghost {\n  float: left;\n}\n</style>\n");
                    var r = await Run(["check", file], dir);
                    Require(r.Code == 1, "应为失败");
                    Require(r.Stderr.Contains("未知的 yuri-ui API \"computed\""), r.Stderr);
                    Require(r.Stderr.Contains("类型不匹配"), r.Stderr);
                    Require(r.Stderr.Contains("<Button> 不支持 v-model"), r.Stderr);
                    Require(r.Stderr.Contains("不支持属性 \"mystery\""), r.Stderr);
                    Require(r.Stderr.Contains("不支持的 CSS 属性 \"float\""), r.Stderr);
                    Require(System.Text.RegularExpressions.Regex.IsMatch(r.Stderr, @"bad\.vue:\d+:\d+: error"), r.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("v-for 缺少稳定主键、子组件缺少 prop 和未知事件会报错", async () =>
            {
                var dir = TempDir();
                try
                {
                    WriteFile(dir, "child.vue",
                        "<script setup lang=\"ts\">\nconst props = defineProps<{ label: string }>();\nconst emit = defineEmits<{ done: [] }>();\n</script>\n" +
                        "<template>\n  <Button @click=\"emit('done')\">{{ label }}</Button>\n</template>\n");
                    var file = WriteFile(dir, "parent.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nimport Child from './child.vue';\nconst items = ref([{ id: 1, label: 'a' }]);\n</script>\n" +
                        "<template>\n  <VBox>\n    <Child v-for=\"item in items\" :label=\"item.label\" @click=\"item\" />\n  </VBox>\n</template>\n");
                    var r = await Run(["check", file], dir);
                    Require(r.Code == 1, "应为失败");
                    Require(r.Stderr.Contains("v-for 缺少稳定的 :key 主键"), r.Stderr);
                    Require(r.Stderr.Contains("没有声明事件 \"click\""), r.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("ref 必须显式使用 .value 读写", async () =>
            {
                var dir = TempDir();
                try
                {
                    var shorthand = WriteFile(dir, "short/counter.vue", ShorthandCounter);
                    var r1 = await Run(["check", shorthand], dir);
                    Require(r1.Code == 1, "简写应报错");
                    Require(r1.Stderr.Contains("必须显式使用 .value"), r1.Stderr);
                    Require(r1.Stderr.Contains("count.value++"), r1.Stderr);
                    var explicitFile = WriteFile(dir, "explicit/counter.vue", ExplicitCounter);
                    var r2 = await Run(["check", explicitFile], dir);
                    Require(r2.Code == 0, r2.Stderr);
                    var outExpl = Path.Combine(dir, "out-explicit");
                    var b2 = await Run(["build", explicitFile, "--out", outExpl, "--root", Path.Combine(dir, "explicit")], dir);
                    Require(b2.Code == 0, b2.Stderr);
                    var explCode = File.ReadAllText(Path.Combine(outExpl, "counter.cppm"));
                    Require(explCode.Contains("count_.set(count_.get() + 1.0);"), explCode);
                    Require(explCode.Contains("count_.set(count_.get() - 1.0);"), explCode);
                    Require(explCode.Contains("count_.set(0.0);"), explCode);
                    // 字符串字面量中的文字不参与解析
                    var literal = WriteFile(dir, "literal.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst label = ref('count++ count = 0');\nconst count = ref(0);\nfunction add(): void {\n  count.value++;\n}\n</script>\n" +
                        "<template><VBox><Label>{{ label }} {{ count }}</Label><Button @click=\"add\">加</Button></VBox></template>\n");
                    var r3 = await Run(["check", literal], dir);
                    Require(r3.Code == 0, r3.Stderr);
                    var outLit = Path.Combine(dir, "out-lit");
                    var b3 = await Run(["build", literal, "--out", outLit, "--root", dir], dir);
                    Require(b3.Code == 0, b3.Stderr);
                    var litCode = File.ReadAllText(Path.Combine(outLit, "literal.cppm"));
                    Require(litCode.Contains("std::string(\"count++ count = 0\")"), litCode);
                }
                finally { Cleanup(dir); }
            });
            await Test("ref 显式 .value 错误：遮蔽、只读、非数值、重新绑定与字段写入", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "err.vue",
                        "<script setup lang=\"ts\">\nimport { ref, toRefs } from 'yuri-ui';\nconst count = ref(0);\nconst title = ref('a');\nconst other = ref(1);\n" +
                        "const props = defineProps<{ liked: boolean }>();\nconst { liked } = toRefs(props);\n" +
                        "function shadow(count: number): void {\n  count++;\n}\n" +
                        "function shorthand(): void {\n  count++;\n  title++;\n  liked++;\n  count = other;\n}\n" +
                        "function member(other: { count: number }): void {\n  other.count++;\n}\n" +
                        "function cold(): void {\n  title.value++;\n}\n" +
                        "function propw(): void {\n  liked.value++;\n}\n" +
                        "function rebind(): void {\n  count.value = other;\n}\n" +
                        "function propassign(): void {\n  liked.value = true;\n}\n" +
                        "</script>\n<template><Label>{{ count }}{{ title }}</Label></template>\n");
                    var r = await Run(["check", file], dir);
                    Require(r.Code == 1, "应为失败");
                    Require(r.Stderr.Contains("\"count\" 是局部常量或参数，不可自增减"), r.Stderr);
                    Require(r.Stderr.Contains("必须显式使用 .value"), r.Stderr);
                    Require(r.Stderr.Contains("赋值目标必须是 ref 的 .value"), r.Stderr);
                    Require(r.Stderr.Contains("当前类型为 string"), r.Stderr);
                    Require(r.Stderr.Contains("只读状态"), r.Stderr);
                    Require(r.Stderr.Contains("禁止给 ref 重新绑定另一个 ref"), r.Stderr);
                    Require(r.Stderr.Contains("props \"liked\" 是只读的，不能赋值"), r.Stderr);
                    // count.value = count.value + 1 与对象字段读取合法
                    var good = WriteFile(dir, "good.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst count = ref(0);\nconst stats = ref({ count: 1 });\n" +
                        "function bump(): void {\n  count.value = count.value + 1;\n  count.value += 2;\n}\n" +
                        "function read(other: { count: number }): number {\n  const value = other.count + stats.value.count;\n  return value;\n}\n" +
                        "</script>\n<template><Label>{{ count }}</Label></template>\n");
                    var goodResult = await Run(["check", good], dir);
                    Require(goodResult.Code == 0, goodResult.Stderr);
                    var outDir = Path.Combine(dir, "gen");
                    var b = await Run(["build", good, "--out", outDir, "--root", dir], dir);
                    Require(b.Code == 0, b.Stderr);
                    var code = File.ReadAllText(Path.Combine(outDir, "good.cppm"));
                    Require(code.Contains("count_.set(((count_.get()) + (1.0)));"), code);
                    Require(code.Contains("count_.set(((count_.get()) + (2.0)));"), code);
                }
                finally { Cleanup(dir); }
            });
            await Test("旧版 --shorthand 只启用 void 函数声明写法", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "void.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst count = ref(0);\nvoid add() {\n  count.value++;\n}\nvoid shadow(count: number) {\n  count++;\n}\n</script>\n" +
                        "<template><Label>{{ count }}</Label></template>\n");
                    var plain = await Run(["check", file], dir);
                    Require(plain.Code == 1 && plain.Stderr.Contains("TypeScript 语法错误"), plain.Stderr);
                    var shortRun = await Run(["check", "--shorthand", file], dir);
                    Require(shortRun.Code == 1, "遮蔽应报错");
                    Require(shortRun.Stderr.Contains("不可自增减"), shortRun.Stderr);
                    var good = WriteFile(dir, "good.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst count = ref(0);\nvoid add() {\n  count.value++;\n}\n</script>\n" +
                        "<template><VBox><Label>{{ count }}</Label><Button @click=\"add\">加</Button></VBox></template>\n");
                    var ok = await Run(["check", "--shorthand", good], dir);
                    Require(ok.Code == 0, ok.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("循环导入报告完整路径", async () =>
            {
                var dir = TempDir();
                try
                {
                    WriteFile(dir, "a.vue", "<script setup lang=\"ts\">\nimport B from './b.vue';\n</script>\n<template><B /></template>\n");
                    var file = WriteFile(dir, "b.vue", "<script setup lang=\"ts\">\nimport A from './a.vue';\n</script>\n<template><A /></template>\n");
                    var r = await Run(["check", file], dir);
                    Require(r.Code == 1, "应为失败");
                    Require(r.Stderr.Contains("循环导入"), r.Stderr);
                    Require(r.Stderr.Contains("a.vue") && r.Stderr.Contains("b.vue"), r.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("preview 数据校验失败会报错", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "child.vue",
                        "<script setup lang=\"ts\">\nconst props = defineProps<{ title: string }>();\n</script>\n<template><Label>{{ title }}</Label></template>\n" +
                        "<preview lang=\"json\">\n{ \"width\": -1, \"props\": { \"missing\": 1 } }\n</preview>\n");
                    var r = await Run(["check", file], dir);
                    Require(r.Code == 1, "应为失败");
                    Require(r.Stderr.Contains("preview.width 必须是有限正数"), r.Stderr);
                    Require(r.Stderr.Contains("未声明的 prop \"missing\""), r.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("types 生成自包含 SDK、组件和 Web Types", async () =>
            {
                var dir = TempDir();
                try
                {
                    var outDir = Path.Combine(dir, "types");
                    var r = await Run(["types", "--out", outDir], dir);
                    Require(r.Code == 0, r.Stderr);
                    var sdk = File.ReadAllText(Path.Combine(outDir, "yuri-ui.d.ts"));
                    Require(File.ReadAllText(Path.Combine(outDir, "raw.d.ts")).Contains("declare module '*?raw'"), "缺少 ?raw 文本模块声明");
                    Require(sdk.Contains("export interface Ref<T>"), sdk);
                    Require(sdk.Contains("export interface ReadonlyRef<T>"), sdk);
                    Require(sdk.Contains("export declare function ref<T>(value: T): Ref<T>;"), sdk);
                    Require(sdk.Contains("export declare function ref<T>(): Ref<T | undefined>;"), sdk);
                    Require(sdk.Contains("toRefs<T extends object>") && sdk.Contains("ReadonlyRef<T[K]>"), sdk);
                    Require(!sdk.Contains("from 'vue'") && !sdk.Contains("from \"vue\""), sdk);
                    Require(sdk.Contains("declare module 'vue'"), sdk);
                    Require(sdk.Contains("GlobalComponents"), sdk);
                    Require(sdk.Contains("VBox: DefineComponent"), sdk);
                    Require(sdk.Contains("export interface VBoxProps"), sdk);
                    Require(sdk.Contains("export declare const VBox"), sdk);
                    Require(sdk.Contains("$emit: Emit") && sdk.Contains("\"onClick\"?: () => void;") &&
                        sdk.Contains("(event: \"click\"): void;") && sdk.Contains("模板事件 @click"), sdk);
                    Require(sdk.Contains("Button: DefineComponent<ButtonProps, ButtonEmits>") &&
                        sdk.Contains("button: DefineComponent<ButtonProps, ButtonEmits>"), sdk);
                    Require(sdk.Contains("(event: \"changed\", arg0: number): void;") &&
                        sdk.Contains("(event: \"update:modelValue\", arg0: number): void;"), sdk);
                    Require(sdk.Contains("h1: DefineComponent<H1Props>"), sdk);
                    Require(sdk.Contains("export interface SliderProps") && sdk.Contains("modelValue") && sdk.Contains("onUpdate:modelValue"), sdk);
                    Require(!File.Exists(Path.Combine(outDir, "components.d.ts")), "组件类型应合并在 yuri-ui.d.ts 中");
                    Require(!File.Exists(Path.Combine(outDir, "app-player.d.ts")), "UI 库类型目录不应包含业务模块声明");
                    var webTypes = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "web-types.json")))!;
                    var tags = webTypes["contributions"]!["html"]!["tags"]!.AsArray();
                    foreach (var (tag, name, type) in new[] {
                        ("Button", "click", "() => void"), ("button", "click", "() => void"),
                        ("Slider", "changed", "(arg0: number) => void") })
                    {
                        var node = tags.Single(t => t?["name"]?.GetValue<string>() == tag)!;
                        var attr = node["attributes"]!.AsArray().Single(a => a!["name"]!.GetValue<string>() == "@" + name)!;
                        Require(attr["value"]!["kind"]!.GetValue<string>() == "expression" &&
                            attr["value"]!["type"]!.GetValue<string>() == type, attr.ToJsonString());
                        var ev = node["js"]!["events"]!.AsArray().Single(e => e!["name"]!.GetValue<string>() == name)!;
                        Require(ev["type"]!.GetValue<string>() == type, ev.ToJsonString());
                    }
                    // 无 @app/player 的项目不应生成 app-player.d.ts
                    Require(File.Exists(Path.Combine(outDir, "yuri-ui.d.ts")), "缺少 yuri-ui.d.ts");
                }
                finally { Cleanup(dir); }
            });
            await Test("types 从元数据读取 SDK 签名和重载，--check 只读校验框架声明", async () =>
            {
                var dir = TempDir();
                try
                {
                    WriteFile(dir, "cmake/yuri-ui-views.cmake", "");
                    WriteFile(dir, "metadata/yuri-ui.json", """
                        {
                          "sdk": { "exports": {
                            "sample": {
                              "signature": "function sample(value: string): number;",
                              "overloads": ["function sample(): undefined"]
                            }
                          } }
                        }
                        """);
                    WriteFile(dir, "src/demo.cppm", "export module yuri.demo; export void sample();");
                    var missing = await Run(["types", "--check"], dir);
                    Require(missing.Code == 1 && !Directory.Exists(Path.Combine(dir, "types")) &&
                        !File.Exists(Path.Combine(dir, "tsconfig.json")), "--check 不应创建文件或目录");
                    var run = await Run(["types"], dir);
                    Require(run.Code == 0, run.Stderr);
                    var path = Path.Combine(dir, "types", "yuri-ui.d.ts");
                    var sdk = File.ReadAllText(path);
                    Require(sdk.Contains("export declare function sample(value: string): number;\n" +
                        "export declare function sample(): undefined;"), sdk);
                    Require(!sdk.Contains("function ref<") && !sdk.Contains("function toRefs<"), sdk);
                    foreach (var file in new[] { path, Path.Combine(dir, "types", "raw.d.ts"),
                        Path.Combine(dir, "generated", "types", "yuri-demo.d.ts") })
                    {
                        Require(File.ReadLines(file).First().Contains("自动生成，请勿手动修改"), file);
                    }
                    File.WriteAllText(path, sdk.ReplaceLineEndings("\r\n"));
                    var ok = await Run(["types", "--check"], dir);
                    Require(ok.Code == 0, ok.Stderr);
                    File.WriteAllText(path, "stale");
                    var stale = await Run(["types", "--check"], dir);
                    Require(stale.Code == 1 && stale.Stderr.Contains("yuri-ui.d.ts") &&
                        File.ReadAllText(path) == "stale", "--check 应指出过期文件并保留其内容");
                }
                finally { Cleanup(dir); }
            });
            await Test("依赖目录中的框架与外层应用分别生成类型", async () =>
            {
                var app = TempDir();
                try
                {
                    var lib = Path.Combine(app, "libs", "yuri-ui");
                    WriteFile(lib, "cmake/yuri-ui-views.cmake", "");
                    WriteFile(lib, "metadata/yuri-ui.json", """{ "version": 1 }""");
                    WriteFile(app, "metadata/yuri-ui.json", """
                        {
                          "sdk": { "exports": { "localToApp": { "signature": "function localToApp(): number" } } },
                          "modules": { "@app/stale": { "exports": {} } }
                        }
                        """);
                    WriteFile(app, "src/demo.cppm", "export module demo; export void test();");
                    var framework = await Run(["types"], lib);
                    Require(framework.Code == 0, framework.Stderr);
                    var sdk = Path.Combine(lib, "types", "yuri-ui.d.ts");
                    Require(!File.ReadAllText(sdk).Contains("localToApp"), "框架声明混入了应用 API");
                    Require(!File.Exists(Path.Combine(lib, "generated", "types", "app-demo.d.ts")) &&
                        !File.Exists(Path.Combine(app, "tsconfig.json")), "框架生成时不应读取或更新应用配置");
                    var application = await Run(["types"], app);
                    Require(application.Code == 0, application.Stderr);
                    var module = Path.Combine(app, "generated", "types", "app-demo.d.ts");
                    Require(File.ReadLines(module).First().Contains("自动生成，请勿手动修改"), module);
                    Require(!File.Exists(Path.Combine(app, "generated", "types", "app-stale.d.ts")), "旧 JSON 不能声明 C++ 模块");
                    Require(!File.Exists(Path.Combine(app, "generated", "types", "yuri-ui.d.ts")), "重复生成了框架类型");
                    var ok = await Run(["types", "--check"], app);
                    Require(ok.Code == 0, ok.Stderr);
                    File.WriteAllText(module, "stale");
                    var stale = await Run(["types", "--check"], app);
                    Require(stale.Code == 1 && File.ReadAllText(module) == "stale", "应用类型检查应只读");
                }
                finally { Cleanup(app); }
            });
            await Test("应用与框架均没有 Vue 元数据时，types 仍能发现两个项目的 C++ 导出", async () =>
            {
                var app = TempDir();
                try
                {
                    WriteFile(app, "libs/yuri-ui/cmake/yuri-ui-views.cmake", "");
                    WriteFile(app, "libs/yuri-ui/src/platform.cppm",
                        "export module yuri.platform; export bool available();");
                    WriteFile(app, "src/app.cppm", "export module support; export struct Status { bool ok; };");
                    var run = await Run(["types"], app);
                    var types = Path.Combine(app, "generated", "types");
                    Require(run.Code == 0 && File.ReadAllText(Path.Combine(types, "yuri-platform.d.ts")).Contains("available(): boolean") &&
                        File.ReadAllText(Path.Combine(types, "app-support.d.ts")).Contains("ok: boolean"), run.Stderr);
                }
                finally { Cleanup(app); }
            });
            await Test("C++ 导出无需 JSON，合并分区并按源文件增量生成和安全清理", async () =>
            {
                var app = TempDir();
                try
                {
                    WriteFile(app, "metadata/yuri-ui.json", "invalid");
                    var main = WriteFile(app, "src/support/demo.cppm", """
                        export module demo.support;
                        export import :data;
                        void hidden();
                        export namespace app::support {
                          using Count = std::uint32_t;
                          class Service {
                            int secret;
                          public:
                            explicit Service(int n) : secret{n} {}
                            static bool ready();
                            struct Stats { Count count; };
                            Stats stats() const;
                            Service &operator=(const Service &) = delete;
                            std::string name() const;
                          private:
                            void hidden();
                          };
                          bool send(const std::string &source, int count = 1);
                          bool send(int value);
                        }
                        // export void fake();
                        """);
                    var part = WriteFile(app, "src/data.cppm", """
                        export module demo.support:data;
                        export { struct Point { int x, y; std::vector<double> values; }; }
                        """);
                    var helper = WriteFile(app, "src/test_export.cppm",
                        "export module test_export; export class Later; class Later { public: void run(); }; export void test() {}");
                    WriteFile(app, "src/generated/old.cppm", "export module stale; export void fake();");
                    WriteFile(app, "generated/cppm/view.cppm", "export module view; export void fake();");
                    var run = await Run(["types"], app);
                    Require(run.Code == 0 && run.Stdout.Contains("解析 3 个"), run.Stderr + run.Stdout);
                    var types = Path.Combine(app, "generated", "types");
                    var demo = Path.Combine(types, "app-demo.support.d.ts");
                    var test = Path.Combine(types, "app-test_export.d.ts");
                    var code = File.ReadAllText(demo);
                    Require(Directory.GetFiles(types).Length == 2 && code.Contains("class Service") &&
                        code.Contains("constructor(n: number)") && code.Contains("static ready(): boolean") &&
                        code.Contains("type Count = number") && !code.Contains("operator:") &&
                        code.Contains("stats(): Service.Stats") && code.Contains("count: Count") &&
                        code.Contains("name(): string") && !code.Contains("secret") && !code.Contains("hidden") &&
                        !code.Contains("fake") && code.Contains("class Point") && code.Contains("x: number") &&
                        code.Contains("y: number") && code.Contains("values: Array<number>") &&
                        code.Contains("send(source: string, count?: number): boolean") &&
                        code.Contains("send(value: number): boolean"), code);
                    Require(File.ReadAllText(test).Contains("run(): void"), "缺少前置声明之后的公开方法");
                    var stamp = File.GetLastWriteTimeUtc(test);
                    var repeat = await Run(["types"], app);
                    Require(repeat.Code == 0 && repeat.Stdout.Contains("解析 0 个"), repeat.Stderr + repeat.Stdout);
                    File.AppendAllText(part, "\nexport void refresh();");
                    var change = await Run(["types"], app);
                    Require(change.Code == 0 && change.Stdout.Contains("解析 1 个") &&
                        File.ReadAllText(demo).Contains("refresh()") && File.GetLastWriteTimeUtc(test) == stamp, change.Stdout);
                    File.AppendAllText(test, "// local");
                    File.Delete(main);
                    File.Delete(part);
                    File.Delete(helper);
                    var remove = await Run(["types"], app);
                    Require(remove.Code == 0 && !File.Exists(demo) && File.ReadAllText(test).EndsWith("// local"), remove.Stderr);
                }
                finally { Cleanup(app); }
            });
            await Test("主题媒体查询与 dark: 颜色工具类共用原生响应式表达式", async () =>
            {
                var app = TempDir();
                try
                {
                    WriteFile(app, "src/palette.css", """
                        .active { color: #451122; }
                        @media (prefers-color-scheme: dark) { .active { color: #ffaacc; } }
                        @media (prefers-color-scheme: light) { .panel { background-color: #ffffff; } }
                        """);
                    WriteFile(app, "src/app.vue", """
                        <script setup lang="ts">
                        import './palette.css'
                        import { ref } from 'yuri-ui'
                        const chosen = ref(false)
                        </script>
                        <template>
                          <VBox class="panel">
                            <Label :class="{ active: chosen }">标签</Label>
                            <Label class="text-[#111111] dark:text-[#ffffff]">标题</Label>
                            <VBox class="bg-[#ffffff] dark:bg-[#333333]" />
                          </VBox>
                        </template>
                        """);
                    var result = await Run(["build", "src/app.vue", "--root", "src"], app);
                    Require(result.Code == 0, result.Stderr);
                    var code = File.ReadAllText(Path.Combine(app, "generated", "cppm", "app.cppm"));
                    Require(code.Split("dark_scheme()").Length == 5 && code.Contains("chosen") &&
                            code.Contains("0xffffaacc", StringComparison.OrdinalIgnoreCase), code);
                    var invalid = WriteFile(app, "src/invalid.vue", """
                        <template><VBox class="panel" /></template>
                        <style scoped>
                        @media (prefers-color-scheme: dark) { .panel { flex: 1; } }
                        </style>
                        """);
                    var bad = await Run(["check", invalid], app);
                    Require(bad.Code != 0 && bad.Stderr.Contains("主题媒体查询"), bad.Stderr);
                }
                finally { Cleanup(app); }
            });
            await Test("import type 记录型 props 只保存一份，禁止不同原生类型互传", async () =>
            {
                var app = TempDir();
                try
                {
                    WriteFile(app, "src/catalog.cppm", """
                        export module catalog;
                        export namespace lib {
                          struct Entry { std::string itemKey; std::string title; };
                          struct Other { std::string itemKey; std::string title; };
                          const yuri::ui::Property<std::vector<Entry>> &entries();
                        }
                        """);
                    var row = WriteFile(app, "src/row.vue", """
                        <script setup lang="ts">
                        import type { Entry as Item } from '@app/catalog'
                        const props = defineProps<{ item: Item }>()
                        </script>
                        <template><Label>{{ props.item.title }}</Label></template>
                        """);
                    WriteFile(app, "src/app.vue", """
                        <script setup lang="ts">
                        import { entries } from '@app/catalog'
                        import Row from './row.vue'
                        </script>
                        <template>
                          <VBox>
                            <Row v-for="entry in entries" :key="entry.itemKey" :item="entry" />
                            <LazyColumn item-height="50">
                              <Row v-for="entry in entries" :key="entry.itemKey" :item="entry" />
                            </LazyColumn>
                          </VBox>
                        </template>
                        """);
                    string[] args = ["build", "src/app.vue", "--root", "src"];
                    var first = await Run(args, app);
                    Require(first.Code == 0, first.Stderr);
                    var dir = Path.Combine(app, "generated", "cppm");
                    var parent = File.ReadAllText(Path.Combine(dir, "app.cppm"));
                    var child = File.ReadAllText(Path.Combine(dir, "row.cppm"));
                    Require(parent.Contains(".bind_item(") && parent.Contains(".item(") &&
                            parent.Contains("Expression<const lib::Entry &> entry") &&
                            parent.Contains("record_expression<lib::Entry>(entry)") &&
                            parent.Contains(".flex(1.0f)"), parent);
                    Require(child.Contains("import catalog;") && child.Contains("Expression<const lib::Entry &>") &&
                            child.Contains("value.title") && !child.Contains("struct Entry"), child);
                    var original = File.ReadAllText(row);
                    File.WriteAllText(row, original.Replace("import type { Entry", "import { type Entry"));
                    var mixed = await Run(args, app);
                    Require(mixed.Code == 0, mixed.Stderr);
                    File.WriteAllText(row, original.Replace("Entry as", "Other as"));
                    var bad = await Run(args, app);
                    Require(bad.Code != 0 && bad.Stderr.Contains("Other"), bad.Stderr);
                }
                finally { Cleanup(app); }
            });
            await Test("原生属性、类型化工厂与 LazyColumn 直接桥接 C++，CSS 传递依赖使缓存失效", async () =>
            {
                var app = TempDir();
                try
                {
                    WriteFile(app, "src/catalog.cppm", """
                        export module catalog;
                        export namespace lib {
                          struct Entry { std::string itemKey; std::string title; };
                          const yuri::ui::Property<std::vector<Entry>> &entries();
                          yuri::ui::Property<bool> &active();
                          void more();
                          void select(std::string key);
                          yuri::ui::dsl::Create Cover(yuri::ui::Expression<std::string> src, std::function<void()> onClick);
                          yuri::ui::dsl::Create Frame(std::function<void()> onPress, yuri::ui::dsl::Create content);
                        }
                        """);
                    var sheet = WriteFile(app, "src/css/text.css", ".title { font-size: 18px; }");
                    WriteFile(app, "src/shared.css", "@import './css/text.css';");
                    WriteFile(app, "src/row.css", ".row { gap: 2px; } .selected { color: #bb6688; }");
                    WriteFile(app, "src/app.vue", """
                        <script setup lang="ts">
                        import './shared.css'
                        import { entries, Frame, Cover, active, more, select } from '@app/catalog'
                        function flip(): void { active.value = !active.value }
                        </script>
                        <template>
                          <LazyColumn item-height="60" overscan="4" prefetch="12" @reach-end="more()">
                            <HBox v-for="entry in entries" :key="entry.itemKey" class="row" @click="select(entry.itemKey)">
                              <Frame @press="select(entry.itemKey)">
                                <Cover :key="active" :src="entry.itemKey" @click="flip" />
                              </Frame>
                              <Label class="title pointer-events-none" :title="entry.title" :class="{ selected: active }">{{ entry.title }}</Label>
                            </HBox>
                          </LazyColumn>
                        </template>
                        <style scoped src="./row.css" />
                        """);
                    string[] args = ["build", "src/app.vue", "--root", "src"];
                    var first = await Run(args, app);
                    Require(first.Code == 0, first.Stderr);
                    var output = Path.Combine(app, "generated", "cppm", "app.cppm");
                    var code = File.ReadAllText(output);
                    Require(code.Contains("LazyColumn(lib::entries().expression())") && code.Contains("lib::Cover(") && code.Contains("dsl::Keyed(") &&
                        code.Contains("const lib::Entry &") && code.Contains(".itemKey") && code.Contains(".on_reach_end(") &&
                        code.Contains(".overscan(4)") && code.Contains(".prefetch(12)") &&
                        !code.Contains("self->lib::") && code.Contains("HitTestMode::Ignore") && code.Contains(".tooltip(") &&
                        code.Contains("dynamic_value<std::optional<yuri::graphics::Color>>(std::nullopt"), code);
                    var types = File.ReadAllText(Path.Combine(app, "generated", "types", "app-catalog.d.ts"));
                    Require(types.Contains("ReadonlyRef<Array<Entry>>") && types.Contains("onClick?: () => void") &&
                        types.Contains("Ref<boolean>") && types.Contains("default: () => any") &&
                        !types.Contains("content?: () => void"), types);
                    Require(code.Contains("lib::Frame(") && code.Contains("mount_into(slot_parent,"), code);
                    var badSlot = WriteFile(app, "src/bad-slot.vue", """
                        <script setup lang="ts">
                        import { Frame } from '@app/catalog'
                        </script>
                        <template><Frame><HBox/><VBox/></Frame></template>
                        """);
                    var slot = await Run(["check", badSlot], app);
                    Require(slot.Code != 0 && slot.Stderr.Contains("INVALID_NATIVE_SLOT"), slot.Stderr);
                    var irPath = Path.Combine(app, "list.json");
                    var irResult = await Run(["ir", "src/app.vue", "--root", "src", "--out", irPath], app);
                    Require(irResult.Code == 0, irResult.Stderr);
                    var irRoot = JsonNode.Parse(File.ReadAllText(irPath))!["blocks"]!.AsObject().Single().Value!["root"]!;
                    Require(irRoot["list"]!["prefetch"]!.GetValue<int>() == 12 &&
                            irRoot["list"]!["overscan"]!.GetValue<int>() == 4, irRoot.ToJsonString());
                    foreach (string bad in new[] { "-1", "1.5", "2147483648" })
                    {
                        var invalid = WriteFile(app, "src/invalid.vue", $$"""
                            <script setup lang="ts">
                            import { entries, more } from '@app/catalog'
                            </script>
                            <template>
                              <LazyColumn item-height="60" prefetch="{{bad}}" @reach-end="more()">
                                <Label v-for="row in entries" :key="row.itemKey">标题</Label>
                              </LazyColumn>
                            </template>
                            """);
                        var invalidResult = await Run(["check", invalid], app);
                        Require(invalidResult.Code != 0 && invalidResult.Stderr.Contains("prefetch 必须是非负整数常量"), invalidResult.Stderr);
                    }
                    File.WriteAllText(sheet, ".title { font-size: 24px; }");
                    var edited = await Run(args, app);
                    Require(edited.Code == 0 && code != File.ReadAllText(output), edited.Stderr + edited.Stdout);
                    File.WriteAllText(sheet, "@import '../shared.css';");
                    var cycle = await Run(args, app);
                    Require(cycle.Code != 0 && cycle.Stderr.Contains("循环导入") && cycle.Stderr.Contains("text.css"), cycle.Stderr);
                }
                finally { Cleanup(app); }
            });
            await Test("build 使用真实模块名与命名空间，只重建引用已变更签名的视图", async () =>
            {
                var app = TempDir();
                try
                {
                    WriteFile(app, "src/test_export.cppm", "export module test_export; export void test() {}");
                    var helper = WriteFile(app, "src/api.cppm", """
                        export module api;
                        export namespace a { bool send(const std::string &source, int count = 1); }
                        """);
                    WriteFile(app, "src/all.cppm", "export module all; export import api;");
                    WriteFile(app, "src/app.vue", """
                        <script setup lang="ts">
                        import { test } from '@app/test_export'
                        import { send } from '@app/all'
                        function copy(): void { test(); send('ok') }
                        </script>
                        <template><Button @click="copy">Copy</Button></template>
                        """);
                    WriteFile(app, "src/other.vue", "<template><Label>other</Label></template>");
                    string[] args = ["build", "src/app.vue", "src/other.vue", "--root", "src"];
                    var first = await Run(args, app);
                    Require(first.Code == 0, first.Stderr);
                    var source = Path.Combine(app, "generated", "cppm", "app.cppm");
                    var code = File.ReadAllText(source);
                    Require(code.Contains("import test_export;") && code.Contains("::test();") &&
                        code.Contains("import all;") && code.Contains("a::send("), code);
                    Require(File.Exists(Path.Combine(app, "generated", "types", "app-test_export.d.ts")), first.Stdout);
                    var repeat = await Run(args, app);
                    Require(repeat.Code == 0 && repeat.Stdout.Contains("生成 0/2"), repeat.Stderr + repeat.Stdout);
                    File.AppendAllText(helper, "\nexport void unrelated();");
                    var unrelated = await Run(args, app);
                    Require(unrelated.Code == 0 && unrelated.Stdout.Contains("生成 0/2"), unrelated.Stderr + unrelated.Stdout);
                    File.WriteAllText(helper, File.ReadAllText(helper).Replace("namespace a ", "namespace changed "));
                    var modified = await Run(args, app);
                    Require(modified.Code == 0 && modified.Stdout.Contains("生成 1/2") &&
                        File.ReadAllText(source).Contains("changed::send("), modified.Stderr + modified.Stdout);
                    File.WriteAllText(helper, "export module api; export void renamed();");
                    var broken = await Run(args, app);
                    var types = File.ReadAllText(Path.Combine(app, "generated", "types", "app-api.d.ts"));
                    Require(broken.Code != 0 && types.Contains("renamed()") && !types.Contains("send("),
                        "Vue 调用失效时仍应同步类型");
                }
                finally { Cleanup(app); }
            });
            await Test("右键插槽复用行作用域，C++ 与 IR 均将菜单独立于布局", async () =>
            {
                var dir = TempDir();
                try
                {
                    WriteFile(dir, "src/row.vue", """
                        <script setup lang="ts">
                        const props = defineProps<{ id: string }>()
                        const emit = defineEmits<{ play: [id: string], queue: [id: string] }>()
                        </script>
                        <template>
                          <HBox @click="emit('play', props.id)">
                            <Label>{{ props.id }}</Label>
                            <template #contextmenu>
                              <MenuItem @click="emit('queue', props.id)">下一首播放</MenuItem>
                              <MenuSeparator />
                              <MenuItem v-on:click="emit('play', props.id)">播放 {{ props.id }}</MenuItem>
                            </template>
                          </HBox>
                        </template>
                        """);
                    var r = await Run(["build", "src/row.vue", "--root", "src"], dir);
                    Require(r.Code == 0, r.Stderr);
                    string code = File.ReadAllText(Path.Combine(dir, "generated", "cppm", "row.cppm"));
                    Require(code.Split(".context_menu(").Length == 2 && code.Contains("dsl::LazyMenu") &&
                        code.Contains("dsl::MenuItem(\"下一首播放\")") && code.Contains("dsl::MenuSeparator()") &&
                        code.Contains("props_.id.get()") && code.Contains("concat_expression"), code);
                    var irFile = Path.Combine(dir, "row.json");
                    var irRun = await Run(["ir", "src/row.vue", "--root", "src", "--out", irFile], dir);
                    Require(irRun.Code == 0, irRun.Stderr);
                    var block = JsonNode.Parse(File.ReadAllText(irFile))!["blocks"]!.AsObject().Single().Value!;
                    var root = block["root"]!;
                    var menu = root["contextMenu"]!.AsArray();
                    Require(root["children"]!.AsArray().Count == 1 && root["events"]!["click"] != null &&
                        menu.Count == 3 && menu[0]!["staticText"]!.GetValue<string>() == "下一首播放" &&
                        menu[0]!["click"] != null && menu[1]!["separator"]!.GetValue<bool>() &&
                        menu[2]!["expr"] != null, root.ToJsonString());
                    WriteFile(dir, "src/list.vue", """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const rows = ref(['A', 'B'])
                        const active = ref('')
                        function pick(id: string): void { active.value = id }
                        </script>
                        <template>
                          <VBox>
                            <HBox v-for="id in rows" :key="id">
                              <template v-slot:contextmenu>
                                <MenuItem @click="pick(id)">{{ id }}</MenuItem>
                              </template>
                            </HBox>
                          </VBox>
                        </template>
                        """);
                    var rows = await Run(["build", "src/list.vue", "--root", "src"], dir);
                    Require(rows.Code == 0, rows.Stderr);
                    var list = File.ReadAllText(Path.Combine(dir, "generated", "cppm", "list.cppm"));
                    Require(list.Contains("ForEach") && list.Split(".context_menu(").Length == 2, list);
                }
                finally { Cleanup(dir); }
            });
            await Test("菜单插槽拒绝非法位置、条目和无效回调", async () =>
            {
                var dir = TempDir();
                try
                {
                    const string item = "<MenuItem @click=\"pick\">选中</MenuItem>";
                    const string slot = "<template #contextmenu>" + item + "</template>";
                    foreach (string body in new[] {
                        item, "<MenuSeparator />", slot + slot, "<template #contextmenu/>",
                        "<template #other>" + item + "</template>",
                        "<template #contextmenu><Label>错误</Label></template>",
                        "<template #contextmenu><MenuItem>没有动作</MenuItem></template>",
                        "<template #contextmenu><MenuItem @click=\"pick\" /></template>",
                        "<template #contextmenu>" + item + "<MenuSeparator /></template>",
                        "<template #contextmenu><MenuSeparator />" + item + "</template>",
                        "<template #contextmenu><MenuItem @click=\"missing()\">错误</MenuItem></template>"
                    })
                    {
                        var file = WriteFile(dir, "bad.vue",
                            "<script setup lang=\"ts\">\nfunction pick(): void {}\n</script>\n" +
                            $"<template><HBox>{body}</HBox></template>");
                        var r = await Run(["check", file], dir);
                        Require(r.Code != 0 && r.Stderr.Contains("bad.vue:4:"), body + " " + r.Stderr);
                    }
                }
                finally { Cleanup(dir); }
            });
            await Test("build 生成 C++ 模块、IR 和依赖清单，内容未变时保留时间戳", async () =>
            {
                var dir = TempDir();
                try
                {
                    var outDir = Path.Combine(dir, "gen");
                    var r = await Run(["build", "examples/example.vue", "--out", outDir], _fixtureRoot);
                    Require(r.Code == 0, r.Stderr);
                    var example = Path.Combine(outDir, "examples", "example.cppm");
                    var song = Path.Combine(outDir, "examples", "song_item.cppm");
                    Require(File.Exists(example) && File.Exists(song), "缺少生成模块");
                    var text = File.ReadAllText(example);
                    Require(text.StartsWith("// 本文件由 yuc 自动生成，请勿手动修改。") &&
                        text.Contains("请修改源文件 examples/example.vue。"), "缺少视图生成提示或源路径");
                    Require(text.Contains("export module yuri.views.examples.example;"), text);
                    Require(text.Contains("import yuri.views.examples.song_item;"), text);
                    Require(text.Contains("Property<std::vector<Song>> songs_"), text);
                    Require(text.Contains("ForEach"), text);
                    Require(File.ReadAllText(song).Contains("invoke_event"), "song_item 缺少 invoke_event");
                    var first = File.GetLastWriteTimeUtc(example);
                    var r2 = await Run(["build", "examples/example.vue", "--out", outDir], _fixtureRoot);
                    Require(r2.Code == 0, r2.Stderr);
                    Require(File.GetLastWriteTimeUtc(example) == first, "未变化时不应重写文件");

                    var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "manifest.json")))!;
                    Require(manifest["formatVersion"]!.GetValue<int>() == 1, "manifest 版本");
                    Require(manifest["modules"]!.AsArray().Any(m => m?["moduleName"]?.GetValue<string>() == "yuri.views.examples.example"), "manifest 模块名");

                    var depfile = Path.Combine(dir, "example.dep");
                    var r3 = await Run(["build", "examples/example.vue", "--out", outDir, "--depfile", depfile], _fixtureRoot);
                    Require(r3.Code == 0, r3.Stderr);
                    var depText = File.ReadAllText(depfile);
                    Require(depText.Contains("song_item.vue") && depText.Contains("metadata") && depText.Contains("yuri-ui.json"), depText);

                    var irFile = Path.Combine(dir, "ir.json");
                    var irRun = await Run(["ir", "examples/example.vue", "--out", irFile], _fixtureRoot);
                    Require(irRun.Code == 0, irRun.Stderr);
                    var ir = JsonNode.Parse(File.ReadAllText(irFile))!;
                    Require(ir["formatVersion"]!.GetValue<int>() == 1, "IR 版本");
                    Require(ir["root"]!.GetValue<string>() == "examples/example.vue", "IR root");
                    Require(ir["blocks"]!["examples/example.vue"] is not null, "IR block");
                    Require(ir["blocks"]!["examples/song_item.vue"] is not null, "IR child block");
                }
                finally { Cleanup(dir); }
            });
            await Test("IR、生成模块与组件依赖保持一致", async () =>
            {
                var dir = TempDir();
                try
                {
                    var irFile = Path.Combine(dir, "app.ir.json");
                    var irRun = await Run(["ir", "examples/app.vue", "--out", irFile], _fixtureRoot);
                    Require(irRun.Code == 0, irRun.Stderr);
                    var appIr = JsonNode.Parse(File.ReadAllText(irFile))!;
                    Require(appIr["root"]!.GetValue<string>() == "examples/app.vue", "IR root");
                    Require(appIr["blocks"]!["examples/counter.vue"] is not null, "IR 应包含导入的 counter 组件");
                    Require(appIr["blocks"]!["examples/app.vue"]!["root"]!["children"]!.AsArray().Count >= 2, "app 根节点布局");

                    var playerIr = Path.Combine(dir, "player.ir.json");
                    var pRun = await Run(["ir", "test/fixtures/player_view.vue", "--out", playerIr], _fixtureRoot);
                    Require(pRun.Code == 0, pRun.Stderr);
                    var player = JsonNode.Parse(File.ReadAllText(playerIr))!;
                    var playerBlock = player["blocks"]!["test/fixtures/player_view.vue"]!;
                    Require(playerBlock["preview"]!["width"]!.GetValue<int>() == 320, "预览宽度");
                    Require(playerBlock["props"]!.AsArray().Count == 2, "player props");

                    var outDir = Path.Combine(dir, "codegen");
                    var b = await Run(["build", "examples/app.vue", "examples/example.vue", "test/fixtures/player_view.vue", "--out", outDir], _fixtureRoot);
                    Require(b.Code == 0, b.Stderr);
                    foreach (var rel in new[]
                    {
                        "examples/app.cppm", "examples/counter.cppm", "examples/example.cppm",
                        "examples/song_item.cppm", "test/fixtures/player_view.cppm",
                    })
                    {
                        Require(File.Exists(Path.Combine(outDir, rel)), $"缺少生成模块：{rel}");
                    }

                    var appCode = File.ReadAllText(Path.Combine(outDir, "examples/app.cppm"));
                    Require(appCode.Contains("export module yuri.views.examples.app;"), appCode);
                    Require(appCode.Contains("import yuri.views.examples.counter;"), appCode);
                    var playerCode = File.ReadAllText(Path.Combine(outDir, "test/fixtures/player_view.cppm"));
                    Require(playerCode.Contains("invoke_event"), "player_view 缺少 invoke_event");

                    var planOut = Path.Combine(dir, "plan");
                    var planRun = await Run(["plan", "examples/example.vue", "--out", planOut, "--root", Path.Combine(_fixtureRoot, "examples")], _fixtureRoot);
                    Require(planRun.Code == 0, planRun.Stderr);
                    var plan = JsonNode.Parse(planRun.Stdout)!;
                    Require(plan["modules"]!.AsArray().Any(m => m?["id"]?.GetValue<string>() == "example.vue"), planRun.Stdout);
                    Require(plan["modules"]!.AsArray().Any(m =>
                        m?["id"]?.GetValue<string>() == "example.vue" &&
                        m["depends"]!.AsArray().Any(d => d!.GetValue<string>().EndsWith("song_item.vue"))), planRun.Stdout);
                }
                finally { Cleanup(dir); }
            });
            await Test("嵌套 DTO 按字段依赖输出，脚本与模板的浮点取余使用 fmod", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "app.vue", """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const props = defineProps<{ demos: { lines: { text: string }[] }[] }>()
                        const n = ref(-7.5)
                        const op = ref('+')
                        function next(): void {
                          n.value %= 3
                          op.value = op.value === '-' ? '!' : '+'
                        }
                        </script>
                        <template>
                          <VBox>
                            <Button @click="next">{{ op }} {{ n % 2 }}</Button>
                            <VBox v-for="(demo, i) in demos" :key="i">
                              <Label v-for="(line, i) in demo.lines" :key="i">{{ i + 1 }} {{ line.text }}</Label>
                            </VBox>
                          </VBox>
                        </template>
                        """);
                    var r = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(r.Code == 0, r.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    int child = cpp.IndexOf("struct AppDemoLine {", StringComparison.Ordinal);
                    Require(child >= 0 && child < cpp.IndexOf("struct AppDemo {", StringComparison.Ordinal), cpp);
                    Require(cpp.Split("std::fmod(").Length == 3, cpp);
                    Require(cpp.Contains("double i_1) -> double { return i_1; }") && cpp.Contains("((i_1) + (1.0))"), cpp);
                } finally { Cleanup(dir); }
            });
            await Test("列表借用属性，按值捕获用到的行变量，下标与字段在同一次求值中读取", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "app.vue", """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const items = ref([{ id: 1, title: 'A' }, { id: 2, title: 'B' }])
                        const page = ref(0)
                        function select(i: number): void { page.value = i }
                        </script>
                        <template>
                          <VBox>
                            <Button v-for="(item, i) in items" :key="item.id" @click="select(i)">{{ item.title }}</Button>
                            <Label>{{ items[page].title }}</Label>
                            <Label>{{ items[0].title }}</Label>
                          </VBox>
                        </template>
                        """);
                    var r = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(r.Code == 0, r.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    Require(cpp.Contains("ForEach(self->items_)") && cpp.Contains(".key([=]("), cpp);
                    Require(cpp.Contains(".on_click([=]() { self->select(i); })"), cpp);
                    Require(cpp.Split("[static_cast<std::size_t>(right)].title;").Length == 3, cpp);
                    Require(cpp.Contains(".map([right = 0.0]") && cpp.Contains("ui::combine("), cpp);
                } finally { Cleanup(dir); }
            });
            await Test("按钮共享同一类条件并按字段优先级覆盖，纯色叶节点不创建空布局", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "app.vue", """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const selected = ref(false)
                        const alert = ref(false)
                        </script>
                        <template>
                          <VBox>
                            <Button :class="{ active: selected, alert: alert }">按钮</Button>
                            <div class="tile" width="8"/>
                            <div class="tile"><span>内容</span></div>
                          </VBox>
                        </template>
                        <style scoped>
                        .active { background-color: #123456; color: #ffffff; border-radius: 3px; padding: 4px; font-size: 16px; }
                        .alert { color: #ff0000; }
                        .tile { background-color: #123456; }
                        </style>
                        """);
                    var r = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(r.Code == 0, r.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    Require(cpp.Split("bind_button_appearance(").Length == 2, cpp);
                    Require(cpp.Split("selected_.expression()").Length == 2, cpp);
                    Require(cpp.Split("if (active[0])").Length == 6, cpp);
                    int first = cpp.IndexOf("result.foreground = 0xffffffffu", StringComparison.Ordinal);
                    Require(first >= 0 && cpp.IndexOf("if (active[1]) result.foreground = 0xffff0000u", StringComparison.Ordinal) > first, cpp);
                    Require(cpp.Split("dsl::Border()").Length == 3 && cpp.Split("dsl::VBox()").Length == 3, cpp);
                } finally { Cleanup(dir); }
            });
            await Test("只合并相邻且互斥的等值分支，保留重复条件与 else", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "app.vue", """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const page = ref(0)
                        const tab = ref('x')
                        </script>
                        <template>
                          <VBox>
                            <Label v-if="page === 0">零</Label>
                            <Label v-if="1 === page">一</Label>
                            <Label v-if="tab === 'x'">X</Label>
                            <Label v-if="tab === 'y'">Y</Label>
                            <Label v-if="page === 2">二</Label>
                            <Label v-if="page === 2">同时显示</Label>
                            <Label v-if="page === 3">三</Label>
                            <Label v-else>其他</Label>
                            <Label v-if="page === 4">四</Label>
                            <Label>隔开</Label>
                            <Label v-if="page === 5">五</Label>
                          </VBox>
                        </template>
                        """);
                    var r = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(r.Code == 0, r.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    Require(cpp.Split("dsl::Switch(").Length == 3 && cpp.Split("dsl::Case(").Length == 5, cpp);
                    Require(cpp.Split("dsl::When(").Length == 6 && cpp.Contains(".otherwise("), cpp);
                } finally { Cleanup(dir); }
            });
            await Test("静态标签盒样式、同级动态颜色与双向滚动保留到 IR 和 C++", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "app.vue", """
                        <script setup lang="ts">
                        import { ref } from 'yuri-ui'
                        const alert = ref(false)
                        </script>
                        <template>
                          <ScrollArea class="overflow-auto" :reset-key="alert ? 'logs' : 'code'">
                            <span class="chip text-slate-500" :class="{ 'text-rose-500': alert, 'text-emerald-600': !alert }">状态</span>
                            <div class="overflow-x-auto"><Label class="chip">代码</Label></div>
                            <div class="lines"><span>内容</span></div>
                            <Label class="bg-slate-500" :class="{ 'bg-rose-500': alert }">提示</Label>
                          </ScrollArea>
                        </template>
                        <style scoped>
                        .chip { background-color: #eeeeee; padding: 4px; border-radius: 8px; }
                        .lines { overflow-y: scroll; }
                        </style>
                        """);
                    var r = await Run(["build", "app.vue", "--out", "gen"], dir);
                    Require(r.Code == 0, r.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    Require(cpp.Split("style_wrap(").Length == 4 && cpp.Contains("style.padding(") && cpp.Contains("box.set_normal_background(value)"), cpp);
                    Require(cpp.Contains("ScrollAxes::Both") && cpp.Contains("ScrollAxes::Horizontal"), cpp);
                    Require(cpp.Split("dsl::ScrollArea()").Length == 4 && cpp.Contains(".reset_key("), cpp);
                    var ir = await Run(["ir", "app.vue", "--out", "page.json"], dir);
                    Require(ir.Code == 0, ir.Stderr);
                    var root = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "page.json")))!["blocks"]!["app.vue"]!["root"]!;
                    var style = root["children"]![0]!["style"]!;
                    Require(style["base"]!["color"]!.GetValue<uint>() == 0xff64748b, cpp);
                    var rules = style["dynamic"]!["color"]!.AsArray();
                    Require(rules.Count == 2 && rules[0]!["value"]!.GetValue<uint>() == 0xfff43f5e &&
                            rules[1]!["value"]!.GetValue<uint>() == 0xff059669, cpp);
                } finally { Cleanup(dir); }
            });
            await Test("文本资源参与依赖跟踪，分行后可用下标作键，命令带预览动作", async () =>
            {
                var dir = TempDir();
                try {
                    WriteFile(dir, "sample.txt", "x\r\nx\r\n");
                    WriteFile(dir, "app.vue", """
                        <script setup lang="ts">
                        import source from './sample.txt?raw'
                        import { clipboard_set_text } from '@yuri/platform'
                        import { ref } from 'yuri-ui'
                        const code = ref(source)
                        function copy(): void { clipboard_set_text(code.value) }
                        </script>
                        <template>
                          <VBox>
                            <Label v-for="(line, i) in code.split('\n')" :key="i">{{ i + 1 }} {{ line }}</Label>
                            <Button @click="copy">复制</Button>
                          </VBox>
                        </template>
                        """);
                    var r = await Run(["build", "app.vue", "--out", "gen", "--depfile", "app.d"], dir);
                    Require(r.Code == 0, r.Stderr);
                    var cpp = File.ReadAllText(Path.Combine(dir, "gen", "app.cppm"));
                    Require(cpp.Contains("split_text(") && cpp.Contains("x\\nx\\n") &&
                            cpp.Contains("static_cast<void>(yuri::platform::clipboard_set_text") && cpp.Split("double i)").Length == 3, cpp);
                    Require(File.ReadAllText(Path.Combine(dir, "app.d")).Contains("sample.txt"), cpp);
                    var ir = await Run(["ir", "app.vue", "--out", "page.json"], dir);
                    Require(ir.Code == 0, ir.Stderr);
                    var page = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "page.json")))!;
                    Require(page["blocks"]!["app.vue"]!["root"]!["children"]![0]!["list"]!["indexName"]!.GetValue<string>() == "i", cpp);
                    Require(page["previewMetadata"]!["modules"]!["@yuri/platform"]!["exports"]!["clipboard_set_text"]!["preview"]!["actions"]![0]!["type"]!.GetValue<string>() == "copyText", cpp);
                } finally { Cleanup(dir); }
            });
            await Test("纯布局组件可以省略 script 块", async () =>
            {
                var dir = TempDir();
                try
                {
                    var noScript = WriteFile(dir, "layout.vue",
                        "<template>\n  <Label text=\"yuri is yes\" />\n</template>\n");
                    var r = await Run(["check", noScript], dir);
                    Require(r.Code == 0, r.Stderr);
                    var outNoScript = Path.Combine(dir, "out-no-script");
                    var b1 = await Run(["build", noScript, "--out", outNoScript, "--root", dir], dir);
                    Require(b1.Code == 0, b1.Stderr);
                    var code1 = File.ReadAllText(Path.Combine(outNoScript, "layout.cppm"));
                    Require(code1.Contains("yuri::ui::dsl::mount_into"), code1);
                    Require(code1.Contains("yuri::ui::dsl::Label"), code1);

                    var emptyScript = WriteFile(dir, "layout_script.vue",
                        "<template>\n  <Label text=\"yuri is yes\" />\n</template>\n<script setup lang=\"ts\">\n</script>\n");
                    var r2 = await Run(["check", emptyScript], dir);
                    Require(r2.Code == 0, r2.Stderr);
                    var outEmpty = Path.Combine(dir, "out-empty-script");
                    var b2 = await Run(["build", emptyScript, "--out", outEmpty, "--root", dir], dir);
                    Require(b2.Code == 0, b2.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("统一原生样式编译为状态、过渡、关键帧动画与伪元素", async () =>
            {
                var dir = TempDir();
                try
                {
                    var outDir = Path.Combine(dir, "gen");
                    var r = await Run(["build", "test/fixtures/hello_button.vue", "--out", outDir], _fixtureRoot);
                    Require(r.Code == 0, r.Stderr);
                    var code = File.ReadAllText(Path.Combine(outDir, "test", "fixtures", "hello_button.cppm"));
                    Require(code.Contains("yuri::ui::views::style_wrap"), code);
                    Require(code.Contains("yuri::ui::style::build_style"), code);
                    Require(code.Contains("yuri::ui::style::LinearGradient"), code);
                    Require(code.Contains("yuri::ui::style::BoxShadow"), code);
                    Require(code.Contains("style.hover().transform"), code);
                    Require(code.Contains("transition_duration_override(80.0f)"), code);
                    Require(code.Contains("style.before_decoration"), code);
                    Require(code.Contains("style.after_decoration"), code);
                    Require(code.Contains("disable_animation_on_reduced_motion(true)"), code);
                    Require(code.Contains("disable_transition_on_reduced_motion(true)"), code);
                    Require(code.Contains("animation_0.frames.push_back"), code);
                    Require(code.Contains(".bold(true)") && code.Contains(".letter_spacing(1.0f)"), code);
                    Require(code.Contains(".content_align(yuri::ui::layout::Alignment::Center)"), code);
                    Require(code.Contains("halignment(yuri::ui::layout::HorizontalAlignment::Left)"), code);

                    var irFile = Path.Combine(dir, "hello.ir.json");
                    var irRun = await Run(["ir", "test/fixtures/hello_button.vue", "--out", irFile], _fixtureRoot);
                    Require(irRun.Code == 0, irRun.Stderr);
                    var ir = JsonNode.Parse(File.ReadAllText(irFile))!;
                    var root = ir["blocks"]!["test/fixtures/hello_button.vue"]!["root"]!;
                    var style = root["style"]!;
                    Require(style["base"]!["gradient"] is not null, "IR 缺少线性渐变");
                    Require(style["base"]!["boxShadows"] is not null, "IR 缺少阴影");
                    Require(style["states"]!["hover"]!["transform"] is not null, "IR 缺少 hover 变换");
                    Require(style["states"]!["active"]!["transitionDurationMs"] is not null, "IR 缺少 active 过渡时长");
                    Require(style["transitions"]!["transform"] is not null, "IR 缺少过渡定义");
                    Require(style["animations"]!.AsArray().Count == 1, "IR 缺少关键帧动画");
                    Require(style["before"]!["present"]!.GetValue<bool>(), "IR 缺少 ::before");
                    Require(style["after"]!["inheritRadius"]!.GetValue<bool>(), "IR 缺少 ::after 继承圆角");
                }
                finally { Cleanup(dir); }
            });
            await Test("静态表达式在编译期折叠为静态属性", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "static.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst count = ref(0);\n</script>\n" +
                        "<template>\n  <VBox>\n    <Label height=\"68\" :width=\"120\">x</Label>\n    <Button :enabled=\"count > 0\">ok</Button>\n  </VBox>\n</template>\n");
                    var outDir = Path.Combine(dir, "gen");
                    var r = await Run(["build", file, "--out", outDir, "--root", dir], dir);
                    Require(r.Code == 0, r.Stderr);
                    var text = File.ReadAllText(Path.Combine(outDir, "static.cppm"));
                    Require(text.Contains(".height(68.0f)"), text);
                    Require(text.Contains(".width(120.0f)"), text);
                }
                finally { Cleanup(dir); }
            });
            await Test("v-model 为局部组件和 Slider 生成共享同一个 Property 的双向绑定", async () =>
            {
                var dir = TempDir();
                try
                {
                    WriteFile(dir, "child.vue",
                        "<script setup lang=\"ts\">\nconst props = defineProps<{ modelValue: number }>();\nconst emit = defineEmits<{ 'update:modelValue': [number] }>();\n</script>\n" +
                        "<template>\n  <Button @click=\"emit('update:modelValue', 1)\">{{ modelValue }}</Button>\n</template>\n");
                    var file = WriteFile(dir, "parent.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nimport Child from './child.vue';\nconst count = ref(0);\n</script>\n" +
                        "<template>\n  <VBox>\n    <Child v-model=\"count\" />\n    <Slider v-model=\"count\" />\n  </VBox>\n</template>\n");
                    var check = await Run(["check", file], dir);
                    Require(check.Code == 0, check.Stderr);
                    var outDir = Path.Combine(dir, "gen");
                    var built = await Run(["build", file, "--out", outDir, "--root", dir], dir);
                    Require(built.Code == 0, built.Stderr);
                    var code = File.ReadAllText(Path.Combine(outDir, "parent.cppm"));
                    Require(code.Contains(".model_value = yuri::ui::views::value_expression(self->count_.expression())"), code);
                    Require(code.Contains(".update_model_value = [=](double update_modelValue_0)"), code);
                    Require(code.Contains("self->count_.set(static_cast<double>(update_modelValue_0));"), code);
                    Require(System.Text.RegularExpressions.Regex.IsMatch(code, @"yuri::ui::dsl::Slider\([^;]*count_\.expression\(\)"), code);
                    Require(code.Contains("self->count_.set(static_cast<double>(value));"), code);

                    var irFile = Path.Combine(dir, "parent.ir.json");
                    var irRun = await Run(["ir", file, "--out", irFile], dir);
                    Require(irRun.Code == 0, irRun.Stderr);
                    var ir = JsonNode.Parse(File.ReadAllText(irFile))!;
                    var children = ir["blocks"]!["parent.vue"]!["root"]!["children"]!.AsArray();
                    Require(children[0]!["componentEvents"]!["update:modelValue"]!["k"]!.GetValue<string>() == "modelUpdate",
                        children[0]!.ToJsonString());
                    Require(children[1]!["events"]!["changed"]!["k"]!.GetValue<string>() == "modelUpdate",
                        children[1]!.ToJsonString());
                }
                finally { Cleanup(dir); }
            });
            await Test("v-model 支持具名参数并校验目标、prop、事件与重复绑定", async () =>
            {
                var dir = TempDir();
                try
                {
                    WriteFile(dir, "child.vue",
                        "<script setup lang=\"ts\">\nconst props = defineProps<{ checked: boolean }>();\nconst emit = defineEmits<{ 'update:checked': [boolean] }>();\n</script>\n" +
                        "<template>\n  <Button @click=\"emit('update:checked', true)\">切换</Button>\n</template>\n");
                    var named = WriteFile(dir, "named.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nimport Child from './child.vue';\nconst state = ref(false);\n</script>\n" +
                        "<template><Child v-model:checked=\"state\" /></template>\n");
                    var namedCheck = await Run(["check", named], dir);
                    Require(namedCheck.Code == 0, namedCheck.Stderr);
                    var namedOut = Path.Combine(dir, "named-gen");
                    var namedBuild = await Run(["build", named, "--out", namedOut, "--root", dir], dir);
                    Require(namedBuild.Code == 0, namedBuild.Stderr);
                    var namedCode = File.ReadAllText(Path.Combine(namedOut, "named.cppm"));
                    Require(namedCode.Contains(".checked = yuri::ui::views::value_expression(self->state_.expression())"), namedCode);
                    Require(namedCode.Contains(".update_checked = [=](bool update_checked_0)"), namedCode);
                    Require(namedCode.Contains("self->state_.set(static_cast<bool>(update_checked_0));"), namedCode);

                    var ro = WriteFile(dir, "ro.vue",
                        "<script setup lang=\"ts\">\nconst props = defineProps<{ title: string }>();\nconst emit = defineEmits<{ 'update:title': [string] }>();\n</script>\n" +
                        "<template><Slider v-model=\"title\" /></template>\n");
                    var roCheck = await Run(["check", ro], dir);
                    Require(roCheck.Code == 1, "只读 prop 目标应报错");
                    Require(roCheck.Stderr.Contains("只读的，不能作为 v-model 目标"), roCheck.Stderr);

                    WriteFile(dir, "missing_emit.vue",
                        "<script setup lang=\"ts\">\nconst props = defineProps<{ modelValue: number }>();\n</script>\n" +
                        "<template><Button>ok</Button></template>\n");
                    var missingEmit = WriteFile(dir, "missing_emit_parent.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nimport Child from './missing_emit.vue';\nconst count = ref(0);\n</script>\n" +
                        "<template><Child v-model=\"count\" /></template>\n");
                    var missingEmitCheck = await Run(["check", missingEmit], dir);
                    Require(missingEmitCheck.Code == 1, "缺少 update 事件应报错");
                    Require(missingEmitCheck.Stderr.Contains("没有声明事件 \"update:modelValue\""), missingEmitCheck.Stderr);

                    var wrong = WriteFile(dir, "wrong.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nimport Child from './child.vue';\nconst count = ref(0);\n</script>\n" +
                        "<template><VBox><Child v-model=\"count\" /><Button v-model=\"count\" /><Slider v-model.trim=\"count\" /></VBox></template>\n");
                    var wrongCheck = await Run(["check", wrong], dir);
                    Require(wrongCheck.Code == 1, "应为失败");
                    Require(wrongCheck.Stderr.Contains("没有 prop \"modelValue\""), wrongCheck.Stderr);
                    Require(wrongCheck.Stderr.Contains("<Button> 不支持 v-model"), wrongCheck.Stderr);
                    Require(wrongCheck.Stderr.Contains("暂不支持 v-model 修饰符"), wrongCheck.Stderr);

                    var badTarget = WriteFile(dir, "bad_target.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst state = ref({ count: 1 });\n</script>\n" +
                        "<template><Slider v-model=\"state.count\" /></template>\n");
                    var badTargetCheck = await Run(["check", badTarget], dir);
                    Require(badTargetCheck.Code == 1, "字段目标应报错");
                    Require(badTargetCheck.Stderr.Contains("v-model 目标必须是可写的 ref 变量"), badTargetCheck.Stderr);

                    var conflict = WriteFile(dir, "conflict.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst level = ref(0);\n</script>\n" +
                        "<template><Slider v-model=\"level\" :value=\"level\" /></template>\n");
                    var conflictCheck = await Run(["check", conflict], dir);
                    Require(conflictCheck.Code == 1, "重复绑定应报错");
                    Require(conflictCheck.Stderr.Contains("重复绑定"), conflictCheck.Stderr);
                }
                finally { Cleanup(dir); }
            });
            await Test("create 支持本地工作区、默认 libs、third_party、带空格路径与错误拒绝", async () =>
            {
                var dir = TempDir("yuc fixture space ");
                try
                {
                    var fixture = Path.Combine(dir, "framework repo");
                    Directory.CreateDirectory(Path.Combine(fixture, "cmake"));
                    Directory.CreateDirectory(Path.Combine(fixture, "metadata"));
                    File.WriteAllText(Path.Combine(fixture, "cmake", "toolchain.cmake"), "# fixture\n");
                    File.WriteAllText(Path.Combine(fixture, "cmake", "cxx_modules.cmake"), "# fixture\n");
                    File.WriteAllText(Path.Combine(fixture, "cmake", "yuri-ui-views.cmake"), "# fixture\n");
                    File.Copy(Path.Combine(_repoRoot, "metadata", "yuri-ui.json"), Path.Combine(fixture, "metadata", "yuri-ui.json"));
                    Directory.CreateDirectory(Path.Combine(fixture, "types"));
                    File.WriteAllText(Path.Combine(fixture, "types", "yuri-ui.d.ts"), "export interface Ref<T> { value: T }\n", new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(fixture, "web-types.json"), "{}\n", new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(fixture, "tsconfig.json"), "{}\n", new UTF8Encoding(false));
                    WriteFile(fixture, "README.md", "fixture\n");
                    Require(Git(fixture, "init") == 0, "git init 失败");
                    Require(Git(fixture, "add", ".") == 0, "git add 失败");
                    Require(Git(fixture, "commit", "-m", "init") == 0, "git commit 失败");
                    var head = GitOutput(fixture, "rev-parse", "HEAD").Trim();
                    Require(head.Length >= 7, "无法读取 fixture 提交");
                    // 未提交文件也应被本地工作区复制包含
                    File.WriteAllText(Path.Combine(fixture, "uncommitted-marker.txt"), "working tree", new UTF8Encoding(false));

                    var previousRoot = Environment.GetEnvironmentVariable("YURI_UI_ROOT");
                    try {
                        Environment.SetEnvironmentVariable("YURI_UI_ROOT", fixture);
                        var linked = await Run(["create", "shared"], dir);
                        var dependency = Path.Combine(dir, "shared", "libs", "yuri-ui");
                        Require(linked.Code == 0 && linked.Stdout.Contains($"依赖目录：libs/yuri-ui（链接 -> {fixture}）") &&
                            (File.GetAttributes(dependency) & FileAttributes.ReparsePoint) != 0 &&
                            File.ReadAllText(Path.Combine(dependency, "uncommitted-marker.txt")) == "working tree",
                            linked.Stdout + linked.Stderr);
                        Environment.SetEnvironmentVariable("YURI_UI_ROOT", Path.Combine(dir, "missing"));
                        var invalid = await Run(["create", "missing_sdk"], dir);
                        Require(invalid.Code == 1 && invalid.Stderr.Contains("YURI_UI_ROOT") &&
                            !Directory.Exists(Path.Combine(dir, "missing_sdk")), invalid.Stderr);
                        var overridden = await Run(["create", "custom", "--repo", fixture, "--ref", head], dir);
                        Require(overridden.Code == 0 && !File.Exists(Path.Combine(dir, "custom", "libs", "yuri-ui",
                            "uncommitted-marker.txt")), overridden.Stderr);
                    } finally {
                        Environment.SetEnvironmentVariable("YURI_UI_ROOT", previousRoot);
                    }

                    var project = Path.Combine(dir, "third party project");
                    var r = await Run(["create", "radio", "--output", project, "--libs-dir", "third_party", "--repo", fixture], dir);
                    Require(r.Code == 0, r.Stdout + r.Stderr);
                    const string configure = "  cmake -S . -B build -G Ninja";
                    string quotedProject = OperatingSystem.IsWindows() ? $"\"{project}\"" : $"'{project}'";
                    Require(r.Stdout.Contains($"  cd {quotedProject}{Environment.NewLine}{configure}"), r.Stdout);
                    const string previewBuild = "cmake --build build --target yuri-ui-preview";
                    Require(!r.Stdout.Contains(previewBuild) && r.Stdout.Contains("PATH"), r.Stdout);
                    Require(File.Exists(Path.Combine(project, "CMakeLists.txt")), "缺少 CMakeLists.txt");
                    Require(File.Exists(Path.Combine(project, "src", "app.vue")), "缺少 src/app.vue");
                    Require(!File.Exists(Path.Combine(project, "src", "main.cpp")), "新项目应由 app.vue 生成入口");
                    Require(File.Exists(Path.Combine(project, "tsconfig.json")), "缺少 tsconfig.json");
                    Require(File.Exists(Path.Combine(project, "package.json")), "缺少 package.json");
                    Require(!File.Exists(Path.Combine(project, "generated", "types", "yuri-ui.d.ts")), "yuri-ui.d.ts 不应生成到 generated 目录");
                    Require(File.Exists(Path.Combine(project, "third_party", "yuri-ui", "types", "yuri-ui.d.ts")), "缺少依赖目录中的类型声明");
                    var projectTsconfig = File.ReadAllText(Path.Combine(project, "tsconfig.json"));
                    Require(projectTsconfig.Contains("extends") && projectTsconfig.Contains("third_party/yuri-ui/tsconfig.json"), projectTsconfig);
                    var projectPackage = JsonNode.Parse(File.ReadAllText(Path.Combine(project, "package.json")))!;
                    Require(projectPackage["web-types"]!.GetValue<string>() == "./third_party/yuri-ui/web-types.json", projectPackage.ToJsonString());
                    var cmake = File.ReadAllText(Path.Combine(project, "CMakeLists.txt"));
                    Require(cmake.Contains("yuri_add_views(radio\n  MAIN\n") && !cmake.Contains("src/main.cpp"), cmake);
                    Require(cmake.Contains("third_party/yuri-ui") && !cmake.Contains("libs/yuri-ui"), cmake);
                    Require(cmake.Contains("include(\"${YURI_SOURCE_DIR}/cmake/yuri-ui-views.cmake\")"), cmake);
                    Require(cmake.Contains("EXISTS \"${YURI_SOURCE_DIR}/preview/CMakeLists.txt\""), cmake);
                    Require(cmake.Contains("add_subdirectory(\"${YURI_SOURCE_DIR}/preview\" preview EXCLUDE_FROM_ALL)"), cmake);
                    Require(cmake.Contains("cmake_diagnostic(SET CMD_EXPERIMENTAL IGNORE)"), cmake);
                    int projectIndex = cmake.IndexOf("\n\nproject(", StringComparison.Ordinal);
                    Require(projectIndex >= 0, cmake);
                    var beforeProject = cmake[..projectIndex];
                    Require(beforeProject.Contains("GENERATOR_IS_MULTI_CONFIG") &&
                            beforeProject.Contains("if(NOT CMAKE_CONFIGURATION_TYPES AND NOT CMAKE_BUILD_TYPE)") &&
                            beforeProject.Contains("set(CMAKE_BUILD_TYPE Release CACHE STRING \"Build type\" FORCE)"),
                        "单配置生成器未指定构建类型时应在 project() 前默认使用 Release");
                    Require(!cmake.Contains("OUTPUT_DIRECTORY"), "默认应生成到源码目录的 generated/，不应覆盖到构建目录");
                    var gitignore = File.ReadAllText(Path.Combine(project, ".gitignore"));
                    Require(gitignore.Contains("generated/"), gitignore);
                    Require(!File.Exists(Path.Combine(project, "yuc.json")), "不应生成 yuc.json");
                    Require(File.Exists(Path.Combine(project, "third_party", "yuri-ui", "metadata", "yuri-ui.json")), "缺少框架源码克隆");
                    Require(File.Exists(Path.Combine(project, "third_party", "yuri-ui", "uncommitted-marker.txt")), "本地工作区未提交修改未被复制");
                    Require(
                        (File.GetAttributes(Path.Combine(project, "third_party", "yuri-ui")) & FileAttributes.ReparsePoint) != 0,
                        "本地框架默认应创建目录链接而不是复制");
                    // 链接与本地框架工作区同步
                    var linkedMarker = Path.Combine(project, "third_party", "yuri-ui", "uncommitted-marker.txt");
                    File.WriteAllText(Path.Combine(fixture, "uncommitted-marker.txt"), "updated", new UTF8Encoding(false));
                    Require(File.ReadAllText(linkedMarker) == "updated", "目录链接应反映本地框架修改");

                    // --copy 显式复制工作区
                    WriteFile(fixture, "preview/CMakeLists.txt", "add_executable(yuri-ui-preview)\n");
                    var copyProject = Path.Combine(dir, "copied");
                    var copyRun = await Run(["create", "copied", "--repo", fixture, "--copy"], dir);
                    Require(copyRun.Code == 0, copyRun.Stdout + copyRun.Stderr);
                    Require(copyRun.Stdout.Contains($"  cd copied{Environment.NewLine}{configure}"), copyRun.Stdout);
                    int buildIndex = copyRun.Stdout.IndexOf(previewBuild, StringComparison.Ordinal);
                    Require(buildIndex >= 0 && buildIndex < copyRun.Stdout.IndexOf("yuc watch src/app.vue --preview", StringComparison.Ordinal), copyRun.Stdout);
                    Require(
                        (File.GetAttributes(Path.Combine(copyProject, "libs", "yuri-ui")) & FileAttributes.ReparsePoint) == 0,
                        "--copy 应复制目录而不是创建链接");
                    Require(
                        File.ReadAllText(Path.Combine(copyProject, "libs", "yuri-ui", "uncommitted-marker.txt")) == "updated",
                        "复制应包含创建时的本地工作区内容");
                    File.WriteAllText(Path.Combine(fixture, "uncommitted-marker.txt"), "working tree", new UTF8Encoding(false));
                    Require(
                        File.ReadAllText(Path.Combine(copyProject, "libs", "yuri-ui", "uncommitted-marker.txt")) == "updated",
                        "复制后的依赖不应随后续工作区修改变化");
                    File.WriteAllText(Path.Combine(fixture, "uncommitted-marker.txt"), "updated", new UTF8Encoding(false));
                    // 在项目内 check / types 能从 CMakeLists.txt 与依赖目录自动发现元数据，不依赖环境变量
                    var previousMetadataEnv = Environment.GetEnvironmentVariable("YUC_METADATA");
                    Environment.SetEnvironmentVariable("YUC_METADATA", null);
                    try {
                        var check = await Run(["check", "src/app.vue"], project);
                        Require(check.Code == 0, check.Stderr);
                        var entry = await Run(["build", "src/app.vue", "--root", "src"], project);
                        Require(entry.Code == 0, entry.Stderr);
                        var main = File.ReadAllText(Path.Combine(project, "generated", "cppm", "main.cpp"));
                        Require(main.Contains("window(720, 480, \"radio\")") && main.Contains("import yuri.views.app;"), main);
                        // 用户编辑的 tsconfig 在 types 后保留并提示差异
                        var tsconfig = Path.Combine(project, "tsconfig.json");
                        File.WriteAllText(tsconfig,
                            "{\n  \"compilerOptions\": { \"strict\": true, \"paths\": { \"yuri-ui\": [\"./custom/yuri-ui.d.ts\"] } }\n}\n");
                        var typesRun = await Run(["types", "--out", "generated/types"], project);
                        Require(typesRun.Code == 0, typesRun.Stderr);
                        Require(File.ReadAllText(tsconfig).Contains("./custom/yuri-ui.d.ts"), "用户 tsconfig 不应被覆盖");
                        Require(typesRun.Stderr.Contains("tsconfig.json"), typesRun.Stderr);
                        Require(!File.Exists(Path.Combine(project, "generated", "types", "yuri-ui.d.ts")),
                            "项目中不应重新生成 yuri-ui.d.ts");
                    } finally {
                        Environment.SetEnvironmentVariable("YUC_METADATA", previousMetadataEnv);
                    }

                    // 非空目录拒绝覆盖并保留文件
                    var nonEmpty = Path.Combine(dir, "existing");
                    Directory.CreateDirectory(nonEmpty);
                    File.WriteAllText(Path.Combine(nonEmpty, "keep.txt"), "keep");
                    var refuse = await Run(["create", "bad", "--output", nonEmpty, "--repo", fixture], dir);
                    Require(refuse.Code == 1 && File.ReadAllText(Path.Combine(nonEmpty, "keep.txt")) == "keep", refuse.Stderr);
                    // 无效 ref 保留空目录
                    var badRefDir = Path.Combine(dir, "bad-ref");
                    Directory.CreateDirectory(badRefDir);
                    var badRef = await Run(["create", "bad", "--output", badRefDir, "--repo", fixture, "--ref", "no-such-ref-xyz"], dir);
                    Require(badRef.Code == 1, "无效 ref 应失败");
                    Require(!Directory.EnumerateFileSystemEntries(badRefDir).Any(), "失败时不应留下文件");
                    // 依赖目录写到项目外拒绝
                    var outside = await Run(["create", "bad", "--output", Path.Combine(dir, "outside"), "--libs-dir", "../escape", "--repo", fixture], dir);
                    Require(outside.Code == 1, "项目外依赖路径应拒绝");
                    // 默认 libs 目录
                    var defaultProj = Path.Combine(dir, "music_demo");
                    var defRun = await Run(["new", "project", "music_demo", "--output", defaultProj, "--repo", fixture], dir);
                    Require(defRun.Code == 0, defRun.Stdout + defRun.Stderr);
                    var defCmake = File.ReadAllText(Path.Combine(defaultProj, "CMakeLists.txt"));
                    Require(defCmake.Contains("libs/yuri-ui"), defCmake);
                    Require(File.Exists(Path.Combine(defaultProj, "libs", "yuri-ui", "cmake", "toolchain.cmake")), "默认依赖目录");
                }
                finally { Cleanup(dir); }
            });
            await Test("h1-h6 映射为带字重预设的 Label 角色", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "headings.vue",
                        "<script setup lang=\"ts\">\n</script>\n<template>\n  <VBox>\n    <h1>一级</h1>\n    <h2 color=\"#112233\">二级</h2>\n" +
                        "    <h3>三级</h3>\n    <h4>四级</h4>\n    <h5>五级</h5>\n    <h6>六级</h6>\n  </VBox>\n</template>\n");
                    var checkResult = await Run(["check", file], dir);
                    Require(checkResult.Code == 0, checkResult.Stderr);
                    var outDir = Path.Combine(dir, "gen");
                    var built = await Run(["build", file, "--out", outDir, "--root", dir], dir);
                    Require(built.Code == 0, built.Stderr);
                    var code = File.ReadAllText(Path.Combine(outDir, "headings.cppm"));
                    for (int i = 1; i <= 6; i++)
                    {
                        Require(code.Contains($"yuri::ui::components::LabelRole::Heading{i}"), code);
                    }
                    Require(code.Contains(".color(0xff112233u)"), code);
                    var irFile = Path.Combine(dir, "headings.ir.json");
                    var irRun = await Run(["ir", file, "--out", irFile], dir);
                    Require(irRun.Code == 0, irRun.Stderr);
                    var ir = JsonNode.Parse(File.ReadAllText(irFile))!;
                    var children = ir["blocks"]!["headings.vue"]!["root"]!["children"]!.AsArray();
                    Require(children.Count == 6, "应有六个标题节点");
                    for (int i = 1; i <= 6; i++)
                    {
                        Require(
                            children[i - 1]!["attrs"]!["role"]!["static"]!.GetValue<string>() == $"Heading{i}",
                            "标题默认角色错误"
                        );
                    }
                    // 显式 role 覆盖标题预设
                    var custom = WriteFile(dir, "custom.vue",
                        "<script setup lang=\"ts\">\n</script>\n<template><h1 role=\"Title\">标题</h1></template>\n");
                    var customOut = Path.Combine(dir, "gen2");
                    var customBuild = await Run(["build", custom, "--out", customOut, "--root", dir], dir);
                    Require(customBuild.Code == 0, customBuild.Stderr);
                    var customCode = File.ReadAllText(Path.Combine(customOut, "custom.cppm"));
                    Require(customCode.Contains("LabelRole::Title") && !customCode.Contains("Heading1"), customCode);
                }
                finally { Cleanup(dir); }
            });
            await Test("模板与样式边界诊断", async () =>
            {
                var dir = TempDir();
                try
                {
                    var file = WriteFile(dir, "edges.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst show = ref(true);\nconst mode = ref(1);\nfunction noop(): void {}\n</script>\n" +
                        "<template>\n  <VBox>\n    <Label v-if=\"show\">一</Label>\n    <Label v-else-if=\"show\">二</Label>\n    <Label v-else>三</Label>\n" +
                        "    <Button @click=\"noop\" @dblclick=\"noop\">按钮</Button>\n    <Label class=\"justify-between\">x</Label>\n  </VBox>\n</template>\n" +
                        "<style scoped>\n@media (min-width: 100px) { .x { color: #fff; } }\n</style>\n");
                    var r = await Run(["check", file], dir);
                    Require(r.Code == 1, "应为失败");
                    Require(r.Stderr.Contains("暂不支持事件修饰符") == false, r.Stderr);
                    Require(r.Stderr.Contains("暂不支持 CSS at-rule"), r.Stderr);
                    Require(r.Stderr.Contains("不支持事件 @dblclick") || r.Stderr.Contains("没有声明事件") == false, r.Stderr);
                    var css = WriteFile(dir, "css.vue",
                        "<script setup lang=\"ts\">\nimport { ref } from 'yuri-ui';\nconst current = ref(false);\nfunction toggle(): void { current.value = !current.value; }\n</script>\n" +
                        "<template>\n  <VBox class=\"p-2 px-4\"><Label :class=\"{ current }\">x</Label><Button @click=\"toggle\">切换</Button></VBox>\n</template>\n" +
                        "<style scoped>\n.current { color: #e85579; }\n</style>\n");
                    var ok = await Run(["check", css], dir);
                    Require(ok.Code == 0, ok.Stderr);
                }
                finally { Cleanup(dir); }
            });
        }

        private const string ShorthandCounter = """
<script setup lang="ts">
import { ref } from 'yuri-ui';
const count = ref(0);
function add(): void {
  count++;
}
function dec(): void {
  count--;
}
function reset(): void {
  count = 0;
}
</script>
<template>
  <VBox class="gap-3 p-4">
    <Label>{{ count }}</Label>
    <Button @click="add">加</Button>
    <Button @click="dec">减</Button>
    <Button :enabled="count > 0" @click="reset">重置</Button>
  </VBox>
</template>
""";

        private const string ExplicitCounter = """
<script setup lang="ts">
import { ref } from 'yuri-ui';
const count = ref(0);
function add(): void {
  count.value++;
}
function dec(): void {
  count.value--;
}
function reset(): void {
  count.value = 0;
}
</script>
<template>
  <VBox class="gap-3 p-4">
    <Label>{{ count }}</Label>
    <Button @click="add">加</Button>
    <Button @click="dec">减</Button>
    <Button :enabled="count > 0" @click="reset">重置</Button>
  </VBox>
</template>
""";

        private static async Task Test(string name, Func<Task> body)
        {
            try
            {
                await body();
                _passed++;
                Console.WriteLine($"✔ {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"✘ {name}\n  {ex.Message}");
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static bool IsFrameworkRoot(string dir)
        {
            return File.Exists(Path.Combine(dir, "metadata", "yuri-ui.json")) &&
                   File.Exists(Path.Combine(dir, "cmake", "yuri-ui-views.cmake"));
        }

        private static string FindRepoRoot()
        {
            var env = Environment.GetEnvironmentVariable("YURI_UI_ROOT") ??
                      Environment.GetEnvironmentVariable("PIXEL_JOURNEY_ROOT");
            if (!string.IsNullOrEmpty(env) && IsFrameworkRoot(env)) return Path.GetFullPath(env);
            foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                var dir = new DirectoryInfo(start);
                while (dir is not null)
                {
                    if (IsFrameworkRoot(dir.FullName)) {
                        return dir.FullName;
                    }
                    foreach (var name in new[] { "yuri-ui", "pixel-journey" }) {
                        var sibling = Path.Combine(dir.FullName, name);
                        if (IsFrameworkRoot(sibling)) return sibling;
                    }
                    dir = dir.Parent;
                }
            }
            throw new Exception("找不到 yuri-ui 框架根目录，可设置 YURI_UI_ROOT");
        }

        private static string FindYucRoot()
        {
            foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                var dir = new DirectoryInfo(start);
                while (dir is not null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "tests", "fixtures", "examples", "app.vue")) &&
                        File.Exists(Path.Combine(dir.FullName, "Yuc.csproj")))
                    {
                        return dir.FullName;
                    }
                    dir = dir.Parent;
                }
            }
            throw new Exception("找不到 yuc 仓库根目录");
        }

        private static string TempDir(string prefix = "yuc-cs-test-")
        {
            var dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void Cleanup(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    Directory.Delete(dir, true);
                }
            }
            catch
            {
                // 忽略清理失败
            }
        }

        private static string WriteFile(string dir, string relative, string content)
        {
            var file = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.WriteAllText(file, content, new UTF8Encoding(false));
            return file;
        }

        private static async Task<(int Code, string Stdout, string Stderr)> Run(string[] args, string cwd)
        {
            var previous = Environment.CurrentDirectory;
            Environment.CurrentDirectory = cwd;
            var outWriter = new StringWriter();
            var errWriter = new StringWriter();
            try
            {
                int code = await Cli.RunAsync(args, outWriter, errWriter);
                return (code, outWriter.ToString(), errWriter.ToString());
            }
            finally
            {
                Environment.CurrentDirectory = previous;
            }
        }

        private static int Git(string cwd, params string[] args)
        {
            return RunGit(cwd, args).Code;
        }

        private static string GitOutput(string cwd, params string[] args)
        {
            return RunGit(cwd, args).Stdout;
        }

        private static (int Code, string Stdout, string Stderr) RunGit(string cwd, string[] args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("user.name=YucTest");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("user.email=yuc@test");
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)!;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, stdout, stderr);
        }

        private static void AssertJsonMatchesBaseline(JsonNode expected, JsonNode actual, string repoRoot, string label)
        {
            var normalizedActual = NormalizeIrPaths(actual, repoRoot);
            var detail = NodesEqual(expected, normalizedActual);
            if (detail is not null)
            {
                throw new Exception($"{label} 与基线不一致：{detail}");
            }
        }

        private static string? NodesEqual(JsonNode? a, JsonNode? b, string path = "$")
        {
            if (a is null && b is null) return null;
            if (a is null || b is null) return $"{path} 一侧为空";
            if (a is JsonObject ao && b is JsonObject bo)
            {
                if (ao.Count != bo.Count) return $"{path} 字段数量不同";
                foreach (var (key, av) in ao)
                {
                    if (!bo.TryGetPropertyValue(key, out var bv)) return $"{path}.{key} 缺失";
                    var inner = NodesEqual(av, bv, path + "." + key);
                    if (inner is not null) return inner;
                }
                return null;
            }
            if (a is JsonArray aa && b is JsonArray ba)
            {
                if (aa.Count != ba.Count) return $"{path} 数组长度不同";
                for (int i = 0; i < aa.Count; i++)
                {
                    var inner = NodesEqual(aa[i], ba[i], $"{path}[{i}]");
                    if (inner is not null) return inner;
                }
                return null;
            }
            if (a is JsonValue av2 && b is JsonValue bv2)
            {
                if (av2.TryGetValue<string>(out var sa) && bv2.TryGetValue<string>(out var sb))
                {
                    return sa == sb ? null : $"{path} 值不同：{sa} != {sb}";
                }
                if (av2.TryGetValue<bool>(out var ba2) && bv2.TryGetValue<bool>(out var bb2))
                {
                    return ba2 == bb2 ? null : $"{path} 值不同";
                }
                if (av2.TryGetValue<double>(out var da) && bv2.TryGetValue<double>(out var db))
                {
                    return da == db ? null : $"{path} 值不同：{da} != {db}";
                }
                return a.ToJsonString() == b.ToJsonString() ? null : $"{path} 值不同";
            }
            return $"{path} 类型不同";
        }

        private static JsonNode NormalizeIrPaths(JsonNode node, string repoRoot)
        {
            if (node is JsonObject obj)
            {
                var copy = new JsonObject();
                foreach (var (key, value) in obj)
                {
                    if (value is JsonValue jsonValue && (key == "file" || key == "sourceFile") &&
                        jsonValue.TryGetValue<string>(out var text))
                    {
                        var normalized = Path.IsPathRooted(text) ? Path.GetRelativePath(repoRoot, text).Replace('\\', '/') : text;
                        copy[key] = normalized;
                    }
                    else
                    {
                        copy[key] = value is null ? null : NormalizeIrPaths(value, repoRoot);
                    }
                }
                return copy;
            }
            if (node is JsonArray array)
            {
                var copy = new JsonArray();
                foreach (var item in array) copy.Add(item is null ? null : NormalizeIrPaths(item, repoRoot));
                return copy;
            }
            return node.DeepClone();
        }
    }
}
