using System.Globalization;
using Yuc.Ir;

namespace Yuc.Semantics;

public static class TypeOps {
    public static string TypeToString(TsType type)
    {
        switch (type.Kind) {
            case TypeKind.Number: return "number";
            case TypeKind.String: return "string";
            case TypeKind.Boolean: return "boolean";
            case TypeKind.Void: return "void";
            case TypeKind.Any: return "any";
            case TypeKind.Null: return "null";
            case TypeKind.Array:
                return $"{TypeToString(type.Element ?? TsType.Any())}[]";
            case TypeKind.Object:
                if (type.Name is not null) {
                    return type.Name;
                }

                return "{ " + string.Join("; ", (type.Fields ?? new Dictionary<string, TsType>()).Select(p =>
                    $"{p.Key}: {TypeToString(p.Value)}")) + " }";
            case TypeKind.Ref:
                return $"Ref<{TypeToString(type.Element ?? TsType.Any())}>";
            case TypeKind.Function:
                return
                    $"({string.Join(", ", (type.Params ?? new List<TsType>()).Select(TypeToString))}) => {TypeToString(type.Returns ?? TsType.Void())}";
            default:
                return "any";
        }
    }

    public static bool IsAssignable(TsType actual, TsType expected)
    {
        if (actual.Kind == TypeKind.Any || expected.Kind == TypeKind.Any) {
            return true;
        }

        if (actual.Kind != expected.Kind) {
            return false;
        }

        return actual.Kind switch {
            TypeKind.Number or TypeKind.String or TypeKind.Boolean or TypeKind.Void or TypeKind.Null => true,
            TypeKind.Array => IsAssignable(actual.Element ?? TsType.Any(), expected.Element ?? TsType.Any()),
            TypeKind.Object => IsObjectAssignable(actual, expected),
            TypeKind.Ref => IsAssignable(actual.Element ?? TsType.Any(), expected.Element ?? TsType.Any()),
            TypeKind.Function => true,
            _ => false
        };
    }

    private static bool IsObjectAssignable(TsType actual, TsType expected)
    {
        // 两个 C++ 结构体即使字段相同也不能隐式互换。
        if (actual.Source == "cpp" || expected.Source == "cpp") {
            return actual.Source == expected.Source && actual.Name == expected.Name;
        }
        var actualFields = actual.Fields ?? new Dictionary<string, TsType>();
        var expectedFields = expected.Fields ?? new Dictionary<string, TsType>();
        foreach ((string key, var expectedField) in expectedFields) {
            if (!actualFields.TryGetValue(key, out var actualField)) {
                return false;
            }

            if (!IsAssignable(actualField, expectedField)) {
                return false;
            }
        }

        return true;
    }

    public static bool SameType(TsType a, TsType b)
    {
        if (a.Kind != b.Kind) {
            return false;
        }

        switch (a.Kind) {
            case TypeKind.Array:
                return SameType(a.Element ?? TsType.Any(), b.Element ?? TsType.Any());
            case TypeKind.Object:
                if (a.Name is not null && b.Name is not null) {
                    return a.Name == b.Name;
                }

                var af = a.Fields ?? new Dictionary<string, TsType>();
                var bf = b.Fields ?? new Dictionary<string, TsType>();
                if (af.Count != bf.Count) {
                    return false;
                }

                return af.All(pair => bf.TryGetValue(pair.Key, out var value) && SameType(pair.Value, value));
            default:
                return true;
        }
    }

    public static TsType MetadataType(string type)
    {
        return type switch {
            "number" => TsType.Number(),
            "string" => TsType.String(),
            "boolean" => TsType.Boolean(),
            "void" => TsType.Void(),
            "color" => TsType.String(),
            _ => TsType.Any()
        };
    }

    public static TsType LiteralValueType(object? value)
    {
        return value switch {
            double => TsType.Number(),
            string => TsType.String(),
            bool => TsType.Boolean(),
            _ => TsType.Null()
        };
    }

    public static string TypeSignature(TsType type)
    {
        switch (type.Kind) {
            case TypeKind.Number: return "number";
            case TypeKind.String: return "string";
            case TypeKind.Boolean: return "boolean";
            case TypeKind.Void: return "void";
            case TypeKind.Any: return "any";
            case TypeKind.Null: return "null";
            case TypeKind.Array:
                return $"[{TypeSignature(type.Element ?? TsType.Any())}]";
            case TypeKind.Object:
                var fields = type.Fields ?? new Dictionary<string, TsType>();
                return "{" + string.Join(",", fields.Keys.OrderBy(k => k, StringComparer.Ordinal)
                    .Select(k => $"{k}:{TypeSignature(fields[k])}")) + "}";
            case TypeKind.Ref:
                return $"ref({TypeSignature(type.Element ?? TsType.Any())})";
            case TypeKind.Function:
                return
                    $"fn({string.Join(",", (type.Params ?? new List<TsType>()).Select(TypeSignature))})->{TypeSignature(type.Returns ?? TsType.Void())}";
            default:
                return "any";
        }
    }

    public static void AssignStructNames(TsType type, string hint)
    {
        if (type.Kind == TypeKind.Array) {
            AssignStructNames(type.Element ?? TsType.Any(), Singularize(hint));
        } else if (type.Kind == TypeKind.Object) {
            if (type.Name is null) {
                type.Name = Capitalize(PascalCase(hint));
            }

            foreach (var field in (type.Fields ?? new Dictionary<string, TsType>()).Values) {
                if (field.Kind is TypeKind.Object or TypeKind.Array) {
                    AssignStructNames(field, type.Name ?? hint);
                }
            }
        }
    }

    public static string Singularize(string name)
    {
        if (name.EndsWith("ies", StringComparison.OrdinalIgnoreCase)) {
            return name.Substring(0, name.Length - 3) + "y";
        }

        if (name.EndsWith("ses", StringComparison.OrdinalIgnoreCase)) {
            return name.Substring(0, name.Length - 2);
        }

        if (name.EndsWith("s", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith("ss", StringComparison.OrdinalIgnoreCase)) {
            return name.Substring(0, name.Length - 1);
        }

        return name;
    }

    public static string PascalCase(string name)
    {
        string[] parts = name.Split(new[] { ' ', '\t', '\r', '\n', '_', '-', '.', '/', ':' },
            StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0) {
            return "";
        }

        return string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1)));
    }

    public static string Capitalize(string name)
    {
        return string.IsNullOrEmpty(name) ? "Item" : char.ToUpperInvariant(name[0]) + name.Substring(1);
    }

    public static TsType MergeObjectTypes(TsType a, TsType b)
    {
        if (a.Kind != TypeKind.Object || b.Kind != TypeKind.Object) {
            return TsType.Any();
        }

        var fields = new Dictionary<string, TsType>(a.Fields ?? new Dictionary<string, TsType>());
        foreach ((string key, var type) in b.Fields ?? new Dictionary<string, TsType>()) {
            if (fields.TryGetValue(key, out var existing) && !SameType(existing, type)) {
                return TsType.Any();
            }

            fields[key] = type;
        }

        return new TsType { Kind = TypeKind.Object, Fields = fields, Name = a.Name ?? b.Name };
    }

    public static string FormatInvariant(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) {
            return "0";
        }

        if (value == 0) {
            return "0";
        }

        if (Math.Truncate(value) == value && Math.Abs(value) < 1e15) {
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant();
    }
}
