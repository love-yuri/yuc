using Yuc.Ir;
using Yuc.Parsing;

namespace Yuc.Semantics;

public sealed class ScriptOutput {
    public Dictionary<string, (string Module, string ExportName, MetadataModuleExport Info)> AppImports = new();
    public List<string> TextFiles = new();
    public List<(string Path, SourceLoc Loc)> CssImports = new();
    public string? EmitAlias;
    public List<EmitDecl> Emits = new();
    public List<FunctionDecl> Functions = new();
    public Dictionary<string, ComponentRefInfo> LocalComponents = new();
    public List<PropDecl> Props = new();
    public string? PropsAlias;
    public Dictionary<string, (string PropName, TsType Type)> PropsRefs = new();
    public List<StateDecl> States = new();
}

public sealed class Scope {
    public bool IsTemplate;
    public Scope? Parent;
    public Dictionary<string, SymbolInfo> Symbols = new();
}

public abstract class SymbolInfo {
    public SourceLoc Loc = new();
}

public sealed class TextImportSymbol : SymbolInfo {
    public string Text = "";
}

public sealed class StateRefSymbol : SymbolInfo {
    public string Name = "";
    public TsType Type = TsType.Any();
    public bool Writable;
}

public sealed class PropRefSymbol : SymbolInfo {
    public string Name = "";
    public string PropName = "";
    public TsType Type = TsType.Any();
}

public sealed class AppStateSymbol : SymbolInfo {
    public string Module = "";
    public string Name = "";
    public TsType Type = TsType.Any();
    public bool Writable;
}

public sealed class PropObjectSymbol : SymbolInfo {
    public string PropAlias = "";
}

public sealed class EmitAliasSymbol : SymbolInfo {
    public string EmitAlias = "";
}

public sealed class LocalVarSymbol : SymbolInfo {
    public string Name = "";
    public bool Readonly;
    public TsType Type = TsType.Any();
}

public sealed class PlainLocalSymbol : SymbolInfo {
    public bool Mutable;
    public string Name = "";
    public TsType Type = TsType.Any();
}

public sealed class FunctionSymbol : SymbolInfo {
    public string Name = "";
    public List<ParamDecl> Params = new();
    public TsType Returns = TsType.Void();
}

public sealed class ComponentSymbol : SymbolInfo {
    public ComponentRefInfo Info = null!;
}

public sealed class SdkApiSymbol : SymbolInfo {
    public string Name = "";
}

public sealed class ModuleExportSymbol : SymbolInfo {
    public string ExportName = "";
    public MetadataModuleExport Info = null!;
    public string Module = "";
}

public enum LowerContextKind {
    Script,
    TemplateRead,
    TemplateEvent,
    ClassBinding
}

public sealed class LowerCtx {
    public LowerContextKind Context = LowerContextKind.Script;
    public TsType? Expected;
    public TsType? FunctionReturns;
    public int OffsetBase;
    public Scope Scope = null!;

    public LowerCtx Clone()
    {
        return new LowerCtx {
            Context = Context,
            Scope = Scope,
            OffsetBase = OffsetBase,
            Expected = Expected,
            FunctionReturns = FunctionReturns
        };
    }
}

public sealed class LoweredExpr {
    public Expr Expr = null!;
    public TsType Type = null!;
}

public sealed class TemplateModelTarget {
    public RefTarget Target = null!;
    public Expr ReadExpr = null!;
    public TsType Type = TsType.Any();
    public string Name = "";
}

public sealed class ScriptAnalyzer {
    private readonly Dictionary<string, EmitDecl> _componentEmits = new();
    private readonly Dictionary<string, PropDecl> _componentProps = new();
    private readonly DiagnosticBag _diagnostics;
    private readonly string _file;
    private readonly SourceMap _fullSource;
    private readonly Func<string, SourceLoc, ComponentRefInfo?> _loadComponent;
    private readonly Metadata _meta;

    private readonly Scope _rootScope = new();
    private readonly int _scriptOffset;
    private readonly Dictionary<string, string> _sdkImports = new();
    private readonly Dictionary<string, TsType> _recordTypes = new();
    private readonly bool _shorthand;

    public ScriptAnalyzer(
        Metadata meta,
        string file,
        SourceMap fullSource,
        int scriptOffset,
        DiagnosticBag diagnostics,
        Func<string, SourceLoc, ComponentRefInfo?> loadComponent,
        bool shorthand = false
    )
    {
        _meta = meta;
        _file = file;
        _fullSource = fullSource;
        _scriptOffset = scriptOffset;
        _diagnostics = diagnostics;
        _loadComponent = loadComponent;
        _shorthand = shorthand;
    }

    public ScriptOutput Output { get; } = new();

    public ScriptOutput Analyze(string scriptContent)
    {
        ScriptProgram program;
        try {
            program = ScriptParser.ParseProgram(scriptContent, _shorthand);
        } catch (ScriptParseException ex) {
            Report(
                _scriptOffset + ex.Start,
                _scriptOffset + ex.End,
                $"TypeScript 语法错误：{ex.Message}"
            );

            return Output;
        }

        var ctx = new LowerCtx {
            Context = LowerContextKind.Script,
            Scope = _rootScope,
            OffsetBase = _scriptOffset
        };

        foreach (var statement in program.Statements) {
            AnalyzeTopLevel(statement, ctx);
        }

        foreach (var fn in Output.Functions) {
            _rootScope.Symbols[fn.Name] = new FunctionSymbol {
                Name = fn.Name,
                Params = fn.Params,
                Returns = fn.Returns,
                Loc = fn.Loc
            };
        }

        return Output;
    }

    private int AbsStart(AstNode node, LowerCtx ctx)
    {
        return ctx.OffsetBase + node.Start;
    }

    private int AbsEnd(AstNode node, LowerCtx ctx)
    {
        return ctx.OffsetBase + node.End;
    }

    public void Report(int startOffset, int endOffset, string message, string? suggestion = null,
        string code = "SCRIPT_ERROR")
    {
        var loc = _fullSource.Loc(startOffset, endOffset);
        _diagnostics.Add(loc, message, suggestion, code);
    }

    public void ReportLoc(SourceLoc loc, string message, string? suggestion = null, string code = "SCRIPT_ERROR")
    {
        _diagnostics.Add(new SourceLoc {
            File = loc.File,
            Line = loc.Line,
            Column = loc.Column,
            EndLine = loc.EndLine,
            EndColumn = loc.EndColumn,
            Offset = loc.Offset
        }, message, suggestion, code);
    }

    private LoweredExpr? Fail(LowerCtx ctx, AstNode node, string message, string? suggestion = null,
        string code = "UNSUPPORTED_EXPRESSION")
    {
        Report(AbsStart(node, ctx), AbsEnd(node, ctx), message, suggestion, code);
        return null;
    }

    private LoweredExpr Make(Expr expr, TsType type, SourceLoc loc)
    {
        expr.Type = type;
        expr.Loc = loc;
        return new LoweredExpr { Expr = expr, Type = type };
    }

    private SourceLoc LocOf(AstNode node, LowerCtx ctx)
    {
        return _fullSource.Loc(AbsStart(node, ctx), AbsEnd(node, ctx));
    }

    // ------------------------------------------------------------------
    // 顶层语句
    // ------------------------------------------------------------------

    private void AnalyzeTopLevel(StmtAst statement, LowerCtx ctx)
    {
        int start = AbsStart(statement, ctx);
        int end = AbsEnd(statement, ctx);
        switch (statement) {
            case ImportStmtAst import:
                HandleImport(import, ctx);
                return;
            case VarDeclStmtAst vars:
                foreach (var decl in vars.Declarations) {
                    HandleTopVariable(decl, vars.IsConst, ctx);
                }

                return;
            case FunctionDeclAst fn:
                HandleFunctionDecl(fn, ctx);
                return;
            case ExprStmtAst:
                Report(start, end, "暂不支持顶层裸表达式语句", "请把交互逻辑放进函数，把状态放进 ref 或 defineProps");
                return;
            case EmptyStmtAst:
                return;
            default:
                Report(
                    start,
                    end,
                    $"暂不支持顶层语句 {statement.KindLabel}",
                    "首版脚本只允许导入、ref 状态、defineProps、defineEmits、toRefs 和函数声明"
                );

                return;
        }
    }

    private void HandleImport(ImportStmtAst statement, LowerCtx ctx)
    {
        int start = AbsStart(statement, ctx);
        int end = AbsEnd(statement, ctx);
        // 类型导入没有运行时符号，只在真正使用字段或 props 时引入对应 C++ 模块。
        if (statement.TypeOnly || statement.Named.Any(spec => spec.TypeOnly)) {
            if (_meta.Modules.TryGetValue(statement.Module, out var owner) && owner.ResolveRecord is not null) {
                foreach (var spec in statement.Named.Where(s => statement.TypeOnly || s.TypeOnly)) {
                    if (owner.ResolveRecord(spec.Imported) is not { Kind: TypeKind.Object } record) {
                        Report(AbsStart(spec, ctx), AbsEnd(spec, ctx),
                            $"模块 \"{statement.Module}\" 没有可绑定的记录类型 \"{spec.Imported}\"",
                            "请导出具有公开字段的 C++ 结构体");
                        continue;
                    }
                    if (!_recordTypes.TryAdd(spec.Local, record)) {
                        Report(AbsStart(spec, ctx), AbsEnd(spec, ctx), $"重复导入类型 \"{spec.Local}\"");
                    }
                    Output.AppImports[spec.Local] = (statement.Module, spec.Imported,
                        new MetadataModuleExport { Kind = "type", Cpp = record.Name, StateType = record });
                }
            }
            if (statement.TypeOnly) return;
        }

        if (statement.Bare) {
            if (statement.Module.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) {
                Output.CssImports.Add((statement.Module, _fullSource.Loc(start, end)));
            }
            return;
        }

        string moduleName = statement.Module;
        var locSpan = _fullSource.Loc(start, end);

        if (moduleName == _meta.SdkPackage) {
            if (statement.DefaultName is not null) {
                Report(start, end, $"不支持默认导出导入 \"{statement.DefaultName}\"",
                    "请使用命名导入 import { ref, toRefs } from 'yuri-ui'");
            }

            if (statement.NamespaceImport || !statement.HasNamed) {
                Report(start, end, "yuri-ui 需要使用命名导入", "例如 import { ref } from 'yuri-ui'");
                return;
            }

            foreach (var spec in statement.Named) {
                if (spec.TypeOnly) continue;
                string imported = spec.Imported;
                string local = spec.Local;
                if (!_meta.SdkExports.ContainsKey(imported)) {
                    var supported = _meta.SdkExports.Keys.ToList();
                    string prefix = imported.Length >= 2
                        ? imported.Substring(0, 2).ToLowerInvariant()
                        : imported.ToLowerInvariant();

                    var hits = supported.Where(n => n.ToLowerInvariant().StartsWith(prefix)).ToList();
                    string suggestion = $"首版支持 {string.Join("、", supported.Select(n => $"`{n}`"))}" +
                                        (hits.Count > 0 ? $"；是否想写 `{hits[0]}`？" : "");

                    Report(
                        AbsStart(spec, ctx),
                        AbsEnd(spec, ctx),
                        $"未知的 yuri-ui API \"{imported}\"",
                        suggestion
                    );

                    continue;
                }

                _sdkImports[local] = imported;
                _rootScope.Symbols[local] = new SdkApiSymbol { Name = imported, Loc = locSpan };
            }

            return;
        }

        if (moduleName.StartsWith('.')) {
            if (moduleName.EndsWith("?raw", StringComparison.Ordinal)) {
                if (statement.DefaultName is null || statement.HasNamed || statement.NamespaceImport) {
                    Report(start, end, "文本资源需要默认导入", "例如 import code from './counter.vue?raw'");
                    return;
                }

                try {
                    string path = Path.GetFullPath(moduleName[..^4], Path.GetDirectoryName(_file)!);
                    Output.TextFiles.Add(path);
                    string text = File.ReadAllText(path, new System.Text.UTF8Encoding(false, true));
                    if (text.Contains('\0')) {
                        Report(start, end, "文本资源不能包含空字符");
                        return;
                    }

                    _rootScope.Symbols[statement.DefaultName] = new TextImportSymbol {
                        Text = text.ReplaceLineEndings("\n"), Loc = locSpan
                    };
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) {
                    Report(start, end, $"无法读取文本资源 {moduleName}，{ex.Message}");
                }

                return;
            }

            if (!moduleName.EndsWith(".vue", StringComparison.OrdinalIgnoreCase)) {
                Report(start, end, $"暂不支持导入 \"{moduleName}\"", "局部组件请导入相对于当前文件的 .vue 文件");
                return;
            }

            if (statement.DefaultName is not null && (statement.HasNamed || statement.NamespaceImport)) {
                Report(start, end, "组件导入同时使用了默认导入和命名导入");
            }

            if ((statement.HasNamed || statement.NamespaceImport) && statement.DefaultName is null) {
                if (!statement.HasNamed || statement.Named.Count == 0) {
                    Report(start, end, "组件导入需要默认导入", "例如 import SongItem from './song_item.vue'");
                    return;
                }
            }

            if (statement.HasNamed) {
                foreach (var element in statement.Named) {
                    Report(
                        AbsStart(element, ctx),
                        AbsEnd(element, ctx),
                        $"命名导入组件 \"{element.Local}\" 不受支持",
                        "请使用默认导入 import SongItem from './song_item.vue'"
                    );
                }
            }

            if (statement.DefaultName is null) {
                return;
            }

            var info = _loadComponent(moduleName, locSpan);
            if (info is not null) {
                Output.LocalComponents[statement.DefaultName] = info;
                _rootScope.Symbols[statement.DefaultName] = new ComponentSymbol { Info = info, Loc = locSpan };
            }

            return;
        }

        if (!_meta.Modules.TryGetValue(moduleName, out var mod)) {
            Report(
                start,
                end,
                $"未知模块 \"{moduleName}\"",
                "检查 src 下的 export module 声明或框架依赖目录"
            );

            return;
        }

        if (statement.DefaultName is not null) {
            Report(start, end, $"模块 \"{moduleName}\" 需要使用命名导入");
        }

        if (!statement.HasNamed) {
            return;
        }

        foreach (var spec in statement.Named) {
            if (spec.TypeOnly) continue;
            string imported = spec.Imported;
            string local = spec.Local;
            if (!mod.Exports.TryGetValue(imported, out var info)) {
                Report(
                    AbsStart(spec, ctx),
                    AbsEnd(spec, ctx),
                    $"模块 \"{moduleName}\" 没有导出 \"{imported}\"",
                    $"可用导出：{string.Join("、", mod.Exports.Keys)}"
                );

                continue;
            }

            Output.AppImports[local] = (moduleName, imported, info);
            if (info.Factory is { } factory) {
                Output.LocalComponents[local] = factory;
                _rootScope.Symbols[local] = new ComponentSymbol { Info = factory, Loc = locSpan };
            } else if (info.Kind == "state") {
                _rootScope.Symbols[local] = new AppStateSymbol {
                    Module = moduleName,
                    Name = imported,
                    Type = info.StateType ?? TypeOps.MetadataType(info.Type ?? "any"),
                    Writable = info.Writable,
                    Loc = locSpan
                };
            } else {
                _rootScope.Symbols[local] = new ModuleExportSymbol {
                    Module = moduleName,
                    ExportName = imported,
                    Info = info,
                    Loc = locSpan
                };
            }
        }
    }

    private void HandleTopVariable(VarDeclaratorAst decl, bool isConst, LowerCtx ctx)
    {
        int start = AbsStart(decl, ctx);
        int end = AbsEnd(decl, ctx);
        var loc = _fullSource.Loc(start, end);
        if (decl.Name is null) {
            if (decl.ObjectPattern is not null && decl.Initializer is not null) {
                HandleToRefsDestructure(decl.ObjectPattern, decl.Initializer, isConst, ctx);
                return;
            }

            Report(start, end, "暂不支持这种解构声明", "支持 const count = ref(0) 或 const { title } = toRefs(props)");
            return;
        }

        string name = decl.Name.Name;
        if (!isConst) {
            if (decl.Initializer is CallExprAst call &&
                call.Callee is IdentExprAst calleeIdent &&
                _sdkImports.TryGetValue(calleeIdent.Name, out string? sdkName) &&
                sdkName == "ref") {
                Report(start, end, "ref 声明必须使用 const，避免替换整个 ref", $"请改为 const {name} = ref(...)");
                RegisterRefDeclaration(name, call, loc, isConst, ctx);
                return;
            }

            var type = decl.Initializer is not null ? InferSimpleValueType(decl.Initializer, ctx) : TsType.Any();
            _rootScope.Symbols[name] = new PlainLocalSymbol {
                Name = name,
                Type = type,
                Mutable = true,
                Loc = loc
            };

            string initialText = decl.Initializer is not null
                ? SourceText(decl.Initializer, ctx).Trim()
                : "";

            string suggestion = initialText.Length > 0 && initialText.Length <= 40
                ? $"如果它会变化，请改为 const {name} = ref({initialText})"
                : $"如果它会变化，请改为 const {name} = ref(0)";

            Report(start, end, $"普通变量 \"{name}\" 不能作为响应式数据源", suggestion);
            return;
        }

        if (decl.Initializer is null) {
            Report(start, end, $" \"{name}\" 缺少初始值");
            return;
        }

        var init = decl.Initializer;
        if (init is CallExprAst initCall && initCall.Callee is IdentExprAst initCallee) {
            string calleeName = initCallee.Name;
            if (calleeName is "defineProps" or "defineEmits" or "withDefaults") {
                if (calleeName == "defineProps") {
                    HandleDefineProps(name, initCall, ctx);
                } else if (calleeName == "defineEmits") {
                    HandleDefineEmits(name, initCall, ctx);
                } else {
                    Report(
                        AbsStart(initCall, ctx),
                        AbsEnd(initCall, ctx),
                        "暂不支持 withDefaults",
                        "请在父组件显式传入 props"
                    );
                }

                return;
            }

            if (_sdkImports.TryGetValue(calleeName, out string? sdk)) {
                if (sdk == "ref") {
                    RegisterRefDeclaration(name, initCall, loc, isConst, ctx);
                    return;
                }

                if (sdk == "toRefs") {
                    Report(start, end, "toRefs 需要配合对象解构使用", "例如 const { title } = toRefs(props)");
                    return;
                }
            }
        }

        if (decl.ObjectPattern is not null) {
            Report(start, end, "暂不支持对象解构", "使用 toRefs 解构 props");
            return;
        }

        var plainType = InferSimpleValueType(init, ctx);
        _rootScope.Symbols[name] = new PlainLocalSymbol {
            Name = name,
            Type = plainType,
            Mutable = false,
            Loc = loc
        };
    }

    private string SourceText(AstNode node, LowerCtx ctx)
    {
        if (node.Start < 0 || node.End > _fullSource.Text.Length) {
            return "";
        }

        int a = Math.Clamp(ctx.OffsetBase + node.Start, 0, _fullSource.Text.Length);
        int b = Math.Clamp(ctx.OffsetBase + node.End, a, _fullSource.Text.Length);
        return _fullSource.Text.Substring(a, b - a);
    }

    private void HandleToRefsDestructure(
        ObjectPatternAst pattern,
        ExprAst initializer,
        bool isConst,
        LowerCtx ctx
    )
    {
        int initStart = AbsStart(initializer, ctx);
        int initEnd = AbsEnd(initializer, ctx);
        if (initializer is not CallExprAst call || call.Callee is not IdentExprAst callee) {
            Report(initStart, initEnd, "props 解构只能通过 toRefs(props)");
            return;
        }

        if (!_sdkImports.TryGetValue(callee.Name, out string? api) || api != "toRefs") {
            Report(initStart, initEnd, "props 解构只能通过 yuri-ui 导出的 toRefs");
            return;
        }

        if (call.Args.Count == 0 || call.Args[0] is not IdentExprAst arg) {
            Report(initStart, initEnd, "toRefs 需要传入 defineProps 的返回值");
            return;
        }

        if (!_rootScope.Symbols.TryGetValue(arg.Name, out var propsSymbol) || propsSymbol is not PropObjectSymbol) {
            Report(
                AbsStart(arg, ctx),
                AbsEnd(arg, ctx),
                $"\"{arg.Name}\" 不是 defineProps 的返回值",
                "先声明 const props = defineProps<{ ... }>()，再 const { title } = toRefs(props)"
            );

            return;
        }

        if (!isConst) {
            Report(initStart, initEnd, "toRefs 解构必须使用 const");
        }

        foreach (var element in pattern.Properties) {
            int elStart = AbsStart(element, ctx);
            int elEnd = AbsEnd(element, ctx);
            if (element.Rest) {
                Report(elStart, elEnd, "暂不支持剩余解构");
                continue;
            }

            if (element.Nested || string.IsNullOrEmpty(element.LocalName) ||
                string.IsNullOrEmpty(element.PropertyName)) {
                Report(elStart, elEnd, "toRefs 解构只支持简单标识符");
                continue;
            }

            string local = element.LocalName;
            string propName = element.PropertyName;
            if (!_componentProps.TryGetValue(propName, out var prop)) {
                Report(
                    elStart,
                    elEnd,
                    $"props 中没有声明 \"{propName}\"",
                    $"可用 props：{string.Join("、", _componentProps.Keys)}"
                );

                continue;
            }

            var loc = _fullSource.Loc(elStart, elEnd);
            _rootScope.Symbols[local] = new PropRefSymbol {
                Name = local,
                PropName = propName,
                Type = prop.Type,
                Loc = loc
            };

            Output.PropsRefs[local] = (propName, prop.Type);
        }
    }

    private void HandleDefineProps(string name, CallExprAst call, LowerCtx ctx)
    {
        if (Output.PropsAlias is not null) {
            Report(AbsStart(call, ctx), AbsEnd(call, ctx), "defineProps 只能调用一次");
            return;
        }

        var typeArg = call.HasTypeArgs && call.TypeArgs is { Count: > 0 } ? call.TypeArgs[0] : null;
        if (typeArg is not ObjectTypeSyntax obj) {
            Report(
                AbsStart(call, ctx),
                AbsEnd(call, ctx),
                "defineProps 需要内联对象类型参数",
                "例如 defineProps<{ title: string; liked: boolean }>()"
            );

            return;
        }

        var props = new List<PropDecl>();
        foreach (var member in obj.Members) {
            if (member.IsIndex || member.IsMethod || string.IsNullOrEmpty(member.Name)) {
                Report(
                    AbsStart(member, ctx),
                    AbsEnd(member, ctx),
                    "defineProps 类型只支持属性签名"
                );

                continue;
            }

            string propName = member.Name;
            var type = member.Type is not null ? ParseTypeNode(member.Type, ctx) : TsType.Any();
            bool required = !member.Optional;
            if (props.Any(p => p.Name == propName)) {
                Report(
                    AbsStart(member, ctx),
                    AbsEnd(member, ctx),
                    $"props 字段 \"{propName}\" 重复声明"
                );
            }

            var decl = new PropDecl { Name = propName, Type = type, Required = required };
            props.Add(decl);
            _componentProps[propName] = decl;
        }

        Output.Props = props;
        Output.PropsAlias = name;
        var loc = _fullSource.Loc(AbsStart(call, ctx), AbsEnd(call, ctx));
        _rootScope.Symbols[name] = new PropObjectSymbol { PropAlias = name, Loc = loc };
    }

    private void HandleDefineEmits(string name, CallExprAst call, LowerCtx ctx)
    {
        if (Output.EmitAlias is not null) {
            Report(AbsStart(call, ctx), AbsEnd(call, ctx), "defineEmits 只能调用一次");
            return;
        }

        var typeArg = call.HasTypeArgs && call.TypeArgs is { Count: > 0 } ? call.TypeArgs[0] : null;
        if (typeArg is not ObjectTypeSyntax obj) {
            Report(
                AbsStart(call, ctx),
                AbsEnd(call, ctx),
                "defineEmits 需要对象类型参数",
                "例如 defineEmits<{ 'toggle-play': [] }>()"
            );

            return;
        }

        var emits = new List<EmitDecl>();
        foreach (var member in obj.Members) {
            if (member.IsIndex || member.IsMethod || member.Name.Length == 0 ||
                member.Type is not TupleTypeSyntax tuple) {
                Report(
                    AbsStart(member, ctx),
                    AbsEnd(member, ctx),
                    "defineEmits 只支持 '事件名': [参数类型] 声明"
                );

                continue;
            }

            string emitName = member.Name;
            var args = tuple.Elements.Select(el => ParseTypeNode(el, ctx)).ToList();
            if (emits.Any(e => e.Name == emitName)) {
                Report(
                    AbsStart(member, ctx),
                    AbsEnd(member, ctx),
                    $"事件 \"{emitName}\" 重复声明"
                );
            }

            var emit = new EmitDecl { Name = emitName, Args = args };
            emits.Add(emit);
            _componentEmits[emitName] = emit;
        }

        Output.Emits = emits;
        Output.EmitAlias = name;
        var loc = _fullSource.Loc(AbsStart(call, ctx), AbsEnd(call, ctx));
        _rootScope.Symbols[name] = new EmitAliasSymbol { EmitAlias = name, Loc = loc };
    }

    private void RegisterRefDeclaration(string name, CallExprAst call, SourceLoc loc, bool isConst, LowerCtx ctx)
    {
        TsType stateType;
        Expr initial;
        if (call.Args.Count > 0) {
            var arg = call.Args[0];
            var lowered = LowerExpression(arg, ctx);
            if (lowered is null) {
                return;
            }

            if (lowered.Expr is ObjectExpr or ArrayExpr or LiteralExpr) {
                initial = lowered.Expr;
                stateType = lowered.Type;
            } else {
                Report(
                    AbsStart(arg, ctx),
                    AbsEnd(arg, ctx),
                    "ref 初值必须是字面量、数组或对象",
                    "复杂逻辑请放在函数或 C++ 模块中"
                );

                return;
            }
        } else {
            initial = new LiteralExpr { Value = null, Type = TsType.Null() };
            stateType = TsType.Null();
        }

        if (call.HasTypeArgs && call.TypeArgs is { Count: > 0 }) {
            stateType = ParseTypeNode(call.TypeArgs[0], ctx);
        }

        if (_rootScope.Symbols.ContainsKey(name)) {
            ReportLoc(loc, $"标识符 \"{name}\" 重复声明");
            return;
        }

        Output.States.Add(new StateDecl {
            Name = name,
            Type = stateType,
            Initial = initial,
            Writable = true
        });

        _rootScope.Symbols[name] = new StateRefSymbol {
            Name = name,
            Type = stateType,
            Writable = isConst,
            Loc = loc
        };
    }

    private void HandleFunctionDecl(FunctionDeclAst statement, LowerCtx ctx)
    {
        int fnStart = AbsStart(statement, ctx);
        int fnEnd = AbsEnd(statement, ctx);
        var loc = _fullSource.Loc(fnStart, fnEnd);
        if (string.IsNullOrEmpty(statement.Name) || statement.NameNode is null) {
            Report(fnStart, fnEnd, "函数必须具有名称");
            return;
        }

        string name = statement.Name;
        if (statement.Async) {
            Report(fnStart, fnEnd, $"暂不支持异步函数 \"{name}\"", "异步数据请交给 C++ 模块并通过属性通知界面");
            return;
        }

        if (_rootScope.Symbols.ContainsKey(name)) {
            Report(fnStart, fnEnd, $"标识符 \"{name}\" 重复声明");
            return;
        }

        if (statement.Generic) {
            Report(fnStart, fnEnd, "暂不支持泛型函数");
            return;
        }

        var parameters = new List<ParamDecl>();
        var scope = new Scope { Parent = _rootScope };
        foreach (var param in statement.Params) {
            if (param.InvalidPattern || param.Name is null) {
                Report(AbsStart(param, ctx), AbsEnd(param, ctx), "函数参数只支持简单标识符");
                continue;
            }

            if (param.Rest || param.HasDefault) {
                Report(AbsStart(param, ctx), AbsEnd(param, ctx), "暂不支持剩余参数和默认参数");
            }

            var type = param.Type is not null ? ParseTypeNode(param.Type, ctx) : TsType.Any();
            if (type.Kind == TypeKind.Any) {
                Report(
                    AbsStart(param, ctx),
                    AbsEnd(param, ctx),
                    $"参数 \"{param.Name.Name}\" 需要显式类型注解",
                    "例如 id: number"
                );
            }

            string paramName = param.Name.Name;
            if (parameters.Any(p => p.Name == paramName)) {
                Report(AbsStart(param, ctx), AbsEnd(param, ctx), $"参数 \"{paramName}\" 重复");
            }

            parameters.Add(new ParamDecl { Name = paramName, Type = type });
            scope.Symbols[paramName] = new LocalVarSymbol {
                Name = paramName,
                Type = type,
                Loc = loc,
                Readonly = true
            };
        }

        var returns = statement.ReturnType is not null ? ParseTypeNode(statement.ReturnType, ctx) : TsType.Void();
        List<Stmt> body = new();
        if (statement.Body is not null) {
            var bodyCtx = ctx.Clone();
            bodyCtx.Scope = scope;
            bodyCtx.FunctionReturns = returns;
            body = LowerStatementList(statement.Body.Statements, bodyCtx);
        } else {
            Report(fnStart, fnEnd, $"函数 \"{name}\" 缺少函数体");
        }

        var fnDecl = new FunctionDecl {
            Name = name,
            Params = parameters,
            Returns = returns,
            Body = body,
            Loc = loc
        };

        Output.Functions.Add(fnDecl);
        _rootScope.Symbols[name] = new FunctionSymbol {
            Name = name,
            Params = parameters,
            Returns = returns,
            Loc = loc
        };
    }

    // ------------------------------------------------------------------
    // 函数体语句
    // ------------------------------------------------------------------

    private List<Stmt> LowerStatementList(IEnumerable<StmtAst> statements, LowerCtx ctx)
    {
        var result = new List<Stmt>();
        foreach (var stmt in statements) {
            var lowered = LowerStatement(stmt, ctx);
            if (lowered is not null) {
                result.AddRange(lowered);
            }
        }

        return result;
    }

    private List<Stmt>? LowerStatement(StmtAst statement, LowerCtx ctx)
    {
        int startAbs = AbsStart(statement, ctx);
        int endAbs = AbsEnd(statement, ctx);
        var loc = _fullSource.Loc(startAbs, endAbs);
        switch (statement) {
            case BlockAst block:
                return LowerStatementList(block.Statements, ctx);
            case VarDeclStmtAst vars: {
                var output = new List<Stmt>();
                foreach (var decl in vars.Declarations) {
                    if (decl.Name is null || decl.ObjectPattern is not null || decl.UnsupportedPattern) {
                        Report(AbsStart(decl, ctx), AbsEnd(decl, ctx), "局部变量只支持 const 标识符声明");
                        continue;
                    }

                    if (!vars.IsConst) {
                        Report(
                            AbsStart(decl, ctx),
                            AbsEnd(decl, ctx),
                            "函数内只允许局部常量 const",
                            "需要跨事件保持状态请使用 ref"
                        );
                    }

                    if (decl.Initializer is null) {
                        Report(AbsStart(decl, ctx), AbsEnd(decl, ctx), "局部常量需要初始值");
                        continue;
                    }

                    var lowered = LowerExpression(decl.Initializer, ctx);
                    if (lowered is null) {
                        continue;
                    }

                    string name = decl.Name.Name;
                    var type = decl.Type is not null ? ParseTypeNode(decl.Type, ctx) : lowered.Type;
                    if (decl.Type is not null && !TypeOps.IsAssignable(lowered.Type, type)) {
                        Report(
                            AbsStart(decl.Initializer, ctx),
                            AbsEnd(decl.Initializer, ctx),
                            $"局部常量 \"{name}\" 的类型 {TypeOps.TypeToString(lowered.Type)} 不能赋给 {TypeOps.TypeToString(type)}"
                        );
                    }

                    ctx.Scope.Symbols[name] = new LocalVarSymbol {
                        Name = name,
                        Type = type,
                        Loc = loc,
                        Readonly = true
                    };

                    output.Add(new LocalConstStmt {
                        Name = name,
                        Type = type,
                        Value = lowered.Expr,
                        Loc = loc
                    });
                }

                return output;
            }
            case ExprStmtAst exprStmt: {
                var stmt = LowerExpressionStatement(exprStmt.Expression, ctx, loc);
                return stmt is null ? null : [stmt];
            }
            case IfStmtAst ifStmt: {
                var test = LowerExpression(ifStmt.Test, ctx);
                if (test is null) {
                    return null;
                }

                RequireType(test.Type, TsType.Boolean(), ifStmt.Test, ctx, "if 条件");
                var thenStmts = ifStmt.Then is BlockAst thenBlock
                    ? LowerStatementList(thenBlock.Statements, ctx)
                    : LowerStatement(ifStmt.Then, ctx) ?? new List<Stmt>();

                List<Stmt>? elseStmts = null;
                if (ifStmt.Else is not null) {
                    elseStmts = ifStmt.Else is BlockAst elseBlock
                        ? LowerStatementList(elseBlock.Statements, ctx)
                        : LowerStatement(ifStmt.Else, ctx) ?? new List<Stmt>();
                }

                return [
                    new IfStmt {
                        Test = test.Expr,
                        Then = thenStmts,
                        Else = elseStmts,
                        Loc = loc
                    }
                ];
            }
            case ReturnStmtAst returnStmt: {
                var expectedReturn = ctx.FunctionReturns ?? TsType.Void();
                if (returnStmt.Value is null) {
                    if (expectedReturn.Kind != TypeKind.Void && expectedReturn.Kind != TypeKind.Any) {
                        Report(startAbs, endAbs, $"函数需要返回 {TypeOps.TypeToString(expectedReturn)} 类型的值");
                    }

                    return [new ReturnStmt { Loc = loc }];
                }

                if (expectedReturn.Kind == TypeKind.Void) {
                    Report(startAbs, endAbs, "返回类型为 void 的函数不能返回值");
                    return [new ReturnStmt { Loc = loc }];
                }

                var value = LowerExpression(returnStmt.Value, ctx);
                if (value is null) {
                    return null;
                }

                RequireType(value.Type, expectedReturn, returnStmt.Value, ctx, "return 值");
                return [new ReturnStmt { Value = value.Expr, Loc = loc }];
            }
            case UnsupportedStmtAst unsupported:
                Report(
                    startAbs,
                    endAbs,
                    $"暂不支持语句 {unsupported.Label}",
                    "首版函数体支持 const 局部常量、赋值、自增减、if、return 和已登记函数调用；复杂逻辑交给 C++ 模块"
                );

                return null;
            case FunctionDeclAst:
                Report(
                    startAbs,
                    endAbs,
                    "暂不支持语句 FunctionDeclaration",
                    "首版函数体支持 const 局部常量、赋值、自增减、if、return 和已登记函数调用；复杂逻辑交给 C++ 模块"
                );

                return null;
            case ImportStmtAst:
                Report(startAbs, endAbs, "暂不支持语句 ImportDeclaration",
                    "首版函数体支持 const 局部常量、赋值、自增减、if、return 和已登记函数调用；复杂逻辑交给 C++ 模块");

                return null;
            case EmptyStmtAst:
                return null;
            default:
                Report(
                    startAbs,
                    endAbs,
                    $"暂不支持语句 {statement.KindLabel}",
                    "首版函数体支持 const 局部常量、赋值、自增减、if、return 和已登记函数调用；复杂逻辑交给 C++ 模块"
                );

                return null;
        }
    }

    private static bool IsAssignmentOperator(string op)
    {
        return op is "=" or "+=" or "-=" or "*=" or "/=" or "%=";
    }

    private static bool IsIncDec(string op)
    {
        return op is "++" or "--";
    }

    private Stmt? LowerExpressionStatement(ExprAst expression, LowerCtx ctx, SourceLoc loc)
    {
        if (expression is UnaryExprAst unary && IsIncDec(unary.Op)) {
            return LowerIncDecStatement(unary, ctx, loc);
        }

        if (expression is BinaryExprAst binary && IsAssignmentOperator(binary.Op)) {
            return LowerAssignmentStatement(binary, ctx, loc);
        }

        if (expression is CallExprAst call) {
            var lowered = LowerCall(call, ctx);
            if (lowered is null) {
                return null;
            }

            return new ExprStmt { Value = lowered.Expr, Loc = loc };
        }

        if (expression is BinaryExprAst otherBinary) {
            Report(
                AbsStart(otherBinary, ctx),
                AbsEnd(otherBinary, ctx),
                "函数体语句只支持赋值、自增减、if、return 和函数调用",
                "未使用的表达式结果请删除"
            );

            return null;
        }

        if (expression is IdentExprAst or MemberExprAst) {
            Report(
                AbsStart(expression, ctx),
                AbsEnd(expression, ctx),
                "暂不支持这种函数体表达式语句",
                "请调用已登记函数，或给 ref.value 赋值"
            );

            return null;
        }

        Report(
            AbsStart(expression, ctx),
            AbsEnd(expression, ctx),
            "暂不支持这种函数体表达式语句",
            "请调用已登记函数，或给 ref.value 赋值"
        );

        return null;
    }

    private RefTarget? ResolveShorthandOrExplicitTarget(
        ExprAst targetAst,
        LowerCtx ctx,
        out TsType targetType,
        out string displayName,
        out bool writable,
        out bool isPropRef
    )
    {
        targetType = TsType.Any();
        displayName = "";
        writable = true;
        isPropRef = false;
        int startAbs = AbsStart(targetAst, ctx);
        int endAbs = AbsEnd(targetAst, ctx);

        if (targetAst is MemberExprAst member && member.Property == "value" && member.Object is IdentExprAst objIdent) {
            var sym = Lookup(objIdent.Name, ctx.Scope);
            if (sym is null) {
                Report(
                    startAbs,
                    endAbs,
                    $"未知标识符 \"{objIdent.Name}\"",
                    "脚本只能修改通过 ref 声明的状态或导入的可写状态"
                );

                return null;
            }

            return ResolveSymbolTarget(sym, objIdent.Name, startAbs, endAbs, out targetType, out displayName,
                out writable, out isPropRef);
        }

        if (targetAst is IdentExprAst ident) {
            var sym = Lookup(ident.Name, ctx.Scope);
            if (sym is null) {
                Report(
                    startAbs,
                    endAbs,
                    $"未知标识符 \"{ident.Name}\"",
                    "脚本只能修改通过 ref 声明的状态或导入的可写状态"
                );

                return null;
            }

            if (sym is StateRefSymbol or PropRefSymbol or AppStateSymbol) {
                Report(
                    startAbs,
                    endAbs,
                    $"ref \"{ident.Name}\" 必须显式使用 .value",
                    $"请写成 {ident.Name}.value = ...",
                    "REF_VALUE_REQUIRED"
                );

                return null;
            }

            return ResolveSymbolTarget(sym, ident.Name, startAbs, endAbs, out targetType, out displayName, out writable,
                out isPropRef);
        }

        Report(
            startAbs,
            endAbs,
            "赋值目标必须是 ref 的 .value",
            "模板中不能写入状态；脚本中写 count.value = ..."
        );

        return null;
    }

    private RefTarget? ResolveSymbolTarget(
        SymbolInfo sym,
        string sourceName,
        int startAbs,
        int endAbs,
        out TsType targetType,
        out string displayName,
        out bool writable,
        out bool isPropRef
    )
    {
        targetType = TsType.Any();
        displayName = sourceName;
        writable = false;
        isPropRef = false;
        switch (sym) {
            case StateRefSymbol state:
                targetType = state.Type;
                displayName = state.Name;
                writable = state.Writable;
                return new RefTargetRef { Name = state.Name };
            case PropRefSymbol prop:
                targetType = prop.Type;
                displayName = prop.PropName;
                writable = false;
                isPropRef = true;
                return new RefTargetPropRef { Name = prop.PropName };
            case AppStateSymbol app:
                targetType = app.Type;
                displayName = app.Name;
                writable = app.Writable;
                return new RefTargetAppState { Module = app.Module, Name = app.Name };
            case PlainLocalSymbol plain:
                Report(
                    startAbs,
                    endAbs,
                    $"普通变量 \"{plain.Name}\" 不是 ref，不能作为响应式状态写入",
                    $"请改为 const {plain.Name} = ref(...)"
                );

                return null;
            case LocalVarSymbol local:
                Report(startAbs, endAbs, $"\"{local.Name}\" 是局部常量或参数，不可赋值");
                return null;
            default:
                Report(startAbs, endAbs, $"\"{sourceName}\" 不是可写的 ref");
                return null;
        }
    }

    private Stmt? LowerIncDecStatement(UnaryExprAst unary, LowerCtx ctx, SourceLoc loc)
    {
        int exprStart = AbsStart(unary, ctx);
        int exprEnd = AbsEnd(unary, ctx);
        var operand = unary.Operand;
        int delta = unary.Op == "++" ? 1 : -1;
        if (operand is IdentExprAst ident) {
            var sym = Lookup(ident.Name, ctx.Scope);
            if (sym is StateRefSymbol or PropRefSymbol or AppStateSymbol) {
                Report(
                    exprStart,
                    exprEnd,
                    $"ref \"{ident.Name}\" 必须显式使用 .value",
                    $"请写成 {ident.Name}.value{unary.Op}",
                    "REF_VALUE_REQUIRED"
                );

                return null;
            }

            if (sym is LocalVarSymbol or PlainLocalSymbol) {
                Report(
                    exprStart,
                    exprEnd,
                    $"\"{ident.Name}\" 是局部常量或参数，不可自增减",
                    "自增减只支持可写的数值 ref"
                );

                return null;
            }

            Report(
                exprStart,
                exprEnd,
                "赋值目标必须是 ref 的 .value",
                "模板中不能写入状态；脚本中写 count.value = ..."
            );

            return null;
        }

        if (operand is MemberExprAst member && member.Property == "value") {
            var target = ResolveShorthandOrExplicitTarget(operand, ctx, out var type, out string name,
                out bool writable, out bool isPropRef);

            if (target is null) {
                return null;
            }

            if (isPropRef) {
                Report(AbsStart(operand, ctx), AbsEnd(operand, ctx), "只读状态不能自增减");
                return null;
            }

            if (!writable) {
                Report(
                    AbsStart(operand, ctx),
                    AbsEnd(operand, ctx),
                    target is RefTargetAppState ? $"原生状态 \"{name}\" 是只读的，不能直接赋值" : $"只读状态 \"{name}\" 不能自增减",
                    "请调用该模块提供的命令函数修改状态"
                );

                return null;
            }

            if (type.Kind != TypeKind.Number && type.Kind != TypeKind.Any) {
                Report(
                    exprStart,
                    exprEnd,
                    $"只有 number 状态支持自增减，当前类型为 {TypeOps.TypeToString(type)}"
                );

                return null;
            }

            return new UpdateRefStmt { Target = target, Delta = delta, Loc = loc };
        }

        Report(
            AbsStart(operand, ctx),
            AbsEnd(operand, ctx),
            "赋值目标必须是 ref 的 .value",
            "模板中不能写入状态；脚本中写 count.value = ..."
        );

        return null;
    }

    private bool IsRefRebindingRhs(ExprAst rhs, LowerCtx ctx, out string? reason)
    {
        reason = null;
        if (rhs is IdentExprAst id) {
            var sym = Lookup(id.Name, ctx.Scope);
            if (sym is StateRefSymbol or PropRefSymbol or AppStateSymbol) {
                reason = id.Name;
                return true;
            }
        }

        if (rhs is CallExprAst call && call.Callee is IdentExprAst callee &&
            _sdkImports.TryGetValue(callee.Name, out string? sdk) && sdk == "ref") {
            reason = callee.Name;
            return true;
        }

        return false;
    }

    private Stmt? LowerAssignmentStatement(BinaryExprAst binary, LowerCtx ctx, SourceLoc loc)
    {
        var left = binary.Left;
        int startAbs = AbsStart(binary, ctx);
        int endAbs = AbsEnd(binary, ctx);

        if (left is not IdentExprAst &&
            !(left is MemberExprAst m && m.Property == "value" && m.Object is IdentExprAst)) {
            Report(
                AbsStart(left, ctx),
                AbsEnd(left, ctx),
                "赋值目标必须是 ref 的 .value",
                "模板中不能写入状态；脚本中写 count.value = ..."
            );

            return null;
        }

        var target = ResolveShorthandOrExplicitTarget(
            left,
            ctx,
            out var targetType,
            out string targetName,
            out bool writable,
            out bool isPropRef
        );

        if (target is null) {
            return null;
        }

        if (isPropRef) {
            Report(
                startAbs,
                endAbs,
                $"props \"{targetName}\" 是只读的，不能赋值",
                "请通过 emit 通知父组件修改，或由父组件传入新的动态属性"
            );

            return null;
        }

        if (!writable) {
            Report(
                AbsStart(left, ctx),
                AbsEnd(left, ctx),
                target is RefTargetAppState
                    ? $"原生状态 \"{targetName}\" 是只读的，不能直接赋值"
                    : $"只读状态 \"{targetName}\" 不能赋值",
                target is RefTargetAppState ? "请调用该模块提供的命令函数修改状态" : null
            );

            return null;
        }

        if (IsRefRebindingRhs(binary.Right, ctx, out string? refReason)) {
            Report(
                AbsStart(binary.Right, ctx),
                AbsEnd(binary.Right, ctx),
                $"禁止给 ref 重新绑定另一个 ref（\"{refReason}\"）",
                "读写必须显式使用 .value；请读取 ref.value 或直接写入具体值"
            );

            return null;
        }

        var value = LowerExpression(binary.Right, ctx);
        if (value is null) {
            return null;
        }

        var finalValue = value.Expr;
        if (binary.Op != "=") {
            string op = binary.Op.Substring(0, binary.Op.Length - 1);
            if (targetType.Kind == TypeKind.Number && value.Type.Kind == TypeKind.Number) {
                finalValue = new BinaryExpr {
                    Op = op,
                    Left = MakeRefRead(target, targetType),
                    Right = value.Expr,
                    Type = targetType,
                    Loc = _fullSource.Loc(AbsStart(binary.Right, ctx), AbsEnd(binary.Right, ctx))
                };
            } else if (op == "+" && targetType.Kind == TypeKind.String && value.Type.Kind == TypeKind.String) {
                finalValue = new BinaryExpr {
                    Op = "+",
                    Left = MakeRefRead(target, targetType),
                    Right = value.Expr,
                    Type = targetType
                };
            } else {
                Report(
                    startAbs,
                    endAbs,
                    $"复合赋值 {op}= 需要相同类型的数值或字符串",
                    "请写成 x.value = x.value + ... 或直接使用数字"
                );

                return null;
            }
        } else {
            RequireType(value.Type, targetType, binary.Right, ctx, $"赋值给 {targetName}");
        }

        return new SetRefStmt { Target = target, Value = finalValue, Loc = loc };
    }

    private Expr MakeRefRead(RefTarget target, TsType type)
    {
        return target switch {
            RefTargetRef r => new RefExpr { Name = r.Name, Type = type },
            RefTargetPropRef p => new PropRefExpr { Name = p.Name, Type = type },
            RefTargetAppState a => new AppStateExpr { Module = a.Module, Name = a.Name, Type = type },
            _ => new LiteralExpr { Value = null, Type = type }
        };
    }

    // ------------------------------------------------------------------
    // 表达式
    // ------------------------------------------------------------------

    public LoweredExpr? LowerExpression(ExprAst node, LowerCtx ctx)
    {
        int startAbs = AbsStart(node, ctx);
        int endAbs = AbsEnd(node, ctx);
        var loc = _fullSource.Loc(startAbs, endAbs);

        switch (node) {
            case LiteralAst literal: {
                var type = literal.Value switch {
                    double => TsType.Number(),
                    string => TsType.String(),
                    bool => TsType.Boolean(),
                    _ => TsType.Null()
                };

                var expr = new LiteralExpr { Value = literal.Value };
                return Make(expr, type, loc);
            }
            case IdentExprAst ident:
                return LowerIdentifier(ident, ctx, loc);
            case MemberExprAst member:
                return LowerMember(member, ctx, loc);
            case IndexExprAst index: {
                var obj = LowerExpression(index.Object, ctx);
                if (obj is null) {
                    return null;
                }

                var idx = LowerExpression(index.Index, ctx);
                if (idx is null) {
                    return null;
                }

                RequireType(idx.Type, TsType.Number(), index.Index, ctx, "索引");
                var type = TsType.Any();
                if (obj.Type.Kind == TypeKind.Array) {
                    type = obj.Type.Element ?? TsType.Any();
                } else if (obj.Type.Kind == TypeKind.Object) {
                    type = TsType.Any();
                } else if (obj.Type.Kind == TypeKind.String) {
                    type = TsType.String();
                } else if (obj.Type.Kind != TypeKind.Any) {
                    return Fail(ctx, node, $"类型 {TypeOps.TypeToString(obj.Type)} 不支持下标访问");
                }

                return Make(new IndexExpr { Object = obj.Expr, Index = idx.Expr }, type, loc);
            }
            case UnaryExprAst unary: {
                if (IsIncDec(unary.Op)) {
                    return Fail(ctx, node, "自增减只能作为函数体语句使用", "写成 count.value++ 或 count.value--");
                }

                if (unary.Op is not ("!" or "-" or "+")) {
                    return Fail(ctx, node, $"暂不支持前缀运算符 {unary.Op}", "支持 !、-、+ 以及自增减语句");
                }

                var arg = LowerExpression(unary.Operand, ctx);
                if (arg is null) {
                    return null;
                }

                if (unary.Op == "!") {
                    RequireType(arg.Type, TsType.Boolean(), unary.Operand, ctx, "逻辑非");
                    return Make(new UnaryExpr { Op = "!", Arg = arg.Expr }, TsType.Boolean(), loc);
                }

                RequireType(arg.Type, TsType.Number(), unary.Operand, ctx, "数值一元运算");
                if (arg.Expr is LiteralExpr { Value: double value }) {
                    return Make(new LiteralExpr { Value = unary.Op == "-" ? -value : value }, TsType.Number(), loc);
                }

                return Make(new UnaryExpr { Op = unary.Op, Arg = arg.Expr }, TsType.Number(), loc);
            }
            case BinaryExprAst binary:
                return LowerBinary(binary, ctx);
            case CondExprAst cond: {
                var test = LowerExpression(cond.Test, ctx);
                if (test is null) {
                    return null;
                }

                RequireType(test.Type, TsType.Boolean(), cond.Test, ctx, "条件表达式");
                var a = LowerExpression(cond.WhenTrue, ctx);
                var b = LowerExpression(cond.WhenFalse, ctx);
                if (a is null || b is null) {
                    return null;
                }

                TsType resultType;
                if (TypeOps.SameType(a.Type, b.Type)) {
                    resultType = a.Type;
                } else if (a.Type.Kind == TypeKind.Any) {
                    resultType = b.Type;
                } else if (b.Type.Kind == TypeKind.Any) {
                    resultType = a.Type;
                } else {
                    return Fail(ctx, node,
                        $"三元表达式两支类型不一致：{TypeOps.TypeToString(a.Type)} 与 {TypeOps.TypeToString(b.Type)}");
                }

                return Make(
                    new CondExpr { Test = test.Expr, Then = a.Expr, Else = b.Expr },
                    resultType,
                    loc
                );
            }
            case CallExprAst call: {
                if (call.Callee is MemberExprAst { Property: "split" }) {
                    return LowerCall(call, ctx);
                }

                if (ctx.Context == LowerContextKind.TemplateRead || ctx.Context == LowerContextKind.ClassBinding) {
                    return Fail(ctx, node, "绑定表达式必须纯读，不能调用函数", "请在事件中调用函数，或改用 ref 派生的表达式");
                }

                return LowerCall(call, ctx);
            }
            case ObjectExprAst obj:
                return LowerObjectLiteral(obj, ctx);
            case ArrayExprAst array: {
                var items = new List<Expr>();
                TsType? elementType = null;
                foreach (var element in array.Items) {
                    if (element is SpreadExprAst) {
                        return Fail(ctx, node, "数组展开暂不支持", "请直接列出元素");
                    }

                    var item = LowerExpression(element, ctx);
                    if (item is null) {
                        return null;
                    }

                    if (elementType is null) {
                        elementType = item.Type;
                    } else if (!TypeOps.SameType(elementType, item.Type)) {
                        if (elementType.Kind == TypeKind.Object && item.Type.Kind == TypeKind.Object) {
                            elementType = TypeOps.MergeObjectTypes(elementType, item.Type);
                        } else if (!TypeOps.IsAssignable(item.Type, elementType)) {
                            return Fail(ctx, node,
                                $"数组元素类型不一致：{TypeOps.TypeToString(elementType)} 与 {TypeOps.TypeToString(item.Type)}");
                        }
                    }

                    items.Add(item.Expr);
                }

                var type = TsType.ArrayOf(elementType ?? TsType.Any());
                return Make(new ArrayExpr { Items = items }, type, loc);
            }
            case ArrowExprAst:
                return Fail(ctx, node, "暂不支持内联函数表达式", "请把回调写成命名函数，或在 .map(...) 中使用简单箭头函数");
            case UnsupportedExprAst unsupported:
                return LowerUnsupported(unsupported, ctx, loc);
            default:
                return Fail(ctx, node, $"暂不支持的表达式 {node.KindLabel}",
                    "首版表达式支持字面量、ref、props、字段、比较、算术、逻辑、三元和已登记函数调用");
        }
    }

    private LoweredExpr? LowerUnsupported(UnsupportedExprAst node, LowerCtx ctx, SourceLoc loc)
    {
        switch (node.Label) {
            case "TemplateExpression":
                return Fail(ctx, node, "暂不支持模板字符串", "模板插值请写成 a + b 或使用 Vue 的 {{ }}");
            case "new":
                return Fail(ctx, node, "暂不支持 new 表达式", "请把对象创建放到 C++ 模块中");
            case "AwaitExpression":
            case "YieldExpression":
                return Fail(ctx, node, "暂不支持异步或生成器表达式");
            case "ObjectMethod":
                return Fail(ctx, node, "对象字面量只支持字段赋值、展开和简写属性");
            case "PrefixUnaryExpression":
                return Fail(ctx, node, $"暂不支持前缀运算符 {node.Detail ?? ""}", "支持 !、-、+ 以及自增减语句");
            default:
                return Fail(ctx, node, $"暂不支持的表达式 {node.Label}");
        }
    }

    private LoweredExpr? LowerIdentifier(IdentExprAst ident, LowerCtx ctx, SourceLoc loc)
    {
        string name = ident.Name;
        var sym = Lookup(name, ctx.Scope);
        if (sym is null) {
            if (ctx.Context != LowerContextKind.Script && _componentProps.TryGetValue(name, out var prop)) {
                return Make(new PropRefExpr { Name = prop.Name }, prop.Type, loc);
            }

            return Fail(ctx, ident, $"未知标识符 \"{name}\"",
                "模板只能读取 ref、props 和 v-for 行变量；检查拼写或是否遗漏 import");
        }

        switch (sym) {
            case TextImportSymbol resource:
                return Make(new LiteralExpr { Value = resource.Text }, TsType.String(), loc);
            case StateRefSymbol state:
                if (ctx.Context == LowerContextKind.Script) {
                    return Fail(ctx, ident, $"ref \"{name}\" 必须显式使用 .value",
                        $"请写成 {name}.value", "REF_VALUE_REQUIRED");
                }

                return Make(new RefExpr { Name = state.Name }, state.Type, loc);
            case PropRefSymbol prop:
                if (ctx.Context == LowerContextKind.Script) {
                    return Fail(ctx, ident, $"ref \"{name}\" 必须显式使用 .value",
                        $"请写成 {name}.value", "REF_VALUE_REQUIRED");
                }

                return Make(new PropRefExpr { Name = prop.PropName }, prop.Type, loc);
            case AppStateSymbol app:
                if (ctx.Context == LowerContextKind.Script) {
                    return Fail(ctx, ident, $"ref \"{name}\" 必须显式使用 .value",
                        $"请写成 {name}.value", "REF_VALUE_REQUIRED");
                }

                return Make(new AppStateExpr { Module = app.Module, Name = app.Name }, app.Type, loc);
            case LocalVarSymbol local:
                return Make(new LocalExpr { Name = local.Name }, local.Type, loc);
            case PlainLocalSymbol plain:
                if (ctx.Context != LowerContextKind.Script || ctx.Scope.IsTemplate) {
                    return Fail(ctx, ident,
                        $"变量 \"{name}\" 不是 ref，不能用于响应式绑定",
                        $"请改为 const {name} = ref(...)（声明于 {plain.Loc.Line} 行）",
                        "NON_REACTIVE_VARIABLE");
                }

                return Make(new LocalExpr { Name = plain.Name }, plain.Type, loc);
            case FunctionSymbol:
                return Fail(ctx, ident, $"函数 \"{name}\" 只能作为事件处理函数调用",
                    $"写成 @click=\"{name}\" 或在函数体里调用 {name}(...)");
            case ComponentSymbol:
                return Fail(ctx, ident, $"组件 \"{name}\" 只能作为模板标签使用");
            case PropObjectSymbol:
                return Fail(ctx, ident, $"props 对象 \"{name}\" 不能直接插值",
                    $"请使用 toRefs(props) 解构字段或 {name}.字段");
            case EmitAliasSymbol:
                return Fail(ctx, ident, "emit 只能作为函数调用", $"例如 {name}('event-name')");
            case ModuleExportSymbol:
                return Fail(ctx, ident, $"\"{name}\" 是命令函数，需要调用 {name}(...)");
            default:
                return Fail(ctx, ident, $"\"{name}\" 不能用作值");
        }
    }

    private LoweredExpr? LowerMember(MemberExprAst node, LowerCtx ctx, SourceLoc loc)
    {
        int startAbs = AbsStart(node, ctx);
        int endAbs = AbsEnd(node, ctx);
        if (node.Object is IdentExprAst objIdent) {
            var sym = Lookup(objIdent.Name, ctx.Scope);
            if (sym is StateRefSymbol state) {
                if (node.Property == "value") {
                    return Make(new RefExpr { Name = state.Name }, state.Type, loc);
                }

                if (ctx.Context == LowerContextKind.Script) {
                    return Fail(ctx, node, $"ref \"{objIdent.Name}\" 必须显式使用 .value",
                        $"请写成 {objIdent.Name}.value.{node.Property}", "REF_VALUE_REQUIRED");
                }

                var baseExpr = new RefExpr { Name = state.Name, Type = state.Type, Loc = loc };
                var memberType = MemberType(state.Type, node.Property, startAbs, endAbs);
                if (memberType is null) {
                    return null;
                }

                return Make(new MemberExpr { Object = baseExpr, Property = node.Property }, memberType, loc);
            }

            if (sym is PropRefSymbol prop) {
                if (node.Property == "value") {
                    return Make(new PropRefExpr { Name = prop.PropName }, prop.Type, loc);
                }

                if (ctx.Context == LowerContextKind.Script) {
                    return Fail(ctx, node, $"ref \"{objIdent.Name}\" 必须显式使用 .value",
                        $"请写成 {objIdent.Name}.value.{node.Property}", "REF_VALUE_REQUIRED");
                }

                var baseExpr = new PropRefExpr { Name = prop.PropName, Type = prop.Type, Loc = loc };
                var memberType = MemberType(prop.Type, node.Property, startAbs, endAbs);
                if (memberType is null) {
                    return null;
                }

                return Make(new MemberExpr { Object = baseExpr, Property = node.Property }, memberType, loc);
            }

            if (sym is AppStateSymbol app) {
                if (node.Property == "value") {
                    return Make(new AppStateExpr { Module = app.Module, Name = app.Name }, app.Type, loc);
                }

                if (ctx.Context == LowerContextKind.Script) {
                    return Fail(ctx, node, $"ref \"{objIdent.Name}\" 必须显式使用 .value",
                        $"请写成 {objIdent.Name}.value.{node.Property}", "REF_VALUE_REQUIRED");
                }

                var baseExpr = new AppStateExpr { Module = app.Module, Name = app.Name, Type = app.Type, Loc = loc };
                var memberType = MemberType(app.Type, node.Property, startAbs, endAbs);
                if (memberType is null) {
                    return null;
                }

                return Make(new MemberExpr { Object = baseExpr, Property = node.Property }, memberType, loc);
            }

            if (sym is PropObjectSymbol) {
                if (!_componentProps.TryGetValue(node.Property, out var propDecl)) {
                    return Fail(ctx, node, $"props 中没有声明 \"{node.Property}\"",
                        $"可用 props：{string.Join("、", _componentProps.Keys)}");
                }

                return Make(new PropRefExpr { Name = propDecl.Name }, propDecl.Type, loc);
            }

            if (sym is EmitAliasSymbol) {
                return Fail(ctx, node, "emit 只能作为函数调用");
            }

            if (sym is PlainLocalSymbol plain &&
                (ctx.Context != LowerContextKind.Script || ctx.Scope.IsTemplate)) {
                return Fail(ctx, node,
                    $"变量 \"{objIdent.Name}\" 不是 ref，不能用于响应式绑定",
                    $"请改为 const {objIdent.Name} = ref(...)（声明于 {plain.Loc.Line} 行）",
                    "NON_REACTIVE_VARIABLE");
            }
        }

        var obj = LowerExpression(node.Object, ctx);
        if (obj is null) {
            return null;
        }

        string property = node.Property;
        var type = MemberType(obj.Type, property, startAbs, endAbs);
        if (type is null) {
            return null;
        }

        return Make(new MemberExpr { Object = obj.Expr, Property = property }, type, loc);
    }

    private LoweredExpr? LowerBinary(BinaryExprAst node, LowerCtx ctx)
    {
        int startAbs = AbsStart(node, ctx);
        int endAbs = AbsEnd(node, ctx);
        var loc = _fullSource.Loc(startAbs, endAbs);
        string kind = node.Op;
        if (IsAssignmentOperator(kind)) {
            Report(startAbs, endAbs, "绑定表达式不能包含赋值", "事件处理请写在函数中");
            return null;
        }

        string? op;
        bool logical = kind is "&&" or "||";
        if (logical) {
            op = kind;
        } else {
            op = kind switch {
                "+" => "+",
                "-" => "-",
                "*" => "*",
                "/" => "/",
                "%" => "%",
                "===" or "==" => "==",
                "!==" or "!=" => "!=",
                "<" => "<",
                "<=" => "<=",
                ">" => ">",
                ">=" => ">=",
                _ => null
            };
        }

        if (op is null) {
            Report(startAbs, endAbs, $"暂不支持的运算符 {kind}", "支持算术、比较、=== / !==、&&、|| 和三元表达式");
            return null;
        }

        var left = LowerExpression(node.Left, ctx);
        if (left is null) {
            return null;
        }

        var right = LowerExpression(node.Right, ctx);
        if (right is null) {
            return null;
        }

        if (logical) {
            RequireType(left.Type, TsType.Boolean(), node.Left, ctx, "逻辑运算");
            RequireType(right.Type, TsType.Boolean(), node.Right, ctx, "逻辑运算");
            var type = TsType.Boolean();
            return Make(new LogicalExpr { Op = op, Left = left.Expr, Right = right.Expr }, type, loc);
        }

        if (op is "==" or "!=" or "<" or "<=" or ">" or ">=") {
            if (op is "<" or "<=" or ">" or ">=") {
                if (!(left.Type.Kind is TypeKind.Number or TypeKind.Any) ||
                    !(right.Type.Kind is TypeKind.Number or TypeKind.Any)) {
                    Report(startAbs, endAbs,
                        $"比较运算需要 number 类型，当前为 {TypeOps.TypeToString(left.Type)} 和 {TypeOps.TypeToString(right.Type)}");

                    return null;
                }
            } else if (!TypeOps.IsAssignable(left.Type, right.Type) &&
                       !TypeOps.IsAssignable(right.Type, left.Type) &&
                       left.Type.Kind != TypeKind.Any && right.Type.Kind != TypeKind.Any) {
                Report(startAbs, endAbs,
                    $"无法比较 {TypeOps.TypeToString(left.Type)} 与 {TypeOps.TypeToString(right.Type)}");

                return null;
            }

            var type = TsType.Boolean();
            return Make(new BinaryExpr { Op = op, Left = left.Expr, Right = right.Expr }, type, loc);
        }

        if (op == "+" && (left.Type.Kind == TypeKind.String || right.Type.Kind == TypeKind.String)) {
            if (left.Type.Kind == TypeKind.String && right.Type.Kind == TypeKind.String) {
                var type = TsType.String();
                return Make(new BinaryExpr { Op = op, Left = left.Expr, Right = right.Expr }, type, loc);
            }

            Report(startAbs, endAbs, "不支持数字与字符串直接相加", "在模板中使用字符串插值，或统一转换为字符串");
            return null;
        }

        if (!(left.Type.Kind is TypeKind.Number or TypeKind.Any) ||
            !(right.Type.Kind is TypeKind.Number or TypeKind.Any)) {
            Report(startAbs, endAbs,
                $"算术运算需要 number 类型，当前为 {TypeOps.TypeToString(left.Type)} 和 {TypeOps.TypeToString(right.Type)}");

            return null;
        }

        var numberType = TsType.Number();
        return Make(new BinaryExpr { Op = op, Left = left.Expr, Right = right.Expr }, numberType, loc);
    }

    private LoweredExpr? LowerObjectLiteral(ObjectExprAst node, LowerCtx ctx)
    {
        int startAbs = AbsStart(node, ctx);
        int endAbs = AbsEnd(node, ctx);
        var loc = _fullSource.Loc(startAbs, endAbs);
        var fields = new List<ObjectField>();
        var fieldTypes = new Dictionary<string, TsType>();
        Expr? spread = null;
        TsType? spreadType = null;
        foreach (var prop in node.Properties) {
            if (prop is ObjectSpreadPropAst spreadProp) {
                if (spread is not null) {
                    Report(startAbs, endAbs, "对象字面量暂不支持多个展开");
                    return null;
                }

                var value = LowerExpression(spreadProp.Expression, ctx);
                if (value is null) {
                    return null;
                }

                if (value.Type.Kind != TypeKind.Object && value.Type.Kind != TypeKind.Any) {
                    Report(
                        AbsStart(spreadProp, ctx),
                        AbsEnd(spreadProp, ctx),
                        $"对象展开需要对象类型，当前为 {TypeOps.TypeToString(value.Type)}"
                    );

                    return null;
                }

                spread = value.Expr;
                spreadType = value.Type;
                if (value.Type.Kind == TypeKind.Object && value.Type.Fields is not null) {
                    foreach ((string key, var type) in value.Type.Fields) {
                        fieldTypes[key] = type;
                    }
                }

                continue;
            }

            if (prop is ObjectKeyValuePropAst kv) {
                if (kv.Value is UnsupportedExprAst { Label: "ObjectMethod" }) {
                    Report(
                        AbsStart(prop, ctx),
                        AbsEnd(prop, ctx),
                        "对象字面量只支持字段赋值、展开和简写属性"
                    );

                    return null;
                }

                var value = LowerExpression(kv.Value, ctx);
                if (value is null) {
                    return null;
                }

                fields.Add(new ObjectField { Key = kv.Key, Value = value.Expr });
                fieldTypes[kv.Key] = value.Type;
            }
        }

        var objectType = new TsType { Kind = TypeKind.Object, Fields = fieldTypes };
        var resultType = objectType;
        if (spreadType is not null && spreadType.Kind == TypeKind.Object && spreadType.Name is not null) {
            var spreadFields = spreadType.Fields ?? new Dictionary<string, TsType>();
            bool matches = spreadFields.Count == fieldTypes.Count &&
                           fieldTypes.All(pair =>
                               spreadFields.TryGetValue(pair.Key, out var spreadField) &&
                               TypeOps.SameType(pair.Value, spreadField));

            if (matches) {
                resultType = spreadType;
            }
        }

        var expr = new ObjectExpr { Fields = fields, Spread = spread };
        return Make(expr, resultType, loc);
    }

    private LoweredExpr? LowerCall(CallExprAst node, LowerCtx ctx)
    {
        int startAbs = AbsStart(node, ctx);
        int endAbs = AbsEnd(node, ctx);
        var loc = _fullSource.Loc(startAbs, endAbs);

        LoweredExpr? CallFail(string message, string? suggestion = null, string code = "UNSUPPORTED_CALL")
        {
            Report(startAbs, endAbs, message, suggestion, code);
            return null;
        }

        if (node.Callee is IdentExprAst ident) {
            string name = ident.Name;
            var sym = Lookup(name, ctx.Scope);
            if (sym is null) {
                return CallFail($"未知函数 \"{name}\"", "只能调用脚本中声明的函数、emit 或C++ 导出的函数");
            }

            if (sym is FunctionSymbol fn) {
                if (node.Args.Count != fn.Params.Count) {
                    return CallFail($"函数 \"{name}\" 需要 {fn.Params.Count} 个参数，实际传入 {node.Args.Count} 个");
                }

                var args = new List<Expr>();
                for (var i = 0; i < node.Args.Count; i++) {
                    var arg = node.Args[i];
                    if (arg is SpreadExprAst) {
                        return CallFail("函数调用暂不支持展开参数");
                    }

                    var argCtx = ctx.Clone();
                    argCtx.Expected = fn.Params[i].Type;
                    var lowered = LowerExpression(arg, argCtx);
                    if (lowered is null) {
                        return null;
                    }

                    RequireType(lowered.Type, fn.Params[i].Type, arg, ctx, $"函数 {name} 的第 {i + 1} 个参数");
                    args.Add(lowered.Expr);
                }

                return Make(
                    new CallExpr {
                        Call = new CallInfo { Kind = "localFunction", Name = name },
                        Args = args
                    },
                    fn.Returns,
                    loc
                );
            }

            if (sym is EmitAliasSymbol emitAlias) {
                if (node.Args.Count < 1) {
                    return CallFail("emit 需要事件名字符串", $"例如 {emitAlias.EmitAlias}('event-name')");
                }

                var nameArg = node.Args[0];
                if (nameArg is not LiteralAst { IsStringLiteral: true } nameLit) {
                    return CallFail("emit 的事件名必须是字符串字面量");
                }

                var emitName = (string)(nameLit.Value ?? "");
                if (!_componentEmits.TryGetValue(emitName, out var emit)) {
                    return CallFail(
                        $"未在 defineEmits 中声明事件 \"{emitName}\"",
                        $"已声明事件：{string.Join("、", _componentEmits.Keys.Select(n => $"'{n}'"))}"
                    );
                }

                if (node.Args.Count - 1 != emit.Args.Count) {
                    return CallFail($"事件 \"{emitName}\" 需要 {emit.Args.Count} 个参数，实际传入 {node.Args.Count - 1} 个");
                }

                var args = new List<Expr>();
                for (var i = 1; i < node.Args.Count; i++) {
                    var arg = node.Args[i];
                    if (arg is SpreadExprAst) {
                        return CallFail("事件参数暂不支持展开");
                    }

                    var lowered = LowerExpression(arg, ctx);
                    if (lowered is null) {
                        return null;
                    }

                    RequireType(lowered.Type, emit.Args[i - 1], arg, ctx, $"事件 {emitName} 参数");
                    args.Add(lowered.Expr);
                }

                return Make(
                    new CallExpr {
                        Call = new CallInfo {
                            Kind = "emit",
                            Name = emitAlias.EmitAlias,
                            EmitName = emitName
                        },
                        Args = args
                    },
                    TsType.Void(),
                    loc
                );
            }

            if (sym is ModuleExportSymbol moduleExport) {
                var info = moduleExport.Info;
                var candidates = info.Overloads.Prepend(info)
                    .Where(e => node.Args.Count >= e.RequiredArgs && node.Args.Count <= e.Params!.Count).ToList();
                if (candidates.Count == 0) {
                    return CallFail(
                        $"命令 \"{moduleExport.ExportName}\" 没有接受 {node.Args.Count} 个参数的重载"
                    );
                }

                var args = new List<Expr>();
                for (var i = 0; i < node.Args.Count; i++) {
                    var arg = node.Args[i];
                    if (arg is SpreadExprAst) {
                        return CallFail("命令调用暂不支持展开参数");
                    }

                    var expected = TypeOps.MetadataType(candidates[0].Params![i].Type);
                    var argCtx = ctx.Clone();
                    argCtx.Expected = expected;
                    var lowered = LowerExpression(arg, argCtx);
                    if (lowered is null) {
                        return null;
                    }

                    candidates.RemoveAll(e => !TypeOps.IsAssignable(lowered.Type, TypeOps.MetadataType(e.Params![i].Type)));
                    if (candidates.Count == 0) {
                        RequireType(lowered.Type, expected, arg, ctx, $"命令 {moduleExport.ExportName} 的第 {i + 1} 个参数");
                        return null;
                    }
                    args.Add(lowered.Expr);
                }

                if (candidates.Any(e => e.Cpp != candidates[0].Cpp)) {
                    return CallFail($"不同 C++ 命名空间中有多个匹配的函数 {moduleExport.ExportName}，请使用不同的导出名");
                }

                var returnType = TypeOps.MetadataType(candidates[0].Returns ?? "void");
                return Make(
                    new CallExpr {
                        Call = new CallInfo {
                            Kind = "command",
                            Name = moduleExport.ExportName,
                            CppName = candidates[0].Cpp,
                            Module = moduleExport.Module
                        },
                        Args = args
                    },
                    returnType,
                    loc
                );
            }

            if (sym is AppStateSymbol) {
                return CallFail($"\"{name}\" 是原生状态，不是函数");
            }

            if (sym is SdkApiSymbol sdk) {
                return CallFail(
                    $"yuri-ui 的 \"{sdk.Name}\" 只能用于顶层声明",
                    "ref 用于 const count = ref(0)，toRefs 用于 props 解构"
                );
            }

            return CallFail($"\"{name}\" 不是可调用的函数");
        }

        if (node.Callee is MemberExprAst member) {
            string method = member.Property;
            if (method == "split") {
                if (node.Args.Count != 1 || node.Args[0] is not LiteralAst { Value: string separator }
                    || separator.Length == 0) {
                    return CallFail("split 需要一个非空字符串字面量作为分隔符");
                }

                var source = LowerExpression(member.Object, ctx);
                if (source is null) {
                    return null;
                }

                if (source.Type.Kind != TypeKind.String) {
                    return CallFail("split 只能用于字符串");
                }

                return Make(new CallExpr {
                    Call = new CallInfo { Kind = "split" },
                    Args = [source.Expr, new LiteralExpr { Value = separator, Type = TsType.String(), Loc = loc }]
                }, TsType.ArrayOf(TsType.String()), loc);
            }

            if (method == "map") {
                var source = LowerExpression(member.Object, ctx);
                if (source is null) {
                    return null;
                }

                if (source.Type.Kind != TypeKind.Array && source.Type.Kind != TypeKind.Any) {
                    return CallFail(
                        $".map 只能用于数组，当前类型为 {TypeOps.TypeToString(source.Type)}",
                        "暂不支持其他对象方法"
                    );
                }

                if (node.Args.Count != 1) {
                    return CallFail(".map 需要一个箭头函数参数");
                }

                if (node.Args[0] is not ArrowExprAst callback || callback.IsFunctionExpression) {
                    return CallFail(
                        ".map 只支持简单箭头函数",
                        "例如 song => song.id === id ? { ...song, liked: !song.liked } : song"
                    );
                }

                if (callback.Params.Count != 1 || string.IsNullOrEmpty(callback.Params[0].Name)) {
                    return CallFail(".map 回调只支持单个标识符参数", "例如 song => ...");
                }

                if (callback.BlockBody is not null || callback.ExprBody is null) {
                    return CallFail(".map 回调只支持单个表达式", "复杂映射请改为多个已有函数或整体替换数组");
                }

                string paramName = callback.Params[0].Name;
                var paramType = source.Type.Kind == TypeKind.Array
                    ? source.Type.Element ?? TsType.Any()
                    : TsType.Any();

                var mapScope = new Scope { Parent = ctx.Scope };
                mapScope.Symbols[paramName] = new LocalVarSymbol {
                    Name = paramName,
                    Type = paramType,
                    Loc = loc,
                    Readonly = true
                };

                var bodyCtx = ctx.Clone();
                bodyCtx.Scope = mapScope;
                bodyCtx.Expected = TsType.ArrayOf(paramType);
                var body = LowerExpression(callback.ExprBody, bodyCtx);
                if (body is null) {
                    return null;
                }

                var resultType = body.Type;
                if (paramType.Kind == TypeKind.Object && body.Type.Kind == TypeKind.Object &&
                    paramType.Name is not null) {
                    var paramFields = paramType.Fields ?? new Dictionary<string, TsType>();
                    var bodyFields = body.Type.Fields ?? new Dictionary<string, TsType>();
                    if (paramFields.Count == bodyFields.Count &&
                        bodyFields.All(pair =>
                            paramFields.TryGetValue(pair.Key, out var paramField) &&
                            TypeOps.SameType(paramField, pair.Value))) {
                        resultType = paramType;
                    }
                }

                var arrayType = TsType.ArrayOf(resultType);
                return Make(
                    new MapExpr {
                        Source = source.Expr,
                        Param = paramName,
                        ParamType = paramType,
                        Body = body.Expr
                    },
                    arrayType,
                    loc
                );
            }

            return CallFail(
                $"暂不支持调用方法 \"{method}\"",
                "首版只支持数组 .map 和已登记的函数/命令"
            );
        }

        return CallFail("暂不支持这种函数调用形式", "只允许调用命名函数、emit 或C++ 导出的函数");
    }

    private bool RequireType(TsType actual, TsType expected, AstNode node, LowerCtx ctx, string contextLabel)
    {
        if (TypeOps.IsAssignable(actual, expected)) {
            return true;
        }

        Report(
            AbsStart(node, ctx),
            AbsEnd(node, ctx),
            $"{contextLabel}类型不匹配：需要 {TypeOps.TypeToString(expected)}，实际为 {TypeOps.TypeToString(actual)}",
            "检查 ref 初值、props 声明或函数参数类型",
            "TYPE_MISMATCH"
        );

        return false;
    }

    private TsType? MemberType(TsType objectType, string property, int startAbs, int endAbs)
    {
        if (objectType.Kind == TypeKind.Any) {
            return TsType.Any();
        }

        if (objectType.Kind == TypeKind.Array) {
            if (property == "length") {
                return TsType.Number();
            }

            Report(startAbs, endAbs, $"数组类型没有字段 \"{property}\"", "可用字段只有 length，或使用 .map(...)");
            return null;
        }

        if (objectType.Kind == TypeKind.String) {
            if (property == "length") {
                return TsType.Number();
            }

            Report(startAbs, endAbs, $"string 暂不支持属性 \"{property}\"");
            return null;
        }

        if (objectType.Kind == TypeKind.Object) {
            if (objectType.Fields is not null && objectType.Fields.TryGetValue(property, out var type)) {
                return type;
            }

            Report(
                startAbs,
                endAbs,
                $"对象类型没有字段 \"{property}\"",
                $"可用字段：{string.Join("、", objectType.Fields?.Keys ?? Enumerable.Empty<string>())}"
            );

            return null;
        }

        Report(startAbs, endAbs, $"类型 {TypeOps.TypeToString(objectType)} 没有字段 \"{property}\"");
        return null;
    }

    private TsType InferSimpleValueType(ExprAst expr, LowerCtx ctx)
    {
        switch (expr) {
            case LiteralAst { IsNumeric: true }:
                return TsType.Number();
            case LiteralAst { IsStringLiteral: true }:
                return TsType.String();
            case LiteralAst literal when literal.Value is bool:
                return TsType.Boolean();
            case ArrayExprAst array: {
                if (array.Items.Count > 0 && array.Items[0] is not SpreadExprAst) {
                    return TsType.ArrayOf(InferSimpleValueType(array.Items[0], ctx));
                }

                return TsType.ArrayOf(TsType.Any());
            }
            case ObjectExprAst obj: {
                var fields = new Dictionary<string, TsType>();
                foreach (var p in obj.Properties) {
                    if (p is ObjectKeyValuePropAst kv) {
                        if (kv.Shorthand && kv.Value is IdentExprAst id) {
                            var sym = Lookup(id.Name, ctx.Scope);
                            fields[kv.Key] = sym switch {
                                StateRefSymbol s => s.Type,
                                PropRefSymbol pr => pr.Type,
                                AppStateSymbol a => a.Type,
                                LocalVarSymbol l => l.Type,
                                PlainLocalSymbol pl => pl.Type,
                                _ => TsType.Any()
                            };
                        } else {
                            fields[kv.Key] = InferSimpleValueType(kv.Value, ctx);
                        }
                    }
                }

                return new TsType { Kind = TypeKind.Object, Fields = fields };
            }
            case IdentExprAst ident: {
                var sym = Lookup(ident.Name, ctx.Scope);
                return sym switch {
                    StateRefSymbol s => s.Type,
                    PropRefSymbol pr => pr.Type,
                    AppStateSymbol a => a.Type,
                    LocalVarSymbol l => l.Type,
                    PlainLocalSymbol pl => pl.Type,
                    _ => TsType.Any()
                };
            }
            default:
                return TsType.Any();
        }
    }

    private TsType ParseTypeNode(TypeSyntax node, LowerCtx ctx)
    {
        int startAbs = AbsStart(node, ctx);
        int endAbs = AbsEnd(node, ctx);
        switch (node) {
            case PrimitiveTypeSyntax prim:
                return prim.Keyword switch {
                    "number" => TsType.Number(),
                    "string" => TsType.String(),
                    "boolean" => TsType.Boolean(),
                    "void" => TsType.Void(),
                    "any" or "unknown" => TsType.Any(),
                    "null" => ReportUnsupportedType("LiteralType", startAbs, endAbs),
                    "undefined" => ReportUnsupportedType("UndefinedKeyword", startAbs, endAbs),
                    _ => ReportUnsupportedType(prim.Keyword, startAbs, endAbs)
                };
            case LiteralTypeSyntax literal:
                return literal.LiteralKind switch {
                    "boolean" or "true" or "false" => TsType.Boolean(),
                    "string" => TsType.String(),
                    "number" => TsType.Number(),
                    _ => ReportUnsupportedType("LiteralType", startAbs, endAbs)
                };
            case ArrayTypeSyntax array:
                return TsType.ArrayOf(ParseTypeNode(array.Element, ctx));
            case ParenthesizedTypeSyntax parenthesized:
                return ParseTypeNode(parenthesized.Inner, ctx);
            case ObjectTypeSyntax objectType: {
                var fields = new Dictionary<string, TsType>();
                foreach (var member in objectType.Members) {
                    if (member.IsIndex || member.IsMethod) {
                        Report(startAbs, endAbs, "对象类型只支持属性签名");
                        continue;
                    }

                    fields[member.Name] = member.Type is not null ? ParseTypeNode(member.Type, ctx) : TsType.Any();
                }

                return new TsType { Kind = TypeKind.Object, Fields = fields };
            }
            case UnionTypeSyntax union: {
                var members = union.Types.Where(t => !IsNullishType(t)).ToList();
                if (members.Count == 1) {
                    return ParseTypeNode(members[0], ctx);
                }

                Report(
                    startAbs,
                    endAbs,
                    "暂不支持联合类型",
                    "请使用 number、string、boolean、数组或对象类型"
                );

                return TsType.Any();
            }
            case TupleTypeSyntax:
                return ReportUnsupportedType("TupleType", startAbs, endAbs);
            case TypeRefSyntax reference when _recordTypes.TryGetValue(reference.Name, out var record) &&
                                              reference.End - reference.Start == reference.Name.Length:
                return record;
            case TypeRefSyntax:
                return ReportUnsupportedType("TypeReference", startAbs, endAbs);
            case UnsupportedTypeSyntax unsupported:
                return ReportUnsupportedType(unsupported.Label, startAbs, endAbs);
            default:
                return ReportUnsupportedType(node.KindLabel, startAbs, endAbs);
        }
    }

    private TsType ReportUnsupportedType(string label, int startAbs, int endAbs)
    {
        Report(
            startAbs,
            endAbs,
            $"暂不支持类型 {label}",
            "首版支持 number、string、boolean、void、数组和对象类型"
        );

        return TsType.Any();
    }

    private static bool IsNullishType(TypeSyntax node)
    {
        if (node is PrimitiveTypeSyntax prim) {
            return prim.Keyword is "undefined" or "null";
        }

        return false;
    }

    public SymbolInfo? Lookup(string name, Scope scope)
    {
        var current = scope;
        while (current is not null) {
            if (current.Symbols.TryGetValue(name, out var sym)) {
                return sym;
            }

            current = current.Parent;
        }

        return null;
    }

    // ------------------------------------------------------------------
    // 模板相关解析入口
    // ------------------------------------------------------------------

    public LoweredExpr? ParseTemplateExpression(
        string code,
        int absoluteStartOffset,
        Scope scope,
        LowerContextKind context
    )
    {
        ExprAst ast;
        try {
            ast = ScriptParser.ParseExpressionOnly(code);
        } catch (ScriptParseException ex) {
            Report(
                absoluteStartOffset + ex.Start,
                absoluteStartOffset + ex.End,
                $"模板表达式语法错误：{ex.Message}"
            );

            return null;
        }

        var ctx = new LowerCtx {
            Context = context,
            Scope = scope,
            OffsetBase = absoluteStartOffset
        };

        return LowerExpression(ast, ctx);
    }

    public TemplateModelTarget? ParseTemplateModel(string code, int absoluteStartOffset, Scope scope)
    {
        ExprAst ast;
        try {
            ast = ScriptParser.ParseExpressionOnly(code);
        } catch (ScriptParseException ex) {
            Report(
                absoluteStartOffset + ex.Start,
                absoluteStartOffset + ex.End,
                $"v-model 表达式语法错误：{ex.Message}",
                null,
                "TEMPLATE_PARSE_ERROR"
            );

            return null;
        }

        int endAbs = absoluteStartOffset + code.Length;
        if (ast is not IdentExprAst ident) {
            if (ast is MemberExprAst member && member.Object is IdentExprAst objIdent &&
                _rootScope.Symbols.TryGetValue(objIdent.Name, out var maybeProps) &&
                maybeProps is PropObjectSymbol) {
                Report(
                    absoluteStartOffset,
                    endAbs,
                    "props 是只读的，不能作为 v-model 目标",
                    "把修改通过事件交给父组件，或改用组件内的 ref",
                    "MODEL_TARGET_READONLY"
                );
            } else {
                Report(
                    absoluteStartOffset,
                    endAbs,
                    "v-model 目标必须是可写的 ref 变量",
                    "例如 v-model=\"count\"；不支持写入字段或下标",
                    "MODEL_TARGET_INVALID"
                );
            }

            return null;
        }

        string name = ident.Name;
        var sym = Lookup(name, scope);
        if (sym is null) {
            if (_componentProps.ContainsKey(name)) {
                Report(
                    absoluteStartOffset,
                    endAbs,
                    $"prop \"{name}\" 是只读的，不能作为 v-model 目标",
                    "把修改通过事件交给父组件，或改用组件内的 ref",
                    "MODEL_TARGET_READONLY"
                );
            } else {
                Report(
                    absoluteStartOffset,
                    endAbs,
                    $"未知标识符 \"{name}\"",
                    "v-model 需要绑定到脚本中通过 ref 声明的状态",
                    "MODEL_TARGET_INVALID"
                );
            }

            return null;
        }

        var loc = _fullSource.Loc(absoluteStartOffset, endAbs);
        switch (sym) {
            case StateRefSymbol state:
                if (!state.Writable) {
                    Report(
                        absoluteStartOffset,
                        endAbs,
                        $"状态 \"{name}\" 是只读的，不能作为 v-model 目标",
                        "把状态声明为 const name = ref(...)",
                        "MODEL_TARGET_READONLY"
                    );

                    return null;
                }

                return new TemplateModelTarget {
                    Name = state.Name,
                    Type = state.Type,
                    Target = new RefTargetRef { Name = state.Name },
                    ReadExpr = new RefExpr { Name = state.Name, Type = state.Type, Loc = loc }
                };
            case PropRefSymbol prop:
                Report(
                    absoluteStartOffset,
                    endAbs,
                    $"prop \"{prop.PropName}\" 是只读的，不能作为 v-model 目标",
                    "把修改通过事件交给父组件，或改用组件内的 ref",
                    "MODEL_TARGET_READONLY"
                );

                return null;
            case AppStateSymbol app:
                if (!app.Writable) {
                    Report(
                        absoluteStartOffset,
                        endAbs,
                        $"原生状态 \"{name}\" 是只读的，不能作为 v-model 目标",
                        "只读状态请通过模块命令修改",
                        "MODEL_TARGET_READONLY"
                    );

                    return null;
                }

                return new TemplateModelTarget {
                    Name = name,
                    Type = app.Type,
                    Target = new RefTargetAppState { Module = app.Module, Name = app.Name },
                    ReadExpr = new AppStateExpr {
                        Module = app.Module,
                        Name = app.Name,
                        Type = app.Type,
                        Loc = loc
                    }
                };
            case LocalVarSymbol local:
                Report(
                    absoluteStartOffset,
                    endAbs,
                    $"\"{local.Name}\" 是只读局部变量，不能作为 v-model 目标",
                    "v-model 只能绑定可写的 ref",
                    "MODEL_TARGET_INVALID"
                );

                return null;
            case PlainLocalSymbol plain:
                Report(
                    absoluteStartOffset,
                    endAbs,
                    $"变量 \"{name}\" 不是 ref，不能作为 v-model 目标",
                    $"请改为 const {name} = ref(...)（声明于 {plain.Loc.Line} 行）",
                    "NON_REACTIVE_VARIABLE"
                );

                return null;
            default:
                Report(
                    absoluteStartOffset,
                    endAbs,
                    $"\"{name}\" 不能作为 v-model 目标",
                    "v-model 只能绑定到脚本中可写的 ref",
                    "MODEL_TARGET_INVALID"
                );

                return null;
        }
    }

    public Expr? ParseTemplateEvent(string code, int absoluteStartOffset, Scope scope)
    {
        ExprAst ast;
        try {
            ast = ScriptParser.ParseExpressionOnly(code);
        } catch (ScriptParseException ex) {
            Report(
                absoluteStartOffset + ex.Start,
                absoluteStartOffset + ex.End,
                $"事件表达式语法错误：{ex.Message}"
            );

            return null;
        }

        var ctx = new LowerCtx {
            Context = LowerContextKind.TemplateEvent,
            Scope = scope,
            OffsetBase = absoluteStartOffset
        };

        var loc = _fullSource.Loc(absoluteStartOffset, absoluteStartOffset + code.Length);
        if (ast is IdentExprAst ident) {
            string name = ident.Name;
            var sym = Lookup(name, scope);
            if (sym is null) {
                Report(
                    absoluteStartOffset,
                    absoluteStartOffset + code.Length,
                    $"未知事件处理函数 \"{name}\"",
                    "事件只能连接脚本中声明的函数、emit 或C++ 导出的函数"
                );

                return null;
            }

            if (sym is FunctionSymbol fn) {
                if (fn.Params.Count != 0) {
                    Report(
                        absoluteStartOffset,
                        absoluteStartOffset + code.Length,
                        $"函数 \"{name}\" 需要 {fn.Params.Count} 个参数，请写成 @click=\"{name}(...)\""
                    );

                    return null;
                }

                return new CallExpr {
                    Call = new CallInfo { Kind = "localFunction", Name = name },
                    Args = new List<Expr>(),
                    Type = TsType.Void(),
                    Loc = loc
                };
            }

            if (sym is ModuleExportSymbol moduleExport) {
                var parameters = moduleExport.Info.Params ?? new List<(string Name, string Type)>();
                if (!moduleExport.Info.Overloads.Prepend(moduleExport.Info).Any(e => e.RequiredArgs == 0)) {
                    Report(
                        absoluteStartOffset,
                        absoluteStartOffset + code.Length,
                        $"命令 \"{moduleExport.ExportName}\" 需要 {parameters.Count} 个参数，请写成 @click=\"{name}(...)\""
                    );

                    return null;
                }

                return new CallExpr {
                    Call = new CallInfo {
                        Kind = "command",
                        Name = moduleExport.ExportName,
                        Module = moduleExport.Module
                    },
                    Args = new List<Expr>(),
                    Type = TsType.Void(),
                    Loc = loc
                };
            }

            if (sym is EmitAliasSymbol) {
                Report(
                    absoluteStartOffset,
                    absoluteStartOffset + code.Length,
                    "emit 需要调用并传入事件名",
                    $"写成 @click=\"{name}('event-name')\""
                );

                return null;
            }

            Report(
                absoluteStartOffset,
                absoluteStartOffset + code.Length,
                $"\"{name}\" 不是事件处理函数",
                "事件处理需要引用脚本函数、调用 emit 或调用登记命令"
            );

            return null;
        }

        if (ast is not CallExprAst call) {
            Report(
                absoluteStartOffset,
                absoluteStartOffset + code.Length,
                "事件处理器只支持函数引用或函数调用",
                "把多步逻辑写进脚本函数，例如 @click=\"add\""
            );

            return null;
        }

        var lowered = LowerCall(call, ctx);
        return lowered?.Expr;
    }

    public List<(string Key, Expr When)>? ParseClassBinding(string code, int absoluteStartOffset, Scope scope)
    {
        ExprAst ast;
        try {
            ast = ScriptParser.ParseExpressionOnly(code);
        } catch (ScriptParseException ex) {
            Report(
                absoluteStartOffset + ex.Start,
                absoluteStartOffset + ex.End,
                $"class 绑定语法错误：{ex.Message}"
            );

            return null;
        }

        if (ast is not ObjectExprAst obj) {
            Report(
                absoluteStartOffset,
                absoluteStartOffset + code.Length,
                ":class 首版只支持对象语法",
                "例如 :class=\"{ current }\" 或 :class=\"{ current: currentId === song.id }\""
            );

            return null;
        }

        var ctx = new LowerCtx {
            Context = LowerContextKind.ClassBinding,
            Scope = scope,
            OffsetBase = absoluteStartOffset
        };

        var result = new List<(string, Expr)>();
        foreach (var prop in obj.Properties) {
            if (prop is ObjectSpreadPropAst) {
                Report(
                    AbsStart(prop, ctx),
                    AbsEnd(prop, ctx),
                    ":class 对象只支持 \"类名: 布尔表达式\" 和简写属性"
                );

                return null;
            }

            if (prop is not ObjectKeyValuePropAst kv) {
                Report(
                    AbsStart(prop, ctx),
                    AbsEnd(prop, ctx),
                    ":class 对象只支持 \"类名: 布尔表达式\" 和简写属性"
                );

                return null;
            }

            if (kv.Value is UnsupportedExprAst { Label: "ObjectMethod" }) {
                Report(
                    AbsStart(prop, ctx),
                    AbsEnd(prop, ctx),
                    ":class 对象只支持 \"类名: 布尔表达式\" 和简写属性"
                );

                return null;
            }

            var lowered = LowerExpression(kv.Value, ctx);
            if (lowered is null) {
                return null;
            }

            RequireType(lowered.Type, TsType.Boolean(), kv.Value, ctx, $"class \"{kv.Key}\" 条件");
            result.Add((kv.Key, lowered.Expr));
        }

        return result;
    }

    public Scope CreateTemplateScope()
    {
        return new Scope { Parent = _rootScope, IsTemplate = true };
    }

    public Scope CreateRowScope(Scope parent, string name, TsType type, (string Name, TsType Type)? extra = null)
    {
        var symbols = new Dictionary<string, SymbolInfo> {
            [name] = new LocalVarSymbol {
                Name = name,
                Type = type,
                Loc = new SourceLoc { File = _file, Line = 1, Column = 1 },
                Readonly = true
            }
        };

        if (extra is not null) {
            symbols[extra.Value.Name] = new LocalVarSymbol {
                Name = extra.Value.Name,
                Type = extra.Value.Type,
                Loc = new SourceLoc { File = _file, Line = 1, Column = 1 },
                Readonly = true
            };
        }

        return new Scope { Parent = parent, Symbols = symbols, IsTemplate = true };
    }
}
