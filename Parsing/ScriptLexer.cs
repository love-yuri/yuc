using System.Globalization;
using System.Text;

namespace Yuc.Parsing;

public enum TokenKind {
    Identifier,
    Number,
    String,
    TemplateString,
    Operator,
    Eof
}

public sealed class Token {
    public int End;
    public TokenKind Kind;
    public double NumberValue;
    public string Raw = "";
    public int Start;
    public string StringValue = "";
    public bool TemplateHasSubstitution;
    public string Text = "";

    public bool Is(string text)
    {
        return Text == text;
    }
}

/// <summary>脚本子集的词法分析器。</summary>
public sealed class ScriptLexer {
    private static readonly string[] MultiOperators = [
        "===", "!==", "...", "=>", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=",
        "==", "!=", "<=", ">=", "**"
    ];

    private static readonly HashSet<char> SingleOperators = new(
        "{}()[];,:?!+-*/%<>=&|.~^".ToCharArray()
    );

    private readonly string _source;
    private readonly List<Token> _tokens = new();
    private int _pos;

    private ScriptLexer(string source)
    {
        _source = source;
    }

    public static List<Token> Tokenize(string source)
    {
        var lexer = new ScriptLexer(source);
        lexer.Run();
        return lexer._tokens;
    }

    private void Run()
    {
        int len = _source.Length;
        while (true) {
            SkipTrivia();
            if (_pos >= len) {
                _tokens.Add(new Token { Kind = TokenKind.Eof, Start = _pos, End = _pos, Text = "" });
                return;
            }

            char ch = _source[_pos];
            if (IsIdentStart(ch)) {
                LexIdentifier();
            } else if (char.IsAsciiDigit(ch) || (ch == '.' && _pos + 1 < len && char.IsAsciiDigit(_source[_pos + 1]))) {
                LexNumber();
            } else if (ch == '"' || ch == '\'') {
                LexString(ch);
            } else if (ch == '`') {
                LexTemplate();
            } else {
                LexOperator();
            }
        }
    }

    private void SkipTrivia()
    {
        int len = _source.Length;
        while (_pos < len) {
            char ch = _source[_pos];
            if (char.IsWhiteSpace(ch)) {
                _pos++;
                continue;
            }

            if (ch == '/' && _pos + 1 < len && _source[_pos + 1] == '/') {
                _pos += 2;
                while (_pos < len && _source[_pos] != '\n') {
                    _pos++;
                }

                continue;
            }

            if (ch == '/' && _pos + 1 < len && _source[_pos + 1] == '*') {
                int end = _source.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                if (end < 0) {
                    throw new ScriptParseException("块注释没有结束", _pos, len);
                }

                _pos = end + 2;
                continue;
            }

            break;
        }
    }

    private void LexIdentifier()
    {
        int start = _pos;
        _pos++;
        while (_pos < _source.Length && IsIdentPart(_source[_pos])) {
            _pos++;
        }

        string text = _source.Substring(start, _pos - start);
        _tokens.Add(new Token {
            Kind = TokenKind.Identifier,
            Text = text,
            Raw = text,
            Start = start,
            End = _pos
        });
    }

    private void LexNumber()
    {
        int start = _pos;
        int len = _source.Length;
        if (_source[_pos] == '0' && _pos + 1 < len && (_source[_pos + 1] == 'x' || _source[_pos + 1] == 'X')) {
            _pos += 2;
            int hexStart = _pos;
            while (_pos < len && Uri.IsHexDigit(_source[_pos])) {
                _pos++;
            }

            string hex = _source.Substring(hexStart, _pos - hexStart);
            if (hex.Length == 0) {
                throw new ScriptParseException("无效的数字字面量", start, _pos);
            }

            var value = Convert.ToInt64(hex, 16);
            _tokens.Add(new Token {
                Kind = TokenKind.Number,
                Text = _source.Substring(start, _pos - start),
                Raw = _source.Substring(start, _pos - start),
                NumberValue = value,
                Start = start,
                End = _pos
            });

            return;
        }

        while (_pos < len && char.IsAsciiDigit(_source[_pos])) {
            _pos++;
        }

        if (_pos < len && _source[_pos] == '.') {
            _pos++;
            while (_pos < len && char.IsAsciiDigit(_source[_pos])) {
                _pos++;
            }
        }

        if (_pos < len && (_source[_pos] == 'e' || _source[_pos] == 'E')) {
            int save = _pos;
            _pos++;
            if (_pos < len && (_source[_pos] == '+' || _source[_pos] == '-')) {
                _pos++;
            }

            int digits = _pos;
            while (_pos < len && char.IsAsciiDigit(_source[_pos])) {
                _pos++;
            }

            if (_pos == digits) {
                _pos = save;
            }
        }

        string raw = _source.Substring(start, _pos - start);
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) {
            throw new ScriptParseException($"无效的数字字面量 \"{raw}\"", start, _pos);
        }

        _tokens.Add(new Token {
            Kind = TokenKind.Number,
            Text = raw,
            Raw = raw,
            NumberValue = number,
            Start = start,
            End = _pos
        });
    }

    private void LexString(char quote)
    {
        int start = _pos;
        _pos++;
        var sb = new StringBuilder();
        int len = _source.Length;
        while (_pos < len) {
            char ch = _source[_pos];
            if (ch == quote) {
                _pos++;
                string raw = _source[start.._pos];
                _tokens.Add(new Token {
                    Kind = TokenKind.String,
                    Text = raw,
                    StringValue = sb.ToString(),
                    Raw = raw,
                    Start = start,
                    End = _pos
                });

                return;
            }

            if (ch == '\n' || ch == '\r') {
                throw new ScriptParseException("字符串字面量没有结束", start, _pos);
            }

            if (ch == '\\') {
                _pos++;
                DecodeEscape(sb, start);
                continue;
            }

            sb.Append(ch);
            _pos++;
        }

        throw new ScriptParseException("字符串字面量没有结束", start, len);
    }

    private void LexTemplate()
    {
        int start = _pos;
        _pos++;
        var sb = new StringBuilder();
        var hasSubstitution = false;
        int len = _source.Length;
        while (_pos < len) {
            char ch = _source[_pos];
            if (ch == '`') {
                _pos++;
                string raw = _source[start.._pos];
                var content = sb.ToString();
                _tokens.Add(new Token {
                    Kind = TokenKind.TemplateString,
                    Text = raw,
                    StringValue = content,
                    Raw = raw,
                    TemplateHasSubstitution = hasSubstitution,
                    Start = start,
                    End = _pos
                });

                return;
            }

            if (ch == '\\') {
                _pos++;
                DecodeEscape(sb, start);
                continue;
            }

            if (ch == '$' && _pos + 1 < len && _source[_pos + 1] == '{') {
                hasSubstitution = true;
                // 跳过 ${...} 的平衡括号，只需保留整体原始范围
                _pos += 2;
                var depth = 1;
                var quote = '\0';
                while (_pos < len && depth > 0) {
                    char c = _source[_pos];
                    if (quote != '\0') {
                        if (c == '\\') {
                            _pos += 2;
                            continue;
                        }

                        if (c == quote) {
                            quote = '\0';
                        }

                        _pos++;
                        continue;
                    }

                    if (c == '"' || c == '\'' || c == '`') {
                        quote = c;
                    } else if (c == '{') {
                        depth++;
                    } else if (c == '}') {
                        depth--;
                    }

                    _pos++;
                }

                continue;
            }

            sb.Append(ch);
            _pos++;
        }

        throw new ScriptParseException("模板字符串没有结束", start, len);
    }

    private void DecodeEscape(StringBuilder sb, int literalStart)
    {
        if (_pos >= _source.Length) {
            throw new ScriptParseException("字符串转义没有结束", literalStart, _pos);
        }

        char esc = _source[_pos++];
        switch (esc) {
            case 'n': sb.Append('\n'); break;
            case 'r': sb.Append('\r'); break;
            case 't': sb.Append('\t'); break;
            case 'b': sb.Append('\b'); break;
            case 'f': sb.Append('\f'); break;
            case 'v': sb.Append('\v'); break;
            case '0': sb.Append('\0'); break;
            case '\\': sb.Append('\\'); break;
            case '\'': sb.Append('\''); break;
            case '"': sb.Append('"'); break;
            case '`': sb.Append('`'); break;
            case '\n': break;
            case 'x':
                if (_pos + 2 <= _source.Length &&
                    int.TryParse(_source.AsSpan(_pos, 2), NumberStyles.HexNumber, null, out int hex)) {
                    sb.Append((char)hex);
                    _pos += 2;
                } else {
                    throw new ScriptParseException("无效的十六进制转义", literalStart, _pos);
                }

            break;
            case 'u':
                if (_pos < _source.Length && _source[_pos] == '{') {
                    int close = _source.IndexOf('}', _pos + 1);
                    if (close < 0) {
                        throw new ScriptParseException("无效的 Unicode 转义", literalStart, _pos);
                    }

                    if (int.TryParse(_source.AsSpan(_pos + 1, close - _pos - 1), NumberStyles.HexNumber, null,
                            out int code)) {
                        sb.Append(char.ConvertFromUtf32(Math.Clamp(code, 0, 0x10FFFF)));
                    }

                    _pos = close + 1;
                } else if (_pos + 4 <= _source.Length &&
                           int.TryParse(_source.AsSpan(_pos, 4), NumberStyles.HexNumber, null, out int code2)) {
                    sb.Append((char)code2);
                    _pos += 4;
                } else {
                    throw new ScriptParseException("无效的 Unicode 转义", literalStart, _pos);
                }

            break;
            default:
                sb.Append(esc);
            break;
        }
    }

    private void LexOperator()
    {
        int start = _pos;
        foreach (string op in MultiOperators) {
            if (_pos + op.Length <= _source.Length &&
                string.CompareOrdinal(_source, _pos, op, 0, op.Length) == 0) {
                _pos += op.Length;
                _tokens.Add(new Token {
                    Kind = TokenKind.Operator,
                    Text = op,
                    Raw = op,
                    Start = start,
                    End = _pos
                });

                return;
            }
        }

        char ch = _source[_pos];
        if (SingleOperators.Contains(ch)) {
            _pos++;
            var text = ch.ToString();
            _tokens.Add(new Token {
                Kind = TokenKind.Operator,
                Text = text,
                Raw = text,
                Start = start,
                End = _pos
            });

            return;
        }

        throw new ScriptParseException($"无法识别的字符 \"{ch}\"", start, start + 1);
    }

    private static bool IsIdentStart(char ch)
    {
        return char.IsLetter(ch) || ch == '_' || ch == '$';
    }

    private static bool IsIdentPart(char ch)
    {
        return char.IsLetterOrDigit(ch) || ch == '_' || ch == '$';
    }
}
