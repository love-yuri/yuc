using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Yuc.Ir;
using Yuc.Semantics;

namespace Yuc.CodeGen;

public static class CppGenerator {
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
        public List<string> RowParams = new();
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
        private readonly Dictionary<string, StructInfo> _structs = new();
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

        private static string CppString(string value)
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

            if (node.Text?.Expr is not null) {
                EnsureExpr(node.Text.Expr);
            }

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

            if (type.Kind == TypeKind.Object) {
                type.Name ??= UniqueStructName(PascalCaseName(hint));
                string name = type.Name;
                if (_structs.ContainsKey(name)) {
                    return;
                }

                var fields = new List<(string Key, TsType Type)>();
                var fieldMap = new Dictionary<string, string>();
                _structs[name] = new StructInfo { Name = name, Fields = fields };
                _fieldsByStruct[name] = fieldMap;
                _usedStructNames.Add(name);
                foreach ((string key, var fieldType) in type.Fields ?? new Dictionary<string, TsType>()) {
                    fields.Add((key, fieldType));
                    fieldMap[key] = SanitizeIdent(ToSnake(key));
                    EnsureType(fieldType, name + PascalCaseName(key));
                }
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
                return Regex.Replace(raw, @"\(\)\s*$", "");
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
            lines.Add("// 本文件由 yuc 自动生成，请勿手动修改。");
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

            foreach (var info in _structs.Values) {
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
                lines.Add(
                    $"  yuri::ui::Expression<{cpp}> {PropField(prop.Name)} = yuri::ui::views::constant<{cpp}>({DefaultValue(prop.Type)});");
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
            lines.Add($"    return yuri::ui::dsl::mount_into(parent, {nodeExpr});");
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
                RefTargetAppState a => $"{prefix}{AppNamespace(a.Module)}::{AppStateAccessor(a.Module, a.Name)}()",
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
                case AppStateExpr app:
                    return $"{AppNamespace(app.Module)}::{AppStateAccessor(app.Module, app.Name)}().get()";
                case LocalExpr local:
                    return SanitizeIdent(local.Name);
                case MemberExpr member: {
                    string obj = EmitValue(member.Object, ctx);
                    if (member.Property == "length") {
                        return $"static_cast<double>(({obj}).size())";
                    }

                    return $"({obj}).{FieldName(member.Object.Type, member.Property)}";
                }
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
                    return $"(({EmitValue(binary.Left, ctx)}) {binary.Op} ({EmitValue(binary.Right, ctx)}))";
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
                default:
                    return "0.0";
            }
        }

        private string EmitCallValue(CallExpr expr, GenCtx ctx)
        {
            string args = string.Join(", ", expr.Args.Select(a => EmitValue(a, ctx)));
            string prefix = Prefix(ctx);
            var call = expr.Call;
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

        private TplResult EmitTpl(Expr expr, GenCtx ctx)
        {
            string prefix = Prefix(ctx);
            switch (expr) {
                case LiteralExpr literal:
                    return new TplResult { Code = CppRawLiteral(literal.Value), Reactive = false };
                case RefExpr r:
                    return new TplResult { Code = $"{prefix}{StateMember(r.Name)}.expression()", Reactive = true };
                case PropRefExpr p:
                    return new TplResult { Code = $"{prefix}props_.{PropField(p.Name)}", Reactive = true };
                case AppStateExpr app:
                    return new TplResult {
                        Code = $"{AppNamespace(app.Module)}::{AppStateAccessor(app.Module, app.Name)}().expression()",
                        Reactive = true
                    };
                case LocalExpr local:
                    return new TplResult { Code = SanitizeIdent(local.Name), Reactive = false };
                case MemberExpr member: {
                    var obj = EmitTpl(member.Object, ctx);
                    if (member.Property == "length") {
                        if (obj.Reactive) {
                            return new TplResult {
                                Code =
                                    $"({obj.Code}).map([](const auto &value) {{ return static_cast<double>(value.size()); }})",
                                Reactive = true
                            };
                        }

                        return new TplResult {
                            Code = $"static_cast<double>(({obj.Code}).size())",
                            Reactive = false
                        };
                    }

                    string field = FieldName(member.Object.Type, member.Property);
                    if (obj.Reactive) {
                        return new TplResult {
                            Code = $"({obj.Code}).map([](const auto &value) {{ return value.{field}; }})",
                            Reactive = true
                        };
                    }

                    return new TplResult { Code = $"({obj.Code}).{field}", Reactive = false };
                }
                case IndexExpr index: {
                    var obj = EmitTpl(index.Object, ctx);
                    var idx = EmitTpl(index.Index, ctx);
                    if (!obj.Reactive && !idx.Reactive) {
                        return new TplResult {
                            Code = $"({obj.Code})[static_cast<std::size_t>({idx.Code})]",
                            Reactive = false
                        };
                    }

                    if (obj.Reactive && !idx.Reactive) {
                        return new TplResult {
                            Code =
                                $"({obj.Code}).map([index = {idx.Code}](const auto &value) {{ return value[static_cast<std::size_t>(index)]; }})",
                            Reactive = true
                        };
                    }

                    string objExpr = obj.Reactive ? obj.Code : $"yuri::ui::views::constant({obj.Code})";
                    string idxExpr = idx.Reactive ? idx.Code : $"yuri::ui::views::constant({idx.Code})";
                    return new TplResult {
                        Code =
                            $"yuri::ui::combine({objExpr}, {idxExpr}, [](const auto &value, const auto &i) {{ return value[static_cast<std::size_t>(i)]; }})",
                        Reactive = true
                    };
                }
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

        private TplResult EmitBinaryTpl(Expr leftExpr, Expr rightExpr, string op, GenCtx ctx)
        {
            var left = EmitTpl(leftExpr, ctx);
            var right = EmitTpl(rightExpr, ctx);
            if (!left.Reactive && !right.Reactive) {
                return new TplResult { Code = $"(({left.Code}) {op} ({right.Code}))", Reactive = false };
            }

            if (left.Reactive && !right.Reactive) {
                return new TplResult {
                    Code = $"({left.Code}).map([right = {right.Code}](const auto &left) {{ return left {op} right; }})",
                    Reactive = true
                };
            }

            if (!left.Reactive && right.Reactive) {
                return new TplResult {
                    Code = $"({right.Code}).map([left = {left.Code}](const auto &right) {{ return left {op} right; }})",
                    Reactive = true
                };
            }

            return new TplResult {
                Code =
                    $"yuri::ui::combine({left.Code}, {right.Code}, [](const auto &left, const auto &right) {{ return left {op} right; }})",
                Reactive = true
            };
        }

        private string BoolExpression(Expr expr, GenCtx ctx)
        {
            var result = EmitTpl(expr, ctx);
            if (result.Reactive) {
                return $"yuri::ui::views::value_expression({result.Code})";
            }

            return $"yuri::ui::views::constant<bool>({result.Code})";
        }

        private string CaptureList(GenCtx ctx)
        {
            var names = new List<string> { "self" };
            foreach (string name in ctx.RowParams) {
                if (!names.Contains(name)) {
                    names.Add(name);
                }
            }

            return $"[{string.Join(", ", names)}]";
        }

        private string Lambda(GenCtx ctx, string parameters, string body)
        {
            return $"{CaptureList(ctx)}({parameters}) {{ {body} }}";
        }

        private static string FormatRuleValue(string type, object? value)
        {
            if (type == "yuri::graphics::Color") {
                return CppColor(ToUInt(value));
            }

            if (type == "float") {
                return FormatFloat(ToDouble(value));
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
            string cases = string.Join(", ", rules.Select(rule =>
                $"{{ {BoolExpression(rule.When, ctx)}, {FormatRuleValue(type, rule.Value)} }}"));

            return $"yuri::ui::views::dynamic_value<{type}>({baseCode}, {{ {cases} }})";
        }

        private string EmitNode(IrNode node, GenCtx ctx)
        {
            return node.Kind switch {
                "container" => EmitContainer(node, ctx),
                "label" => EmitLabel(node, ctx),
                "button" => EmitButton(node, ctx),
                "component" => EmitComponent(node, ctx),
                "branch" => EmitBranch(node, ctx),
                "list" => EmitList(node, ctx),
                _ => "yuri::ui::dsl::VBox()"
            };
        }

        private string AttrCall(string method, AttrBinding attr, GenCtx ctx, string kind = "number")
        {
            if (attr.HasStatic) {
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

                if (kind == "bool") {
                    return $"{method}({tpl.Code})";
                }

                return $"{method}(static_cast<float>({tpl.Code}))";
            }

            return "";
        }

        private TplResult CombineTpl(TplResult a, TplResult b, string op)
        {
            if (!a.Reactive && !b.Reactive) {
                return new TplResult { Code = $"(({a.Code}) {op} ({b.Code}))", Reactive = false };
            }

            if (a.Reactive && !b.Reactive) {
                return new TplResult {
                    Code = $"({a.Code}).map([right = {b.Code}](const auto &left) {{ return left {op} right; }})",
                    Reactive = true
                };
            }

            if (!a.Reactive && b.Reactive) {
                return new TplResult {
                    Code = $"({b.Code}).map([left = {a.Code}](const auto &right) {{ return left {op} right; }})",
                    Reactive = true
                };
            }

            return new TplResult {
                Code =
                    $"yuri::ui::combine({a.Code}, {b.Code}, [](const auto &left, const auto &right) {{ return left {op} right; }})",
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

        private void AppendCommonAttrs(List<string> parts, IrNode node, GenCtx ctx, bool skipVisible = false)
        {
            var style = node.Style;
            var baseStyle = style.Base;
            if (baseStyle.Margin is not null) {
                double[] m = baseStyle.Margin;
                parts.Add(
                    $"margin(yuri::ui::layout::Insets{{ {FormatFloat(m[0])}, {FormatFloat(m[1])}, {FormatFloat(m[2])}, {FormatFloat(m[3])} }})");
            }

            if (style.Dynamic.TryGetValue("margin", out var marginRules) && marginRules.Count > 0) {
                double[] baseMargin = baseStyle.Margin ?? [0, 0, 0, 0];
                parts.Add(
                    $"bind({Lambda(ctx, "yuri::ui::Widget &widget", $"auto expr = {DynamicValueCode("yuri::ui::layout::Insets", FormatRuleValue("yuri::ui::layout::Insets", baseMargin), marginRules, ctx)}; return expr.bind([&widget](const yuri::ui::layout::Insets &value) {{ widget.set_margin(value); }});")})"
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

                        string cases = string.Join(", ", rules.Select(rule =>
                            $"{{ {BoolExpression(rule.When, ctx)}, std::optional<float>({FormatFloat(ToDouble(rule.Value))}) }}"));

                        parts.Add(
                            $"{method}(yuri::ui::views::dynamic_value<std::optional<float>>({baseOpt}, {{ {cases} }}))");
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

        private string EmitContainer(IrNode node, GenCtx ctx)
        {
            var style = node.Style;
            string direction = node.Direction ?? style.Base.Direction ?? "column";
            node.Attrs.TryGetValue("padding", out var paddingAttr);
            bool paddingAttrStatic = paddingAttr?.HasStatic == true;
            bool paddingAttrBound = paddingAttr?.Expr is not null && paddingAttr.Expr is not LiteralExpr;
            var dynamicPadding = paddingAttrStatic
                ? new List<DynamicStyleRule>()
                : style.Dynamic.TryGetValue("padding", out var paddingRules)
                    ? paddingRules
                    : new List<DynamicStyleRule>();

            bool useBorder = node.NeedsBorder == true || dynamicPadding.Count > 0 || paddingAttrBound;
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
                        ctx,
                        "yuri::ui::Widget &widget",
                        $"auto expr = {NumericExpression(tpl)}; return expr.bind([&widget](const double value) {{ yuri::ui::views::set_spacing(widget, static_cast<float>(value)); }});"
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
                    ctx,
                    "yuri::ui::Widget &widget",
                    $"auto expr = {DynamicValueCode("float", FormatFloat(baseValue), gapRules, ctx)}; return expr.bind([&widget](const double value) {{ yuri::ui::views::set_spacing(widget, static_cast<float>(value)); }});"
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

            var children = node.Children.Select(child => EmitNode(child, ctx)).ToList();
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
                            $"bind({Lambda(ctx, "yuri::ui::Widget &widget", $"auto *const border = static_cast<yuri::ui::components::Border *>(&widget); auto expr = {NumericExpression(tpl)}; return expr.bind([border](const double value) {{ const auto v = static_cast<float>(value); border->set_padding(yuri::ui::layout::Insets(v)); }});")})"
                        );
                    } else {
                        borderParts.Add($"padding(static_cast<float>({tpl.Code}))");
                    }
                } else if (dynamicPadding.Count > 0) {
                    double[] baseValue = basePadding ?? [0, 0, 0, 0];
                    borderParts.Add(
                        $"bind({Lambda(ctx, "yuri::ui::Widget &widget", $"auto *const border = static_cast<yuri::ui::components::Border *>(&widget); auto expr = {DynamicValueCode("yuri::ui::layout::Insets", FormatRuleValue("yuri::ui::layout::Insets", baseValue), dynamicPadding, ctx)}; return expr.bind([border](const yuri::ui::layout::Insets &value) {{ border->set_padding(value); }});")})"
                    );
                } else if (basePadding is not null) {
                    borderParts.Add(
                        $"padding(yuri::ui::layout::Insets{{ {FormatFloat(basePadding[0])}, {FormatFloat(basePadding[1])}, {FormatFloat(basePadding[2])}, {FormatFloat(basePadding[3])} }})");
                }

                AppendCommonAttrs(borderParts, node, ctx);
                var boxExpr = $"{boxCtor}{string.Concat(boxParts.Select(p => "." + p))}({string.Join(", ", children)})";
                return $"yuri::ui::dsl::Border(){string.Concat(borderParts.Select(p => "." + p))}({boxExpr})";
            } else {
                var boxAllParts = new List<string>(boxParts);
                double[]? basePadding = style.Base.Padding;
                if (paddingAttr?.HasStatic == true) {
                    double p = ToDouble(paddingAttr.Static);
                    basePadding = [p, p, p, p];
                }

                if (paddingAttrBound) {
                    var tpl = EmitTpl(paddingAttr!.Expr!, ctx);
                    if (tpl.Reactive) {
                        boxAllParts.Add(
                            $"bind({Lambda(ctx, "yuri::ui::Widget &widget", $"auto expr = {NumericExpression(tpl)}; return expr.bind([&widget](const double value) {{ const auto v = static_cast<float>(value); yuri::ui::views::set_box_padding(widget, v); }});")})"
                        );
                    } else {
                        boxAllParts.Add($"padding(static_cast<float>({tpl.Code}))");
                    }
                } else if (basePadding is not null) {
                    boxAllParts.Add(
                        $"padding(yuri::ui::layout::Insets{{ {FormatFloat(basePadding[0])}, {FormatFloat(basePadding[1])}, {FormatFloat(basePadding[2])}, {FormatFloat(basePadding[3])} }})");
                }

                AppendCommonAttrs(boxAllParts, node, ctx);
                return $"{boxCtor}{string.Concat(boxAllParts.Select(p => "." + p))}({string.Join(", ", children)})";
            }
        }

        private static string NumericExpression(TplResult tpl)
        {
            if (tpl.Reactive) {
                return $"yuri::ui::views::value_expression({tpl.Code})";
            }

            return $"yuri::ui::views::constant<double>(static_cast<double>({tpl.Code}))";
        }

        private string EmitLabel(IrNode node, GenCtx ctx)
        {
            var parts = new List<string>();
            string textArg = EmitTextArgument(node, ctx);
            var baseExpr = $"yuri::ui::dsl::Label({textArg})";
            var style = node.Style;
            node.Attrs.TryGetValue("role", out var roleAttr);
            string role = roleAttr?.HasStatic == true ? StringValue(roleAttr.Static) : "Body";
            string themeColor = role is "Display" or "Title" or "Heading1" or "Heading2"
                or "Heading3" or "Heading4" or "Heading5" or "Heading6"
                ? "yuri::ui::theme::theme().colors.text_title"
                : role == "Caption"
                    ? "yuri::ui::theme::theme().colors.text_muted"
                    : "yuri::ui::theme::theme().colors.text_body";

            string themeSize = role switch {
                "Display" => "yuri::ui::theme::theme().metrics.font_display",
                "Title" => "yuri::ui::theme::theme().metrics.font_title",
                "Caption" => "yuri::ui::theme::theme().metrics.font_caption",
                "Heading1" => "yuri::ui::theme::theme().metrics.font_heading_1",
                "Heading2" => "yuri::ui::theme::theme().metrics.font_heading_2",
                "Heading3" => "yuri::ui::theme::theme().metrics.font_heading_3",
                "Heading4" => "yuri::ui::theme::theme().metrics.font_heading_4",
                "Heading5" => "yuri::ui::theme::theme().metrics.font_heading_5",
                "Heading6" => "yuri::ui::theme::theme().metrics.font_heading_6",
                _ => "yuri::ui::theme::theme().metrics.font_body"
            };

            node.Attrs.TryGetValue("color", out var colorAttr);
            if (colorAttr?.HasStatic == true) {
                uint? color = Styles.ParseColor(StringValue(colorAttr.Static));
                if (color is not null) {
                    parts.Add($"color({CppColor(color.Value)})");
                }
            } else if (style.Dynamic.TryGetValue("color", out var colorRules) && colorRules.Count > 0) {
                string baseColor = style.Base.Color.HasValue ? CppColor(style.Base.Color.Value) : themeColor;
                parts.Add($"color({DynamicValueCode("yuri::graphics::Color", baseColor, colorRules, ctx)})");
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
                string baseSize = style.Base.FontSize.HasValue ? FormatFloat(style.Base.FontSize.Value) : themeSize;
                parts.Add($"size({DynamicValueCode("float", baseSize, fontSizeRules, ctx)})");
            } else if (style.Base.FontSize.HasValue) {
                parts.Add($"size({FormatFloat(style.Base.FontSize.Value)})");
            }

            if (roleAttr?.HasStatic == true) {
                parts.Add($"role(yuri::ui::components::LabelRole::{role})");
            }

            AppendCommonAttrs(parts, node, ctx);
            return baseExpr + string.Concat(parts.Select(p => "." + p));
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

        private string EmitButton(IrNode node, GenCtx ctx)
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
                const string ns = "yuri::ui::views";
                var body = new List<string> {
                    "auto &button = static_cast<yuri::ui::components::Button &>(widget);",
                    "struct AppearanceState {",
                    "  std::optional<yuri::graphics::Color> background;",
                    "  std::optional<yuri::graphics::Color> foreground;",
                    "  std::optional<float> radius;",
                    "  std::optional<float> font_size;",
                    "  std::optional<yuri::ui::layout::Insets> padding;",
                    "};",
                    "auto state = std::make_shared<AppearanceState>();",
                    "yuri::Scope scope;",
                    $"auto refresh = [&button, state]() {{ button.set_variant(button.variant()); {ns}::ButtonAppearance appearance; appearance.background = state->background; appearance.foreground = state->foreground; appearance.radius = state->radius; appearance.font_size = state->font_size; appearance.padding = state->padding; if (appearance.background || appearance.foreground || appearance.radius || appearance.font_size || appearance.padding) {ns}::apply_button_appearance(button, appearance); }};"
                };

                void BindDynamic(string field, string typeCpp, string? baseValue, List<DynamicStyleRule> rules,
                    string name)
                {
                    var optionalCpp = $"std::optional<{typeCpp}>";
                    string baseArg = baseValue is not null
                        ? $"{optionalCpp}({baseValue})"
                        : $"{optionalCpp}(std::nullopt)";

                    string cases = string.Join(", ", rules.Select(rule =>
                        $"{{ {BoolExpression(rule.When, ctx)}, {optionalCpp}({FormatRuleValue(typeCpp, rule.Value)}) }}"));

                    body.Add($"auto {name} = yuri::ui::views::dynamic_value<{optionalCpp}>({baseArg}, {{ {cases} }});");
                    body.Add(
                        $"scope.append({name}.bind([state, refresh](const {optionalCpp} &value) {{ state->{field} = value; refresh(); }}));");
                }

                if (bgDyn is not null && bgDyn.Count > 0) {
                    BindDynamic("background", "yuri::graphics::Color",
                        style.Base.Background.HasValue ? CppColor(style.Base.Background.Value) : null,
                        bgDyn, "bg_expr");
                } else if (style.Base.Background.HasValue) {
                    body.Add($"state->background = {CppColor(style.Base.Background.Value)};");
                }

                if (colorDyn is not null && colorDyn.Count > 0) {
                    BindDynamic("foreground", "yuri::graphics::Color",
                        style.Base.Color.HasValue ? CppColor(style.Base.Color.Value) : null,
                        colorDyn, "fg_expr");
                } else if (style.Base.Color.HasValue) {
                    body.Add($"state->foreground = {CppColor(style.Base.Color.Value)};");
                }

                if (radiusDyn is not null && radiusDyn.Count > 0) {
                    BindDynamic("radius", "float",
                        style.Base.Radius.HasValue ? FormatFloat(style.Base.Radius.Value) : null,
                        radiusDyn, "radius_expr");
                } else if (style.Base.Radius.HasValue) {
                    body.Add($"state->radius = {FormatFloat(style.Base.Radius.Value)};");
                }

                if (fontSizeDyn is not null && fontSizeDyn.Count > 0) {
                    BindDynamic("font_size", "float",
                        style.Base.FontSize.HasValue ? FormatFloat(style.Base.FontSize.Value) : null,
                        fontSizeDyn, "font_expr");
                } else if (style.Base.FontSize.HasValue) {
                    body.Add($"state->font_size = {FormatFloat(style.Base.FontSize.Value)};");
                }

                if (paddingDyn is not null && paddingDyn.Count > 0) {
                    BindDynamic("padding", "yuri::ui::layout::Insets",
                        style.Base.Padding is not null
                            ? FormatRuleValue("yuri::ui::layout::Insets", style.Base.Padding)
                            : null,
                        paddingDyn, "padding_expr");
                } else if (style.Base.Padding is not null) {
                    double[] p = style.Base.Padding;
                    body.Add(
                        $"state->padding = yuri::ui::layout::Insets{{ {FormatFloat(p[0])}, {FormatFloat(p[1])}, {FormatFloat(p[2])}, {FormatFloat(p[3])} }};");
                }

                body.Add("refresh();");
                body.Add("return scope;");
                parts.Add($"bind({Lambda(ctx, "yuri::ui::Widget &widget", string.Join(" ", body))})");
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

                if (style.Base.Padding is not null) {
                    double[] p = style.Base.Padding;
                    fields.Add(
                        $".padding = yuri::ui::layout::Insets{{ {FormatFloat(p[0])}, {FormatFloat(p[1])}, {FormatFloat(p[2])}, {FormatFloat(p[3])} }}");
                }

                parts.Add(
                    $"bind({Lambda(ctx, "yuri::ui::Widget &widget", $"yuri::ui::views::apply_button_appearance(static_cast<yuri::ui::components::Button &>(widget), yuri::ui::views::ButtonAppearance{{ {string.Join(", ", fields)} }}); return yuri::Scope{{}};")})"
                );
            }

            AppendCommonAttrs(parts, node, ctx);
            if (node.Events.TryGetValue("click", out var click)) {
                string call = EmitValue(click, ctx);
                parts.Add($"on_click({Lambda(ctx, "", $"{call};")})");
            }

            return $"yuri::ui::dsl::Button({ctor}{variant}){string.Concat(parts.Select(p => "." + p))}";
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
            var info = node.Component!;
            var qualified = $"{info.Namespace}::{info.ClassName}";
            var propsParts = new List<string>();
            foreach (var prop in info.Props) {
                if (node.ComponentProps is null || !node.ComponentProps.TryGetValue(prop.Name, out var given)) {
                    continue;
                }

                string cpp = CppType(prop.Type);
                string field = PropFieldForComponent(prop.Name);
                if (given.HasLiteral) {
                    propsParts.Add(
                        $".{field} = yuri::ui::views::constant<{cpp}>({CppLiteralForType(given.Literal, prop.Type)})");
                } else if (given.Expr is not null) {
                    var tpl = EmitTpl(given.Expr, ctx);
                    if (tpl.Reactive) {
                        propsParts.Add($".{field} = yuri::ui::views::value_expression({tpl.Code})");
                    } else {
                        propsParts.Add(
                            $".{field} = yuri::ui::views::constant<{cpp}>({CoerceToType(tpl.Code, prop.Type)})");
                    }
                }
            }

            var eventParts = new List<string>();
            foreach (var emit in info.Emits) {
                if (node.ComponentEvents is null || !node.ComponentEvents.TryGetValue(emit.Name, out var handler)) {
                    continue;
                }

                string field = EmitFieldForComponent(emit.Name);
                string call = EmitValue(handler, ctx);
                string args = string.Join(", ", emit.Args.Select((t, i) => {
                    string cpp = CppType(t);
                    string pass = t.Kind is TypeKind.Object or TypeKind.Array ? $"const {cpp} &" : cpp;
                    string paramName = SanitizeIdent(Regex.Replace(emit.Name, "[^A-Za-z0-9_]", "_")) + "_" + i;
                    return $"{pass} {paramName}";
                }));

                eventParts.Add($".{field} = {Lambda(ctx, args, $"{call};")}");
            }

            var propsArg = $"{qualified}Props{{ {string.Join(", ", propsParts)} }}";
            var eventsArg = $"{qualified}Events{{ {string.Join(", ", eventParts)} }}";
            return $"{qualified}({propsArg}, {eventsArg}).create()";
        }

        private string EmitBranch(IrNode node, GenCtx ctx)
        {
            var branch = node.Branch!;
            string? inner = branch.Otherwise is not null ? EmitNode(branch.Otherwise, ctx) : null;
            for (int i = branch.Cases.Count - 1; i >= 0; i--) {
                var c = branch.Cases[i];
                string cond = BoolExpression(c.Test, ctx);
                string body = EmitNode(c.Node, ctx);
                var expr = $"yuri::ui::dsl::When({cond}).then({body})";
                if (inner is not null) {
                    expr += $".otherwise({inner})";
                }

                inner = expr;
            }

            string result = inner ?? "yuri::ui::dsl::VBox()";
            return $"{result}.flex(0.0f)";
        }

        private string EmitList(IrNode node, GenCtx ctx)
        {
            var list = node.List!;
            var sourceTpl = EmitTpl(list.Source, ctx);
            string sourceCode;
            if (sourceTpl.Reactive) {
                sourceCode = $"yuri::ui::views::value_expression({sourceTpl.Code})";
            } else {
                sourceCode = $"yuri::ui::views::constant<{CppType(list.Source.Type)}>({sourceTpl.Code})";
            }

            string itemName = SanitizeIdent(list.ItemName);
            string itemCpp = CppType(list.ItemType);
            string itemParam = list.ItemType.Kind is TypeKind.Object or TypeKind.Array
                ? $"const {itemCpp} &{itemName}"
                : $"{itemCpp} {itemName}";

            string keyCpp = CppType(list.Key.Type);
            var keyCtx = new GenCtx { Receiver = "self", RowParams = new List<string>(ctx.RowParams) { itemName } };
            var keyLambda = $"{CaptureList(ctx)}({itemParam}) -> {keyCpp} {{ return {EmitValue(list.Key, keyCtx)}; }}";
            var bodyCtx = new GenCtx { Receiver = "self", RowParams = new List<string>(ctx.RowParams) { itemName } };
            string body = EmitNode(list.Body, bodyCtx);
            var itemLambda = $"{CaptureList(ctx)}({itemParam}) {{ return {body}; }}";
            return $"yuri::ui::dsl::ForEach({sourceCode}).key({keyLambda}).item({itemLambda}).flex(0.0f)";
        }
    }
}
