namespace Yuc.Parsing;

// 只记录模块接口中可见的声明，不保留函数体、初始化表达式和私有实现。
internal sealed class CppUnit {
    public string Module { get; set; } = "";
    public List<string> Reexports { get; set; } = [];
    public List<CppDecl> Declarations { get; set; } = [];
}

internal sealed record CppArg(string Name, string Type, bool Optional);

internal sealed class CppDecl {
    public string Name { get; set; } = "";
    public string Namespace { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Static { get; set; }
    public bool Readonly { get; set; }
    public bool Reference { get; set; }
    public bool CopyPreview { get; set; }
    public List<CppArg> Args { get; set; } = [];
    public List<CppDecl> Members { get; set; } = [];
}

/** 按词法和成对分隔符解析 C++ 模块声明，不依赖本机编译器或已编译的模块文件。 */
internal sealed class CppReader {
    private readonly List<string> _tokens = [];
    private readonly Dictionary<int, int> _end = [];
    private readonly CppUnit _unit = new();

    public static CppUnit Read(string source)
    {
        var parser = new CppReader();
        parser.Tokenize(source);
        parser.Scope(0, parser._tokens.Count, "", false, null);
        return parser._unit;
    }

    private static bool Id(char c) => c == '_' || char.IsLetterOrDigit(c);
    private static bool Name(string token) => token.Length > 0 && (token[0] == '_' || char.IsLetter(token[0]));
    private string At(int i) => i >= 0 && i < _tokens.Count ? _tokens[i] : "";
    private int Next(int i) => _end.TryGetValue(i, out int end) ? end + 1 : i + 1;

    private void Tokenize(string s)
    {
        var stack = new Stack<int>();
        for (int i = 0; i < s.Length;) {
            char c = s[i];
            if (char.IsWhiteSpace(c)) {
                i++;
                continue;
            }

            int start = i++;
            char next = i < s.Length ? s[i] : '\0';
            if (c == '#' || (c == '/' && next == '/')) {
                do {
                    int line = s.IndexOf('\n', i);
                    i = line < 0 ? s.Length : line + 1;
                } while (i < s.Length && s[start..i].TrimEnd().EndsWith('\\'));
                continue;
            }

            if (c == '/' && next == '*') {
                int close = s.IndexOf("*/", i + 1, StringComparison.Ordinal);
                i = close < 0 ? s.Length : close + 2;
                if (s.AsSpan(start, i - start).Contains("@preview copyText", StringComparison.Ordinal)) {
                    _tokens.Add("@copy");
                }

                continue;
            }

            if (Id(c)) {
                while (i < s.Length && (Id(s[i]) || (char.IsDigit(c) && s[i] == '\''))) {
                    i++;
                }
                if (i < s.Length && s[i] == '"' && s[start..i] is "R" or "u8R" or "LR" or "uR" or "UR") {
                    int open = s.IndexOf('(', i);
                    if (open > i && open - i <= 17) {
                        string terminator = ")" + s[(i + 1)..open] + "\"";
                        int close = s.IndexOf(terminator, open + 1, StringComparison.Ordinal);
                        i = close < 0 ? s.Length : close + terminator.Length;
                        _tokens.Add("\"\"");
                        continue;
                    }
                }
            } else if (c is '"' or '\'') {
                while (i < s.Length) {
                    char ch = s[i++];
                    if (ch == c) break;
                    if (ch == '\\' && i < s.Length) i++;
                }

                _tokens.Add("\"\"");
                continue;
            } else if ((c == ':' && next == ':') || (c == '-' && next == '>')) {
                i++;
            } else if (c is '(' or '[' or '{') {
                stack.Push(_tokens.Count);
            } else if (c is ')' or ']' or '}' && stack.Count > 0) {
                _end[stack.Pop()] = _tokens.Count;
            }

            _tokens.Add(s[start..i]);
        }
    }

    private int AngleEnd(int start, int limit)
    {
        int depth = 0;
        for (int i = start; i < limit; i = Next(i)) {
            if (At(i) == "<") depth++;
            if (At(i) == ">" && --depth == 0) return i + 1;
            if (At(i) == ";") break;
        }

        return start + 1;
    }

    private int Step(int i, int end) => At(i) == "<" ? AngleEnd(i, end) : Next(i);

    private IEnumerable<(int Start, int End)> Split(int start, int end)
    {
        for (int i = start; i < end; i = Step(i, end)) {
            if (At(i) == ",") {
                yield return (start, i);
                start = i + 1;
            }
        }

        if (start < end) yield return (start, end);
    }

    private static bool Modifier(string t) => t is "static" or "inline" or "constexpr" or "consteval" or
        "constinit" or "explicit" or "virtual" or "mutable" or "extern" or "typename" or "register";

    private string TypeText(int start, int end)
    {
        var parts = new List<string>();
        for (int i = start; i < end;) {
            if (At(i) == "[" && At(i + 1) == "[") {
                i = Next(i);
                continue;
            }

            string token = At(i++);
            if (!Modifier(token) && token is not ("const" or "volatile" or "struct" or "class" or "&")) {
                parts.Add(token);
            }
        }

        return string.Concat(parts);
    }

    private List<CppArg> Arguments(int open, int close)
    {
        var args = new List<CppArg>();
        foreach ((int a, int b) in Split(open + 1, close)) {
            int stop = a;
            while (stop < b && At(stop) != "=") stop = Step(stop, b);
            if (a == stop || (stop == a + 1 && At(a) == "void")) continue;
            int last = stop - 1;
            bool named = Name(At(last)) && At(last - 1) != "::" &&
                At(last) is not ("int" or "long" or "short" or "double" or "char" or "const") &&
                TypeText(a, last).Length > 0;
            string name = named ? At(last) : $"arg{args.Count}";
            args.Add(new CppArg(name, TypeText(a, named ? last : stop), stop < b));
        }

        return args;
    }

    private void Scope(int start, int end, string ns, bool exported, CppDecl? owner)
    {
        bool visible = owner?.Kind != "class";
        for (int i = start; i < end;) {
            if (At(i) is ";" or "}") {
                i++;
                continue;
            }

            if (owner is not null && At(i + 1) == ":" && At(i) is "public" or "protected" or "private") {
                visible = At(i) == "public";
                i += 2;
                continue;
            }

            bool expose = exported;
            bool preview = false;
            while (i < end) {
                if (At(i) == "export") {
                    expose = true;
                    i++;
                } else if (At(i) == "@copy") {
                    preview = true;
                    i++;
                } else if (At(i) == "[" && At(i + 1) == "[") {
                    i = Next(i);
                } else if (At(i) == "template" && At(i + 1) == "<") {
                    i = AngleEnd(i + 1, end);
                } else break;
            }

            if (i >= end) break;
            int head = i;
            int open = -1;
            int assign = -1;
            for (; i < end && At(i) is not (";" or "{" or "}"); i = Step(i, end)) {
                if (At(i) == "=" && assign < 0) assign = i;
                if (At(i) == "(" && open < 0 && assign < 0 &&
                    At(i - 1) is not ("decltype" or "noexcept" or "explicit" or "requires")) open = i;
            }

            int stop = i;
            bool body = At(stop) == "{" && _end.ContainsKey(stop);
            i = Next(i);
            string kind = At(head);
            if (kind is "module" or "import") {
                string value = string.Concat(_tokens.GetRange(head + 1, Math.Max(0, stop - head - 1)));
                if (kind == "module" && value == ":private") break;
                if (expose && kind == "module") _unit.Module = value;
                if (expose && kind == "import" && !value.StartsWith(':')) _unit.Reexports.Add(value);
                continue;
            }

            if (kind == "inline" && At(head + 1) == "namespace") kind = At(++head);
            if (kind == "namespace" && body && head + 1 < stop) {
                string name = string.Concat(_tokens.GetRange(head + 1, stop - head - 1));
                Scope(stop + 1, i - 1, ns.Length == 0 ? name : ns + "::" + name, expose, null);
                continue;
            }

            if (head == stop && body && expose) {
                Scope(stop + 1, i - 1, ns, true, owner);
                continue;
            }

            if (!visible || kind is "friend" or "typedef" or "static_assert" or "concept") continue;
            var declarations = owner?.Members ?? _unit.Declarations;
            if (kind is "class" or "struct" or "enum") {
                int index = head + 1;
                if (kind == "enum" && At(index) is "class" or "struct") index++;
                while (At(index) == "[") index = Next(index);
                string name = At(index);
                if (!Name(name) || index >= stop) continue;
                // 同一命名空间内，导出的前置声明之后可以直接给出定义。
                if (!expose && !(body && declarations.Any(d =>
                    d.Namespace == ns && d.Name == name && d.Kind is "class" or "struct" or "enum"))) continue;
                var item = new CppDecl { Name = name, Namespace = ns, Kind = kind };
                if (body && kind == "enum") {
                    foreach (var (a, _) in Split(stop + 1, i - 1)) {
                        if (Name(At(a))) item.Members.Add(new CppDecl { Name = At(a) });
                    }
                } else if (body) {
                    Scope(stop + 1, i - 1, ns, true, item);
                }

                declarations.Add(item);
                continue;
            }

            if (!expose) continue;
            if (kind == "using") {
                if (owner is null && assign == head + 2 && Name(At(head + 1))) {
                    string type = TypeText(assign + 1, stop);
                    declarations.Add(new CppDecl { Kind = "alias", Name = At(head + 1), Namespace = ns, Type = type });
                }
                continue;
            }

            if (_tokens.IndexOf("operator", head, stop - head) >= 0) continue;
            // 同一声明中的多个字段共享基础类型，如 int x, y = 0;。
            if (owner is not null && open < 0) {
                var fields = Split(head, stop).ToList();
                int typeEnd = -1;
                foreach (var (begin, finish) in fields) {
                    int after = begin;
                    while (after < finish && At(after) != "=") after = Step(after, finish);
                    int pos = after - 1;
                    if (pos < begin || !Name(At(pos)) || At(pos - 1) == "::") continue;
                    if (typeEnd < 0) {
                        typeEnd = pos;
                        while (typeEnd > head && At(typeEnd - 1) is "*" or "&") typeEnd--;
                    }
                    string type = TypeText(head, typeEnd) + TypeText(begin == head ? typeEnd : begin, pos);
                    if (type.Length == 0) continue;
                    declarations.Add(new CppDecl {
                        Name = At(pos), Kind = "field", Type = type,
                        Static = _tokens.IndexOf("static", head, typeEnd - head) >= 0,
                        Readonly = _tokens.IndexOf("const", head, typeEnd - head) >= 0 ||
                                   _tokens.IndexOf("constexpr", head, typeEnd - head) >= 0
                    });
                }
                continue;
            }

            int last = open >= 0 ? open : assign >= 0 ? assign : stop;
            if (last <= head || !Name(At(last - 1)) || At(last - 2) is "::" or "~") continue;
            string symbol = At(last - 1);
            var decl = new CppDecl {
                Namespace = ns, Name = symbol, Type = TypeText(head, last - 1),
                Static = _tokens.IndexOf("static", head, last - head) >= 0,
                CopyPreview = preview
            };
            if (open >= 0 && _end.TryGetValue(open, out int close)) {
                if (assign >= 0 && At(assign + 1) == "delete") continue;
                if (decl.Type == "" && symbol != owner?.Name) continue;
                decl.Kind = "function";
                decl.Args = Arguments(open, close);
                int arrow = _tokens.IndexOf("->", close + 1, Math.Max(0, stop - close - 1));
                if (arrow >= 0) decl.Type = TypeText(arrow + 1, stop);
                // 只有左值引用才能安全地作为响应式状态，按值返回的临时属性不能绑定。
                int begin = arrow >= 0 ? arrow + 1 : head;
                int finish = arrow >= 0 ? stop : last - 1;
                decl.Reference = At(finish - 1) == "&" && At(finish - 2) != "&";
                decl.Readonly = _tokens.IndexOf("const", begin, finish - begin) >= 0;
                // 构造函数的花括号初始化列表后才是真正的函数体。
                if (body && symbol == owner?.Name && _tokens.IndexOf(":", close, stop - close) >= 0) {
                    while (i < end && At(i) is "," or "{") {
                        if (At(i) == "{") { i = Next(i); break; }
                        while (i < end && At(i) is not ("{" or "(" or ";")) i++;
                        i = Next(i);
                    }
                }
            } else continue;
            declarations.Add(decl);
        }
    }
}
