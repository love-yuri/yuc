using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Yuc.Ir;
using Yuc.Semantics;

namespace Yuc.CodeGen;

public static class CppGenerator {
    internal const string GeneratedHeader = "// 本文件由 yuc 自动生成，请勿手动修改。";

    internal static string CppString(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (char ch in value) {
            switch (ch) {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(ch); break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    public static string GenerateModule(IrBlock block, Metadata meta)
    {
        return new Generator(block, meta).GenerateModule();
    }

    private sealed class StructInfo {
        public List<(string Key, TsType Type)> Fields = new();
        public string Name = "";
    }

    private sealed class GenCtx {
        public string Receiver = "state"; // state | self
        public Dictionary<string, string> RowParams = new();
        public List<string> EventParams = new();
    }

    private sealed class TplResult {
        public string Code = "";
        public bool Reactive;
    }

    private sealed class Generator {
        private static readonly HashSet<string> CppKeywords = new(StringComparer.Ordinal) {
            "alignas", "alignof", "and", "and_eq", "asm", "auto", "bitand", "bitor", "bool", "break",
            "case", "catch", "char", "char8_t", "char16_t", "char32_t", "class", "compl", "concept",
            "const", "consteval", "constexpr", "constinit", "const_cast", "continue", "co_await",
            "co_return", "co_yield", "decltype", "default", "delete", "do", "double", "dynamic_cast",
            "else", "enum", "explicit", "export", "extern", "false", "float", "for", "friend", "goto",
            "if", "inline", "int", "long", "mutable", "namespace", "new", "noexcept", "not", "not_eq",
            "nullptr", "operator", "or", "or_eq", "private", "protected", "public", "register",
            "reinterpret_cast", "requires", "return", "short", "signed", "sizeof", "static",
            "static_assert", "static_cast", "struct", "switch", "template", "this", "thread_local",
            "throw", "true", "try", "typedef", "typeid", "typename", "union", "unsigned", "using",
            "virtual", "void", "volatile", "wchar_t", "while", "xor", "xor_eq"
        };

        private readonly HashSet<string> _appImportSet = new();
        private readonly List<string> _appImports = new();
        private readonly IrBlock _block;
        private readonly Dictionary<string, string> _emitFields = new();
        private readonly Dictionary<string, Dictionary<string, string>> _fieldsByStruct = new();
        private readonly Dictionary<string, string> _functionNames = new();
        private readonly Metadata _meta;
        private readonly Dictionary<string, string> _propFields = new();
        private readonly Dictionary<string, string> _stateNames = new();
        private readonly List<StructInfo> _structs = new();
        private readonly HashSet<string> _usedStructNames = new();

        public Generator(IrBlock block, Metadata meta)
        {
            _block = block;
            _meta = meta;
            _usedStructNames.Add(block.ClassName);
            foreach (var state in block.States) {
                _stateNames[state.Name] = SanitizeIdent(ToSnake(state.Name) + "_");
            }

            foreach (var fn in block.Functions) {
                _functionNames[fn.Name] = SanitizeIdent(ToSnake(fn.Name));
            }

            foreach (var prop in block.Props) {
                _propFields[prop.Name] = SanitizeIdent(ToSnake(prop.Name));
            }

            foreach (var emit in block.Emits) {
                _emitFields[emit.Name] = SanitizeIdent(ToSnake(emit.Name));
            }

            CollectTypes();
        }

        private static string ToSnake(string name)
        {
            string result = Regex.Replace(name, "([a-z0-9])([A-Z])", "$1_$2");
            result = Regex.Replace(result, "([A-Z]+)([A-Z][a-z])", "$1_$2");
            result = Regex.Replace(result, "[^A-Za-z0-9_]", "_");
            result = Regex.Replace(result, "_+", "_");
            result = result.Trim('_');
            return result.ToLowerInvariant();
        }

        private static string SanitizeIdent(string name)
        {
            string result = Regex.Replace(name, "[^A-Za-z0-9_]", "_");
            if (result.Length == 0) {
                result = "_v";
            }

            if (char.IsAsciiDigit(result[0])) {
                result = "_" + result;
            }

            if (CppKeywords.Contains(result)) {
                result = result + "_";
            }

            return result;
        }

        private static string PascalCaseName(string name)
        {
            var parts = Regex.Split(name, "[^A-Za-z0-9]+")
                .Where(p => p.Length > 0)
                .Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1));

            string cleaned = string.Concat(parts);
            return cleaned.Length == 0 ? "Item" : cleaned;
        }

        private static string FormatFloat(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) {
                return "0.0f";
            }

            string s = TypeOps.FormatInvariant(value);
            string decorated = s.Contains('.') || s.Contains('e') || s.Contains('E') ? s + "f" : s + ".0f";
            return decorated;
        }

        private static string FormatDouble(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) {
                return "0.0";
            }

            string s = TypeOps.FormatInvariant(value);
            return s.Contains('.') || s.Contains('e') || s.Contains('E') ? s : s + ".0";
        }

        private static string CppColor(uint value)
        {
            return $"0x{value:x8}u";
        }

        private static double ToDouble(object? value)
        {
            return value switch {
                double d => d,
                float f => f,
                int i => i,
                long l => l,
                uint u => u,
                string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => d,
                bool b => b ? 1 : 0,
                _ => 0
            };
        }

        private static uint ToUInt(object? value)
        {
            return value switch {
                uint u => u,
                int i => unchecked((uint)i),
                long l => unchecked((uint)l),
                double d => unchecked((uint)d),
                string s when uint.TryParse(s, out uint u) => u,
                _ => 0
            };
        }

        private static bool ToBool(object? value)
        {
            return value switch {
                bool b => b,
                string s => s.Length > 0,
                double d => d != 0,
                int i => i != 0,
                _ => false
            };
        }

        private static string CppRawLiteral(object? value)
        {
            return value switch {
                string s => $"std::string({CppString(s)})",
                bool b => b ? "true" : "false",
                double d => FormatDouble(d),
                int i => FormatDouble(i),
                float f => FormatDouble(f),
                _ => "nullptr"
            };
        }

        private static string CppLiteralForType(object? value, TsType type)
        {
            return type.Kind switch {
                TypeKind.String => $"std::string({CppString(value?.ToString() ?? "")})",
                TypeKind.Number => FormatDouble(ToDouble(value)),
                TypeKind.Boolean => ToBool(value) ? "true" : "false",
                _ => CppRawLiteral(value)
            };
        }

        private void CollectTypes()
        {
            foreach (var prop in _block.Props) {
                EnsureType(prop.Type, _block.ClassName + PascalCaseName(prop.Name));
            }

            foreach (var emit in _block.Emits) {
                foreach (var arg in emit.Args) {
                    EnsureType(arg, $"{_block.ClassName}Event");
                }
            }

            foreach (var state in _block.States) {
                EnsureType(state.Type, state.Name);
                EnsureExpr(state.Initial);
            }

            foreach (var fn in _block.Functions) {
                foreach (var param in fn.Params) {
                    EnsureType(param.Type, param.Name);
                }

                EnsureType(fn.Returns, $"{fn.Name}Result");
                foreach (var stmt in fn.Body) {
                    EnsureStmt(stmt);
                }
            }

            EnsureNode(_block.Root);
        }

        private void EnsureNode(IrNode node)
        {
            foreach (var rules in node.Style.Dynamic.Values) {
                foreach (var rule in rules) {
                    EnsureExpr(rule.When);
                }
            }

            foreach (var attr in node.Attrs.Values) {
                if (attr.Expr is not null) {
                    EnsureExpr(attr.Expr);
                }
            }

            foreach (var ev in node.Events.Values) {
                EnsureExpr(ev);
            }

            if (node.Popup is { } popup) {
                EnsureExpr(popup.Open);
                EnsureNode(popup.Content);
            }

            if (node.ContextMenu is { } menu) {
                foreach (var item in menu) {
                    if (item.Label?.Expr is { } text) EnsureExpr(text);
                    if (item.Click is { } click) EnsureExpr(click);
                }
            }

            if (node.Text?.Expr is not null) {
                EnsureExpr(node.Text.Expr);
            }

            if (node.ComponentKey is not null) EnsureExpr(node.ComponentKey);
            if (node.Show is not null) {
                EnsureExpr(node.Show);
            }

            if (node.Branch is not null) {
                foreach (var c in node.Branch.Cases) {
                    EnsureExpr(c.Test);
                    EnsureNode(c.Node);
                }

                if (node.Branch.Otherwise is not null) {
                    EnsureNode(node.Branch.Otherwise);
                }
            }

            if (node.List is not null) {
                EnsureExpr(node.List.Source);
                EnsureExpr(node.List.Key);
                EnsureType(node.List.ItemType, node.List.ItemName);
                EnsureNode(node.List.Body);
            }

            if (node.Component?.NativeModule is { } native) AddAppImport(native);
            if (node.ComponentProps is not null) {
                foreach (var prop in node.ComponentProps.Values) {
                    if (prop.Expr is not null) {
                        EnsureExpr(prop.Expr);
                    }
                }
            }

            if (node.ComponentEvents is not null) {
                foreach (var ev in node.ComponentEvents.Values) {
                    EnsureExpr(ev);
                }
            }

            foreach (var child in node.Children) {
                EnsureNode(child);
            }
        }

        private void EnsureStmt(Stmt stmt)
        {
            switch (stmt) {
                case SetRefStmt set:
                    EnsureExpr(set.Value);
                break;
                case ExprStmt exprStmt:
                    EnsureExpr(exprStmt.Value);
                break;
                case IfStmt ifStmt:
                    EnsureExpr(ifStmt.Test);
                    foreach (var s in ifStmt.Then) {
                        EnsureStmt(s);
                    }

                    foreach (var s in ifStmt.Else ?? new List<Stmt>()) {
                        EnsureStmt(s);
                    }

                break;
                case ReturnStmt ret:
                    if (ret.Value is not null) {
                        EnsureExpr(ret.Value);
                    }

                break;
                case LocalConstStmt local:
                    EnsureType(local.Type, local.Name);
                    EnsureExpr(local.Value);
                break;
            }
        }

        private void EnsureExpr(Expr expr)
        {
            EnsureType(expr.Type, "Anonymous");
            switch (expr) {
                case AppStateExpr appState:
                    AddAppImport(appState.Module);
                break;
                case MemberExpr member:
                    EnsureExpr(member.Object);
                break;
                case IndexExpr index:
                    EnsureExpr(index.Object);
                    EnsureExpr(index.Index);
                break;
                case UnaryExpr unary:
                    EnsureExpr(unary.Arg);
                break;
                case BinaryExpr binary:
                    EnsureExpr(binary.Left);
                    EnsureExpr(binary.Right);
                break;
                case LogicalExpr logical:
                    EnsureExpr(logical.Left);
                    EnsureExpr(logical.Right);
                break;
                case CondExpr cond:
                    EnsureExpr(cond.Test);
                    EnsureExpr(cond.Then);
                    EnsureExpr(cond.Else);
                break;
                case TemplateExpr template:
                    foreach (object part in template.Parts) {
                        if (part is Expr partExpr) {
                            EnsureExpr(partExpr);
                        }
                    }

                break;
                case CallExpr call:
                    if (call.Call.Kind == "command" && call.Call.Module is not null) {
                        AddAppImport(call.Call.Module);
                    }

                    foreach (var arg in call.Args) {
                        EnsureExpr(arg);
                    }

                break;
                case ObjectExpr obj:
                    if (obj.Spread is not null) {
                        EnsureExpr(obj.Spread);
                    }

                    foreach (var field in obj.Fields) {
                        EnsureExpr(field.Value);
                    }

                break;
                case ArrayExpr array:
                    foreach (var item in array.Items) {
                        EnsureExpr(item);
                    }

                break;
                case MapExpr map:
                    EnsureExpr(map.Source);
                    EnsureType(map.ParamType, map.Param);
                    EnsureExpr(map.Body);
                break;
            }
        }

        private void AddAppImport(string module)
        {
            if (_appImportSet.Add(module)) {
                _appImports.Add(module);
            }
        }

        private void EnsureType(TsType type, string hint)
        {
            if (type.Kind == TypeKind.Array) {
                EnsureType(type.Element ?? TsType.Any(), TypeOps.Singularize(hint));
                return;
            }

            if (type.NativeModule is not null) AddAppImport(type.NativeModule);
            if (type.Kind == TypeKind.Object && type.Source != "cpp") {
                type.Name ??= UniqueStructName(PascalCaseName(hint));
                string name = type.Name;
                if (_fieldsByStruct.ContainsKey(name)) {
                    return;
                }

                var fields = new List<(string Key, TsType Type)>();
                var fieldMap = new Dictionary<string, string>();
                _fieldsByStruct[name] = fieldMap;
                _usedStructNames.Add(name);
                foreach ((string key, var fieldType) in type.Fields ?? new Dictionary<string, TsType>()) {
                    fields.Add((key, fieldType));
                    fieldMap[key] = SanitizeIdent(ToSnake(key));
                    EnsureType(fieldType, name + PascalCaseName(key));
                }

                // 先登记名字以免递归重入，等字段依赖全部就绪后再输出结构体。
                _structs.Add(new StructInfo { Name = name, Fields = fields });
            }
        }

        private string UniqueStructName(string baseName)
        {
            string name = string.IsNullOrEmpty(baseName) ? "Item" : baseName;
            var index = 2;
            while (_usedStructNames.Contains(name)) {
                name = baseName + index++;
            }

            return name;
        }

        private string CppType(TsType type)
        {
            return type.Kind switch {
                TypeKind.Number => "double",
                TypeKind.String => "std::string",
                TypeKind.Boolean => "bool",
                TypeKind.Void => "void",
                TypeKind.Null => "std::nullptr_t",
                TypeKind.Any => "double",
                TypeKind.Array => $"std::vector<{CppType(type.Element ?? TsType.Any())}>",
                TypeKind.Object => type.Name ?? "double",
                TypeKind.Ref => CppType(type.Element ?? TsType.Any()),
                TypeKind.Function => "std::function<void()>",
                _ => "double"
            };
        }

        private string DefaultValue(TsType type)
        {
            return type.Kind switch {
                TypeKind.Number => "0.0",
                TypeKind.String => "std::string{}",
                TypeKind.Boolean => "false",
                TypeKind.Array => $"{CppType(type)}{{}}",
                TypeKind.Object => $"{CppType(type)}{{}}",
                TypeKind.Null => "nullptr",
                _ => "0.0"
            };
        }

        private string FieldName(TsType objType, string property)
        {
            if (objType.Source == "cpp") return property;
            if (objType.Kind == TypeKind.Object && objType.Name is not null &&
                _fieldsByStruct.TryGetValue(objType.Name, out var map) &&
                map.TryGetValue(property, out string? mapped)) {
                return mapped;
            }

            return SanitizeIdent(ToSnake(property));
        }

        private string StateMember(string name)
        {
            return _stateNames.TryGetValue(name, out string? value) ? value : SanitizeIdent(ToSnake(name) + "_");
        }

        private string FunctionName(string name)
        {
            return _functionNames.TryGetValue(name, out string? value) ? value : SanitizeIdent(ToSnake(name));
        }

        private string PropField(string name)
        {
            return _propFields.TryGetValue(name, out string? value) ? value : SanitizeIdent(ToSnake(name));
        }

        private string EmitField(string name)
        {
            return _emitFields.TryGetValue(name, out string? value) ? value : SanitizeIdent(ToSnake(name));
        }

        private static string Prefix(GenCtx ctx)
        {
            return ctx.Receiver == "self" ? "self->" : "";
        }

        private static string Pad(int level)
        {
            return new string(' ', Math.Max(0, level) * 2);
        }

        private static string IndentAll(string text, int level)
        {
            if (level <= 0) {
                return text;
            }

            string pad = Pad(level);
            return string.Join("\n", text.Split('\n').Select(line => line.Length == 0 ? "" : pad + line));
        }

        private static string IndentTail(string text, int level)
        {
            if (level <= 0) {
                return text;
            }

            string pad = Pad(level);
            string[] parts = text.Split('\n');
            return parts[0] + string.Concat(parts.Skip(1).Select(line => "\n" + (line.Length == 0 ? "" : pad + line)));
        }

        private static string Lines(params string[] lines)
        {
            return string.Join("\n", lines);
        }

        private static void AddChainPart(List<string> lines, int partIndent, string part)
        {
            string pad = Pad(partIndent);
            string[] partLines = part.Split('\n');
            lines.Add(pad + "." + partLines[0]);
            for (int i = 1; i < partLines.Length; i++) {
                string line = partLines[i];
                lines.Add(line.Length == 0 ? "" : pad + line);
            }
        }

        private static string Chain(string baseExpr, IEnumerable<string> parts)
        {
            var lines = new List<string> { baseExpr };
            foreach (string part in parts) {
                AddChainPart(lines, 1, part);
            }

            return string.Join("\n", lines);
        }

        private static string CallWithArg(string method, string arg)
        {
            if (!arg.Contains('\n')) {
                return $"{method}({arg})";
            }

            return $"{method}(\n{IndentAll(arg, 1)}\n)";
        }

        private string AppNamespace(string moduleName)
        {
            if (_meta.Modules.TryGetValue(moduleName, out var mod)) {
                return mod.Namespace ?? mod.CppModule.Replace(".", "::");
            }

            return moduleName.Replace(".", "::");
        }

        private string AppStateAccessor(string moduleName, string name)
        {
            if (_meta.Modules.TryGetValue(moduleName, out var mod) && mod.Exports.TryGetValue(name, out var info)) {
                string raw = info.Getter ?? info.Cpp ?? name;
                string accessor = Regex.Replace(raw, @"\(\)\s*$", "");
                string ns = AppNamespace(moduleName);
                return ns.Length > 0 ? $"{ns}::{accessor}" : accessor;
            }

            return name;
        }

        private string AppCommandName(string moduleName, string name)
        {
            if (_meta.Modules.TryGetValue(moduleName, out var mod) && mod.Exports.TryGetValue(name, out var info)) {
                return info.Cpp ?? name;
            }

            return name;
        }

        public string GenerateModule()
        {
            var b = _block;
            var lines = new List<string>();
            lines.Add(GeneratedHeader);
            lines.Add($"// 请修改源文件 {b.Id.ReplaceLineEndings(" ")}。");
            lines.Add("");
            lines.Add($"export module {b.ModuleName};");
            lines.Add("");
            lines.Add("import std;");
            lines.Add("import yuri.core;");
            lines.Add("import yuri.ui;");
            lines.Add("import yuri.ui.views;");
            foreach (string id in b.Imports) {
                lines.Add($"import {CompilerModuleNamesFor(id)};");
            }

            foreach (string moduleName in _appImports) {
                if (_meta.Modules.TryGetValue(moduleName, out var mod)) {
                    lines.Add($"import {mod.CppModule};");
                }
            }

            lines.Add("");
            lines.Add($"export namespace {b.Namespace} {{");
            lines.Add("");

            foreach (var info in _structs) {
                lines.Add($"export struct {info.Name} {{");
                foreach ((string key, var type) in info.Fields) {
                    lines.Add($"  {CppType(type)} {FieldName(type, key)} = {DefaultValue(type)};");
                }

                lines.Add($"  bool operator==(const {info.Name} &) const = default;");
                lines.Add("};");
                lines.Add("");
            }

            lines.Add($"export struct {b.ClassName}Props {{");
            foreach (var prop in b.Props) {
                string cpp = CppType(prop.Type);
                string expression = prop.Type.Source == "cpp" ? $"const {cpp} &" : cpp;
                string factory = prop.Type.Source == "cpp" ? "record_expression" : "constant";
                lines.Add(
                    $"  yuri::ui::Expression<{expression}> {PropField(prop.Name)} = yuri::ui::views::{factory}<{cpp}>({DefaultValue(prop.Type)});");
            }

            lines.Add("};");
            lines.Add("");
            lines.Add($"export struct {b.ClassName}Events {{");
            foreach (var emit in b.Emits) {
                string args = string.Join(", ", emit.Args.Select(CppType));
                lines.Add($"  std::function<void({args})> {EmitField(emit.Name)};");
            }

            lines.Add("};");
            lines.Add("");
            lines.Add($"export class {b.ClassName} {{");
            lines.Add("public:");
            lines.Add($"  {b.ClassName}();");
            lines.Add($"  {b.ClassName}({b.ClassName}Props props, {b.ClassName}Events events);");
            lines.Add("  yuri::ui::dsl::Create create() const;");
            lines.Add("private:");
            lines.Add("  struct State;");
            lines.Add("  std::shared_ptr<State> state_;");
            lines.Add("};");
            lines.Add("");
            var freeName = $"create_{ToSnake(b.ClassName)}";
            lines.Add($"export yuri::ui::dsl::Create {freeName}();");
            lines.Add("");
            lines.Add($"}} // namespace {b.Namespace}");
            lines.Add("");
            lines.Add($"namespace {b.Namespace} {{");
            lines.Add("");
            lines.Add($"struct {b.ClassName}::State {{");
            lines.Add($"  {b.ClassName}Props props_;");
            lines.Add($"  {b.ClassName}Events events_;");
            foreach (var state in b.States) {
                string member = StateMember(state.Name);
                string cpp = CppType(state.Type);
                string init;
                if (state.Initial is ArrayExpr arrayExpr && arrayExpr.Items.Count == 0 &&
                    state.Type.Kind == TypeKind.Array) {
                    init = $"std::vector<{CppType(state.Type.Element ?? TsType.Any())}>{{}}";
                } else if (state.Initial is ObjectExpr objExpr && objExpr.Fields.Count == 0 &&
                           objExpr.Spread is null && state.Type.Kind == TypeKind.Object) {
                    init = $"{CppType(state.Type)}{{}}";
                } else {
                    init = EmitValue(state.Initial, new GenCtx { Receiver = "state" });
                }

                lines.Add($"  yuri::ui::Property<{cpp}> {member}{{ {init} }};");
            }

            lines.Add($"  State({b.ClassName}Props props, {b.ClassName}Events events);");
            foreach (var fn in b.Functions) {
                string ret = CppType(fn.Returns);
                string parameters = string.Join(", ", fn.Params.Select(p => {
                    string t = CppType(p.Type);
                    string pass = p.Type.Kind is TypeKind.Object or TypeKind.Array ? $"const {t} &" : t;
                    return $"{pass} {SanitizeIdent(p.Name)}";
                }));

                lines.Add($"  {ret} {FunctionName(fn.Name)}({parameters});");
            }

            lines.Add("  yuri::ui::dsl::Create build(const std::shared_ptr<State> &self);");
            lines.Add("};");
            lines.Add("");

            lines.Add($"{b.ClassName}::State::State({b.ClassName}Props props, {b.ClassName}Events events) :");
            lines.Add("  props_(std::move(props)), events_(std::move(events)) {");
            lines.Add("}");
            lines.Add("");

            foreach (var fn in b.Functions) {
                string ret = CppType(fn.Returns);
                string parameters = string.Join(", ", fn.Params.Select(p => {
                    string t = CppType(p.Type);
                    string pass = p.Type.Kind is TypeKind.Object or TypeKind.Array ? $"const {t} &" : t;
                    return $"{pass} {SanitizeIdent(p.Name)}";
                }));

                lines.Add($"{ret} {b.ClassName}::State::{FunctionName(fn.Name)}({parameters}) {{");
                foreach (var stmt in fn.Body) {
                    foreach (string line in EmitStmt(stmt, new GenCtx { Receiver = "state" })) {
                        lines.Add("  " + line);
                    }
                }

                lines.Add("}");
                lines.Add("");
            }

            string nodeExpr = EmitNode(b.Root, new GenCtx { Receiver = "self" });
            lines.Add($"yuri::ui::dsl::Create {b.ClassName}::State::build(const std::shared_ptr<State> &self) {{");
            lines.Add("  return [self](yuri::ui::Widget &parent) -> yuri::ui::Widget * {");
            lines.Add("    return yuri::ui::dsl::mount_into(");
            lines.Add("      parent,");
            lines.AddRange(IndentAll(nodeExpr, 3).Split('\n'));
            lines.Add("    );");
            lines.Add("  };");
            lines.Add("}");
            lines.Add("");

            lines.Add(
                $"{b.ClassName}::{b.ClassName}() : {b.ClassName}({b.ClassName}Props{{}}, {b.ClassName}Events{{}}) {{");

            lines.Add("}");
            lines.Add("");
            lines.Add($"{b.ClassName}::{b.ClassName}({b.ClassName}Props props, {b.ClassName}Events events) :");
            lines.Add("  state_(std::make_shared<State>(std::move(props), std::move(events))) {");
            lines.Add("}");
            lines.Add("");
            lines.Add($"yuri::ui::dsl::Create {b.ClassName}::create() const {{");
            lines.Add("  const auto self = state_;");
            lines.Add("  return self->build(self);");
            lines.Add("}");
            lines.Add("");
            lines.Add($"yuri::ui::dsl::Create {freeName}() {{");
            lines.Add($"  return {b.ClassName}().create();");
            lines.Add("}");
            lines.Add("");
            lines.Add($"}} // namespace {b.Namespace}");
            lines.Add("");
            return string.Join("\n", lines);
        }

        private static string CompilerModuleNamesFor(string id)
        {
            return Compiler.ModuleNamesFor(id).ModuleName;
        }

        private List<string> EmitStmt(Stmt stmt, GenCtx ctx)
        {
            string prefix = Prefix(ctx);
            switch (stmt) {
                case LocalConstStmt local: {
                    string cpp = CppType(local.Type);
                    string value = EmitValue(local.Value, ctx);
                    return [$"const {cpp} {SanitizeIdent(local.Name)} = {value};"];
                }
                case SetRefStmt set:
                    return [$"{RefTargetRef(set.Target, prefix)}.set({EmitValue(set.Value, ctx)});"];
                case UpdateRefStmt update: {
                    string target = RefTargetRef(update.Target, prefix);
                    string op = update.Delta >= 0 ? "+" : "-";
                    return [$"{target}.set({target}.get() {op} {FormatDouble(Math.Abs(update.Delta))});"];
                }
                case ExprStmt exprStmt:
                    return [EmitEffect(exprStmt.Value, ctx)];
                case IfStmt ifStmt: {
                    var lines = new List<string>();
                    lines.Add($"if ({EmitValue(ifStmt.Test, ctx)}) {{");
                    foreach (var s in ifStmt.Then) {
                        foreach (string line in EmitStmt(s, ctx)) {
                            lines.Add("  " + line);
                        }
                    }

                    if (ifStmt.Else is not null && ifStmt.Else.Count > 0) {
                        lines.Add("} else {");
                        foreach (var s in ifStmt.Else) {
                            foreach (string line in EmitStmt(s, ctx)) {
                                lines.Add("  " + line);
                            }
                        }
                    }

                    lines.Add("}");
                    return lines;
                }
                case ReturnStmt ret:
                    return [ret.Value is not null ? $"return {EmitValue(ret.Value, ctx)};" : "return;"];
                default:
                    return [];
            }
        }

        private string RefTargetRef(RefTarget target, string prefix)
        {
            return target switch {
                RefTargetRef r => $"{prefix}{StateMember(r.Name)}",
                RefTargetPropRef p => $"{prefix}props_.{PropField(p.Name)}",
                RefTargetAppState a => $"{AppStateAccessor(a.Module, a.Name)}()",
                _ => prefix
            };
        }

        // 表达式语句和事件回调只执行副作用，显式丢弃原生命令的返回值。
        private string EmitEffect(Expr expr, GenCtx ctx)
        {
            string code = EmitValue(expr, ctx);
            return expr is CallExpr { Call.Kind: "command" } && expr.Type.Kind != TypeKind.Void
                ? $"static_cast<void>({code});"
                : $"{code};";
        }

        private string EmitValue(Expr expr, GenCtx ctx)
        {
            string prefix = Prefix(ctx);
            switch (expr) {
                case LiteralExpr literal:
                    return CppRawLiteral(literal.Value);
                case RefExpr r:
                    return $"{prefix}{StateMember(r.Name)}.get()";
                case PropRefExpr p:
                    return $"{prefix}props_.{PropField(p.Name)}.get()";
                case DarkSchemeExpr:
                    return "yuri::ui::views::dark_scheme().get()";
                case AppStateExpr app:
                    return $"{AppStateAccessor(app.Module, app.Name)}().get()";
                case LocalExpr local:
                    return ctx.RowParams.GetValueOrDefault(local.Name, SanitizeIdent(local.Name));
                case MemberExpr member:
                    return ReadMember(member, $"({EmitValue(member.Object, ctx)})");
                case IndexExpr index:
                    return $"({EmitValue(index.Object, ctx)})[static_cast<std::size_t>({EmitValue(index.Index, ctx)})]";
                case UnaryExpr unary: {
                    string arg = EmitValue(unary.Arg, ctx);
                    if (unary.Op == "!") {
                        return $"!({arg})";
                    }

                    return $"({unary.Op}{arg})";
                }
                case BinaryExpr binary:
                    return BinaryCode(EmitValue(binary.Left, ctx), binary.Op, EmitValue(binary.Right, ctx));
                case LogicalExpr logical:
                    return $"(({EmitValue(logical.Left, ctx)}) {logical.Op} ({EmitValue(logical.Right, ctx)}))";
                case CondExpr cond:
                    return
                        $"(({EmitValue(cond.Test, ctx)}) ? ({EmitValue(cond.Then, ctx)}) : ({EmitValue(cond.Else, ctx)}))";
                case TemplateExpr template: {
                    string args = string.Join(", ", template.Parts.Select(part =>
                        part is string s ? $"std::string({CppString(s)})" : EmitValue((Expr)part, ctx)));

                    return $"yuri::ui::views::concat_expression({args}).get()";
                }
                case CallExpr call:
                    return EmitCallValue(call, ctx);
                case ObjectExpr objExpr: {
                    string? typeName = objExpr.Type.Kind == TypeKind.Object ? objExpr.Type.Name : null;
                    if (typeName is null) {
                        return "double{}";
                    }

                    var overridden = new Dictionary<string, Expr>();
                    foreach (var field in objExpr.Fields) {
                        overridden[field.Key] = field.Value;
                    }

                    var fieldMap = _fieldsByStruct.TryGetValue(typeName, out var map)
                        ? map
                        : new Dictionary<string, string>();

                    var parts = new List<string>();
                    var fields = objExpr.Type.Kind == TypeKind.Object
                        ? objExpr.Type.Fields ?? new Dictionary<string, TsType>()
                        : new Dictionary<string, TsType>();

                    foreach ((string field, var fieldType) in fields) {
                        string cppField = fieldMap.TryGetValue(field, out string? mapped)
                            ? mapped
                            : SanitizeIdent(ToSnake(field));

                        if (overridden.TryGetValue(field, out var value)) {
                            parts.Add($".{cppField} = {EmitValue(value, ctx)}");
                        } else if (objExpr.Spread is not null) {
                            string spread = EmitValue(objExpr.Spread, ctx);
                            parts.Add($".{cppField} = ({spread}).{cppField}");
                        } else {
                            parts.Add($".{cppField} = {DefaultValue(fieldType)}");
                        }
                    }

                    return $"{typeName}{{ {string.Join(", ", parts)} }}";
                }
                case ArrayExpr arrayExpr: {
                    var element = arrayExpr.Type.Kind == TypeKind.Array
                        ? arrayExpr.Type.Element ?? TsType.Any()
                        : TsType.Any();

                    string items = string.Join(", ", arrayExpr.Items.Select(item => EmitValue(item, ctx)));
                    return $"std::vector<{CppType(element)}>{{ {items} }}";
                }
                case MapExpr mapExpr: {
                    string source = EmitValue(mapExpr.Source, ctx);
                    string param = SanitizeIdent(mapExpr.Param);
                    string paramType = CppType(mapExpr.ParamType);
                    string paramDecl = mapExpr.ParamType.Kind is TypeKind.Object or TypeKind.Array
                        ? $"const {paramType} &{param}"
                        : $"{paramType} {param}";

                    var resultType = mapExpr.Type.Kind == TypeKind.Array
                        ? mapExpr.Type.Element ?? TsType.Any()
                        : TsType.Any();

                    string body = EmitValue(mapExpr.Body, ctx);
                    return
                        $"yuri::ui::views::map_vector({source}, [&]({paramDecl}) -> {CppType(resultType)} {{ return {body}; }})";
                }
                case ModelUpdateExpr update: {
                    string param = update.ArgIndex >= 0 && update.ArgIndex < ctx.EventParams.Count
                        ? ctx.EventParams[update.ArgIndex]
                        : "value";
                    string target = RefTargetRef(update.Target, prefix);
                    return $"{target}.set({CoerceToType(param, update.TargetType)})";
                }
                default:
                    return "0.0";
            }
        }

        private string EmitCallValue(CallExpr expr, GenCtx ctx)
        {
            string args = string.Join(", ", expr.Args.Select(a => EmitValue(a, ctx)));
            string prefix = Prefix(ctx);
            var call = expr.Call;
            if (call.Kind == "split") {
                return $"yuri::ui::views::split_text({args})";
            }

            if (call.Kind == "localFunction") {
                return $"{prefix}{FunctionName(call.Name)}({args})";
            }

            if (call.Kind == "emit") {
                string field = EmitField(call.EmitName ?? call.Name);
                string list = args.Length > 0 ? $", {args}" : "";
                return $"yuri::ui::views::invoke_event({prefix}events_.{field}{list})";
            }

            if (call.Kind == "command" && call.Module is not null) {
                string ns = AppNamespace(call.Module);
                string name = call.CppName ?? AppCommandName(call.Module, call.Name);
                return ns.Length == 0 ? $"{name}({args})" : $"{ns}::{name}({args})";
            }

            return $"({args})";
        }

        // ---- 模板表达式（响应式） ----

        private string ReadMember(MemberExpr member, string obj)
        {
            return member.Property == "length"
                ? $"static_cast<double>({obj}.size())"
                : $"{obj}.{FieldName(member.Object.Type, member.Property)}";
        }

        // 在同一个读函数中完成下标和字段访问，避免先按值返回整行，也不暴露临时向量的引用。
        private TplResult EmitIndexedTpl(IndexExpr index, GenCtx ctx, MemberExpr? member = null)
        {
            return CombineTpl(EmitTpl(index.Object, ctx), EmitTpl(index.Index, ctx), (items, i) => {
                string item = $"({items})[static_cast<std::size_t>({i})]";
                return member is null ? item : ReadMember(member, item);
            });
        }

        private TplResult EmitTpl(Expr expr, GenCtx ctx)
        {
            string prefix = Prefix(ctx);
            switch (expr) {
                case CallExpr { Call.Kind: "split" } split: {
                    var source = EmitTpl(split.Args[0], ctx);
                    if (!source.Reactive) {
                        return new TplResult { Code = EmitValue(split, ctx), Reactive = false };
                    }

                    string separator = EmitValue(split.Args[1], ctx);
                    return new TplResult {
                        Code = $"({source.Code}).map([](const auto &text) {{ return yuri::ui::views::split_text(text, {separator}); }})",
                        Reactive = true
                    };
                }
                case LiteralExpr literal:
                    return new TplResult { Code = CppRawLiteral(literal.Value), Reactive = false };
                case RefExpr r:
                    return new TplResult { Code = $"{prefix}{StateMember(r.Name)}.expression()", Reactive = true };
                case PropRefExpr p:
                    return new TplResult { Code = $"{prefix}props_.{PropField(p.Name)}", Reactive = true };
                case DarkSchemeExpr:
                    return new TplResult { Code = "yuri::ui::views::dark_scheme()", Reactive = true };
                case AppStateExpr app:
                    return new TplResult {
                        Code = $"{AppStateAccessor(app.Module, app.Name)}().expression()",
                        Reactive = true
                    };
                case LocalExpr local:
                    return new TplResult { Code = EmitValue(local, ctx), Reactive = false };
                case MemberExpr { Object: IndexExpr index } member:
                    return EmitIndexedTpl(index, ctx, member);
                case MemberExpr member: {
                    var obj = EmitTpl(member.Object, ctx);
                    return obj.Reactive
                        ? new TplResult {
                            Code = $"({obj.Code}).map([](const auto &value) {{ return {ReadMember(member, "value")}; }})",
                            Reactive = true
                        }
                        : new TplResult { Code = ReadMember(member, $"({obj.Code})") };
                }
                case IndexExpr index:
                    return EmitIndexedTpl(index, ctx);
                case UnaryExpr unary: {
                    var arg = EmitTpl(unary.Arg, ctx);
                    if (unary.Op == "!") {
                        return new TplResult { Code = $"!({arg.Code})", Reactive = arg.Reactive };
                    }

                    if (arg.Reactive) {
                        string sign = unary.Op == "-" ? "-" : "+";
                        return new TplResult {
                            Code = $"({arg.Code}).map([](const auto &value) {{ return {sign}value; }})",
                            Reactive = true
                        };
                    }

                    return new TplResult { Code = $"({unary.Op}{arg.Code})", Reactive = false };
                }
                case BinaryExpr binary:
                    return EmitBinaryTpl(binary.Left, binary.Right, binary.Op, ctx);
                case LogicalExpr logical:
                    return EmitBinaryTpl(logical.Left, logical.Right, logical.Op, ctx);
                case CondExpr cond: {
                    var test = EmitTpl(cond.Test, ctx);
                    var thenRes = EmitTpl(cond.Then, ctx);
                    var elseRes = EmitTpl(cond.Else, ctx);
                    if (!test.Reactive && !thenRes.Reactive && !elseRes.Reactive) {
                        return new TplResult {
                            Code = $"(({test.Code}) ? ({thenRes.Code}) : ({elseRes.Code}))",
                            Reactive = false
                        };
                    }

                    string condArg = test.Reactive
                        ? test.Code
                        : $"yuri::ui::views::constant<bool>({test.Code})";

                    return new TplResult {
                        Code = $"yuri::ui::views::select({condArg}, {thenRes.Code}, {elseRes.Code})",
                        Reactive = true
                    };
                }
                case TemplateExpr template: {
                    var args = template.Parts.Select(part =>
                        part is string s
                            ? $"std::string({CppString(s)})"
                            : EmitTpl((Expr)part, ctx).Code);

                    return new TplResult {
                        Code = $"yuri::ui::views::concat_expression({string.Join(", ", args)})",
                        Reactive = true
                    };
                }
                default:
                    return new TplResult { Code = EmitValue(expr, ctx), Reactive = false };
            }
        }

        private static string BinaryCode(string left, string op, string right)
        {
            return op == "%" ? $"std::fmod({left}, {right})" : $"(({left}) {op} ({right}))";
        }

        private TplResult EmitBinaryTpl(Expr leftExpr, Expr rightExpr, string op, GenCtx ctx)
        {
            return CombineTpl(EmitTpl(leftExpr, ctx), EmitTpl(rightExpr, ctx), op);
        }

        private string BoolExpression(Expr expr, GenCtx ctx)
        {
            var result = EmitTpl(expr, ctx);
            if (result.Reactive) {
                return $"yuri::ui::views::value_expression({result.Code})";
            }

            return $"yuri::ui::views::constant<bool>({result.Code})";
        }

        private static string Lambda(string parameters, string body)
        {
            // 让 C++ 只按值捕获实际使用的行变量，嵌套列表和延迟回调同样适用。
            if (body.Contains('\n')) {
                return $"[=]({parameters}) {{\n{IndentAll(body, 1)}\n}}";
            }

            return $"[=]({parameters}) {{ {body} }}";
        }

        private static string FormatRuleValue(string type, object? value)
        {
            if (type is "yuri::graphics::Color" or "std::optional<yuri::graphics::Color>") {
                return CppColor(ToUInt(value));
            }

            if (type is "float" or "std::optional<float>") {
                return FormatFloat(ToDouble(value));
            }

            if (type == "yuri::ui::style::Transform") {
                return CppTransform(value as TransformValue ?? new TransformValue());
            }

            if (type == "yuri::ui::layout::Insets") {
                double[] arr = value as double[] ?? [0, 0, 0, 0];
                return
                    $"yuri::ui::layout::Insets{{ {FormatFloat(arr[0])}, {FormatFloat(arr[1])}, {FormatFloat(arr[2])}, {FormatFloat(arr[3])} }}";
            }

            return value?.ToString() ?? "";
        }

        private string DynamicValueCode(string type, string baseCode, List<DynamicStyleRule> rules, GenCtx ctx)
        {
            string cases = string.Join(",\n", rules.Select(rule =>
                $"{{ {BoolExpression(rule.When, ctx)}, {FormatRuleValue(type, rule.Value)} }}"));

            return $"yuri::ui::views::dynamic_value<{type}>({baseCode}, {{\n{IndentAll(cases, 1)}\n}})";
        }

        private static bool IsRichStyle(IrNode node)
        {
            var style = node.Style;
            var b = style.Base;
            if (style.States.Count > 0 || style.Transitions.Count > 0 || style.Animations.Count > 0) {
                return true;
            }

            if ((style.Before?.Present ?? false) || (style.After?.Present ?? false)) {
                return true;
            }

            if (style.ReducedMotionDisableAnimation || style.ReducedMotionDisableTransition) {
                return true;
            }

            if (b.Gradient is not null || b.Transform is not null || b.Brightness.HasValue ||
                b.Opacity.HasValue || style.Dynamic.Keys.Any(key => key is "transform" or "opacity" or "brightness")) {
                return true;
            }

            if (b.BoxShadows is { Count: > 0 }) {
                return true;
            }

            if ((b.BorderWidth ?? 0) > 0) {
                return true;
            }

            if ((node.Kind == "label" || node.Scroll is not null) &&
                (b.Background.HasValue || b.Radius.HasValue || b.Padding is not null ||
                 style.Dynamic.Keys.Any(key => key is "background" or "radius" or "padding"))) {
                return true;
            }

            if ((b.OverflowX ?? b.Overflow) == "hidden" || (b.OverflowY ?? b.Overflow) == "hidden" || b.Cursor is not null || b.Display == "inline-flex") {
                return true;
            }

            if (b.Position is "relative" or "absolute") {
                return true;
            }

            return false;
        }

        private static string CppLength(LengthValue length)
        {
            return
                $"yuri::ui::style::Length{{ .value = {FormatFloat(length.Value)}, .percent = {(length.Percent ? "true" : "false")} }}";
        }

        private static string CppTransform(TransformValue transform)
        {
            return
                $"yuri::ui::style::Transform{{ .translate_x = {FormatFloat(transform.TranslateX)}, .translate_y = {FormatFloat(transform.TranslateY)}, .scale_x = {FormatFloat(transform.ScaleX)}, .scale_y = {FormatFloat(transform.ScaleY)}, .rotate = {FormatFloat(transform.Rotate)}, .skew_x = {FormatFloat(transform.SkewX)} }}";
        }

        private static string CppGradient(LinearGradientValue gradient)
        {
            string stops = string.Join(", ", gradient.Stops.Select(stop =>
                $"yuri::graphics::GradientStop{{ .position = {FormatFloat(stop.Position)}, .color = {CppColor(stop.Color)} }}"));
            return
                $"yuri::ui::style::LinearGradient{{ .angle = {FormatFloat(gradient.Angle)}, .stops = {{ {stops} }} }}";
        }

        private static string CppShadows(List<BoxShadowValue> shadows)
        {
            string items = string.Join(", ", shadows.Select(shadow =>
                $"yuri::ui::style::BoxShadow{{ .offset_x = {FormatFloat(shadow.OffsetX)}, .offset_y = {FormatFloat(shadow.OffsetY)}, .blur = {FormatFloat(shadow.Blur)}, .spread = {FormatFloat(shadow.Spread)}, .color = {CppColor(shadow.Color)} }}"));
            return $"std::vector<yuri::ui::style::BoxShadow>{{ {items} }}";
        }

        private static string TransitionField(string property)
        {
            return property switch {
                "transform" => "transform",
                "box-shadow" => "box_shadow",
                "filter" => "filter",
                "background" => "background",
                "border-color" => "border_color",
                "opacity" => "opacity",
                "radius" => "radius",
                "left" => "left",
                "right" => "right",
                "top" => "top",
                "bottom" => "bottom",
                "width" => "width",
                "height" => "height",
                _ => ""
            };
        }

        private static string CppTransition(TransitionValue timing)
        {
            return
                $"yuri::ui::style::Transition{{ .duration_ms = {FormatFloat(timing.DurationMs)}, .delay_ms = {FormatFloat(timing.DelayMs)}, .easing = yuri::ui::animation::CubicBezier({FormatFloat(timing.X1)}, {FormatFloat(timing.Y1)}, {FormatFloat(timing.X2)}, {FormatFloat(timing.Y2)}) }}";
        }

        private static void EmitTransitions(
            List<string> lines,
            string target,
            Dictionary<string, TransitionValue> transitions
        )
        {
            foreach ((string property, TransitionValue timing) in transitions) {
                string field = TransitionField(property);
                if (field.Length == 0) {
                    continue;
                }

                lines.Add($"{target}.{field} = {CppTransition(timing)};");
            }
        }

        private static void EmitStateStyleCalls(List<string> lines, string target, StyleValues value)
        {
            if (value.Gradient is not null) {
                lines.Add($"{target}.gradient({CppGradient(value.Gradient)});");
            } else if (value.Background.HasValue) {
                lines.Add($"{target}.background({CppColor(value.Background.Value)});");
            }

            if (value.Radius.HasValue) {
                lines.Add($"{target}.radius({FormatFloat(value.Radius.Value)});");
            }

            if (value.BorderWidth.HasValue) {
                uint color = value.BorderColor ?? 0xff000000u;
                lines.Add($"{target}.border({CppColor(color)}, {FormatFloat(value.BorderWidth.Value)});");
            } else if (value.BorderColor.HasValue) {
                lines.Add($"{target}.border({CppColor(value.BorderColor.Value)}, 1.0f);");
            }

            if (value.Transform is not null) {
                lines.Add($"{target}.transform({CppTransform(value.Transform)});");
            }

            if (value.BoxShadows is not null) {
                lines.Add($"{target}.box_shadow({CppShadows(value.BoxShadows)});");
            }

            if (value.Brightness.HasValue) {
                lines.Add($"{target}.brightness({FormatFloat(value.Brightness.Value)});");
            }

            if (value.Opacity.HasValue) {
                lines.Add($"{target}.opacity({FormatFloat(value.Opacity.Value)});");
            }

            if (value.AnimationPlayState is not null) {
                lines.Add(
                    $"{target}.animation_paused({(value.AnimationPlayState == "paused" ? "true" : "false")});");
            }

            if (value.TransitionDurationMs.HasValue) {
                lines.Add($"{target}.transition_duration_override({FormatFloat(value.TransitionDurationMs.Value)});");
            }

            if (value.TransitionDelayMs.HasValue) {
                lines.Add($"{target}.transition_delay_override({FormatFloat(value.TransitionDelayMs.Value)});");
            }

            if (value.LeftValue is not null) {
                lines.Add($"{target}.position_left({CppLength(value.LeftValue)});");
            }

            if (value.RightValue is not null) {
                lines.Add($"{target}.position_right({CppLength(value.RightValue)});");
            }

            if (value.TopValue is not null) {
                lines.Add($"{target}.position_top({CppLength(value.TopValue)});");
            }

            if (value.BottomValue is not null) {
                lines.Add($"{target}.position_bottom({CppLength(value.BottomValue)});");
            }

            if (value.WidthLength is not null) {
                lines.Add($"{target}.width({CppLength(value.WidthLength)});");
            }

            if (value.HeightLength is not null) {
                lines.Add($"{target}.height({CppLength(value.HeightLength)});");
            }
        }

        private static void EmitDecorationCalls(
            List<string> lines,
            string kind,
            DecorationStyleValue decoration
        )
        {
            lines.Add("{");
            lines.Add($"  auto &deco = style.{kind}_decoration;");
            lines.Add($"  deco.present = {(decoration.Present ? "true" : "false")};");
            lines.Add($"  deco.inherit_radius = {(decoration.InheritRadius ? "true" : "false")};");
            var body = new List<string>();
            EmitStateStyleCalls(body, "deco.base", decoration.Base);
            EmitTransitions(body, "deco.transitions", decoration.Transitions);
            foreach ((string state, StyleValues stateValue) in decoration.States) {
                string target = state switch {
                    "hover" => "deco.hover",
                    "active" => "deco.active",
                    "disabled" => "deco.disabled",
                    _ => ""
                };
                if (target.Length == 0) {
                    continue;
                }

                EmitStateStyleCalls(body, target, stateValue);
            }

            foreach (string line in body) {
                lines.Add("  " + line);
            }

            lines.Add("}");
        }

        private static void EmitAnimationCalls(
            List<string> lines,
            AnimationValue animation,
            int index
        )
        {
            string name = $"animation_{index}";
            lines.Add($"auto {name} = yuri::ui::style::Animation{{}};");
            lines.Add($"{name}.active = true;");
            lines.Add($"{name}.duration_ms = {FormatFloat(animation.DurationMs)};");
            lines.Add($"{name}.delay_ms = {FormatFloat(animation.DelayMs)};");
            lines.Add($"{name}.iterations = {animation.Iterations};");
            lines.Add(
                $"{name}.easing = yuri::ui::animation::CubicBezier({FormatFloat(animation.X1)}, {FormatFloat(animation.Y1)}, {FormatFloat(animation.X2)}, {FormatFloat(animation.Y2)});");
            foreach (KeyframeValue frame in animation.Frames) {
                var fields = new List<string> { $".offset = {FormatFloat(frame.Offset)}" };
                if (frame.Style.Transform is not null) {
                    fields.Add(
                        $".transform = std::optional<yuri::ui::style::Transform>({CppTransform(frame.Style.Transform)})");
                }

                if (frame.Style.Opacity.HasValue) {
                    fields.Add($".opacity = std::optional<float>({FormatFloat(frame.Style.Opacity.Value)})");
                }

                if (frame.Style.Brightness.HasValue) {
                    fields.Add(
                        $".brightness = std::optional<float>({FormatFloat(frame.Style.Brightness.Value)})");
                }

                lines.Add($"{name}.frames.push_back(yuri::ui::style::Keyframe{{ {string.Join(", ", fields)} }});");
            }

            lines.Add($"style.add_animation(std::move({name}));");
        }

        private string BuildStyleExpr(IrNode node)
        {
            var style = node.Style;
            var b = style.Base;
            var lines = new List<string>();
            EmitStateStyleCalls(lines, "style.normal()", b);

            if (b.Padding is not null) {
                double[] p = b.Padding;
                lines.Add(
                    $"style.padding(yuri::ui::layout::Insets{{ {FormatFloat(p[0])}, {FormatFloat(p[1])}, {FormatFloat(p[2])}, {FormatFloat(p[3])} }});");
            }

            if ((b.OverflowX ?? b.Overflow) == "hidden" || (b.OverflowY ?? b.Overflow) == "hidden") {
                lines.Add("style.overflow_hidden(true);");
            }

            if (b.Cursor is not null) {
                string cursor = b.Cursor switch {
                    "pointer" => "cursor_pointer",
                    "text" => "cursor_text",
                    "move" => "cursor_move",
                    "not-allowed" => "cursor_not_allowed",
                    _ => "cursor_default"
                };
                lines.Add($"style.{cursor}();");
            }

            if (node.Kind != "container") {
                string? horizontal = b.JustifyContent switch {
                    "center" => "Center",
                    "flex-end" => "Right",
                    _ => null
                };
                string? vertical = b.AlignItems switch {
                    "center" => "Center",
                    "flex-start" => "Top",
                    "flex-end" => "Bottom",
                    _ => null
                };
                if (horizontal is not null) {
                    lines.Add($"style.justify(yuri::ui::layout::HorizontalAlignment::{horizontal});");
                }

                if (vertical is not null) {
                    lines.Add($"style.align(yuri::ui::layout::VerticalAlignment::{vertical});");
                }
            }

            EmitTransitions(lines, "style.transitions", style.Transitions);
            foreach ((string state, StyleValues stateValue) in style.States) {
                string target = state switch {
                    "hover" => "style.hover()",
                    "active" => "style.active()",
                    "disabled" => "style.disabled()",
                    _ => ""
                };
                if (target.Length == 0) {
                    continue;
                }

                var stateLines = new List<string>();
                EmitStateStyleCalls(stateLines, target, stateValue);
                lines.AddRange(stateLines);
            }

            if (style.ReducedMotionDisableAnimation) {
                lines.Add("style.disable_animation_on_reduced_motion(true);");
            }

            if (style.ReducedMotionDisableTransition) {
                lines.Add("style.disable_transition_on_reduced_motion(true);");
            }

            if (style.Before is not null && style.Before.Present) {
                EmitDecorationCalls(lines, "before", style.Before);
            }

            if (style.After is not null && style.After.Present) {
                EmitDecorationCalls(lines, "after", style.After);
            }

            for (int i = 0; i < style.Animations.Count; i++) {
                EmitAnimationCalls(lines, style.Animations[i], i);
            }

            string body = string.Join("\n", lines);
            return
                $"yuri::ui::style::build_style([](yuri::ui::style::Style &style) {{\n{IndentAll(body, 1)}\n}})";
        }

        private void AppendStyleBindings(List<string> parts, ResolvedStyle style, GenCtx ctx)
        {
            void Bind(string key, string type, object? fallback, string setter)
            {
                if (!style.Dynamic.TryGetValue(key, out var rules) || rules.Count == 0) {
                    return;
                }

                string expression = DynamicValueCode(type, FormatRuleValue(type, fallback), rules, ctx);
                string body = Lines(
                    "auto &box = static_cast<yuri::ui::style::StyleBox &>(widget);",
                    $"auto expression = {expression};",
                    "return expression.bind([&box](const auto &value) {",
                    $"  box.{setter}(value);",
                    "});");
                parts.Add($"bind({Lambda("yuri::ui::Widget &widget", body)})");
            }

            Bind("background", "yuri::graphics::Color", style.Base.Background, "set_normal_background");
            Bind("radius", "float", style.Base.Radius, "set_normal_radius");
            Bind("padding", "yuri::ui::layout::Insets", style.Base.Padding, "set_content_padding");
            Bind("transform", "yuri::ui::style::Transform", style.Base.Transform, "set_normal_transform");
            Bind("opacity", "float", style.Base.Opacity ?? 1, "set_normal_opacity");
            Bind("brightness", "float", style.Base.Brightness ?? 1, "set_normal_brightness");
        }

        private string EmitNode(IrNode node, GenCtx ctx)
        {
            node.Events.TryGetValue("click", out var click);
            bool clickable = node.Kind == "container" && click is not null;
            if (node.Kind != "list" && (clickable || IsRichStyle(node))) {
                string inner = node.Kind switch {
                    "container" => EmitContainer(node, ctx, true),
                    "label" => EmitLabel(node, ctx, true),
                    "button" => EmitButton(node, ctx, true),
                    "slider" => EmitSlider(node, ctx, true),
                    _ => "yuri::ui::dsl::VBox()"
                };
                string styleExpr = BuildStyleExpr(node);
                var wrapperParts = new List<string>();
                AppendCommonAttrs(wrapperParts, node, ctx);
                AppendStyleBindings(wrapperParts, node.Style, ctx);
                if (node.Style.Base.Display == "inline-flex" && !node.Attrs.ContainsKey("width")) {
                    wrapperParts.Add("halignment(yuri::ui::layout::HorizontalAlignment::Left)");
                    wrapperParts.Add("valignment(yuri::ui::layout::VerticalAlignment::Top)");
                }

                var richLines = new List<string> {
                    "yuri::ui::dsl::custom(",
                    "  yuri::ui::views::style_wrap("
                };
                richLines.AddRange(IndentAll(styleExpr + ",", 2).Split('\n'));
                richLines.AddRange(IndentAll(inner, 2).Split('\n'));
                if (clickable) {
                    richLines[^1] += ",";
                    richLines.Add(IndentAll(Lambda("", EmitEffect(click!, ctx)), 2));
                }
                richLines.Add("  )");
                richLines.Add(")");
                foreach (string part in wrapperParts) {
                    AddChainPart(richLines, 1, part);
                }

                return string.Join("\n", richLines);
            }

            return node.Kind switch {
                "container" => EmitContainer(node, ctx, false),
                "label" => EmitLabel(node, ctx, false),
                "button" => EmitButton(node, ctx, false),
                "slider" => EmitSlider(node, ctx, false),
                "component" => EmitComponent(node, ctx),
                "branch" => EmitBranch(node, ctx),
                "list" => EmitList(node, ctx),
                _ => "yuri::ui::dsl::VBox()"
            };
        }

        private string AttrCall(string method, AttrBinding attr, GenCtx ctx, string kind = "number")
        {
            if (attr.HasStatic) {
                if (kind == "string") return $"{method}({CppString(StringValue(attr.Static))})";
                if (kind == "bool") {
                    return $"{method}({(ToBool(attr.Static) ? "true" : "false")})";
                }

                return $"{method}({FormatFloat(ToDouble(attr.Static))})";
            }

            if (attr.Expr is not null) {
                var tpl = EmitTpl(attr.Expr, ctx);
                if (tpl.Reactive) {
                    return $"{method}({tpl.Code})";
                }

                if (kind is "bool" or "string") {
                    return $"{method}({tpl.Code})";
                }

                return $"{method}(static_cast<float>({tpl.Code}))";
            }

            return "";
        }

        private TplResult CombineTpl(TplResult a, TplResult b, string op)
        {
            return CombineTpl(a, b, (left, right) => BinaryCode(left, op, right));
        }

        private static TplResult CombineTpl(TplResult a, TplResult b, Func<string, string, string> combine)
        {
            if (!a.Reactive && !b.Reactive) {
                return new TplResult { Code = combine(a.Code, b.Code), Reactive = false };
            }

            if (a.Reactive && !b.Reactive) {
                return new TplResult {
                    Code = $"({a.Code}).map([right = {b.Code}](const auto &left) {{ return {combine("left", "right")}; }})",
                    Reactive = true
                };
            }

            if (!a.Reactive && b.Reactive) {
                return new TplResult {
                    Code = $"({b.Code}).map([left = {a.Code}](const auto &right) {{ return {combine("left", "right")}; }})",
                    Reactive = true
                };
            }

            return new TplResult {
                Code =
                    $"yuri::ui::combine({a.Code}, {b.Code}, [](const auto &left, const auto &right) {{ return {combine("left", "right")}; }})",
                Reactive = true
            };
        }

        private static double? GetStyleNumber(StyleValues style, string key)
        {
            return key switch {
                "width" => style.Width,
                "height" => style.Height,
                "minWidth" => style.MinWidth,
                "maxWidth" => style.MaxWidth,
                "minHeight" => style.MinHeight,
                "maxHeight" => style.MaxHeight,
                "flex" => style.Flex,
                _ => null
            };
        }

        private string EmitContextMenu(List<ContextMenuEntry> menu, GenCtx ctx)
        {
            // 只安装工厂。打开时读取标题，选中时执行回调，不创建常驻的布局或文本节点。
            var items = menu.Select(item => {
                if (item.Label is null) return "yuri::ui::dsl::MenuSeparator()";
                string label = item.Label.Expr is { } expr ? EmitValue(expr, ctx) : CppString(item.Label.StaticText!);
                string click = Lambda("", EmitEffect(item.Click!, ctx));
                return $"yuri::ui::dsl::MenuItem({label}).on_click({click})";
            });
            string body = $"return yuri::ui::dsl::Menu(\n{IndentAll(string.Join(",\n", items), 1)}\n);";
            return $"context_menu(yuri::ui::dsl::LazyMenu{{ {Lambda("", body)} }})";
        }

        private void AppendCommonAttrs(List<string> parts, IrNode node, GenCtx ctx, bool skipVisible = false)
        {
            if (node.ContextMenu is { Count: > 0 } menu) parts.Add(EmitContextMenu(menu, ctx));
            if (node.Popup is { } popup) {
                string target = RefTargetRef(popup.Target, Prefix(ctx));
                string placement = char.ToUpperInvariant(popup.Placement[0]) + popup.Placement[1..];
                string body = EmitNode(popup.Content, ctx);
                parts.Add($"popup(yuri::ui::dsl::Popup({target})" +
                          $".placement(yuri::ui::Placement::{placement}).gap({FormatFloat(popup.Gap)})" +
                          ".dismiss_on_outside_press().dismiss_on_escape().dismiss_on_focus_lost()" +
                          $".content(\n{IndentAll(body, 1)}\n))");
            }
            var style = node.Style;
            var baseStyle = style.Base;
            if (baseStyle.PointerEvents is not null) {
                string mode = baseStyle.PointerEvents == "none" ? "Ignore" : "Normal";
                parts.Add($"hit_test(yuri::ui::HitTestMode::{mode})");
            }
            if (baseStyle.Margin is not null) {
                double[] m = baseStyle.Margin;
                parts.Add(
                    $"margin(yuri::ui::layout::Insets{{ {FormatFloat(m[0])}, {FormatFloat(m[1])}, {FormatFloat(m[2])}, {FormatFloat(m[3])} }})");
            }

            if (style.Dynamic.TryGetValue("margin", out var marginRules) && marginRules.Count > 0) {
                double[] baseMargin = baseStyle.Margin ?? [0, 0, 0, 0];
                string marginCode = DynamicValueCode(
                    "yuri::ui::layout::Insets",
                    FormatRuleValue("yuri::ui::layout::Insets", baseMargin),
                    marginRules,
                    ctx
                );
                parts.Add(
                    $"bind({Lambda("yuri::ui::Widget &widget", Lines(
                        $"auto expr = {marginCode};",
                        "return expr.bind([&widget](const yuri::ui::layout::Insets &value) {",
                        "  widget.set_margin(value);",
                        "});"))})"
                );
            }

            var styleLayout = new (string StyleKey, string Method)[] {
                ("width", "width"),
                ("height", "height"),
                ("minWidth", "min_width"),
                ("maxWidth", "max_width"),
                ("minHeight", "min_height"),
                ("maxHeight", "max_height"),
                ("flex", "flex")
            };

            var attrKeyForStyle = new Dictionary<string, string> {
                ["width"] = "width",
                ["height"] = "height",
                ["minWidth"] = "min-width",
                ["maxWidth"] = "max-width",
                ["minHeight"] = "min-height",
                ["maxHeight"] = "max-height",
                ["flex"] = "flex"
            };

            foreach ((string styleKey, string method) in styleLayout) {
                if (node.Attrs.ContainsKey(attrKeyForStyle[styleKey])) {
                    continue;
                }

                double? baseValue = GetStyleNumber(baseStyle, styleKey);
                style.Dynamic.TryGetValue(styleKey, out var rules);
                if (rules is not null && rules.Count > 0) {
                    if (styleKey is "width" or "height") {
                        string baseOpt = baseValue.HasValue
                            ? $"std::optional<float>({FormatFloat(baseValue.Value)})"
                            : "std::optional<float>(std::nullopt)";

                        string cases = string.Join(",\n", rules.Select(rule =>
                            $"{{ {BoolExpression(rule.When, ctx)}, std::optional<float>({FormatFloat(ToDouble(rule.Value))}) }}"));

                        parts.Add(
                            $"{method}(yuri::ui::views::dynamic_value<std::optional<float>>({baseOpt}, {{\n{IndentAll(cases, 1)}\n}}))");
                    } else {
                        string baseCode = FormatFloat(baseValue ?? 0);
                        parts.Add($"{method}({DynamicValueCode("float", baseCode, rules, ctx)})");
                    }
                } else if (styleKey == "flex") {
                    parts.Add($"flex({FormatFloat(baseValue ?? 0)})");
                } else if (baseValue.HasValue) {
                    parts.Add($"{method}({FormatFloat(baseValue.Value)})");
                }
            }

            var simple = new (string Key, string Method, string Kind)[] {
                ("width", "width", "number"),
                ("height", "height", "number"),
                ("min-width", "min_width", "number"),
                ("max-width", "max_width", "number"),
                ("min-height", "min_height", "number"),
                ("max-height", "max_height", "number"),
                ("flex", "flex", "number"),
                ("title", "tooltip", "string"),
                ("enabled", "enabled", "bool")
            };

            foreach ((string key, string method, string kind) in simple) {
                if (!node.Attrs.TryGetValue(key, out var attr)) {
                    continue;
                }

                string call = AttrCall(method, attr, ctx, kind);
                if (call.Length > 0) {
                    parts.Add(call);
                }
            }

            if (!skipVisible) {
                node.Attrs.TryGetValue("visible", out var visibleAttr);
                TplResult? visibleTpl = null;
                if (node.Show is not null) {
                    var showTpl = EmitTpl(node.Show, ctx);
                    if (visibleAttr is not null) {
                        var attrTpl = visibleAttr.HasStatic
                            ? new TplResult { Code = ToBool(visibleAttr.Static) ? "true" : "false", Reactive = false }
                            : EmitTpl(visibleAttr.Expr!, ctx);

                        visibleTpl = CombineTpl(showTpl, attrTpl, "&&");
                    } else {
                        visibleTpl = showTpl;
                    }
                } else if (visibleAttr is not null) {
                    if (visibleAttr.HasStatic) {
                        visibleTpl = new TplResult
                            { Code = ToBool(visibleAttr.Static) ? "true" : "false", Reactive = false };
                    } else if (visibleAttr.Expr is not null) {
                        visibleTpl = EmitTpl(visibleAttr.Expr, ctx);
                    }
                }

                style.Dynamic.TryGetValue("display", out var displayRules);
                if (baseStyle.Display == "none") {
                    var hidden = new TplResult { Code = "false", Reactive = false };
                    visibleTpl = visibleTpl is not null ? CombineTpl(visibleTpl, hidden, "&&") : hidden;
                } else if (displayRules is not null && displayRules.Count > 0) {
                    string cases = string.Join(", ", displayRules.Select(rule =>
                        $"{{ {BoolExpression(rule.When, ctx)}, std::string({CppString(StringValue(rule.Value))}) }}"));

                    var baseDisplay = $"std::string({CppString(baseStyle.Display ?? "flex")})";
                    var displayTpl = new TplResult {
                        Code =
                            $"yuri::ui::views::dynamic_value<std::string>({baseDisplay}, {{ {cases} }}).map([](const std::string &value) {{ return value != \"none\"; }})",
                        Reactive = true
                    };

                    visibleTpl = visibleTpl is not null ? CombineTpl(visibleTpl, displayTpl, "&&") : displayTpl;
                }

                if (visibleTpl is not null) {
                    parts.Add($"visible({visibleTpl.Code})");
                }
            }

            if (node.Attrs.TryGetValue("__valign", out var valign) && valign.HasStatic) {
                var map = new Dictionary<string, string> {
                    ["top"] = "Top",
                    ["center"] = "Center",
                    ["bottom"] = "Bottom",
                    ["stretch"] = "Stretch"
                };

                string value = StringValue(valign.Static);
                parts.Add(
                    $"valignment(yuri::ui::layout::VerticalAlignment::{map.GetValueOrDefault(value, "Stretch")})");
            }

            if (node.Attrs.TryGetValue("__halign", out var halign) && halign.HasStatic) {
                var map = new Dictionary<string, string> {
                    ["left"] = "Left",
                    ["center"] = "Center",
                    ["right"] = "Right",
                    ["stretch"] = "Stretch"
                };

                string value = StringValue(halign.Static);
                parts.Add(
                    $"halignment(yuri::ui::layout::HorizontalAlignment::{map.GetValueOrDefault(value, "Stretch")})");
            }
        }

        private static string StringValue(object? value)
        {
            return value switch {
                null => "",
                bool b => b ? "true" : "false",
                double d => TypeOps.FormatInvariant(d),
                _ => value.ToString() ?? ""
            };
        }

        private string EmitContainer(IrNode node, GenCtx ctx, bool rich)
        {
            if (node.SourceTag == "Layers") {
                var layout = new List<string>();
                if (!rich) AppendCommonAttrs(layout, node, ctx);
                return FormatBuilder("yuri::ui::dsl::Layers()", layout, EmitChildren(node.Children, ctx));
            }

            if (node.Scroll is not null) {
                var viewport = new List<string>();
                if (node.Scroll != "y") {
                    string axes = node.Scroll == "x" ? "Horizontal" : "Both";
                    viewport.Add($"axes(yuri::ui::components::ScrollAxes::{axes})");
                }

                if (node.Attrs.TryGetValue("reset-key", out var resetKey) && resetKey.Expr is not null) {
                    var key = EmitTpl(resetKey.Expr, ctx);
                    if (key.Reactive) {
                        viewport.Add($"reset_key(yuri::ui::views::value_expression({key.Code}))");
                    }
                }

                if (!rich) {
                    AppendCommonAttrs(viewport, node, ctx);
                }

                return FormatBuilder("yuri::ui::dsl::ScrollArea()", viewport, [EmitBox(node, ctx, rich)]);
            }

            return EmitBox(node, ctx, rich);
        }

        private string EmitBox(IrNode node, GenCtx ctx, bool rich)
        {
            var style = node.Style;
            string direction = node.Direction ?? style.Base.Direction ?? "column";
            node.Attrs.TryGetValue("padding", out var paddingAttr);
            if (rich) {
                paddingAttr = null;
            }

            bool paddingAttrStatic = paddingAttr?.HasStatic == true;
            bool paddingAttrBound = paddingAttr?.Expr is not null && paddingAttr.Expr is not LiteralExpr;
            var dynamicPadding = paddingAttrStatic
                ? new List<DynamicStyleRule>()
                : !rich && style.Dynamic.TryGetValue("padding", out var paddingRules)
                    ? paddingRules
                    : new List<DynamicStyleRule>();

            bool useBorder = !rich && (node.NeedsBorder == true || dynamicPadding.Count > 0 || paddingAttrBound);
            var boxParts = new List<string>();

            node.Attrs.TryGetValue("spacing", out var spacingAttr);
            double? baseGap = style.Base.Gap;
            if (spacingAttr?.HasStatic == true) {
                baseGap = ToDouble(spacingAttr.Static);
            }

            string? gapBinding = null;
            bool spacingIsBound = spacingAttr?.Expr is not null && spacingAttr.Expr is not LiteralExpr;
            if (spacingIsBound) {
                var tpl = EmitTpl(spacingAttr!.Expr!, ctx);
                if (tpl.Reactive) {
                    gapBinding = Lambda(
                        "yuri::ui::Widget &widget",
                        Lines(
                            $"auto expr = {NumericExpression(tpl)};",
                            "return expr.bind([&widget](const double value) {",
                            "  yuri::ui::views::set_spacing(widget, static_cast<float>(value));",
                            "});")
                    );
                } else {
                    baseGap = null;
                    boxParts.Add($"spacing(static_cast<float>({tpl.Code}))");
                }
            } else if (baseGap.HasValue) {
                boxParts.Add($"spacing({FormatFloat(baseGap.Value)})");
            }

            if (gapBinding is null && !spacingIsBound && spacingAttr?.HasStatic != true &&
                style.Dynamic.TryGetValue("gap", out var gapRules) && gapRules.Count > 0) {
                double baseValue = baseGap ?? 0;
                gapBinding = Lambda(
                    "yuri::ui::Widget &widget",
                    Lines(
                        $"auto expr = {DynamicValueCode("float", FormatFloat(baseValue), gapRules, ctx)};",
                        "return expr.bind([&widget](const double value) {",
                        "  yuri::ui::views::set_spacing(widget, static_cast<float>(value));",
                        "});")
                );
            }

            if (gapBinding is not null) {
                boxParts.Add($"bind({gapBinding})");
            }

            string? justify = style.Base.JustifyContent;
            if (justify is not null && justify != "flex-start") {
                var map = new Dictionary<string, string> {
                    ["center"] = "Center",
                    ["flex-end"] = direction == "row" ? "Right" : "Bottom"
                };

                if (map.TryGetValue(justify, out string? alignment)) {
                    if (direction == "row") {
                        boxParts.Add(
                            $"content_align(yuri::ui::layout::Alignment{{ .horizontal = yuri::ui::layout::HorizontalAlignment::{alignment}, .vertical = yuri::ui::layout::VerticalAlignment::Stretch }})");
                    } else {
                        boxParts.Add(
                            $"content_align(yuri::ui::layout::Alignment{{ .horizontal = yuri::ui::layout::HorizontalAlignment::Stretch, .vertical = yuri::ui::layout::VerticalAlignment::{alignment} }})");
                    }
                }
            }

            var children = EmitChildren(node.Children, ctx);
            string boxCtor = direction == "row" ? "yuri::ui::dsl::HBox()" : "yuri::ui::dsl::VBox()";

            if (useBorder) {
                var borderParts = new List<string>();
                if (style.Dynamic.TryGetValue("background", out var bgRules) && bgRules.Count > 0) {
                    uint baseColor = style.Base.Background ?? 0;
                    borderParts.Add(
                        $"background({DynamicValueCode("yuri::graphics::Color", CppColor(baseColor), bgRules, ctx)})");
                } else if (style.Base.Background.HasValue) {
                    borderParts.Add($"background({CppColor(style.Base.Background.Value)})");
                }

                if (style.Dynamic.TryGetValue("radius", out var radiusRules) && radiusRules.Count > 0) {
                    double baseRadius = style.Base.Radius ?? 0;
                    borderParts.Add($"radius({DynamicValueCode("float", FormatFloat(baseRadius), radiusRules, ctx)})");
                } else if (style.Base.Radius.HasValue) {
                    borderParts.Add($"radius({FormatFloat(style.Base.Radius.Value)})");
                }

                double[]? basePadding = paddingAttrStatic ? null : style.Base.Padding;
                if (paddingAttrStatic) {
                    double p = ToDouble(paddingAttr!.Static);
                    basePadding = [p, p, p, p];
                }

                if (paddingAttrBound) {
                    var tpl = EmitTpl(paddingAttr!.Expr!, ctx);
                    if (tpl.Reactive) {
                        borderParts.Add(
                            $"bind({Lambda("yuri::ui::Widget &widget", Lines(
                                "auto *const border = static_cast<yuri::ui::components::Border *>(&widget);",
                                $"auto expr = {NumericExpression(tpl)};",
                                "return expr.bind([border](const double value) {",
                                "  const auto v = static_cast<float>(value);",
                                "  border->set_padding(yuri::ui::layout::Insets(v));",
                                "});"))})"
                        );
                    } else {
                        borderParts.Add($"padding(static_cast<float>({tpl.Code}))");
                    }
                } else if (dynamicPadding.Count > 0) {
                    double[] baseValue = basePadding ?? [0, 0, 0, 0];
                    borderParts.Add(
                        $"bind({Lambda("yuri::ui::Widget &widget", Lines(
                            "auto *const border = static_cast<yuri::ui::components::Border *>(&widget);",
                            $"auto expr = {DynamicValueCode("yuri::ui::layout::Insets", FormatRuleValue("yuri::ui::layout::Insets", baseValue), dynamicPadding, ctx)};",
                            "return expr.bind([border](const yuri::ui::layout::Insets &value) {",
                            "  border->set_padding(value);",
                            "});"))})"
                    );
                } else if (basePadding is not null) {
                    borderParts.Add(
                        $"padding(yuri::ui::layout::Insets{{ {FormatFloat(basePadding[0])}, {FormatFloat(basePadding[1])}, {FormatFloat(basePadding[2])}, {FormatFloat(basePadding[3])} }})");
                }

                if (!rich && node.Scroll is null) {
                    AppendCommonAttrs(borderParts, node, ctx);
                }

                if (children.Count == 0 && boxParts.Count == 0) {
                    return Chain("yuri::ui::dsl::Border()", borderParts);
                }

                string boxExpr = FormatBuilder(boxCtor, boxParts, children);
                return FormatBuilder("yuri::ui::dsl::Border()", borderParts, new List<string> { boxExpr });
            } else {
                var boxAllParts = new List<string>(boxParts);
                double[]? basePadding = rich ? null : style.Base.Padding;
                if (paddingAttr?.HasStatic == true) {
                    double p = ToDouble(paddingAttr.Static);
                    basePadding = [p, p, p, p];
                }

                if (paddingAttrBound) {
                    var tpl = EmitTpl(paddingAttr!.Expr!, ctx);
                    if (tpl.Reactive) {
                        boxAllParts.Add(
                            $"bind({Lambda("yuri::ui::Widget &widget", Lines(
                                $"auto expr = {NumericExpression(tpl)};",
                                "return expr.bind([&widget](const double value) {",
                                "  const auto v = static_cast<float>(value);",
                                "  yuri::ui::views::set_box_padding(widget, v);",
                                "});"))})"
                        );
                    } else {
                        boxAllParts.Add($"padding(static_cast<float>({tpl.Code}))");
                    }
                } else if (basePadding is not null) {
                    boxAllParts.Add(
                        $"padding(yuri::ui::layout::Insets{{ {FormatFloat(basePadding[0])}, {FormatFloat(basePadding[1])}, {FormatFloat(basePadding[2])}, {FormatFloat(basePadding[3])} }})");
                }

                if (!rich && node.Scroll is null) {
                    AppendCommonAttrs(boxAllParts, node, ctx);
                }

                return FormatBuilder(boxCtor, boxAllParts, children);
            }
        }

        private static string FormatBuilder(string baseExpr, List<string> parts, List<string> children)
        {
            var lines = new List<string> { baseExpr };
            foreach (string part in parts) {
                AddChainPart(lines, 1, part);
            }

            if (children.Count == 0) {
                lines[^1] += "()";
                return string.Join("\n", lines);
            }

            int openIndent = parts.Count > 0 ? 1 : 0;
            lines[^1] += "(";
            for (int i = 0; i < children.Count; i++) {
                string child = IndentAll(children[i], openIndent + 1);
                if (i < children.Count - 1) {
                    child += ",";
                }

                lines.AddRange(child.Split('\n'));
            }

            lines.Add(Pad(openIndent) + ")");
            return string.Join("\n", lines);
        }

        private static string NumericExpression(TplResult tpl)
        {
            if (tpl.Reactive) {
                return $"yuri::ui::views::value_expression({tpl.Code})";
            }

            return $"yuri::ui::views::constant<double>(static_cast<double>({tpl.Code}))";
        }

        private string EmitLabel(IrNode node, GenCtx ctx, bool rich)
        {
            var parts = new List<string>();
            string textArg = EmitTextArgument(node, ctx);
            var baseExpr = $"yuri::ui::dsl::Label({textArg})";
            var style = node.Style;
            node.Attrs.TryGetValue("role", out var roleAttr);
            string role = roleAttr?.HasStatic == true ? StringValue(roleAttr.Static) : "Body";
            node.Attrs.TryGetValue("color", out var colorAttr);
            if (colorAttr?.HasStatic == true) {
                uint? color = Styles.ParseColor(StringValue(colorAttr.Static));
                if (color is not null) {
                    parts.Add($"color({CppColor(color.Value)})");
                }
            } else if (style.Dynamic.TryGetValue("color", out var colorRules) && colorRules.Count > 0) {
                // 空规则回到当前角色令牌，不能在挂载时把某个主题的颜色写死。
                string baseColor = style.Base.Color.HasValue ? CppColor(style.Base.Color.Value) : "std::nullopt";
                parts.Add($"color({DynamicValueCode("std::optional<yuri::graphics::Color>", baseColor, colorRules, ctx)})");
            } else if (style.Base.Color.HasValue) {
                parts.Add($"color({CppColor(style.Base.Color.Value)})");
            }

            node.Attrs.TryGetValue("size", out var sizeAttr);
            if (sizeAttr?.HasStatic == true) {
                parts.Add($"size({FormatFloat(ToDouble(sizeAttr.Static))})");
            } else if (sizeAttr?.Expr is not null) {
                var tpl = EmitTpl(sizeAttr.Expr, ctx);
                if (tpl.Reactive) {
                    parts.Add($"size({tpl.Code})");
                } else {
                    parts.Add($"size(static_cast<float>({tpl.Code}))");
                }
            } else if (style.Dynamic.TryGetValue("fontSize", out var fontSizeRules) && fontSizeRules.Count > 0) {
                string baseSize = style.Base.FontSize.HasValue ? FormatFloat(style.Base.FontSize.Value) : "std::nullopt";
                parts.Add($"size({DynamicValueCode("std::optional<float>", baseSize, fontSizeRules, ctx)})");
            } else if (style.Base.FontSize.HasValue) {
                parts.Add($"size({FormatFloat(style.Base.FontSize.Value)})");
            }

            if (roleAttr?.HasStatic == true) {
                parts.Add($"role(yuri::ui::components::LabelRole::{role})");
            }

            if (style.Base.FontWeight == "bold") {
                parts.Add("bold(true)");
            } else if (style.Base.FontWeight == "normal") {
                parts.Add("bold(false)");
            }

            if (style.Base.LetterSpacing.HasValue) {
                parts.Add($"letter_spacing({FormatFloat(style.Base.LetterSpacing.Value)})");
            }

            if (style.Base.TextAlign is { } alignment) {
                string side = alignment switch { "left" => "CenterLeft", "right" => "CenterRight", _ => "Center" };
                parts.Add($"content_align(yuri::ui::layout::Alignment::{side})");
            } else if (rich &&
                (style.Base.JustifyContent == "center" || style.Base.AlignItems == "center")) {
                parts.Add("content_align(yuri::ui::layout::Alignment::Center)");
            }

            if (!rich) {
                AppendCommonAttrs(parts, node, ctx);
            }

            return Chain(baseExpr, parts);
        }

        private string EmitTextArgument(IrNode node, GenCtx ctx)
        {
            (bool IsStatic, string? Text, Expr? Expr) source = (false, null, null);
            if (!string.IsNullOrEmpty(node.Text?.StaticText)) {
                source = (true, node.Text!.StaticText, null);
            } else if (node.Text?.Expr is not null) {
                source = (false, null, node.Text.Expr);
            } else if (node.Attrs.TryGetValue("text", out var attr)) {
                if (attr.HasStatic) {
                    source = (true, StringValue(attr.Static), null);
                } else if (attr.Expr is not null) {
                    source = (false, null, attr.Expr);
                }
            }

            if (source.IsStatic && source.Text is not null) {
                return CppString(source.Text);
            }

            if (source.Expr is not null) {
                return EmitTpl(source.Expr, ctx).Code;
            }

            return "\"\"";
        }

        private (string Ctor, string TextSuffix) EmitTextArgumentInner(IrNode node, GenCtx ctx)
        {
            (bool IsStatic, string? Text, Expr? Expr) source = (false, null, null);
            if (!string.IsNullOrEmpty(node.Text?.StaticText)) {
                source = (true, node.Text!.StaticText, null);
            } else if (node.Text?.Expr is not null) {
                source = (false, null, node.Text.Expr);
            } else if (node.Attrs.TryGetValue("text", out var attr)) {
                if (attr.HasStatic) {
                    source = (true, StringValue(attr.Static), null);
                } else if (attr.Expr is not null) {
                    source = (false, null, attr.Expr);
                }
            }

            if (source.IsStatic && source.Text is not null) {
                return (CppString(source.Text), "");
            }

            if (source.Expr is not null) {
                var tpl = EmitTpl(source.Expr, ctx);
                if (tpl.Reactive) {
                    return ("\"\"", $".text({tpl.Code})");
                }

                return (tpl.Code, "");
            }

            return ("\"\"", "");
        }

        private string SliderValueSource(IrNode node, GenCtx ctx)
        {
            if (!node.Attrs.TryGetValue("value", out var attr)) {
                return "yuri::ui::views::constant<double>(0.0)";
            }

            if (attr.HasStatic) {
                return $"yuri::ui::views::constant<double>({FormatDouble(ToDouble(attr.Static))})";
            }

            if (attr.Expr is not null) {
                var tpl = EmitTpl(attr.Expr, ctx);
                if (tpl.Reactive) {
                    return $"yuri::ui::views::value_expression({tpl.Code})";
                }

                return $"yuri::ui::views::constant<double>(static_cast<double>({tpl.Code}))";
            }

            return "yuri::ui::views::constant<double>(0.0)";
        }

        private string EmitSlider(IrNode node, GenCtx ctx, bool rich)
        {
            string valueSource = SliderValueSource(node, ctx);
            string callback = "[](const float) {}";
            if (node.Events.TryGetValue("changed", out var changed)) {
                var eventCtx = new GenCtx {
                    Receiver = ctx.Receiver,
                    RowParams = ctx.RowParams,
                    EventParams = new List<string> { "value" }
                };
                callback = Lambda("const float value", EmitEffect(changed, eventCtx));
            }

            var parts = new List<string>();
            if (!rich) {
                AppendCommonAttrs(parts, node, ctx);
            }

            return Chain($"yuri::ui::dsl::Slider({valueSource}, {callback})", parts);
        }

        private string EmitButton(IrNode node, GenCtx ctx, bool rich)
        {
            (string ctor, string textSuffix) = EmitTextArgumentInner(node, ctx);
            node.Attrs.TryGetValue("variant", out var variantAttr);
            string variant = variantAttr?.HasStatic == true
                ? $", yuri::ui::components::ButtonVariant::{StringValue(variantAttr.Static)}"
                : "";

            var parts = new List<string>();
            if (textSuffix.Length > 0) {
                parts.Add(textSuffix.Substring(1));
            }

            var style = node.Style;
            style.Dynamic.TryGetValue("background", out var bgDyn);
            style.Dynamic.TryGetValue("color", out var colorDyn);
            style.Dynamic.TryGetValue("radius", out var radiusDyn);
            style.Dynamic.TryGetValue("fontSize", out var fontSizeDyn);
            style.Dynamic.TryGetValue("padding", out var paddingDyn);
            bool hasDynamicAppearance =
                (bgDyn?.Count ?? 0) > 0 ||
                (colorDyn?.Count ?? 0) > 0 ||
                (radiusDyn?.Count ?? 0) > 0 ||
                (fontSizeDyn?.Count ?? 0) > 0 ||
                (paddingDyn?.Count ?? 0) > 0;

            bool hasBaseAppearance =
                style.Base.Background.HasValue || style.Base.Color.HasValue ||
                style.Base.Radius.HasValue || style.Base.FontSize.HasValue ||
                style.Base.Padding is not null;

            if (hasDynamicAppearance) {
                // 多个字段可以引用同一条 :class 条件。只求值一次，仍按每个字段的原优先级应用。
                var conditions = new List<string>();
                var assignments = new List<string>();
                void AddField(string name, string type, object? initial, List<DynamicStyleRule>? rules)
                {
                    if (initial is not null) {
                        assignments.Add($"result.{name} = {FormatRuleValue(type, initial)};");
                    }

                    foreach (var rule in rules ?? []) {
                        string condition = BoolExpression(rule.When, ctx);
                        int index = conditions.IndexOf(condition);
                        if (index < 0) {
                            index = conditions.Count;
                            conditions.Add(condition);
                        }

                        assignments.Add($"if (active[{index}]) result.{name} = {FormatRuleValue(type, rule.Value)};");
                    }
                }

                AddField("background", "yuri::graphics::Color", style.Base.Background, bgDyn);
                AddField("foreground", "yuri::graphics::Color", style.Base.Color, colorDyn);
                AddField("radius", "float", style.Base.Radius, radiusDyn);
                AddField("font_size", "float", style.Base.FontSize, fontSizeDyn);
                AddField("padding", "yuri::ui::layout::Insets", style.Base.Padding, paddingDyn);

                string body = Lines(
                    "return yuri::ui::views::bind_button_appearance(",
                    "  static_cast<yuri::ui::components::Button &>(widget),",
                    "  std::array{",
                    IndentAll(string.Join(",\n", conditions), 2),
                    "  },",
                    "  [](const auto &active) {",
                    "    yuri::ui::views::ButtonAppearance result;",
                    IndentAll(string.Join("\n", assignments), 2),
                    "    return result;",
                    "  }",
                    ");");
                parts.Add($"bind({Lambda("yuri::ui::Widget &widget", body)})");
            } else if (hasBaseAppearance) {
                var fields = new List<string>();
                if (style.Base.Background.HasValue) {
                    fields.Add($".background = {CppColor(style.Base.Background.Value)}");
                }

                if (style.Base.Color.HasValue) {
                    fields.Add($".foreground = {CppColor(style.Base.Color.Value)}");
                }

                if (style.Base.Radius.HasValue) {
                    fields.Add($".radius = {FormatFloat(style.Base.Radius.Value)}");
                }

                if (style.Base.FontSize.HasValue) {
                    fields.Add($".font_size = {FormatFloat(style.Base.FontSize.Value)}");
                }

                if (!rich && style.Base.Padding is not null) {
                    double[] p = style.Base.Padding;
                    fields.Add(
                        $".padding = yuri::ui::layout::Insets{{ {FormatFloat(p[0])}, {FormatFloat(p[1])}, {FormatFloat(p[2])}, {FormatFloat(p[3])} }}");
                }

                if (rich) {
                    fields.RemoveAll(field => field.StartsWith(".background =", StringComparison.Ordinal));
                    fields.Insert(0, ".background = 0x00000000u");
                }

                parts.Add(
                    $"bind({Lambda("yuri::ui::Widget &widget", Lines(
                        $"yuri::ui::views::apply_button_appearance(static_cast<yuri::ui::components::Button &>(widget), yuri::ui::views::ButtonAppearance{{ {string.Join(", ", fields)} }});",
                        "return yuri::Scope{};"))})"
                );
            }

            if (!rich) {
                AppendCommonAttrs(parts, node, ctx);
            }
            if (node.Events.TryGetValue("click", out var click)) {
                parts.Add($"on_click({Lambda("", EmitEffect(click, ctx))})");
            }

            return Chain($"yuri::ui::dsl::Button({ctor}{variant})", parts);
        }

        private string CoerceToType(string code, TsType type)
        {
            return type.Kind switch {
                TypeKind.Number => $"static_cast<double>({code})",
                TypeKind.String => $"std::string({code})",
                TypeKind.Boolean => $"static_cast<bool>({code})",
                _ => code
            };
        }

        private static string PropFieldForComponent(string name)
        {
            return SanitizeIdent(ToSnake(name));
        }

        private static string EmitFieldForComponent(string name)
        {
            return SanitizeIdent(ToSnake(name));
        }

        private string EmitComponent(IrNode node, GenCtx ctx)
        {
            string body = EmitComponentFactory(node, ctx);
            if (node.ComponentKey is not { } expr) return body;

            var key = EmitTpl(expr, ctx);
            if (!key.Reactive) return body;
            return $"yuri::ui::dsl::Keyed({key.Code}, [=]() {{\n{IndentAll("return " + body + ";", 1)}\n}})";
        }

        private string EmitComponentFactory(IrNode node, GenCtx ctx)
        {
            var info = node.Component!;
            var qualified = $"{info.Namespace}::{info.ClassName}";
            var propsParts = new List<string>();
            bool native = info.Factory is not null;
            foreach (var prop in info.Props) {
                if (node.ComponentProps is null || !node.ComponentProps.TryGetValue(prop.Name, out var given)) {
                    continue;
                }

                string cpp = CppType(prop.Type);
                string initializer = native ? "" : $".{PropFieldForComponent(prop.Name)} = ";
                if (given.HasLiteral) {
                    propsParts.Add(
                        $"{initializer}yuri::ui::views::constant<{cpp}>({CppLiteralForType(given.Literal, prop.Type)})");
                } else if (given.Expr is not null) {
                    var tpl = EmitTpl(given.Expr, ctx);
                    if (!native && prop.Type.Source == "cpp") {
                        propsParts.Add($"{initializer}yuri::ui::views::record_expression<{cpp}>({tpl.Code})");
                    } else if (tpl.Reactive) {
                        propsParts.Add($"{initializer}yuri::ui::views::value_expression({tpl.Code})");
                    } else {
                        propsParts.Add(
                            $"{initializer}yuri::ui::views::constant<{cpp}>({CoerceToType(tpl.Code, prop.Type)})");
                    }
                }
            }

            var eventParts = new List<string>();
            foreach (var emit in info.Emits) {
                if (node.ComponentEvents is null || !node.ComponentEvents.TryGetValue(emit.Name, out var handler)) {
                    if (native) eventParts.Add("{}");
                    continue;
                }

                string field = EmitFieldForComponent(emit.Name);
                var paramNames = new List<string>();
                string args = string.Join(", ", emit.Args.Select((t, i) => {
                    string cpp = CppType(t);
                    string pass = t.Kind is TypeKind.Object or TypeKind.Array ? $"const {cpp} &" : cpp;
                    string paramName = SanitizeIdent(Regex.Replace(emit.Name, "[^A-Za-z0-9_]", "_")) + "_" + i;
                    paramNames.Add(paramName);
                    return $"{pass} {paramName}";
                }));
                var eventCtx = new GenCtx {
                    Receiver = ctx.Receiver,
                    RowParams = ctx.RowParams,
                    EventParams = paramNames
                };
                string call = EmitEffect(handler, eventCtx);

                eventParts.Add(native ? Lambda(args, call) : $".{field} = {Lambda(args, call)}");
            }

            if (native) {
                if (info.DefaultSlot) {
                    // 保留插槽作用域，按原生容器给出的父控件直接挂载，不增加中转 Widget。
                    var content = EmitNode(node.Children.Single(), ctx);
                    eventParts.Add(Lambda("yuri::ui::Widget &slot_parent",
                        $"return yuri::ui::dsl::mount_into(slot_parent,\n{IndentAll(content, 1)}\n);"));
                }
                return $"{info.Factory}({string.Join(", ", propsParts.Concat(eventParts))})";
            }
            var lines = new List<string> { $"{qualified}(" };
            var propLines = FormatStructInitializer($"{qualified}Props", propsParts, 1);
            propLines[^1] += ",";
            lines.AddRange(propLines);
            lines.AddRange(FormatStructInitializer($"{qualified}Events", eventParts, 1));
            lines.Add(").create()");
            return string.Join("\n", lines);
        }

        private static List<string> FormatStructInitializer(string typeName, List<string> fields, int indent)
        {
            var lines = new List<string>();
            if (fields.Count == 0) {
                lines.Add(Pad(indent) + $"{typeName}{{}}");
                return lines;
            }

            lines.Add(Pad(indent) + $"{typeName}{{");
            for (int i = 0; i < fields.Count; i++) {
                string[] fieldLines = fields[i].Split('\n');
                lines.Add(Pad(indent + 1) + fieldLines[0]);
                for (int j = 1; j < fieldLines.Length; j++) {
                    lines.Add(fieldLines[j].Length == 0 ? "" : Pad(indent + 1) + fieldLines[j]);
                }

                if (i < fields.Count - 1) {
                    lines[^1] += ",";
                }
            }

            lines.Add(Pad(indent) + "}");
            return lines;
        }

        // 只合并相邻、无 else、直接比较同一个响应式值与不同字面量的独立 v-if。
        private (string Source, string Key, IrNode Child)? SwitchCase(IrNode node, GenCtx ctx)
        {
            if (node.Branch is not { Otherwise: null, Cases: [var branch] } ||
                branch.Test is not BinaryExpr { Op: "==" } test) {
                return null;
            }

            var (source, key) = test.Left is LiteralExpr
                ? (test.Right, test.Left)
                : (test.Left, test.Right);
            if (source is not (RefExpr or PropRefExpr or AppStateExpr) ||
                key is not LiteralExpr { Value: double or string or bool } literal ||
                source.Type.Kind != key.Type.Kind) {
                return null;
            }

            return (EmitTpl(source, ctx).Code, CppRawLiteral(literal.Value), branch.Node);
        }

        private List<string> EmitChildren(List<IrNode> nodes, GenCtx ctx)
        {
            var children = new List<string>();
            for (int i = 0; i < nodes.Count;) {
                if (SwitchCase(nodes[i], ctx) is not { } first) {
                    children.Add(EmitNode(nodes[i++], ctx));
                    continue;
                }

                var cases = new List<(string Key, IrNode Child)> { (first.Key, first.Child) };
                int begin = i++;
                while (i < nodes.Count && SwitchCase(nodes[i], ctx) is { } next && next.Source == first.Source) {
                    cases.Add((next.Key, next.Child));
                    i++;
                }

                // 重复条件允许同时挂载多项，不能交给只显示一个分支的 Switch。
                if (cases.Count == 1 || cases.DistinctBy(c => c.Key).Count() != cases.Count) {
                    for (int j = begin; j < i; j++) {
                        children.Add(EmitNode(nodes[j], ctx));
                    }
                    continue;
                }

                var bodies = cases.Select(c =>
                    $"yuri::ui::dsl::Case({c.Key},\n{IndentAll(EmitNode(c.Child, ctx), 1)}\n)").ToList();
                children.Add(FormatBuilder($"yuri::ui::dsl::Switch({first.Source})", ["flex(0.0f)"], bodies));
            }

            return children;
        }

        private string EmitBranch(IrNode node, GenCtx ctx)
        {
            var branch = node.Branch!;
            string? inner = branch.Otherwise is not null ? EmitNode(branch.Otherwise, ctx) : null;
            for (int i = branch.Cases.Count - 1; i >= 0; i--) {
                var c = branch.Cases[i];
                string cond = BoolExpression(c.Test, ctx);
                string body = EmitNode(c.Node, ctx);
                var lines = new List<string> { $"yuri::ui::dsl::When({cond})" };
                AddChainPart(lines, 1, CallWithArg("then", body));
                if (inner is not null) {
                    AddChainPart(lines, 1, CallWithArg("otherwise", inner));
                }

                inner = string.Join("\n", lines);
            }

            var resultLines = new List<string> { inner ?? "yuri::ui::dsl::VBox()" };
            AddChainPart(resultLines, 1, "flex(0.0f)");
            return string.Join("\n", resultLines);
        }

        private string EmitList(IrNode node, GenCtx ctx)
        {
            var list = node.List!;
            // ForEach 直接借用属性的向量，计算出的临时向量由列表接管。
            string sourceCode = list.Source is RefExpr source
                ? $"{Prefix(ctx)}{StateMember(source.Name)}"
                : EmitTpl(list.Source, ctx).Code;

            var rowCtx = new GenCtx { Receiver = "self", RowParams = new(ctx.RowParams) };
            // 内层行变量可以遮蔽外层同名变量。C++ 参数不能和捕获项同名。
            string AddParam(string name)
            {
                string stem = SanitizeIdent(name);
                string candidate = stem;
                int suffix = 1;
                while (candidate == "self" || ctx.RowParams.ContainsValue(candidate) ||
                       rowCtx.RowParams.ContainsValue(candidate)) {
                    candidate = $"{stem}_{suffix++}";
                }

                rowCtx.RowParams[name] = candidate;
                return candidate;
            }

            string itemName = AddParam(list.ItemName);
            string itemCpp = CppType(list.ItemType);
            string itemParam = list.ItemType.Kind is TypeKind.Object or TypeKind.Array or TypeKind.String
                ? $"const {itemCpp} &{itemName}"
                : $"{itemCpp} {itemName}";

            if (list.IndexName is not null) {
                itemParam += $", double {AddParam(list.IndexName)}";
            }

            string keyCpp = CppType(list.Key.Type);
            string keyBody = EmitValue(list.Key, rowCtx);
            string keyLambda = $"[=]({itemParam}) -> {keyCpp} {{ return {keyBody}; }}";
            // 整行作为唯一原生记录 prop 交给 Vue 子组件时，允许同键更新而不重建。
            // 其他行表达式、事件和虚拟列表仍然使用按值快照，避免闭包捕获过期数据。
            var row = list.Body;
            bool bindItem = !list.ItemHeight.HasValue && list.IndexName is null &&
                list.ItemType.Source == "cpp" && list.ItemType.Kind == TypeKind.Object &&
                row.Component is { Factory: null } && row.ComponentKey is null && row.Show is null &&
                row.ComponentProps is { Count: 1 } props &&
                props.Values.First().Expr is LocalExpr local && local.Name == list.ItemName &&
                row.ComponentEvents is not { Count: > 0 } && row.Events.Count == 0 &&
                row.Attrs.Count == 0 && row.Children.Count == 0 && row.ContextMenu is null && row.Popup is null;
            if (bindItem) itemParam = $"yuri::ui::Expression<const {itemCpp} &> {itemName}";
            string body = EmitNode(list.Body, rowCtx);
            string itemLambda = body.Contains('\n')
                ? $"[=]({itemParam}) {{\n  return {IndentTail(body, 1)};\n}}"
                : $"[=]({itemParam}) {{ return {body}; }}";
            bool lazy = list.ItemHeight.HasValue;
            var builder = lazy ? "LazyColumn" : "ForEach";
            var lines = new List<string> { $"yuri::ui::dsl::{builder}({sourceCode})" };
            if (lazy) {
                AddChainPart(lines, 1, $"item_height({FormatFloat(list.ItemHeight!.Value)})");
                AddChainPart(lines, 1, $"overscan({list.Overscan})");
                if (list.Prefetch > 0) AddChainPart(lines, 1, $"prefetch({list.Prefetch})");
                if (node.Events.TryGetValue("reach-end", out var reach)) {
                    AddChainPart(lines, 1, $"on_reach_end({Lambda("", EmitEffect(reach, ctx))})");
                }
            }
            AddChainPart(lines, 1, CallWithArg("key", keyLambda));
            AddChainPart(lines, 1, CallWithArg(bindItem ? "bind_item" : "item", itemLambda));
            if (!lazy) {
                AddChainPart(lines, 1, "flex(0.0f)");
            } else {
                var attrs = new List<string>();
                AppendCommonAttrs(attrs, node, ctx);
                foreach (string part in attrs) AddChainPart(lines, 1, part);
            }
            return string.Join("\n", lines);
        }
    }
}
