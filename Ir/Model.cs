namespace Yuc.Ir;

/// <summary>源码位置，行列均从 1 开始。</summary>
public sealed class SourceLoc {
    public int Column;
    public int? EndColumn;
    public int? EndLine;
    public string File = "";
    public int Line;
    public int? Offset;

    public SourceLoc Clone()
    {
        return new SourceLoc {
            File = File,
            Line = Line,
            Column = Column,
            EndLine = EndLine,
            EndColumn = EndColumn,
            Offset = Offset
        };
    }
}

/// <summary>编译诊断。</summary>
public sealed class Diagnostic {
    public string Code = "VUE_ERROR";
    public int Column;
    public int? EndColumn;
    public int? EndLine;
    public string File = "";
    public int Line;
    public string Message = "";
    public string Severity = "error";
    public string? Suggestion;
}

public enum TypeKind {
    Number,
    String,
    Boolean,
    Void,
    Any,
    Null,
    Array,
    Object,
    Ref,
    Function
}

/// <summary>脚本与模板共享的类型。</summary>
public sealed class TsType {
    internal string? NativeModule;
    public TsType? Element;
    public Dictionary<string, TsType>? Fields;
    public TypeKind Kind;
    public string? Name;
    public List<TsType>? Params;
    public bool Readonly;
    public TsType? Returns;
    public string Source = "local";

    public static TsType Number()
    {
        return new TsType { Kind = TypeKind.Number };
    }

    public static TsType String()
    {
        return new TsType { Kind = TypeKind.String };
    }

    public static TsType Boolean()
    {
        return new TsType { Kind = TypeKind.Boolean };
    }

    public static TsType Void()
    {
        return new TsType { Kind = TypeKind.Void };
    }

    public static TsType Any()
    {
        return new TsType { Kind = TypeKind.Any };
    }

    public static TsType Null()
    {
        return new TsType { Kind = TypeKind.Null };
    }

    public static TsType ArrayOf(TsType element)
    {
        return new TsType { Kind = TypeKind.Array, Element = element };
    }

    public static TsType ObjectOf(Dictionary<string, TsType> fields)
    {
        return new TsType { Kind = TypeKind.Object, Fields = fields };
    }

    public static TsType RefOf(TsType element, bool isReadonly = false, string source = "local")
    {
        return new TsType { Kind = TypeKind.Ref, Element = element, Readonly = isReadonly, Source = source };
    }
}

public abstract class Expr {
    public SourceLoc? Loc;
    public TsType Type = TsType.Any();
    public abstract string K { get; }
}

public sealed class LiteralExpr : Expr {
    public object? Value;
    public override string K => "literal";
}

public sealed class RefExpr : Expr {
    public string Name = "";
    public override string K => "ref";
}

public sealed class PropRefExpr : Expr {
    public string Name = "";
    public override string K => "propRef";
}

public sealed class DarkSchemeExpr : Expr {
    public override string K => "darkScheme";
}

public sealed class AppStateExpr : Expr {
    public string Module = "";
    public string Name = "";
    public override string K => "appState";
}

public sealed class LocalExpr : Expr {
    public string Name = "";
    public override string K => "local";
}

public sealed class MemberExpr : Expr {
    public Expr Object = null!;
    public string Property = "";
    public override string K => "member";
}

public sealed class IndexExpr : Expr {
    public Expr Index = null!;
    public Expr Object = null!;
    public override string K => "index";
}

public sealed class UnaryExpr : Expr {
    public Expr Arg = null!;
    public string Op = "";
    public override string K => "unary";
}

public sealed class BinaryExpr : Expr {
    public Expr Left = null!;
    public string Op = "";
    public Expr Right = null!;
    public override string K => "binary";
}

public sealed class LogicalExpr : Expr {
    public Expr Left = null!;
    public string Op = "";
    public Expr Right = null!;
    public override string K => "logical";
}

public sealed class CondExpr : Expr {
    public Expr Else = null!;
    public Expr Test = null!;
    public Expr Then = null!;
    public override string K => "cond";
}

public sealed class TemplateExpr : Expr {
    public List<object> Parts = new(); // string 或 Expr
    public override string K => "template";
}

public sealed class CallInfo {
    internal string? CppName;
    public string? EmitName;
    public string Kind = ""; // localFunction | emit | command | method
    public string? Module;
    public string Name = "";
}

public sealed class CallExpr : Expr {
    public List<Expr> Args = new();
    public CallInfo Call = new();
    public override string K => "call";
}

/// <summary>把事件参数写回可写 ref，用于 v-model 的更新事件。</summary>
public sealed class ModelUpdateExpr : Expr {
    public int ArgIndex;
    public RefTarget Target = null!;
    public TsType TargetType = TsType.Any();
    public override string K => "modelUpdate";
}

public sealed class ObjectField {
    public string Key = "";
    public Expr Value = null!;
}

public sealed class ObjectExpr : Expr {
    public List<ObjectField> Fields = new();
    public Expr? Spread;
    public override string K => "object";
}

public sealed class ArrayExpr : Expr {
    public List<Expr> Items = new();
    public override string K => "array";
}

public sealed class MapExpr : Expr {
    public Expr Body = null!;
    public string Param = "";
    public TsType ParamType = TsType.Any();
    public Expr Source = null!;
    public override string K => "map";
}

public abstract class RefTarget {
    public abstract string Kind { get; }
}

public sealed class RefTargetRef : RefTarget {
    public string Name = "";
    public override string Kind => "ref";
}

public sealed class RefTargetPropRef : RefTarget {
    public string Name = "";
    public override string Kind => "propRef";
}

public sealed class RefTargetAppState : RefTarget {
    public string Module = "";
    public string Name = "";
    public override string Kind => "appState";
}

public abstract class Stmt {
    public SourceLoc? Loc;
    public abstract string K { get; }
}

public sealed class SetRefStmt : Stmt {
    public RefTarget Target = null!;
    public Expr Value = null!;
    public override string K => "setRef";
}

public sealed class UpdateRefStmt : Stmt {
    public int Delta;
    public RefTarget Target = null!;
    public override string K => "updateRef";
}

public sealed class ExprStmt : Stmt {
    public Expr Value = null!;
    public override string K => "exprStmt";
}

public sealed class IfStmt : Stmt {
    public List<Stmt>? Else;
    public Expr Test = null!;
    public List<Stmt> Then = new();
    public override string K => "if";
}

public sealed class ReturnStmt : Stmt {
    public Expr? Value;
    public override string K => "return";
}

public sealed class LocalConstStmt : Stmt {
    public string Name = "";
    public TsType Type = TsType.Any();
    public Expr Value = null!;
    public override string K => "localConst";
}

public sealed class StateDecl {
    public Expr Initial = null!;
    public string Name = "";
    public TsType Type = TsType.Any();
    public bool Writable = true;
}

public sealed class PropDecl {
    public string Name = "";
    public bool Required;
    public TsType Type = TsType.Any();
}

public sealed class EmitDecl {
    public List<TsType> Args = new();
    public string Name = "";
}

public sealed class ParamDecl {
    public string Name = "";
    public TsType Type = TsType.Any();
}

public sealed class FunctionDecl {
    public List<Stmt> Body = new();
    public SourceLoc Loc = new();
    public string Name = "";
    public List<ParamDecl> Params = new();
    public TsType Returns = TsType.Void();
}

public sealed class ComponentRefInfo {
    // 非空时为 C++ DSL 控件工厂，不导入额外的 .vue 模块。
    public string? NativeModule;
    public string? Factory;
    public bool DefaultSlot;
    public string ClassName = "";
    public List<EmitDecl> Emits = new();
    public string ModuleName = "";
    public string Namespace = "";
    public List<PropDecl> Props = new();
    public string SourceFile = "";
}

public sealed class LengthValue {
    public bool Percent;
    public double Value;
}

public sealed class GradientStopValue {
    public uint Color;
    public double Position;
}

public sealed class LinearGradientValue {
    public double Angle = 180;
    public List<GradientStopValue> Stops = new();
}

public sealed class BoxShadowValue {
    public double Blur;
    public uint Color;
    public double OffsetX;
    public double OffsetY;
    public double Spread;
}

public sealed class TransformValue {
    public double Rotate;
    public double ScaleX = 1;
    public double ScaleY = 1;
    public double SkewX;
    public double TranslateX;
    public double TranslateY;
}

public sealed class TransitionValue {
    public double DelayMs;
    public double DurationMs;
    public double X1 = 0.25;
    public double X2 = 0.25;
    public double Y1 = 0.1;
    public double Y2 = 1;
}

public sealed class AnimationShorthandValue {
    public double DelayMs;
    public double DurationMs;
    public int Iterations = 1;
    public string Name = "";
    public double X1 = 0.25;
    public double X2 = 0.25;
    public double Y1 = 0.1;
    public double Y2 = 1;
}

public sealed class KeyframeValue {
    public double Offset;
    public StyleValues Style = new();
}

public sealed class AnimationValue {
    public double DelayMs;
    public double DurationMs;
    public List<KeyframeValue> Frames = new();
    public int Iterations = 1;
    public string Name = "";
    public double X1 = 0.25;
    public double X2 = 0.25;
    public double Y1 = 0.1;
    public double Y2 = 1;
}

public sealed class DecorationStyleValue {
    public StyleValues Base = new();
    public bool InheritRadius;
    public bool Present;
    public Dictionary<string, StyleValues> States = new();
    public Dictionary<string, TransitionValue> Transitions = new();
}

public sealed class StyleValues {
    public string? AlignItems;
    public uint? Background;
    public uint? Color;
    public string? Direction;
    public string? Display;
    public double? Flex;
    public double? FontSize;
    public string? FontWeight;
    public double? Gap;
    public double? Height;
    public string? PointerEvents;
    public string? TextAlign;
    public string? JustifyContent;
    public double[]? Margin;
    public double? MaxHeight;
    public double? MaxWidth;
    public double? MinHeight;
    public double? MinWidth;
    public double[]? Padding;
    public double? Radius;
    public double? Width;
    public LinearGradientValue? Gradient;
    public List<BoxShadowValue>? BoxShadows;
    public TransformValue? Transform;
    public double? Brightness;
    public double? Opacity;
    public double? BorderWidth;
    public uint? BorderColor;
    public string? Position;
    public string? Overflow;
    public string? OverflowX;
    public string? OverflowY;
    public string? Cursor;
    public double? LetterSpacing;
    public LengthValue? WidthLength;
    public LengthValue? HeightLength;
    public LengthValue? LeftValue;
    public LengthValue? RightValue;
    public LengthValue? TopValue;
    public LengthValue? BottomValue;
    public Dictionary<string, TransitionValue>? Transitions;
    public AnimationShorthandValue? Animation;
    public string? AnimationPlayState;
    public double? TransitionDurationMs;
    public double? TransitionDelayMs;
    public bool? ContentPresent;
    public bool? RadiusInherit;

    public StyleValues Clone()
    {
        return new StyleValues {
            Background = Background,
            Color = Color,
            FontSize = FontSize,
            Gap = Gap,
            Padding = Padding is null ? null : (double[])Padding.Clone(),
            Margin = Margin is null ? null : (double[])Margin.Clone(),
            Width = Width,
            Height = Height,
            MinWidth = MinWidth,
            MaxWidth = MaxWidth,
            MinHeight = MinHeight,
            MaxHeight = MaxHeight,
            Radius = Radius,
            Display = Display,
            Direction = Direction,
            AlignItems = AlignItems,
            PointerEvents = PointerEvents,
            TextAlign = TextAlign,
            JustifyContent = JustifyContent,
            Flex = Flex,
            FontWeight = FontWeight,
            Gradient = Gradient,
            BoxShadows = BoxShadows is null ? null : new List<BoxShadowValue>(BoxShadows),
            Transform = Transform,
            Brightness = Brightness,
            Opacity = Opacity,
            BorderWidth = BorderWidth,
            BorderColor = BorderColor,
            Position = Position,
            Overflow = Overflow,
            OverflowX = OverflowX,
            OverflowY = OverflowY,
            Cursor = Cursor,
            LetterSpacing = LetterSpacing,
            WidthLength = WidthLength,
            HeightLength = HeightLength,
            LeftValue = LeftValue,
            RightValue = RightValue,
            TopValue = TopValue,
            BottomValue = BottomValue,
            Transitions = Transitions is null ? null : new Dictionary<string, TransitionValue>(Transitions),
            Animation = Animation,
            AnimationPlayState = AnimationPlayState,
            TransitionDurationMs = TransitionDurationMs,
            TransitionDelayMs = TransitionDelayMs,
            ContentPresent = ContentPresent,
            RadiusInherit = RadiusInherit
        };
    }
}

public sealed class DynamicStyleRule {
    public int Priority;
    public object? Value;
    public Expr When = null!;
}

public sealed class ResolvedStyle {
    public StyleValues Base = new();
    public List<string> Classes = new();
    public Dictionary<string, List<DynamicStyleRule>> Dynamic = new();
    public List<string> DynamicClasses = new();
    public Dictionary<string, StyleValues> States = new();
    public Dictionary<string, TransitionValue> Transitions = new();
    public List<AnimationValue> Animations = new();
    public DecorationStyleValue? Before;
    public DecorationStyleValue? After;
    public bool ReducedMotionDisableAnimation;
    public bool ReducedMotionDisableTransition;
}

public sealed class AttrBinding {
    public Expr? Expr;
    public bool HasStatic;
    public object? Static;
    public string Type = "";
}

public sealed class TextContent {
    public Expr? Expr;
    public string? StaticText;
}

public sealed class BranchCase {
    public IrNode Node = null!;
    public Expr Test = null!;
}

public sealed class BranchData {
    public List<BranchCase> Cases = new();
    public IrNode? Otherwise;
}

public sealed class ListData {
    public double? ItemHeight;
    public int Overscan = 3;
    public int Prefetch;
    public IrNode Body = null!;
    public string ItemName = "";
    public string? IndexName;
    public TsType ItemType = TsType.Any();
    public Expr Key = null!;
    public Expr Source = null!;
}

public sealed class ComponentPropBinding {
    public Expr? Expr;
    public bool HasLiteral;
    public object? Literal;
    public TsType Type = TsType.Any();
}

// 分隔线的标题与操作均为空。菜单不是布局子节点。
public sealed record ContextMenuEntry(TextContent? Label, Expr? Click);

// 锚定浮层不参与父容器测量，首次打开时才实例化内容。
public sealed record PopupBinding(RefTarget Target, Expr Open, string Placement, double Gap, IrNode Content);

public sealed class IrNode {
    public Dictionary<string, AttrBinding> Attrs = new();
    public BranchData? Branch;
    public List<IrNode> Children = new();
    public ComponentRefInfo? Component;
    public Dictionary<string, Expr>? ComponentEvents;
    public Dictionary<string, ComponentPropBinding>? ComponentProps;
    public List<ContextMenuEntry>? ContextMenu;
    public PopupBinding? Popup;
    public string? Direction;
    public Dictionary<string, Expr> Events = new();
    public int Id;
    public string Kind = "container";
    public ListData? List;
    public bool? NeedsBorder;
    public Expr? Show;
    public Expr? ComponentKey;
    public SourceLoc Source = new();
    public string? Scroll;
    public string SourceTag = "";
    public ResolvedStyle Style = new();
    public TextContent? Text;
}

public sealed class PreviewData {
    public double? Height;
    public Dictionary<string, object?>? Props;
    public string? Title;
    public double? Width;
}

public sealed class IrStyleRule {
    public string ClassName = "";
    public Dictionary<string, object?> Declarations = new();
    public string Layer = "scoped";
    public string State = "normal";
    public string Pseudo = "";
    public bool ReducedMotion;
    public int Order;
}

public sealed class IrBlock {
    internal AppOptions? App;
    internal string NativeBindings = "";
    public string ClassName = "";
    public List<EmitDecl> Emits = new();
    public List<FunctionDecl> Functions = new();
    public string Id = "";
    public List<string> Imports = new();
    public List<string> TextFiles = new();
    public string ModuleName = "";
    public string Name = "";
    public string Namespace = "";
    public PreviewData? Preview;
    public List<PropDecl> Props = new();
    public IrNode Root = null!;
    public string SourceFile = "";
    public List<StateDecl> States = new();
    public List<IrStyleRule> StyleRules = new();
}

public sealed class UIIR {
    public Dictionary<string, IrBlock> Blocks = new();
    public int Build;
    public int FormatVersion = 1;
    public Dictionary<string, MetadataModule> PreviewModules = new();
    public string Root = "";
}
