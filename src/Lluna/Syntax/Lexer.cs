#nullable enable

using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Text;

namespace Lluna.Syntax
{
    /// <summary>
    /// Lua 5.5 lexer (llex.c rules) plus the Lluna symbols <c>! ? @</c>. Works on UTF-8 bytes; bytes ≥ 0x80 are only
    /// valid inside strings and comments, as in Lua with the C locale. Comments are kept apart for directives.
    /// </summary>
    public sealed class Lexer
    {
        private readonly SourceText _source;
        private readonly DiagnosticBag _diagnostics;
        private readonly List<Comment> _comments = new List<Comment>();
        private int _pos;
        private bool _lineBreakSeen;
        private bool _started;

        private readonly bool _compound;

        /// <summary>Open interpolated strings: for each, the depth of '{' inside its current embedded expression.</summary>
        private readonly List<int> _templates = new List<int>();

        /// <summary>A lexer; <paramref name="compound"/> lexes the Lluna compound assignment tokens (<c>+=</c>…), off for plain Lua.</summary>
        public Lexer(SourceText source, DiagnosticBag diagnostics, bool compound = false)
        {
            _source = source;
            _diagnostics = diagnostics;
            _compound = compound;
        }

        public IReadOnlyList<Comment> Comments => _comments;

        /// <summary>Lexes the whole source. The last token is always <see cref="TokenKind.EndOfFile"/>.</summary>
        public static List<Token> Tokenize(SourceText source, DiagnosticBag diagnostics, out IReadOnlyList<Comment> comments,
            bool compound = false)
        {
            var lexer = new Lexer(source, diagnostics, compound);
            var tokens = new List<Token>();
            Token token;
            do
            {
                token = lexer.Next();
                tokens.Add(token);
            } while (token.Kind != TokenKind.EndOfFile);
            comments = lexer.Comments;
            return tokens;
        }

        private int Peek(int offset = 0)
        {
            int i = _pos + offset;
            return i < _source.Length ? _source[i] : -1;
        }

        private static bool IsDigit(int c) => c >= '0' && c <= '9';

        private static bool IsHexDigit(int c) => IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        private static bool IsAlpha(int c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';

        private static bool IsAlnum(int c) => IsAlpha(c) || IsDigit(c);

        private static bool IsNewline(int c) => c == '\n' || c == '\r';

        private static bool IsSpace(int c) => c == ' ' || c == '\t' || c == '\v' || c == '\f' || IsNewline(c);

        /// <summary>Skips one line break (<c>\n</c>, <c>\r</c>, <c>\r\n</c> or <c>\n\r</c>).</summary>
        private void SkipNewline()
        {
            int first = Peek();
            _pos++;
            int second = Peek();
            if (IsNewline(second) && second != first)
                _pos++;
            _lineBreakSeen = true;
        }

        public Token Next()
        {
            if (!_started)
            {
                _started = true;
                if (Peek() == 0xEF && Peek(1) == 0xBB && Peek(2) == 0xBF)
                    _pos = 3; // UTF-8 BOM, skipped by luaL_loadfile
                if (Peek() == '#')
                {
                    int start = _pos;
                    while (_pos < _source.Length && !IsNewline(Peek())) _pos++;
                    _comments.Add(new Comment(CommentKind.Shebang, TextSpan.FromBounds(start, _pos)));
                }
            }

            while (true)
            {
                int c = Peek();
                if (c < 0)
                    return Make(TokenKind.EndOfFile, _pos, _pos);

                if (IsNewline(c))
                {
                    SkipNewline();
                    continue;
                }
                if (IsSpace(c))
                {
                    _pos++;
                    continue;
                }
                if (c == '-' && Peek(1) == '-')
                {
                    LexComment();
                    continue;
                }
                break;
            }

            int s = _pos;
            int ch = Peek();

            if (IsAlpha(ch))
            {
                while (IsAlnum(Peek())) _pos++;
                return Make(KeywordOrName(s, _pos), s, _pos);
            }

            if (IsDigit(ch) || (ch == '.' && IsDigit(Peek(1))))
                return LexNumber(s);

            switch (ch)
            {
                case '"':
                case '\'':
                    return LexShortString(s, ch);
                case '[':
                {
                    int level = LongBracketLevel();
                    if (level >= 0)
                    {
                        LexLongBracket(s, level, isComment: false);
                        return Make(TokenKind.String, s, _pos);
                    }
                    if (level == -2)
                    {
                        // '[=' without a second '[': Lua reports "invalid long string delimiter".
                        _pos++;
                        while (Peek() == '=') _pos++;
                        _diagnostics.Error(1003, TextSpan.FromBounds(s, _pos), "Unfinished long string or comment.");
                        return Make(TokenKind.BadToken, s, _pos);
                    }
                    return Single(TokenKind.OpenBracket);
                }
                case '=':
                    if (Peek(1) == '=') return Double(TokenKind.EqualEqual);
                    return _compound && Peek(1) == '>' ? Double(TokenKind.Arrow) : Single(TokenKind.Equal);
                case '`' when _compound:
                    return LexTemplate(s, opening: true);
                case '<':
                    if (Peek(1) == '=') return Double(TokenKind.LessEqual);
                    if (Peek(1) == '<') return Double(TokenKind.LessLess);
                    return Single(TokenKind.Less);
                case '>':
                    if (Peek(1) == '=') return Double(TokenKind.GreaterEqual);
                    if (Peek(1) == '>') return Double(TokenKind.GreaterGreater);
                    return Single(TokenKind.Greater);
                case '/':
                    if (Peek(1) == '/') return _compound && Peek(2) == '=' ? Triple(TokenKind.SlashSlashEqual) : Double(TokenKind.SlashSlash);
                    return Compound(TokenKind.Slash, TokenKind.SlashEqual);
                case '~': return Peek(1) == '=' ? Double(TokenKind.TildeEqual) : Single(TokenKind.Tilde);
                case ':': return Peek(1) == ':' ? Double(TokenKind.ColonColon) : Single(TokenKind.Colon);
                case '.':
                    if (Peek(1) == '.')
                    {
                        if (Peek(2) == '.') return Triple(TokenKind.DotDotDot);
                        return _compound && Peek(2) == '=' ? Triple(TokenKind.DotDotEqual) : Double(TokenKind.DotDot);
                    }
                    return Single(TokenKind.Dot);
                case '+': return Compound(TokenKind.Plus, TokenKind.PlusEqual);
                case '-': return Compound(TokenKind.Minus, TokenKind.MinusEqual);
                case '*': return Compound(TokenKind.Star, TokenKind.StarEqual);
                case '%': return Compound(TokenKind.Percent, TokenKind.PercentEqual);
                case '^': return Compound(TokenKind.Caret, TokenKind.CaretEqual);
                case '#': return Single(TokenKind.Hash);
                case '&': return Single(TokenKind.Ampersand);
                case '|': return Single(TokenKind.Pipe);
                case '(': return Single(TokenKind.OpenParen);
                case ')': return Single(TokenKind.CloseParen);
                case '{':
                    if (_templates.Count > 0) _templates[_templates.Count - 1]++;
                    return Single(TokenKind.OpenBrace);
                case '}':
                    if (_templates.Count > 0)
                    {
                        if (_templates[_templates.Count - 1] == 0) return LexTemplate(s, opening: false);
                        _templates[_templates.Count - 1]--;
                    }
                    return Single(TokenKind.CloseBrace);
                case ']': return Single(TokenKind.CloseBracket);
                case ';': return Single(TokenKind.Semicolon);
                case ',': return Single(TokenKind.Comma);
                case '!': return Single(TokenKind.Bang);
                case '?': return _compound && Peek(1) == '?' ? Double(TokenKind.QuestionQuestion) : Single(TokenKind.Question);
                case '@': return Single(TokenKind.At);
            }

            // Unknown byte: skip a whole UTF-8 sequence so one character gives one diagnostic.
            _pos++;
            if (ch >= 0xC0)
                while (_pos < _source.Length && (Peek() & 0xC0) == 0x80) _pos++;
            var bad = TextSpan.FromBounds(s, _pos);
            _diagnostics.Error(1001, bad, "Unexpected character '" + _source.ToString(bad) + "'.");
            return Make(TokenKind.BadToken, s, _pos);
        }

        private Token Compound(TokenKind single, TokenKind compound) =>
            _compound && Peek(1) == '=' && Peek(2) != '=' ? Double(compound) : Single(single);

        private Token Make(TokenKind kind, int start, int end)
        {
            var token = new Token(kind, TextSpan.FromBounds(start, end), _lineBreakSeen);
            _lineBreakSeen = false;
            return token;
        }

        private Token Single(TokenKind kind)
        {
            _pos += 1;
            return Make(kind, _pos - 1, _pos);
        }

        private Token Double(TokenKind kind)
        {
            _pos += 2;
            return Make(kind, _pos - 2, _pos);
        }

        private Token Triple(TokenKind kind)
        {
            _pos += 3;
            return Make(kind, _pos - 3, _pos);
        }

        private TokenKind KeywordOrName(int start, int end)
        {
            var w = _source.Slice(TextSpan.FromBounds(start, end));
            switch (w.Length)
            {
                case 2:
                    if (Is(w, "do")) return TokenKind.Do;
                    if (Is(w, "if")) return TokenKind.If;
                    if (Is(w, "in")) return TokenKind.In;
                    if (Is(w, "or")) return TokenKind.Or;
                    break;
                case 3:
                    if (Is(w, "and")) return TokenKind.And;
                    if (Is(w, "end")) return TokenKind.End;
                    if (Is(w, "for")) return TokenKind.For;
                    if (Is(w, "nil")) return TokenKind.Nil;
                    if (Is(w, "not")) return TokenKind.Not;
                    break;
                case 4:
                    if (Is(w, "else")) return TokenKind.Else;
                    if (Is(w, "goto")) return TokenKind.Goto;
                    if (Is(w, "then")) return TokenKind.Then;
                    if (Is(w, "true")) return TokenKind.True;
                    break;
                case 5:
                    if (Is(w, "break")) return TokenKind.Break;
                    if (Is(w, "false")) return TokenKind.False;
                    if (Is(w, "local")) return TokenKind.Local;
                    if (Is(w, "until")) return TokenKind.Until;
                    if (Is(w, "while")) return TokenKind.While;
                    break;
                case 6:
                    if (Is(w, "elseif")) return TokenKind.ElseIf;
                    if (Is(w, "repeat")) return TokenKind.Repeat;
                    if (Is(w, "return")) return TokenKind.Return;
                    break;
                case 8:
                    if (Is(w, "function")) return TokenKind.Function;
                    break;
            }
            return TokenKind.Name;
        }

        private static bool Is(System.ReadOnlySpan<byte> word, string ascii)
        {
            for (int i = 0; i < word.Length; i++)
                if (word[i] != ascii[i]) return false;
            return true;
        }

        private void LexComment()
        {
            int start = _pos;
            _pos += 2;
            if (Peek() == '[')
            {
                int level = LongBracketLevel();
                if (level >= 0)
                {
                    LexLongBracket(start, level, isComment: true);
                    _comments.Add(new Comment(CommentKind.Long, TextSpan.FromBounds(start, _pos)));
                    return;
                }
                _pos = start + 2; // '[' or '[=' without second '[': a line comment, as in Lua.
            }
            while (_pos < _source.Length && !IsNewline(Peek())) _pos++;
            _comments.Add(new Comment(CommentKind.Line, TextSpan.FromBounds(start, _pos)));
        }

        /// <summary>At '[': the level of '[==[' (and leaves the position after it), -1 for a plain '[',
        /// -2 for '[=' not followed by '['. Leaves the position at '[' when it returns a negative value.</summary>
        private int LongBracketLevel()
        {
            int i = 1;
            while (Peek(i) == '=') i++;
            if (Peek(i) == '[')
            {
                _pos += i + 1;
                return i - 1;
            }
            return i == 1 ? -1 : -2;
        }

        private void LexLongBracket(int start, int level, bool isComment)
        {
            while (true)
            {
                int c = Peek();
                if (c < 0)
                {
                    _diagnostics.Error(1003, TextSpan.FromBounds(start, _pos),
                        "Unfinished long string or comment.");
                    return;
                }
                if (c == ']')
                {
                    int i = 1;
                    while (Peek(i) == '=') i++;
                    if (Peek(i) == ']' && i - 1 == level)
                    {
                        _pos += i + 1;
                        return;
                    }
                    _pos++;
                }
                else if (IsNewline(c))
                {
                    SkipNewline();
                    if (isComment) _lineBreakSeen = true;
                }
                else
                {
                    _pos++;
                }
            }
        }

        private Token LexShortString(int start, int quote)
        {
            _pos++;
            while (true)
            {
                int c = Peek();
                if (c < 0 || IsNewline(c))
                {
                    _diagnostics.Error(1002, TextSpan.FromBounds(start, _pos), "Unfinished string.");
                    return Make(TokenKind.String, start, _pos);
                }
                if (c == quote)
                {
                    _pos++;
                    return Make(TokenKind.String, start, _pos);
                }
                if (c == '\\')
                {
                    LexEscape();
                    continue;
                }
                _pos++;
            }
        }

        /// <summary>
        /// A piece of an interpolated string (v0.10), from its <c>`</c> (<paramref name="opening"/>) or from the <c>}</c>
        /// that ends an embedded expression, to the next <c>{</c> (an expression follows) or the closing <c>`</c>. Line
        /// breaks are part of the text; escapes are Lua's plus <c>\`</c>, <c>\{</c> and <c>\}</c>.
        /// </summary>
        private Token LexTemplate(int start, bool opening)
        {
            _pos++; // '`' or '}'
            while (true)
            {
                int c = Peek();
                if (c < 0)
                {
                    _diagnostics.Error(1002, TextSpan.FromBounds(start, _pos), "Unfinished interpolated string.");
                    if (!opening) _templates.RemoveAt(_templates.Count - 1);
                    return Make(opening ? TokenKind.TemplateString : TokenKind.TemplateTail, start, _pos);
                }
                if (c == '`')
                {
                    _pos++;
                    if (!opening) _templates.RemoveAt(_templates.Count - 1);
                    return Make(opening ? TokenKind.TemplateString : TokenKind.TemplateTail, start, _pos);
                }
                if (c == '{')
                {
                    _pos++;
                    if (opening) _templates.Add(0);
                    return Make(opening ? TokenKind.TemplateHead : TokenKind.TemplateMiddle, start, _pos);
                }
                if (c == '\\')
                {
                    int next = Peek(1);
                    if (next == '`' || next == '{' || next == '}') _pos += 2;
                    else LexEscape();
                    continue;
                }
                if (IsNewline(c))
                {
                    bool seen = _lineBreakSeen;
                    SkipNewline();
                    _lineBreakSeen = seen; // inside a token: not a break between tokens
                    continue;
                }
                _pos++;
            }
        }

        private void LexEscape()
        {
            int start = _pos;
            _pos++; // '\'
            int c = Peek();
            switch (c)
            {
                case 'a': case 'b': case 'f': case 'n': case 'r': case 't': case 'v':
                case '\\': case '"': case '\'':
                    _pos++;
                    return;
                case '\n': case '\r':
                    SkipNewline();
                    _lineBreakSeen = false; // inside a token: not a break between tokens
                    return;
                case 'x':
                    _pos++;
                    for (int i = 0; i < 2; i++)
                    {
                        if (!IsHexDigit(Peek()))
                        {
                            BadEscape(start);
                            return;
                        }
                        _pos++;
                    }
                    return;
                case 'z':
                    _pos++;
                    while (IsSpace(Peek()))
                    {
                        if (IsNewline(Peek())) SkipNewline();
                        else _pos++;
                    }
                    _lineBreakSeen = false;
                    return;
                case 'u':
                {
                    _pos++;
                    if (Peek() != '{')
                    {
                        BadEscape(start);
                        return;
                    }
                    _pos++;
                    if (!IsHexDigit(Peek()))
                    {
                        BadEscape(start);
                        return;
                    }
                    ulong value = 0;
                    while (IsHexDigit(Peek()))
                    {
                        value = (value << 4) | (uint)HexValue(Peek());
                        _pos++;
                        if (value > 0x7FFFFFFFUL)
                        {
                            BadEscape(start);
                            return;
                        }
                    }
                    if (Peek() != '}')
                    {
                        BadEscape(start);
                        return;
                    }
                    _pos++;
                    return;
                }
                default:
                    if (IsDigit(c))
                    {
                        int value = 0;
                        for (int i = 0; i < 3 && IsDigit(Peek()); i++)
                        {
                            value = value * 10 + (Peek() - '0');
                            _pos++;
                        }
                        if (value > 255) BadEscape(start);
                        return;
                    }
                    if (c >= 0) _pos++;
                    BadEscape(start);
                    return;
            }
        }

        private void BadEscape(int start)
        {
            var span = TextSpan.FromBounds(start, _pos);
            _diagnostics.Error(1005, span, "Invalid escape sequence '" + _source.ToString(span) + "'.");
        }

        private static int HexValue(int c) => IsDigit(c) ? c - '0' : (c | 0x20) - 'a' + 10;

        /// <summary>read_numeral of llex.c: greedy over hex digits, '.', and a sign after the exponent mark;
        /// one trailing letter is taken to force an error (as Lua). Then validated as luaO_str2num would.</summary>
        private Token LexNumber(int start)
        {
            int e1 = 'e', e2 = 'E';
            if (Peek() == '0' && (Peek(1) == 'x' || Peek(1) == 'X'))
            {
                _pos += 2;
                e1 = 'p';
                e2 = 'P';
            }
            while (true)
            {
                int c = Peek();
                if (c == e1 || c == e2)
                {
                    _pos++;
                    if (Peek() == '+' || Peek() == '-') _pos++;
                }
                else if (IsHexDigit(c) || c == '.')
                {
                    _pos++;
                }
                else
                {
                    break;
                }
            }
            if (IsAlpha(Peek())) _pos++;
            var span = TextSpan.FromBounds(start, _pos);
            if (!IsValidNumber(_source.Slice(span)))
            {
                _diagnostics.Error(1004, span, "Malformed number '" + _source.ToString(span) + "'.");
                return Make(TokenKind.BadToken, start, _pos);
            }
            return Make(TokenKind.Number, start, _pos);
        }

        /// <summary>Lua's luaO_str2num on a numeral (integer or float, decimal or hex; no inf/nan).</summary>
        public static bool IsValidNumber(System.ReadOnlySpan<byte> s)
        {
            int i = 0;
            bool hex = s.Length >= 2 && s[0] == '0' && (s[1] == 'x' || s[1] == 'X');
            if (hex) i = 2;
            int digits = 0;
            while (i < s.Length && (hex ? IsHexDigit(s[i]) : IsDigit(s[i]))) { i++; digits++; }
            if (i < s.Length && s[i] == '.')
            {
                i++;
                while (i < s.Length && (hex ? IsHexDigit(s[i]) : IsDigit(s[i]))) { i++; digits++; }
            }
            if (digits == 0) return false;
            if (i < s.Length && (hex ? (s[i] == 'p' || s[i] == 'P') : (s[i] == 'e' || s[i] == 'E')))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                int expDigits = 0;
                while (i < s.Length && IsDigit(s[i])) { i++; expDigits++; }
                if (expDigits == 0) return false;
            }
            return i == s.Length;
        }
    }
}
