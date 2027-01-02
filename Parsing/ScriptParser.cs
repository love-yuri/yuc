namespace Yuc.Parsing;

/// <summary>TypeScript 子集的递归下降解析器，保留精确的字符偏移。</summary>
public sealed class ScriptParser {
    private readonly bool _allowVoidShorthand;
    private readonly string _source;
    private readonly List<Token> _tokens;
    private int _pos;

    private ScriptParser(string source, bool allowVoidShorthand)
    {
        _source = source;
        _allowVoidShorthand = allowVoidShorthand;
        _tokens = ScriptLexer.Tokenize(source);
    }

    private Token Current => _tokens[_pos];
    private bool IsEof => Current.Kind == TokenKind.Eof;

    public static ScriptProgram ParseProgram(string source, bool allowVoidShorthand = false)
    {
        var parser = new ScriptParser(source, allowVoidShorthand);
        var program = new ScriptProgram();
        while (!parser.IsEof) {
            var stmt = parser.ParseStatement(true);
            if (stmt is EmptyStmtAst) {
                continue;
            }

            program.Statements.Add(stmt);
        }

        return program;
    }

    public static ExprAst ParseExpressionOnly(string source)
    {
        var parser = new ScriptParser(source, false);
        if (parser.IsEof) {
            throw new ScriptParseException("表达式为空", 0, 0);
        }

        var expr = parser.ParseExpression();
        if (parser.Match(";")) {
            // 允许末尾分号
        }

        if (!parser.IsEof) {
            var token = parser.Current;
            throw new ScriptParseException($"意外的标记 \"{token.Text}\"", token.Start, token.End);
        }

        return expr;
    }

    private Token Peek(int offset)
    {
        int index = _pos + offset;
        if (index >= _tokens.Count) {
            return _tokens[^1];
        }

        return _tokens[index];
    }

    private Token Advance()
    {
        var token = Current;
        if (_pos < _tokens.Count - 1) {
            _pos++;
        }

        return token;
    }

    private bool Match(string text)
    {
        if (!IsEof && Current.Text == text) {
            Advance();
            return true;
        }

        return false;
    }

    private Token Expect(string text, string? message = null)
    {
        if (IsEof || Current.Text != text) {
            var token = Current;
            throw new ScriptParseException(
                message ?? $"需要 \"{text}\"，实际为 \"{(IsEof ? "文件结尾" : token.Text)}\"",
                token.Start,
                Math.Max(token.End, token.Start + 1)
            );
        }

        return Advance();
    }

    private Token ExpectIdentifier(string? message = null)
    {
        if (IsEof || Current.Kind != TokenKind.Identifier) {
            var token = Current;
            throw new ScriptParseException(
                message ?? $"需要标识符，实际为 \"{(IsEof ? "文件结尾" : token.Text)}\"",
                token.Start,
                Math.Max(token.End, token.Start + 1)
            );
        }

        return Advance();
    }

    private StmtAst ParseStatement(bool topLevel)
    {
        var token = Current;
        if (IsEof) {
            return new EmptyStmtAst { Start = token.Start, End = token.End };
        }

        if (Match(";")) {
            return new EmptyStmtAst { Start = token.Start, End = token.End };
        }

        if (token.Text == "{") {
            return ParseBlock();
        }

        if (token.Text == "import") {
            if (topLevel) {
                return ParseImport();
            }

            return ParseUnsupportedStatement("ImportDeclaration");
        }

        if (token.Text == "const" || token.Text == "let" || token.Text == "var") {
            return ParseVarStatement();
        }

        if (token.Text == "function") {
            return ParseFunctionDeclaration(false, false);
        }

        if (token.Text == "async" && Peek(1).Text == "function") {
            Advance();
            return ParseFunctionDeclaration(true, false);
        }

        if (topLevel && token.Text == "void") {
            if (!_allowVoidShorthand) {
                throw new ScriptParseException(
                    "暂不支持 void 函数声明（TypeScript 语法错误），请使用 function 声明",
                    token.Start,
                    token.End
                );
            }

            // 只有顶层 void name(params) { ... } 形式作为简写函数声明
            if (Peek(1).Kind == TokenKind.Identifier && Peek(2).Text == "(") {
                return ParseFunctionDeclaration(false, true);
            }

            throw new ScriptParseException(
                "TypeScript 语法错误：无法解析的 void 声明",
                token.Start,
                token.End
            );
        }

        if (token.Text == "if") {
            return ParseIf();
        }

        if (token.Text == "return") {
            return ParseReturn();
        }

        if (IsUnsupportedStatementStart(token.Text)) {
            return ParseUnsupportedStatement(MapStatementLabel(token.Text, Peek(1).Text));
        }

        return ParseExpressionStatement();
    }

    private static bool IsUnsupportedStatementStart(string text)
    {
        return text is "for" or "while" or "do" or "switch" or "try" or "throw" or "break"
            or "continue" or "class" or "interface" or "enum" or "export" or "with"
            or "debugger" or "type";
    }

    private static string MapStatementLabel(string keyword, string next)
    {
        return keyword switch {
            "for" => "ForStatement",
            "while" => "WhileStatement",
            "do" => "DoStatement",
            "switch" => "SwitchStatement",
            "try" => "TryStatement",
            "throw" => "ThrowStatement",
            "break" => "BreakStatement",
            "continue" => "ContinueStatement",
            "class" => "ClassDeclaration",
            "interface" => "InterfaceDeclaration",
            "enum" => "EnumDeclaration",
            "export" => "ExportDeclaration",
            "with" => "WithStatement",
            "debugger" => "DebuggerStatement",
            "type" => "TypeAliasDeclaration",
            _ => keyword
        };
    }

    private StmtAst ParseUnsupportedStatement(string label)
    {
        int start = Current.Start;
        int end = SkipOneStatement();
        return new UnsupportedStmtAst { Label = label, Start = start, End = end };
    }

    private int SkipOneStatement()
    {
        int end = Current.End;
        // 跳过可选的条件/参数括号组
        while (!IsEof && (Current.Text == "(" || Current.Text == "async")) {
            if (Current.Text == "async") {
                Advance();
            } else {
                SkipBalanced("(", ")");
                end = _tokens[_pos - 1].End;
            }
        }

        if (IsEof) {
            return end;
        }

        if (Current.Text == "{") {
            SkipBalanced("{", "}");
            return _tokens[_pos - 1].End;
        }

        if (Current.Text == ";") {
            var t = Advance();
            return t.End;
        }

        // 跳过直到分号或块结束，忽略括号内部
        var depth = 0;
        while (!IsEof) {
            var t = Current;
            if (t.Text == "(" || t.Text == "[" || t.Text == "{") {
                depth++;
            } else if (t.Text == ")" || t.Text == "]" || t.Text == "}") {
                if (depth == 0) {
                    return end;
                }

                depth--;
            } else if (t.Text == ";" && depth == 0) {
                Advance();
                return t.End;
            }

            end = t.End;
            Advance();
        }

        return end;
    }

    private void SkipBalanced(string open, string close)
    {
        Expect(open);
        var depth = 1;
        while (!IsEof && depth > 0) {
            var t = Advance();
            if (t.Text == open) {
                depth++;
            } else if (t.Text == close) {
                depth--;
            }
        }

        if (depth > 0) {
            throw new ScriptParseException($"缺少 \"{close}\"", Current.Start, Current.End);
        }
    }

    private BlockAst ParseBlock()
    {
        var open = Expect("{");
        var block = new BlockAst { Start = open.Start };
        while (!IsEof && Current.Text != "}") {
            var stmt = ParseStatement(false);
            if (stmt is EmptyStmtAst) {
                continue;
            }

            block.Statements.Add(stmt);
        }

        if (IsEof) {
            throw new ScriptParseException("缺少 \"}\"", Current.Start, Current.End);
        }

        var close = Advance();
        block.End = close.End;
        return block;
    }

    private ImportStmtAst ParseImport()
    {
        var startToken = Expect("import");
        var stmt = new ImportStmtAst { Start = startToken.Start };
        if (Current.Kind == TokenKind.String) {
            var moduleToken = Advance();
            stmt.Bare = true;
            stmt.Module = moduleToken.StringValue;
            int end = moduleToken.End;
            if (Current.Text == ";") {
                end = Advance().End;
            }

            stmt.End = end;
            return stmt;
        }

        if (Current.Text == "type" && Peek(1).Text != "from" &&
            (Peek(1).Text is "{" or "*" || Peek(1).Kind == TokenKind.Identifier)) {
            stmt.TypeOnly = true;
            Advance();
        }

        if (Current.Kind == TokenKind.Identifier && Current.Text != "from") {
            var ident = Advance();
            stmt.DefaultName = ident.Text;
            stmt.DefaultStart = ident.Start;
            stmt.DefaultEnd = ident.End;
            Match(",");
        }

        if (Current.Text == "*") {
            Advance();
            var asToken = ExpectIdentifier();
            if (asToken.Text != "as") {
                throw new ScriptParseException("需要 \"as\"", asToken.Start, asToken.End);
            }

            var nameToken = ExpectIdentifier();
            stmt.NamespaceImport = true;
            stmt.NamespaceName = nameToken.Text;
            stmt.NamespaceStart = nameToken.Start;
            stmt.NamespaceEnd = nameToken.End;
        } else if (Match("{")) {
            stmt.HasNamed = true;
            while (!IsEof && Current.Text != "}") {
                if (Match(",")) {
                    continue;
                }

                bool typeOnly = Current.Text == "type" && Peek(1).Kind == TokenKind.Identifier && Peek(1).Text != "as";
                if (typeOnly) Advance();
                var importedToken = ExpectIdentifier();
                string imported = importedToken.Text;
                var localToken = importedToken;
                if (Current.Text == "as") {
                    Advance();
                    localToken = ExpectIdentifier();
                }

                stmt.Named.Add(new ImportSpecAst {
                    TypeOnly = typeOnly,
                    Imported = imported,
                    Local = localToken.Text,
                    Start = importedToken.Start,
                    End = localToken.End
                });

                if (!Match(",")) {
                    break;
                }
            }

            Expect("}");
        }

        var fromToken = ExpectIdentifier();
        if (fromToken.Text != "from") {
            throw new ScriptParseException("需要 \"from\"", fromToken.Start, fromToken.End);
        }

        if (Current.Kind != TokenKind.String) {
            var t = Current;
            throw new ScriptParseException("导入路径必须是字符串字面量", t.Start, t.End);
        }

        var module = Advance();
        stmt.Module = module.StringValue;
        int stmtEnd = module.End;
        if (Current.Text == ";") {
            stmtEnd = Advance().End;
        }

        stmt.End = stmtEnd;
        return stmt;
    }

    private VarDeclStmtAst ParseVarStatement()
    {
        var keyword = Advance();
        bool isConst = keyword.Text == "const";
        bool isLet = keyword.Text == "let";
        var stmt = new VarDeclStmtAst {
            Start = keyword.Start,
            IsConst = isConst,
            IsLet = isLet
        };

        while (true) {
            var decl = ParseVarDeclarator();
            stmt.Declarations.Add(decl);
            if (!Match(",")) {
                break;
            }
        }

        int end = stmt.Declarations.Count > 0 ? stmt.Declarations[^1].End : keyword.End;
        if (Current.Text == ";") {
            end = Advance().End;
        }

        stmt.End = end;
        return stmt;
    }

    private VarDeclaratorAst ParseVarDeclarator()
    {
        int start = Current.Start;
        var decl = new VarDeclaratorAst { Start = start };
        if (Current.Text == "{") {
            decl.ObjectPattern = ParseObjectPattern();
        } else if (Current.Text == "[") {
            int bracketStart = Current.Start;
            SkipBalanced("[", "]");
            decl.UnsupportedPattern = true;
            decl.PatternText = _source.Substring(bracketStart, _tokens[_pos - 1].End - bracketStart);
        } else if (Current.Kind == TokenKind.Identifier) {
            var id = Advance();
            decl.Name = new IdentAst { Name = id.Text, Start = id.Start, End = id.End };
        } else {
            var token = Current;
            throw new ScriptParseException($"需要变量名，实际为 \"{token.Text}\"", token.Start, token.End);
        }

        if (Current.Text == "!") {
            Advance();
        }

        if (Match(":")) {
            decl.Type = ParseTypeSyntax();
        }

        if (Match("=")) {
            decl.Initializer = ParseAssignmentExpression();
        }

        decl.End = decl.Initializer?.End ?? decl.Type?.End ?? CodeAfterPattern(decl, start);
        return decl;
    }

    private int CodeAfterPattern(VarDeclaratorAst decl, int start)
    {
        if (decl.Name is not null) {
            return decl.Name.End;
        }

        if (decl.ObjectPattern is not null) {
            return decl.ObjectPattern.End;
        }

        return _tokens[Math.Max(0, _pos - 1)].End;
    }

    private ObjectPatternAst ParseObjectPattern()
    {
        var open = Expect("{");
        var pattern = new ObjectPatternAst { Start = open.Start };
        while (!IsEof && Current.Text != "}") {
            if (Match(",")) {
                continue;
            }

            int propStart = Current.Start;
            if (Match("...")) {
                var restName = ExpectIdentifier();
                pattern.Properties.Add(new PatternPropAst {
                    Rest = true,
                    PropertyName = restName.Text,
                    LocalName = restName.Text,
                    PropertyStart = propStart,
                    PropertyEnd = restName.End,
                    Start = propStart,
                    End = restName.End
                });

                if (!Match(",")) {
                    break;
                }

                continue;
            }

            var keyToken = Current;
            if (keyToken.Kind != TokenKind.Identifier && keyToken.Kind != TokenKind.String) {
                var t = Current;
                throw new ScriptParseException("解构模式只支持标识符属性", t.Start, t.End);
            }

            Advance();
            string propName = keyToken.Kind == TokenKind.String ? keyToken.StringValue : keyToken.Text;
            string localName = propName;
            int propEnd = keyToken.End;
            var nested = false;
            if (Match(":")) {
                if (Current.Kind == TokenKind.Identifier) {
                    var localToken = Advance();
                    localName = localToken.Text;
                    propEnd = localToken.End;
                } else if (Current.Text == "{" || Current.Text == "[") {
                    nested = true;
                    if (Current.Text == "{") {
                        SkipBalanced("{", "}");
                    } else {
                        SkipBalanced("[", "]");
                    }

                    propEnd = _tokens[_pos - 1].End;
                } else {
                    var t = Current;
                    throw new ScriptParseException("需要解构绑定名", t.Start, t.End);
                }
            }

            if (Match("=")) {
                // 解构默认值不在支持范围内，跳过表达式但保留语法位置
                ParseAssignmentExpression();
            }

            pattern.Properties.Add(new PatternPropAst {
                PropertyName = propName,
                LocalName = localName,
                PropertyStart = keyToken.Start,
                PropertyEnd = propEnd,
                Nested = nested,
                Start = propStart,
                End = propEnd
            });

            if (!Match(",")) {
                break;
            }
        }

        var close = Expect("}");
        pattern.End = close.End;
        return pattern;
    }

    private FunctionDeclAst ParseFunctionDeclaration(bool isAsync, bool isVoidShorthand)
    {
        var startToken = isVoidShorthand ? Expect("void") : Expect("function");
        var fn = new FunctionDeclAst {
            Start = startToken.Start,
            Async = isAsync,
            VoidShorthand = isVoidShorthand
        };

        if (isVoidShorthand) {
            var nameToken = ExpectIdentifier();
            fn.Name = nameToken.Text;
            fn.NameNode = new IdentAst { Name = nameToken.Text, Start = nameToken.Start, End = nameToken.End };
        } else if (Current.Kind == TokenKind.Identifier) {
            var nameToken = Advance();
            fn.Name = nameToken.Text;
            fn.NameNode = new IdentAst { Name = nameToken.Text, Start = nameToken.Start, End = nameToken.End };
        }

        if (Current.Text == "<") {
            fn.Generic = true;
            SkipBalancedAngle();
        }

        Expect("(");
        fn.Params = ParseParamList();
        if (isVoidShorthand) {
            if (Current.Text == ":") {
                throw new ScriptParseException(
                    "TypeScript 语法错误：void 简写函数不能带返回类型注解",
                    Current.Start,
                    Current.End
                );
            }

            fn.ReturnType = new PrimitiveTypeSyntax {
                Keyword = "void",
                Start = fn.NameNode?.End ?? startToken.End,
                End = fn.NameNode?.End ?? startToken.End
            };
        } else if (Match(":")) {
            fn.ReturnType = ParseTypeSyntax();
        }

        if (Current.Text == "{") {
            fn.Body = ParseBlock();
        } else if (Current.Text == ";") {
            Advance();
        } else {
            var token = Current;
            throw new ScriptParseException(
                $"函数 \"{fn.Name}\" 缺少函数体",
                token.Start,
                token.End
            );
        }

        fn.End = fn.Body?.End ?? _tokens[Math.Max(0, _pos - 1)].End;
        return fn;
    }

    private void SkipBalancedAngle()
    {
        Expect("<");
        var depth = 1;
        while (!IsEof && depth > 0) {
            var t = Advance();
            if (t.Text == "<") {
                depth++;
            } else if (t.Text == ">") {
                depth--;
            } else if (t.Text == "=>") {
                // 箭头中的 > 已在词法层合并，按矛盾情况忽略
            }
        }

        if (depth > 0) {
            throw new ScriptParseException("缺少 \">\"", Current.Start, Current.End);
        }
    }

    private List<ParamAst> ParseParamList()
    {
        var list = new List<ParamAst>();
        if (Match(")")) {
            return list;
        }

        while (!IsEof) {
            list.Add(ParseParam());
            if (Match(",")) {
                if (Current.Text == ")") {
                    break;
                }

                continue;
            }

            break;
        }

        Expect(")");
        return list;
    }

    private ParamAst ParseParam()
    {
        int start = Current.Start;
        var param = new ParamAst { Start = start };
        if (Match("...")) {
            param.Rest = true;
        }

        if (Current.Kind == TokenKind.Identifier) {
            var id = Advance();
            param.Name = new IdentAst { Name = id.Text, Start = id.Start, End = id.End };
        } else if (Current.Text == "{" || Current.Text == "[") {
            int pStart = Current.Start;
            if (Current.Text == "{") {
                SkipBalanced("{", "}");
            } else {
                SkipBalanced("[", "]");
            }

            param.InvalidPattern = true;
            param.PatternText = _source.Substring(pStart, _tokens[_pos - 1].End - pStart);
        } else {
            var t = Current;
            throw new ScriptParseException($"需要参数名，实际为 \"{t.Text}\"", t.Start, t.End);
        }

        if (Match("?")) {
            // 可选参数沿用原有类型检查
        }

        if (Match(":")) {
            param.Type = ParseTypeSyntax();
        }

        if (Match("=")) {
            param.HasDefault = true;
            param.DefaultValue = ParseAssignmentExpression();
        }

        param.End = param.DefaultValue?.End ?? param.Type?.End ?? param.Name?.End ?? _tokens[Math.Max(0, _pos - 1)].End;
        return param;
    }

    private StmtAst ParseIf()
    {
        var start = Expect("if");
        Expect("(");
        var test = ParseExpression();
        Expect(")");
        var thenStmt = ParseStatement(false);
        StmtAst? elseStmt = null;
        if (Match("else")) {
            elseStmt = ParseStatement(false);
        }

        return new IfStmtAst {
            Start = start.Start,
            End = elseStmt?.End ?? thenStmt.End,
            Test = test,
            Then = thenStmt,
            Else = elseStmt
        };
    }

    private StmtAst ParseReturn()
    {
        var start = Expect("return");
        ExprAst? value = null;
        if (!IsEof && Current.Text != ";" && Current.Text != "}") {
            value = ParseExpression();
        }

        int end = value?.End ?? start.End;
        if (Current.Text == ";") {
            end = Advance().End;
        }

        return new ReturnStmtAst { Start = start.Start, End = end, Value = value };
    }

    private StmtAst ParseExpressionStatement()
    {
        var expr = ParseExpression();
        int end = expr.End;
        if (Current.Text == ";") {
            end = Advance().End;
        }

        return new ExprStmtAst { Start = expr.Start, End = end, Expression = expr };
    }

    private ExprAst ParseExpression()
    {
        return ParseAssignmentExpression();
    }

    private ExprAst ParseAssignmentExpression()
    {
        var left = ParseConditionalExpression();
        if (!IsEof && IsAssignmentOperator(Current.Text)) {
            var op = Advance();
            var right = ParseAssignmentExpression();
            return new BinaryExprAst {
                Start = left.Start,
                End = right.End,
                Op = op.Text,
                Left = left,
                Right = right
            };
        }

        return left;
    }

    private static bool IsAssignmentOperator(string text)
    {
        return text is "=" or "+=" or "-=" or "*=" or "/=" or "%=";
    }

    private ExprAst ParseConditionalExpression()
    {
        var test = ParseBinaryExpression(1);
        if (!IsEof && Current.Text == "?") {
            Advance();
            var whenTrue = ParseAssignmentExpression();
            Expect(":");
            var whenFalse = ParseAssignmentExpression();
            return new CondExprAst {
                Start = test.Start,
                End = whenFalse.End,
                Test = test,
                WhenTrue = whenTrue,
                WhenFalse = whenFalse
            };
        }

        return test;
    }

    private static int BinaryPrecedence(string op)
    {
        return op switch {
            "||" => 1,
            "&&" => 2,
            "|" => 3,
            "^" => 4,
            "&" => 5,
            "==" or "!=" or "===" or "!==" => 6,
            "<" or "<=" or ">" or ">=" => 7,
            "+" or "-" => 8,
            "*" or "/" or "%" => 9,
            _ => 0
        };
    }

    private ExprAst ParseBinaryExpression(int minPrecedence)
    {
        var left = ParseUnaryExpression();
        while (!IsEof && Current.Kind == TokenKind.Operator) {
            int precedence = BinaryPrecedence(Current.Text);
            if (precedence == 0 || precedence < minPrecedence) {
                break;
            }

            var op = Advance();
            var right = ParseBinaryExpression(precedence + 1);
            left = new BinaryExprAst {
                Start = left.Start,
                End = right.End,
                Op = op.Text,
                Left = left,
                Right = right
            };
        }

        return left;
    }

    private ExprAst ParseUnaryExpression()
    {
        if (IsEof) {
            throw new ScriptParseException("表达式为空", Current.Start, Current.End);
        }

        var token = Current;
        if (token.Text is "!" or "-" or "+" or "~") {
            Advance();
            var operand = ParseUnaryExpression();
            if (token.Text == "~") {
                return new UnsupportedExprAst {
                    Label = "PrefixUnaryExpression",
                    Detail = "~",
                    Start = token.Start,
                    End = operand.End
                };
            }

            return new UnaryExprAst {
                Start = token.Start,
                End = operand.End,
                Op = token.Text,
                Operand = operand,
                Prefix = true
            };
        }

        if (token.Text is "++" or "--") {
            Advance();
            var operand = ParseUnaryExpression();
            return new UnaryExprAst {
                Start = token.Start,
                End = operand.End,
                Op = token.Text,
                Operand = operand,
                Prefix = true
            };
        }

        if (token.Text == "new") {
            Advance();
            var inner = ParseUnaryExpression();
            return new UnsupportedExprAst {
                Label = "new",
                Detail = null,
                Start = token.Start,
                End = inner.End
            };
        }

        if (token.Text is "await" or "yield") {
            Advance();
            var inner = ParseUnaryExpression();
            return new UnsupportedExprAst {
                Label = token.Text == "await" ? "AwaitExpression" : "YieldExpression",
                Start = token.Start,
                End = inner.End
            };
        }

        if (token.Text is "typeof" or "delete" or "void") {
            Advance();
            var inner = ParseUnaryExpression();
            return new UnsupportedExprAst {
                Label = "PrefixUnaryExpression",
                Detail = token.Text,
                Start = token.Start,
                End = inner.End
            };
        }

        return ParsePostfixExpression();
    }

    private ExprAst ParsePostfixExpression()
    {
        var expr = ParsePrimaryExpression();
        while (!IsEof) {
            if (Current.Text == ".") {
                Advance();
                var property = ExpectIdentifier("需要属性名");
                expr = new MemberExprAst {
                    Start = expr.Start,
                    End = property.End,
                    Object = expr,
                    Property = property.Text,
                    PropertyNode = new IdentAst {
                        Name = property.Text,
                        Start = property.Start,
                        End = property.End
                    }
                };

                continue;
            }

            if (Current.Text == "[") {
                Advance();
                var index = ParseExpression();
                var close = Expect("]");
                expr = new IndexExprAst {
                    Start = expr.Start,
                    End = close.End,
                    Object = expr,
                    Index = index
                };

                continue;
            }

            if (Current.Text == "<" && expr is IdentExprAst && TryParseTypeArgumentsForCall(out var typeArgs)) {
                var call = ParseCallArguments(expr.Start, expr);
                call.TypeArgs = typeArgs;
                call.HasTypeArgs = true;
                expr = call;
                continue;
            }

            if (Current.Text == "(") {
                expr = ParseCallArguments(expr.Start, expr);
                continue;
            }

            if (Current.Text is "++" or "--") {
                var op = Advance();
                expr = new UnaryExprAst {
                    Start = expr.Start,
                    End = op.End,
                    Op = op.Text,
                    Operand = expr,
                    Prefix = false
                };

                continue;
            }

            if (Current.Text == "!" && Peek(1).Text != "=") {
                // TS 非空断言，忽略
                Advance();
                continue;
            }

            if (Current.Text == "as" && Peek(1).Kind == TokenKind.Identifier) {
                Advance();
                ParseTypeSyntax();
                // 旧实现忽略 as 断言，保留内层表达式的位置
                continue;
            }

            break;
        }

        return expr;
    }

    private CallExprAst ParseCallArguments(int start, ExprAst callee)
    {
        Expect("(");
        var call = new CallExprAst { Start = start, Callee = callee };
        if (Match(")")) {
            call.End = _tokens[_pos - 1].End;
            return call;
        }

        while (!IsEof) {
            if (Current.Text == "...") {
                var spreadToken = Advance();
                var inner = ParseAssignmentExpression();
                call.Args.Add(new SpreadExprAst {
                    Start = spreadToken.Start,
                    End = inner.End,
                    Inner = inner
                });
            } else {
                call.Args.Add(ParseAssignmentExpression());
            }

            if (Match(",")) {
                if (Current.Text == ")") {
                    break;
                }

                continue;
            }

            break;
        }

        var close = Expect(")");
        call.End = close.End;
        return call;
    }

    private bool TryParseTypeArgumentsForCall(out List<TypeSyntax> typeArgs)
    {
        typeArgs = new List<TypeSyntax>();
        int save = _pos;
        try {
            Expect("<");
            if (Current.Text == ">") {
                Advance();
            } else {
                while (!IsEof) {
                    typeArgs.Add(ParseTypeSyntax());
                    if (Match(",")) {
                        continue;
                    }

                    break;
                }

                Expect(">");
            }

            if (Current.Text != "(") {
                _pos = save;
                return false;
            }

            return true;
        } catch (ScriptParseException) {
            _pos = save;
            typeArgs.Clear();
            return false;
        }
    }

    private ExprAst ParsePrimaryExpression()
    {
        var token = Current;
        if (token.Kind == TokenKind.Number) {
            Advance();
            return new LiteralAst {
                Start = token.Start,
                End = token.End,
                Value = token.NumberValue,
                IsNumeric = true
            };
        }

        if (token.Kind == TokenKind.String) {
            Advance();
            return new LiteralAst {
                Start = token.Start,
                End = token.End,
                Value = token.StringValue,
                IsStringLiteral = true
            };
        }

        if (token.Kind == TokenKind.TemplateString) {
            Advance();
            if (!token.TemplateHasSubstitution) {
                return new LiteralAst {
                    Start = token.Start,
                    End = token.End,
                    Value = token.StringValue,
                    IsStringLiteral = true
                };
            }

            return new UnsupportedExprAst {
                Start = token.Start,
                End = token.End,
                Label = "TemplateExpression",
                Detail = "模板字符串"
            };
        }

        if (token.Text == "(") {
            if (LooksLikeArrowFunction()) {
                return ParseArrowFunction(token.Start);
            }

            Advance();
            var inner = ParseExpression();
            var close = Expect(")");
            // 旧实现使用内层表达式的定位，这里保持内层位置
            _ = close;
            return inner;
        }

        if (token.Text == "[") {
            return ParseArrayLiteral();
        }

        if (token.Text == "{") {
            return ParseObjectLiteral();
        }

        if (token.Kind == TokenKind.Identifier) {
            if (token.Text == "true" || token.Text == "false") {
                Advance();
                return new LiteralAst {
                    Start = token.Start,
                    End = token.End,
                    Value = token.Text == "true"
                };
            }

            if (token.Text == "null") {
                Advance();
                return new LiteralAst {
                    Start = token.Start,
                    End = token.End,
                    Value = null
                };
            }

            if (token.Text == "function") {
                return ParseFunctionExpression(false);
            }

            if (token.Text == "async" && Peek(1).Text == "function") {
                Advance();
                return ParseFunctionExpression(true);
            }

            if (Peek(1).Text == "=>") {
                var paramToken = Advance();
                Expect("=>");
                return FinishArrowFunction(
                    token.Start,
                    new List<ArrowParamAst> {
                        new() {
                            Name = paramToken.Text,
                            Start = paramToken.Start,
                            End = paramToken.End
                        }
                    }
                );
            }

            Advance();
            return new IdentExprAst {
                Start = token.Start,
                End = token.End,
                Name = token.Text
            };
        }

        if (token.Text == "this") {
            Advance();
            return new UnsupportedExprAst {
                Start = token.Start,
                End = token.End,
                Label = "ThisKeyword"
            };
        }

        throw new ScriptParseException(
            $"意外的标记 \"{(IsEof ? "文件结尾" : token.Text)}\"",
            token.Start,
            Math.Max(token.End, token.Start + 1)
        );
    }

    private bool LooksLikeArrowFunction()
    {
        if (Current.Text != "(") {
            return false;
        }

        var depth = 0;
        int i = _pos;
        while (i < _tokens.Count) {
            var t = _tokens[i];
            if (t.Text == "(") {
                depth++;
            } else if (t.Text == ")") {
                depth--;
                if (depth == 0) {
                    return i + 1 < _tokens.Count && _tokens[i + 1].Text == "=>";
                }
            }

            i++;
        }

        return false;
    }

    private ExprAst ParseArrowFunction(int start)
    {
        Expect("(");
        var parameters = new List<ArrowParamAst>();
        if (!Match(")")) {
            while (!IsEof) {
                var param = new ArrowParamAst { Start = Current.Start };
                if (Match("...")) {
                    param.Rest = true;
                }

                var nameToken = ExpectIdentifier();
                param.Name = nameToken.Text;
                if (Match("?")) { }

                if (Match(":")) {
                    param.Type = ParseTypeSyntax();
                }

                if (Match("=")) {
                    param.HasDefault = true;
                    ParseAssignmentExpression();
                }

                param.End = _tokens[Math.Max(0, _pos - 1)].End;
                parameters.Add(param);
                if (Match(",")) {
                    if (Current.Text == ")") {
                        break;
                    }

                    continue;
                }

                break;
            }

            Expect(")");
        }

        Expect("=>");
        return FinishArrowFunction(start, parameters);
    }

    private ArrowExprAst FinishArrowFunction(int start, List<ArrowParamAst> parameters)
    {
        var arrow = new ArrowExprAst { Start = start, Params = parameters };
        if (Current.Text == "{") {
            arrow.BlockBody = ParseBlock();
            arrow.End = arrow.BlockBody.End;
        } else {
            arrow.ExprBody = ParseAssignmentExpression();
            arrow.End = arrow.ExprBody.End;
        }

        return arrow;
    }

    private ExprAst ParseFunctionExpression(bool isAsync)
    {
        var startToken = Expect("function");
        if (Current.Kind == TokenKind.Identifier) {
            Advance(); // 函数表达式名称
        }

        if (Current.Text == "<") {
            SkipBalancedAngle();
        }

        Expect("(");
        var paramList = ParseParamList();
        if (Match(":")) {
            ParseTypeSyntax();
        }

        var arrow = new ArrowExprAst {
            Start = startToken.Start,
            IsFunctionExpression = true
        };

        foreach (var p in paramList) {
            arrow.Params.Add(new ArrowParamAst {
                Name = p.Name?.Name ?? "",
                Type = p.Type,
                Rest = p.Rest,
                HasDefault = p.HasDefault,
                Start = p.Start,
                End = p.End
            });
        }

        var body = ParseBlock();
        arrow.BlockBody = body;
        arrow.End = body.End;
        _ = isAsync;
        return arrow;
    }

    private ExprAst ParseArrayLiteral()
    {
        var start = Expect("[");
        var array = new ArrayExprAst { Start = start.Start };
        if (Match("]")) {
            array.End = _tokens[_pos - 1].End;
            return array;
        }

        while (!IsEof) {
            if (Current.Text == "...") {
                var spreadToken = Advance();
                var inner = ParseAssignmentExpression();
                array.Items.Add(new SpreadExprAst {
                    Start = spreadToken.Start,
                    End = inner.End,
                    Inner = inner
                });
            } else {
                array.Items.Add(ParseAssignmentExpression());
            }

            if (Match(",")) {
                if (Current.Text == "]") {
                    break;
                }

                continue;
            }

            break;
        }

        var close = Expect("]");
        array.End = close.End;
        return array;
    }

    private ExprAst ParseObjectLiteral()
    {
        var start = Expect("{");
        var obj = new ObjectExprAst { Start = start.Start };
        while (!IsEof && Current.Text != "}") {
            if (Match(",")) {
                continue;
            }

            int propStart = Current.Start;
            if (Current.Text == "...") {
                Advance();
                var value = ParseAssignmentExpression();
                obj.Properties.Add(new ObjectSpreadPropAst {
                    Start = propStart,
                    End = value.End,
                    Expression = value
                });

                if (!Match(",")) {
                    break;
                }

                continue;
            }

            if (Current.Kind != TokenKind.Identifier && Current.Kind != TokenKind.String &&
                Current.Kind != TokenKind.Number) {
                var t = Current;
                throw new ScriptParseException($"对象字段名不支持 \"{t.Text}\"", t.Start, t.End);
            }

            var keyToken = Advance();
            string key = keyToken.Kind == TokenKind.Identifier ? keyToken.Text : keyToken.StringValue;
            if (keyToken.Kind == TokenKind.Number) {
                key = keyToken.Raw;
            }

            if (Current.Text == "(") {
                // 方法声明不在支持范围：跳过参数与函数体，生成占位节点
                SkipBalanced("(", ")");
                if (Match(":")) {
                    ParseTypeSyntax();
                }

                if (Current.Text == "{") {
                    ParseBlock();
                }

                obj.Properties.Add(new ObjectKeyValuePropAst {
                    Start = propStart,
                    End = _tokens[Math.Max(0, _pos - 1)].End,
                    Key = key,
                    KeyStart = keyToken.Start,
                    KeyEnd = keyToken.End,
                    Value = new UnsupportedExprAst {
                        Start = propStart,
                        End = _tokens[Math.Max(0, _pos - 1)].End,
                        Label = "ObjectMethod"
                    }
                });

                if (!Match(",")) {
                    break;
                }

                continue;
            }

            if (Match(":")) {
                var value = ParseAssignmentExpression();
                obj.Properties.Add(new ObjectKeyValuePropAst {
                    Start = propStart,
                    End = value.End,
                    Key = key,
                    KeyStart = keyToken.Start,
                    KeyEnd = keyToken.End,
                    Value = value
                });
            } else {
                if (keyToken.Kind != TokenKind.Identifier) {
                    throw new ScriptParseException("对象简写属性必须是标识符", keyToken.Start, keyToken.End);
                }

                obj.Properties.Add(new ObjectKeyValuePropAst {
                    Start = propStart,
                    End = keyToken.End,
                    Key = key,
                    KeyStart = keyToken.Start,
                    KeyEnd = keyToken.End,
                    Shorthand = true,
                    Value = new IdentExprAst {
                        Start = keyToken.Start,
                        End = keyToken.End,
                        Name = key
                    }
                });
            }

            if (!Match(",")) {
                break;
            }
        }

        var close = Expect("}");
        obj.End = close.End;
        return obj;
    }

    // ---- 类型解析 ----

    public TypeSyntax ParseTypeSyntax()
    {
        return ParseUnionType();
    }

    private TypeSyntax ParseUnionType()
    {
        if (Current.Text == "|") {
            Advance();
        }

        var first = ParsePostfixType();
        if (Current.Text != "|") {
            return first;
        }

        var union = new UnionTypeSyntax { Start = first.Start };
        union.Types.Add(first);
        while (Match("|")) {
            union.Types.Add(ParsePostfixType());
        }

        union.End = union.Types[^1].End;
        return union;
    }

    private TypeSyntax ParsePostfixType()
    {
        var primary = ParsePrimaryType();
        while (Current.Text == "[" && Peek(1).Text == "]") {
            Advance();
            var close = Advance();
            primary = new ArrayTypeSyntax {
                Start = primary.Start,
                End = close.End,
                Element = primary
            };
        }

        return primary;
    }

    private TypeSyntax ParsePrimaryType()
    {
        var token = Current;
        if (token.Text == "(") {
            Advance();
            if (Current.Text == ")") {
                Advance();
                if (Match("=>")) {
                    ParseTypeSyntax();
                    return new UnsupportedTypeSyntax {
                        Start = token.Start,
                        End = _tokens[_pos - 1].End,
                        Label = "FunctionType"
                    };
                }

                throw new ScriptParseException("需要类型", token.Start, token.End);
            }

            var inner = ParseTypeSyntax();
            var close = Expect(")");
            if (Match("=>")) {
                ParseTypeSyntax();
                return new UnsupportedTypeSyntax {
                    Start = token.Start,
                    End = _tokens[_pos - 1].End,
                    Label = "FunctionType"
                };
            }

            return new ParenthesizedTypeSyntax {
                Start = token.Start,
                End = close.End,
                Inner = inner
            };
        }

        if (token.Text == "{") {
            return ParseObjectType();
        }

        if (token.Text == "[") {
            return ParseTupleType();
        }

        if (token.Kind == TokenKind.String) {
            Advance();
            return new LiteralTypeSyntax {
                Start = token.Start,
                End = token.End,
                LiteralKind = "string",
                Value = token.StringValue
            };
        }

        if (token.Kind == TokenKind.Number) {
            Advance();
            return new LiteralTypeSyntax {
                Start = token.Start,
                End = token.End,
                LiteralKind = "number",
                Value = token.NumberValue
            };
        }

        if (token.Text == "-" && Peek(1).Kind == TokenKind.Number) {
            Advance();
            var num = Advance();
            return new LiteralTypeSyntax {
                Start = token.Start,
                End = num.End,
                LiteralKind = "number",
                Value = -num.NumberValue
            };
        }

        if (token.Kind == TokenKind.Identifier) {
            Advance();
            if (token.Text is "true" or "false") {
                return new LiteralTypeSyntax {
                    Start = token.Start,
                    End = token.End,
                    LiteralKind = "boolean",
                    Value = token.Text == "true"
                };
            }

            if (token.Text is "number" or "string" or "boolean" or "void" or "any"
                or "unknown" or "null" or "undefined") {
                return new PrimitiveTypeSyntax {
                    Start = token.Start,
                    End = token.End,
                    Keyword = token.Text
                };
            }

            int end = token.End;
            if (Current.Text == "<") {
                SkipBalancedAngle();
                end = _tokens[_pos - 1].End;
            }

            return new TypeRefSyntax {
                Start = token.Start,
                End = end,
                Name = token.Text
            };
        }

        throw new ScriptParseException(
            $"需要类型，实际为 \"{(IsEof ? "文件结尾" : token.Text)}\"",
            token.Start,
            Math.Max(token.End, token.Start + 1)
        );
    }

    private TypeSyntax ParseObjectType()
    {
        var open = Expect("{");
        var obj = new ObjectTypeSyntax { Start = open.Start };
        while (!IsEof && Current.Text != "}") {
            if (Match(";") || Match(",")) {
                continue;
            }

            int memberStart = Current.Start;
            if (Current.Text == "readonly") {
                Advance();
            }

            if (Current.Text == "[") {
                SkipBalanced("[", "]");
                Expect(":");
                var indexType = ParseTypeSyntax();
                obj.Members.Add(new PropertySignatureAst {
                    Start = memberStart,
                    End = indexType.End,
                    Name = "",
                    Type = indexType,
                    IsIndex = true
                });

                Match(";");
                Match(",");
                continue;
            }

            if (Current.Kind != TokenKind.Identifier && Current.Kind != TokenKind.String &&
                Current.Kind != TokenKind.Number) {
                var t = Current;
                throw new ScriptParseException($"对象类型成员不支持 \"{t.Text}\"", t.Start, t.End);
            }

            var keyToken = Advance();
            string key = keyToken.Kind == TokenKind.String ? keyToken.StringValue : keyToken.Text;
            bool optional = Match("?");
            if (Current.Text == "(") {
                SkipBalanced("(", ")");
                if (Match(":")) {
                    ParseTypeSyntax();
                }

                obj.Members.Add(new PropertySignatureAst {
                    Start = memberStart,
                    End = _tokens[Math.Max(0, _pos - 1)].End,
                    Name = key,
                    Optional = optional,
                    IsMethod = true
                });
            } else {
                TypeSyntax? type = null;
                if (Match(":")) {
                    type = ParseTypeSyntax();
                }

                obj.Members.Add(new PropertySignatureAst {
                    Start = memberStart,
                    End = type?.End ?? keyToken.End,
                    Name = key,
                    Optional = optional,
                    Type = type
                });
            }

            Match(";");
            Match(",");
        }

        var close = Expect("}");
        obj.End = close.End;
        return obj;
    }

    private TypeSyntax ParseTupleType()
    {
        var open = Expect("[");
        var tuple = new TupleTypeSyntax { Start = open.Start };
        if (Match("]")) {
            tuple.End = _tokens[_pos - 1].End;
            return tuple;
        }

        while (!IsEof) {
            if (Match("...")) {
                // 剩余元素按普通元素类型解析
            }

            if (Current.Kind == TokenKind.Identifier && Peek(1).Text == ":") {
                Advance();
                Advance();
            }

            tuple.Elements.Add(ParseTypeSyntax());
            if (Match(",")) {
                if (Current.Text == "]") {
                    break;
                }

                continue;
            }

            break;
        }

        var close = Expect("]");
        tuple.End = close.End;
        return tuple;
    }
}
