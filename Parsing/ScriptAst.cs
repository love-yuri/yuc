namespace Yuc.Parsing;

public abstract class AstNode {
    public int End;
    public int Start;
}

public sealed class IdentAst : AstNode {
    public string Name = "";
}

public sealed class ScriptProgram {
    public List<StmtAst> Statements = new();
}

public sealed class ImportSpecAst : AstNode {
    public bool TypeOnly;
    public string Imported = "";
    public string Local = "";
}

public sealed class ImportStmtAst : StmtAst {
    public bool Bare;
    public int DefaultEnd;
    public string? DefaultName;
    public int DefaultStart;
    public bool HasNamed;
    public string Module = "";
    public List<ImportSpecAst> Named = new();
    public int NamespaceEnd;
    public bool NamespaceImport;
    public string? NamespaceName;
    public int NamespaceStart;
    public bool TypeOnly;
    public override string KindLabel => "ImportDeclaration";
}

public abstract class StmtAst : AstNode {
    public abstract string KindLabel { get; }
}

public sealed class EmptyStmtAst : StmtAst {
    public override string KindLabel => "EmptyStatement";
}

public sealed class UnsupportedStmtAst : StmtAst {
    public string Label = "";
    public override string KindLabel => Label;
}

public sealed class BlockAst : StmtAst {
    public List<StmtAst> Statements = new();
    public override string KindLabel => "Block";
}

public sealed class VarDeclStmtAst : StmtAst {
    public List<VarDeclaratorAst> Declarations = new();
    public bool IsConst;
    public bool IsLet;
    public override string KindLabel => "VariableStatement";
}

public sealed class PatternPropAst : AstNode {
    public string LocalName = "";
    public bool Nested;
    public int PropertyEnd;
    public string PropertyName = "";
    public int PropertyStart;
    public bool Rest;
}

public sealed class ObjectPatternAst : AstNode {
    public List<PatternPropAst> Properties = new();
}

public sealed class VarDeclaratorAst : AstNode {
    public ExprAst? Initializer;
    public IdentAst? Name;
    public ObjectPatternAst? ObjectPattern;
    public string PatternText = "";
    public TypeSyntax? Type;
    public bool UnsupportedPattern;
}

public sealed class ParamAst : AstNode {
    public ExprAst? DefaultValue;
    public bool HasDefault;
    public bool InvalidPattern;
    public IdentAst? Name;
    public string? PatternText;
    public bool Rest;
    public TypeSyntax? Type;
}

public sealed class FunctionDeclAst : StmtAst {
    public bool Async;
    public BlockAst? Body;
    public bool Generic;
    public string Name = "";
    public IdentAst? NameNode;
    public List<ParamAst> Params = new();
    public TypeSyntax? ReturnType;
    public bool VoidShorthand;
    public override string KindLabel => "FunctionDeclaration";
}

public sealed class ExprStmtAst : StmtAst {
    public ExprAst Expression = null!;
    public override string KindLabel => "ExpressionStatement";
}

public sealed class IfStmtAst : StmtAst {
    public StmtAst? Else;
    public ExprAst Test = null!;
    public StmtAst Then = null!;
    public override string KindLabel => "IfStatement";
}

public sealed class ReturnStmtAst : StmtAst {
    public ExprAst? Value;
    public override string KindLabel => "ReturnStatement";
}

// ---- 表达式 AST ----

public abstract class ExprAst : AstNode {
    public abstract string KindLabel { get; }
}

public sealed class LiteralAst : ExprAst {
    public bool IsNumeric;
    public bool IsStringLiteral;
    public object? Value;
    public override string KindLabel => "Literal";
}

public sealed class IdentExprAst : ExprAst {
    public string Name = "";
    public override string KindLabel => "Identifier";
}

public sealed class MemberExprAst : ExprAst {
    public ExprAst Object = null!;
    public string Property = "";
    public IdentAst? PropertyNode;
    public override string KindLabel => "PropertyAccessExpression";
}

public sealed class IndexExprAst : ExprAst {
    public ExprAst Index = null!;
    public ExprAst Object = null!;
    public override string KindLabel => "ElementAccessExpression";
}

public sealed class UnaryExprAst : ExprAst {
    public string Op = "";
    public ExprAst Operand = null!;
    public bool Prefix = true;
    public override string KindLabel => "PrefixUnaryExpression";
}

public sealed class BinaryExprAst : ExprAst {
    public ExprAst Left = null!;
    public string Op = "";
    public ExprAst Right = null!;
    public override string KindLabel => "BinaryExpression";
}

public sealed class CondExprAst : ExprAst {
    public ExprAst Test = null!;
    public ExprAst WhenFalse = null!;
    public ExprAst WhenTrue = null!;
    public override string KindLabel => "ConditionalExpression";
}

public sealed class CallExprAst : ExprAst {
    public List<ExprAst> Args = new();
    public ExprAst Callee = null!;
    public bool HasTypeArgs;
    public List<TypeSyntax>? TypeArgs;
    public override string KindLabel => "CallExpression";
}

public sealed class SpreadExprAst : ExprAst {
    public ExprAst Inner = null!;
    public override string KindLabel => "SpreadElement";
}

public abstract class ObjectPropAst : AstNode {
    public bool IsSpread;
}

public sealed class ObjectSpreadPropAst : ObjectPropAst {
    public ExprAst Expression = null!;

    public ObjectSpreadPropAst()
    {
        IsSpread = true;
    }
}

public sealed class ObjectKeyValuePropAst : ObjectPropAst {
    public string Key = "";
    public int KeyEnd;
    public int KeyStart;
    public bool Shorthand;
    public ExprAst Value = null!;
}

public sealed class ObjectExprAst : ExprAst {
    public List<ObjectPropAst> Properties = new();
    public override string KindLabel => "ObjectLiteralExpression";
}

public sealed class ArrayExprAst : ExprAst {
    public List<ExprAst> Items = new();
    public override string KindLabel => "ArrayLiteralExpression";
}

public sealed class ArrowParamAst : AstNode {
    public bool HasDefault;
    public string Name = "";
    public bool Rest;
    public TypeSyntax? Type;
}

public sealed class ArrowExprAst : ExprAst {
    public BlockAst? BlockBody;
    public ExprAst? ExprBody;
    public bool IsFunctionExpression;
    public List<ArrowParamAst> Params = new();
    public override string KindLabel => IsFunctionExpression ? "FunctionExpression" : "ArrowFunction";
}

public sealed class UnsupportedExprAst : ExprAst {
    public string? Detail;
    public string Label = "";
    public override string KindLabel => Label;
}

// ---- 类型 AST ----

public abstract class TypeSyntax : AstNode {
    public abstract string KindLabel { get; }
}

public sealed class PrimitiveTypeSyntax : TypeSyntax {
    public string Keyword = "";

    public override string KindLabel => Keyword switch {
        "number" => "NumberKeyword",
        "string" => "StringKeyword",
        "boolean" => "BooleanKeyword",
        "void" => "VoidKeyword",
        "any" => "AnyKeyword",
        "unknown" => "UnknownKeyword",
        "null" => "NullKeyword",
        "undefined" => "UndefinedKeyword",
        _ => Keyword
    };
}

public sealed class LiteralTypeSyntax : TypeSyntax {
    public string LiteralKind = "";
    public object? Value;
    public override string KindLabel => "LiteralType";
}

public sealed class ArrayTypeSyntax : TypeSyntax {
    public TypeSyntax Element = null!;
    public override string KindLabel => "ArrayType";
}

public sealed class ParenthesizedTypeSyntax : TypeSyntax {
    public TypeSyntax Inner = null!;
    public override string KindLabel => "ParenthesizedType";
}

public sealed class PropertySignatureAst : AstNode {
    public bool IsIndex;
    public bool IsMethod;
    public string Name = "";
    public bool Optional;
    public TypeSyntax? Type;
}

public sealed class ObjectTypeSyntax : TypeSyntax {
    public List<PropertySignatureAst> Members = new();
    public override string KindLabel => "TypeLiteral";
}

public sealed class TupleTypeSyntax : TypeSyntax {
    public List<TypeSyntax> Elements = new();
    public override string KindLabel => "TupleType";
}

public sealed class UnionTypeSyntax : TypeSyntax {
    public List<TypeSyntax> Types = new();
    public override string KindLabel => "UnionType";
}

public sealed class TypeRefSyntax : TypeSyntax {
    public string Name = "";
    public override string KindLabel => "TypeReference";
}

public sealed class UnsupportedTypeSyntax : TypeSyntax {
    public string Label = "Type";
    public override string KindLabel => Label;
}

public sealed class ScriptParseException : Exception {
    public ScriptParseException(string message, int start, int end) : base(message)
    {
        Start = start;
        End = end;
    }

    public int Start { get; }
    public int End { get; }
}
