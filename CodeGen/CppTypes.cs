using System.Text;
using Yuc.Parsing;
using Yuc.Ir;

namespace Yuc.CodeGen;

internal sealed class CppTypes {
    public const string Header = "// 本文件由 yuc 从 C++ 模块自动生成，请勿手动修改。";
    private readonly Dictionary<string, NativeModule> _owners;
    private readonly Dictionary<string, string?> _types = new();
    private readonly Dictionary<string, string?> _aliases = new();
    private readonly string _symbols;
    private static readonly HashSet<string> Reserved = new(
        "break case catch class const continue debugger default delete do else enum export extends false finally for function if import in instanceof new null return super switch this throw true try typeof var void while with yield implements interface let package private protected public static await arguments eval".Split(' ')
    );

    public CppTypes(IEnumerable<NativeModule> modules)
    {
        _owners = modules.GroupBy(m => m.Module).ToDictionary(g => g.Key, g => g.First());
        foreach (var mod in modules) {
            foreach (var item in mod.Items.Where(d => d.Kind != "function")) {
                foreach (string key in new[] { item.Name, item.Namespace + "::" + item.Name }) {
                    if (_types.TryGetValue(key, out var owner) && owner != mod.Name) _types[key] = null;
                    else _types[key] = mod.Name;
                    if (item.Kind == "alias") _aliases[key] = Primitive(item.Type);
                }
            }
        }

        _symbols = NativeProject.Hash(string.Join("\n", _types.OrderBy(t => t.Key, StringComparer.Ordinal)) +
            string.Join("\n", _owners.Keys.Order(StringComparer.Ordinal)));
    }

    private readonly Dictionary<string, List<CppDecl>> _visible = new();

    // export import 会继续转发下级聚合模块的导出，优先保留本模块的同名声明。
    public List<CppDecl> Visible(NativeModule module)
    {
        if (_visible.TryGetValue(module.Name, out var cached)) return cached;
        var items = _visible[module.Name] = new List<CppDecl>(module.Items);
        var names = items.Select(i => i.Name).ToHashSet();
        foreach (string imported in module.Reexports.Distinct()) {
            if (!_owners.TryGetValue(imported, out var dep) || dep == module) continue;
            foreach (var group in Visible(dep).GroupBy(i => i.Name)) {
                if (names.Add(group.Key)) items.AddRange(group);
            }
        }
        return items;
    }

    public string Fingerprint(NativeModule module, ExportCache cache)
    {
        var imported = module.Reexports.Where(_owners.ContainsKey)
            .SelectMany(name => Visible(_owners[name]).Select(d => name + ":" + d.Name));
        return NativeProject.Hash(cache.Version + _symbols + string.Join("\n", imported) + string.Join("\n", module.Sources.Select(path =>
            $"{path}:{cache.Files[path].Time}:{cache.Files[path].Length}")));
    }

    public static string? Primitive(string type)
    {
        string value = type.StartsWith("std::", StringComparison.Ordinal) ? type[5..] : type;
        return value switch {
            "void" => "void",
            "bool" => "boolean",
            "string" or "string_view" or "u8string" or "u8string_view" or "wstring" or "wstring_view" or "char*" => "string",
            "char" or "signedchar" or "unsignedchar" or "signed" or "unsigned" or "short" or "unsignedshort" or
                "int" or "unsignedint" or "long" or "unsignedlong" or "longlong" or "unsignedlonglong" or
                "float" or "double" or "longdouble" or "size_t" or "ptrdiff_t" or "intptr_t" or "uintptr_t" or
                "int8_t" or "uint8_t" or "int16_t" or "uint16_t" or "int32_t" or "uint32_t" or
                "int64_t" or "uint64_t" => "number",
            _ => null
        };
    }

    public string? ScriptType(string type)
    {
        if (Primitive(type) is { } simple) return simple;
        if (!_types.ContainsKey(type)) type = type.Split("::").Last();
        return _types.GetValueOrDefault(type) is not null ? _aliases.GetValueOrDefault(type) : null;
    }

    // .vue 中直接导入返回 Property<T>& 的零参函数，向脚本暴露 Ref<T>，
    // 模板继续借用原属性的 expression，尤其避免复制列表或重复订阅。
    private static string? Inner(string type, string wrapper)
    {
        int angle = type.IndexOf('<');
        return angle > 0 && type.EndsWith('>') && type[..angle].Split("::").Last() == wrapper
            ? type[(angle + 1)..^1] : null;
    }

    public TsType? StateValue(NativeModule mod, string type)
    {
        if (Primitive(type) is "number" or "string" or "boolean") {
            return Semantics.TypeOps.MetadataType(Primitive(type)!);
        }
        if (Inner(type, "vector") is { } item && StateValue(mod, item) is { } element) {
            return TsType.ArrayOf(element);
        }

        var matches = Visible(mod).Where(d => d.Kind is "class" or "struct" &&
            (d.Name == type || d.Namespace + "::" + d.Name == type)).ToArray();
        if (matches.Select(m => m.Namespace).Distinct().Count() != 1) return null;
        var decl = matches.MaxBy(m => m.Members.Count)!;
        var fields = new Dictionary<string, TsType>();
        foreach (var field in decl.Members.Where(m => m.Kind == "field" && !m.Static)) {
            if (Primitive(field.Type) is "number" or "string" or "boolean") {
                fields[field.Name] = Semantics.TypeOps.MetadataType(Primitive(field.Type)!);
            }
        }
        if (fields.Count == 0) return null;
        return new TsType { Kind = TypeKind.Object, Fields = fields, Source = "cpp", NativeModule = mod.Name,
            Name = decl.Namespace + "::" + decl.Name };
    }

    public TsType? State(NativeModule mod, CppDecl fn)
    {
        if (fn.Reference && fn.Args.Count == 0 && Inner(fn.Type, "Property") is { } type) {
            return StateValue(mod, type);
        }
        return null;
    }

    // PascalCase 的 Create 工厂可作为原生组件使用。输入为 Expression<T>，
    // 末尾的 onXxx 回调对应 @xxx，保持 C++ 形参顺序。
    public static ComponentRefInfo? Factory(NativeModule mod, CppDecl fn)
    {
        if (fn.Type is not ("yuri::ui::dsl::Create" or "ui::dsl::Create" or "dsl::Create") ||
            fn.Name.Length == 0 || !char.IsUpper(fn.Name[0])) return null;
        var info = new ComponentRefInfo { NativeModule = mod.Name, ModuleName = mod.Module,
            ClassName = fn.Name, Namespace = fn.Namespace, Factory = fn.Namespace + "::" + fn.Name };
        foreach (var arg in fn.Args) {
            if (info.DefaultSlot) return null;
            if (arg.Type is "ui::dsl::Create" or "yuri::ui::dsl::Create" or "dsl::Create") {
                info.DefaultSlot = true;
                continue;
            }
            if (arg.Type == "std::function<void()>" && arg.Name.StartsWith("on", StringComparison.Ordinal) &&
                arg.Name.Length > 2 && char.IsUpper(arg.Name[2])) {
                info.Emits.Add(new EmitDecl { Name = char.ToLowerInvariant(arg.Name[2]) + arg.Name[3..] });
                continue;
            }
            if (info.Emits.Count != 0 || Inner(arg.Type, "Expression") is not { } input ||
                input is not ("std::string" or "bool" or "double")) return null;
            info.Props.Add(new PropDecl { Name = arg.Name, Required = true,
                Type = Semantics.TypeOps.MetadataType(Primitive(input)!) });
        }
        return info;
    }

    internal static string Identifier(string name) => Reserved.Contains(name) ? "_" + name : name;

    private string TypeName(NativeModule mod, string type, CppDecl? owner = null)
    {
        if (Primitive(type) is { } simple) return simple;
        if (type.EndsWith('*')) return TypeName(mod, type[..^1], owner) + " | null";
        int angle = type.IndexOf('<');
        if (angle > 0 && type.EndsWith('>')) {
            string container = type[..angle].Split("::").Last();
            string inner = type[(angle + 1)..^1];
            int depth = 0;
            int comma = 0;
            for (; comma < inner.Length; comma++) {
                if (inner[comma] == '<') depth++;
                if (inner[comma] == '>') depth--;
                if (inner[comma] == ',' && depth == 0) break;
            }
            string value = TypeName(mod, inner[..comma], owner);
            switch (container) {
                case "vector": case "array": case "span": case "list": case "deque":
                    return $"Array<{value}>";
                case "optional": return value + " | undefined";
                case "shared_ptr": case "unique_ptr": case "weak_ptr": return value + " | null";
                case "map": case "unordered_map":
                    if (comma < inner.Length) return $"Map<{value}, {TypeName(mod, inner[(comma + 1)..], owner)}>";
                    break;
            }

            type = type[..angle];
        }

        string name = type.Split("::").Last();
        if (owner?.Members.Any(m => IsNested(m) && m.Name == name) == true) {
            return Identifier(owner.Name) + "." + Identifier(name);
        }
        if (!_types.TryGetValue(type, out string? module)) _types.TryGetValue(name, out module);
        if (module == mod.Name || mod.Items.Any(d => d.Kind != "function" && d.Name == name)) return Identifier(name);
        return module is null ? "unknown" : $"import('{module}').{Identifier(name)}";
    }

    private string Parameters(NativeModule mod, CppDecl item, CppDecl? owner = null)
    {
        return string.Join(", ", item.Args.Select(p =>
            $"{Identifier(p.Name)}{(p.Optional ? "?" : "")}: {TypeName(mod, p.Type, owner)}"));
    }

    private string? Member(NativeModule mod, CppDecl type, CppDecl member)
    {
        string prefix = member.Static ? "static " : "";
        string name = member.Name;
        if (member.Kind == "function") {
            string args = Parameters(mod, member, type);
            if (name == type.Name) return $"constructor({args});";
            return $"{prefix}{name}({args}): {TypeName(mod, member.Type, type)};";
        }

        if (member.Kind == "field") {
            return $"{prefix}{(member.Readonly ? "readonly " : "")}{name}: {TypeName(mod, member.Type, type)};";
        }
        return null;
    }

    private static bool IsNested(CppDecl decl) => decl.Kind is "class" or "struct" or "enum";

    private void AppendType(StringBuilder sb, NativeModule mod, CppDecl type, string indent = "")
    {
        string name = Identifier(type.Name);
        string export = indent.Length == 0 ? "export declare" : "export";
        if (type.Kind == "alias") {
            string target = TypeName(mod, type.Type);
            if (target == name) target = "unknown";
            sb.Append($"export type {name} = {target};\n\n");
            return;
        }
        if (type.Kind == "enum") {
            sb.Append($"{indent}{export} enum {name} {{\n");
            foreach (string symbol in type.Members.Select(m => m.Name).Distinct()) {
                sb.Append($"{indent}  {symbol},\n");
            }
        } else {
            sb.Append($"{indent}{export} class {name} {{\n");
            var fields = new HashSet<string>();
            var methods = new HashSet<string>();
            foreach (var member in type.Members.OrderByDescending(m => m.Kind == "function")) {
                string? line = Member(mod, type, member);
                if (line is null || !methods.Add(line)) continue;
                if (!fields.Add(member.Name) && member.Kind == "field") continue;
                sb.Append($"{indent}  {line}\n");
            }
        }

        sb.Append(indent).Append("}\n\n");
        // TS 的类与同名 namespace 合并，可表达 Widget.Triggers 等公开嵌套类型。
        if (type.Members.Any(IsNested)) {
            sb.Append($"{indent}{export} namespace {name} {{\n");
            foreach (var group in type.Members.Where(IsNested).GroupBy(m => m.Name)) {
                AppendType(sb, mod, group.MaxBy(m => m.Members.Count)!, indent + "  ");
            }
            sb.Append(indent).Append("}\n\n");
        }
    }

    public string Declaration(NativeModule mod)
    {
        var sb = new StringBuilder(Header).Append("\n// C++ 模块 ").Append(mod.Module).Append("\n\n");
        var names = new HashSet<string>();
        foreach (var group in mod.Items.Where(d => d.Kind != "function").GroupBy(d => d.Name)) {
            var type = group.MaxBy(t => t.Members.Count)!;
            names.Add(Identifier(type.Name));
            AppendType(sb, mod, type);
        }

        var signatures = new HashSet<string>();
        foreach (var fn in mod.Items.Where(d => d.Kind == "function")) {
            string name = Identifier(fn.Name);
            string line;
            if (State(mod, fn) is not null) {
                string reference = fn.Readonly ? "ReadonlyRef" : "Ref";
                line = $"export declare const {name}: import('yuri-ui').{reference}<{TypeName(mod, Inner(fn.Type, "Property")!)}>;";
            } else if (Factory(mod, fn) is { } factory) {
                var props = factory.Props.Select(p => $"{p.Name}: {Semantics.TypeOps.TypeToString(p.Type)}")
                    .Concat(fn.Args.Skip(factory.Props.Count).Take(factory.Emits.Count).Select(a => $"{a.Name}?: () => void"));
                string shape = $"{{ {string.Join("; ", props)} }}";
                line = factory.DefaultSlot
                    ? $"export declare const {name}: import('yuri-ui').DefineComponent<{shape}, {{}}, {{ default: () => any }}>;"
                    : $"export declare const {name}: (props: {shape}) => any;";
            } else {
                line = $"export declare function {name}({Parameters(mod, fn)}): {TypeName(mod, fn.Type)};";
            }
            if (signatures.Add(line)) sb.Append(line).Append('\n');
            names.Add(name);
        }

        // 聚合模块仅转发明确导出的符号，避免多个子模块导出同名类型时产生歧义。
        foreach (string imported in mod.Reexports.Distinct()) {
            if (!_owners.TryGetValue(imported, out var dep) || dep == mod) continue;
            var exported = Visible(dep).Select(d => Identifier(d.Name)).Where(names.Add).ToList();
            if (exported.Count > 0) sb.Append($"export {{ {string.Join(", ", exported)} }} from '{dep.Name}';\n");
        }

        if (names.Count == 0) sb.Append("export {};\n");
        return sb.ToString().TrimEnd() + "\n";
    }
}
