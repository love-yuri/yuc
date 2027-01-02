using System.Text;
using Yuc.Ir;
using Yuc.Semantics;

namespace Yuc.CodeGen;

/** 仅显式传入的 app.vue 提供进程入口，子组件和预览仍然只生成视图。 */
internal sealed class MainGenerator(IrBlock entry, string directory) {
    public string Output { get; } = Path.Combine(directory, "main.cpp");

    public static MainGenerator? Resolve(ParsedArgs args, Compiler compiler, string directory)
    {
        if (args.Flags.Contains("no-main") || args.Flags.Contains("single")) {
            return null;
        }

        var entries = args.Positional.Where(Compiler.IsAppFile)
            .Select(compiler.GetBlock).OfType<IrBlock>().Distinct().ToList();
        return entries.Count switch {
            0 => null,
            1 => new MainGenerator(entries[0], directory),
            _ => throw new InvalidOperationException("一次构建只能指定一个 app.vue 入口，可用 --no-main 仅生成组件")
        };
    }

    public void Write()
    {
        // --out 可能指向现有源码目录，保留用户手写的入口。
        if (File.Exists(Output) && File.ReadLines(Output).FirstOrDefault() != CppGenerator.GeneratedHeader) {
            throw new InvalidOperationException($"拒绝覆盖已有入口 {Output}，请更换 --out 或使用 --no-main");
        }

        Cli.WriteIfChanged(Output, Generate());
    }

    private string Generate()
    {
        var app = entry.App ?? new AppOptions();
        var modules = new List<string> { "yuri.application" };
        if (app.Services.Count > 0) {
            modules.Add("yuri.core");
        }

        if (app.Window is null) {
            modules.Add("yuri.ui");
            modules.Add(entry.ModuleName);
        }

        modules.AddRange(app.NativeTypes().Select(item => item.Module));
        var cpp = new StringBuilder().AppendLine(CppGenerator.GeneratedHeader)
            .AppendLine($"// 请修改源文件 {entry.Id.ReplaceLineEndings(" ")}。")
            .AppendLine();
        foreach (string module in modules.Distinct()) {
            cpp.AppendLine($"import {module};");
        }

        cpp.AppendLine()
            .AppendLine("/** 创建主窗口并运行应用事件循环。 */")
            .AppendLine("int main() {")
            .AppendLine("  yuri::Application::create([](const yuri::Application &app) {");
        foreach (var service in app.Services) {
            cpp.AppendLine($"    yuri::injector->add_singleton(new {service.Type}());");
        }

        string indent = "    ";
        if (app.Services.Count > 0) {
            // 窗口和绑定析构后才能移除它们引用的服务。
            cpp.AppendLine("    {");
            indent += "  ";
        }

        if (app.Window is { } window) {
            // 自定义窗口负责挂载根组件，避免生成第二棵视图树。
            cpp.AppendLine($"{indent}{window.Type} window;");
        } else {
            string title = CppGenerator.CppString(app.Title ?? entry.ClassName);
            cpp.AppendLine($"{indent}yuri::ui::Window window({app.Width ?? 720}, {app.Height ?? 480}, {title});")
                .AppendLine($"{indent}window.content().set_layout(new yuri::ui::layout::LayersLayout());")
                .AppendLine($"{indent}yuri::ui::dsl::mount_into(window.content(), {entry.Namespace}::create_app());");
        }

        cpp.AppendLine($"{indent}window.show();")
            .AppendLine($"{indent}app.run();");
        if (app.Services.Count > 0) {
            cpp.AppendLine("    }");
            foreach (var service in app.Services.AsEnumerable().Reverse()) {
                cpp.AppendLine($"    yuri::injector->remove_service<{service.Type}>();");
            }
        }

        return cpp.AppendLine("  });").AppendLine("  return 0;").AppendLine("}").ToString();
    }
}
