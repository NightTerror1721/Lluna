#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Text;

namespace Lluna.Syntax
{
    /// <summary>
    /// Recursive-descent parser for Lua 5.5 (lparser.c) plus the Lluna syntax of docs/Grammar.md. Builds the AST and
    /// collects the spans that type erasure blanks out. After an error it skips to the next statement and goes on, so
    /// one run reports several errors; the tree then holds <see cref="ErrorExpr"/>/<see cref="ErrorType"/> nodes.
    /// </summary>
    public sealed class Parser
    {
        /// <summary>Same limit as Lua's LUAI_MAXCCALLS (nested blocks and expressions).</summary>
        public const int MaxDepth = 200;

        private readonly SourceText _source;
        private readonly SourceKind _kind;
        private readonly DiagnosticBag _diagnostics;
        private readonly List<Token> _tokens;
        private readonly List<TextSpan> _erasures = new List<TextSpan>();
        private readonly List<Node> _lowerings = new List<Node>();
        private readonly List<int> _separators = new List<int>();
        private int _pos;
        private int _depth;
        private int _blockDepth;
        private int _armDepth = -1; // the block depth of the innermost match arm's body
        private bool _inVarargFunction = true; // the main chunk is vararg
        private bool _inDefault; // a parameter default: its '...' would be the enclosing function's, but it runs inside the function
        private bool _depthReported;

        private Parser(SourceText source, SourceKind kind, DiagnosticBag diagnostics, List<Token> tokens)
        {
            _source = source;
            _kind = kind;
            _diagnostics = diagnostics;
            _tokens = tokens;
        }

        private bool Lluna => _kind != SourceKind.Lua;

        /// <summary>Lexes and parses <paramref name="source"/>.</summary>
        public static SyntaxTree Parse(SourceText source, SourceKind kind, DiagnosticBag diagnostics)
        {
            List<Token> tokens = Lexer.Tokenize(source, diagnostics, out IReadOnlyList<Comment> comments, compound: kind != SourceKind.Lua);
            int firstToken = tokens[0].Span.Start;
            // Bad tokens were reported by the lexer; the parser never sees them.
            tokens.RemoveAll(t => t.Kind == TokenKind.BadToken);
            var parser = new Parser(source, kind, diagnostics, tokens);
            Chunk chunk = parser.ParseChunk();
            return new SyntaxTree(source, kind, chunk, comments, parser._erasures, parser._lowerings, parser._separators, firstToken);
        }

        // ------------------------------------------------------------ token helpers

        private sealed class SyntaxError : Exception
        {
        }

        private Token Current => _tokens[_pos];

        private TokenKind Kind => _tokens[_pos].Kind;

        private Token PeekToken(int n = 1)
        {
            int i = _pos + n;
            return i < _tokens.Count ? _tokens[i] : _tokens[_tokens.Count - 1];
        }

        private Token Advance()
        {
            Token t = _tokens[_pos];
            if (t.Kind != TokenKind.EndOfFile) _pos++;
            return t;
        }

        private int LastEnd => _pos > 0 ? _tokens[_pos - 1].Span.End : 0;

        private TextSpan From(int start) => TextSpan.FromBounds(start, Math.Max(start, LastEnd));

        private bool Accept(TokenKind kind)
        {
            if (Kind != kind) return false;
            Advance();
            return true;
        }

        private Token Expect(TokenKind kind)
        {
            if (Kind == kind) return Advance();
            throw Error(1010, Current.Span, "Expected " + TokenKinds.Describe(kind) + ", found " + Describe(Current) + ".");
        }

        /// <summary>Lua's check_match: names the opening token when the closer is on another line.</summary>
        private Token ExpectMatch(TokenKind kind, Token open)
        {
            if (Kind == kind) return Advance();
            if (Line(open) == Line(Current))
                throw Error(1010, Current.Span, "Expected " + TokenKinds.Describe(kind) + ", found " + Describe(Current) + ".");
            throw Error(1011, Current.Span, "'" + TokenKinds.Text(kind) + "' expected (to close '" + _source.ToString(open.Span) +
                                            "' at line " + Line(open) + ").");
        }

        private int Line(Token t) => _source.GetLinePosition(t.Span.Start).Line;

        private string Describe(Token t) =>
            t.Kind == TokenKind.EndOfFile ? "<eof>" : "'" + _source.ToString(t.Span) + "'";

        private SyntaxError Error(int code, TextSpan span, string message)
        {
            _diagnostics.Error(code, span, message);
            return new SyntaxError();
        }

        private NameNode ExpectName() => new NameNode(Expect(TokenKind.Name).Span);

        /// <summary>
        /// A field or method name: in Lluna files also a reserved word (<c>t.end</c>, v0.10), lowered to <c>t["end"]</c>; only
        /// on the line of the dot, so that a half-written <c>t.</c> does not take the next line's <c>end</c>.
        /// </summary>
        private NameNode ExpectFieldName()
        {
            if (Lluna && TokenKinds.IsReservedWord(Kind) && !Current.StartsLine) return new NameNode(Advance().Span);
            return ExpectName();
        }

        /// <summary>Whether <paramref name="b"/> starts right where <paramref name="a"/> ends (<c>?.</c>, <c>?:</c>).</summary>
        private static bool Adjacent(Token a, Token b) => a.Span.End == b.Span.Start;

        private bool IsWord(Token t, string word)
        {
            if (t.Kind != TokenKind.Name || t.Span.Length != word.Length) return false;
            ReadOnlySpan<byte> bytes = _source.Slice(t.Span);
            for (int i = 0; i < bytes.Length; i++)
                if (bytes[i] != word[i]) return false;
            return true;
        }

        private bool IsWord(string word) => IsWord(Current, word);

        private bool AcceptWord(string word)
        {
            if (!IsWord(word)) return false;
            Advance();
            return true;
        }

        /// <summary>Inside type syntax a <c>&gt;</c> may be the first half of <c>&gt;&gt;</c> or <c>&gt;=</c>: split it.</summary>
        private void ExpectCloseAngle()
        {
            Token t = Current;
            if (t.Kind == TokenKind.GreaterGreater || t.Kind == TokenKind.GreaterEqual)
            {
                TokenKind rest = t.Kind == TokenKind.GreaterGreater ? TokenKind.Greater : TokenKind.Equal;
                _tokens[_pos] = new Token(TokenKind.Greater, new TextSpan(t.Span.Start, 1), t.StartsLine);
                _tokens.Insert(_pos + 1, new Token(rest, new TextSpan(t.Span.Start + 1, 1), false));
            }
            Expect(TokenKind.Greater);
        }

        private void Erase(int start, int end)
        {
            if (end > start) _erasures.Add(TextSpan.FromBounds(start, end));
        }

        private void Enter()
        {
            if (++_depth > MaxDepth)
            {
                if (!_depthReported)
                {
                    _depthReported = true;
                    _diagnostics.Error(9002, Current.Span, "Nesting too deep (limit " + MaxDepth + ").");
                }
                throw new SyntaxError();
            }
        }

        private void Leave() => _depth--;

        // ------------------------------------------------------------ chunk and blocks

        private Chunk ParseChunk()
        {
            Block body = ParseBlock();
            if (Kind != TokenKind.EndOfFile)
                _diagnostics.Error(1010, Current.Span, "Expected <eof>, found " + Describe(Current) + ".");
            return new Chunk(TextSpan.FromBounds(0, _source.Length), body);
        }

        private static bool BlockFollow(TokenKind kind, bool withUntil) =>
            kind == TokenKind.Else || kind == TokenKind.ElseIf || kind == TokenKind.End || kind == TokenKind.EndOfFile ||
            (withUntil && kind == TokenKind.Until);

        private Block ParseBlock()
        {
            int start = Current.Span.Start;
            var statements = new List<Stat>();
            ReturnStat? ret = null;
            _blockDepth++;
            while (!BlockFollow(Kind, true) && !ArmEnds())
            {
                if (Kind == TokenKind.Return)
                {
                    ret = ParseReturnOrRecover();
                    if (ret != null)
                    {
                        if (_kind == SourceKind.Declarations)
                            _diagnostics.Error(1025, ret.Span, "A .d.lluna file may only contain declarations.");
                        break;
                    }
                    continue;
                }
                int before = _pos;
                Stat? stat = ParseStatementOrRecover();
                if (stat != null)
                {
                    if (_kind == SourceKind.Declarations && !IsDeclaration(stat))
                        _diagnostics.Error(1025, stat.Span, "A .d.lluna file may only contain declarations.");
                    statements.Add(stat);
                    KeepStatementsApart(stat);
                }
                if (_pos == before) Advance(); // always progress
            }
            _blockDepth--;
            return new Block(From(start), statements, ret);
        }

        private static bool IsDeclaration(Stat stat) =>
            stat is ClassDecl c ? c.IsDeclared
            : stat is EnumDecl e ? e.IsDeclared
            : stat is DeclStat || stat is EmptyStat || (stat is VarDeclStat v && v.IsGlobal && !v.HasAssign);

        /// <summary>
        /// When a statement ends in erased syntax (<c>x = y as T</c>, a <c>type</c> declaration…) and the next one
        /// starts with '(', the erased Lua would read the two as one call (<c>y (f)()</c>). Put a ';' in the blank.
        /// </summary>
        private void KeepStatementsApart(Stat stat)
        {
            if (Kind != TokenKind.OpenParen || _erasures.Count == 0) return;
            int end = stat.Span.End;
            for (int i = _erasures.Count - 1; i >= 0; i--)
            {
                TextSpan e = _erasures[i];
                if (e.End != end) continue;
                int at = e.Start;
                for (int j = i - 1; j >= 0; j--) // the outermost erasure that ends here
                    if (_erasures[j].End == end && _erasures[j].Start < at) at = _erasures[j].Start;
                _separators.Add(at);
                return;
            }
        }

        private ReturnStat? ParseReturnOrRecover()
        {
            int mark = _pos;
            try
            {
                return ParseReturn();
            }
            catch (SyntaxError)
            {
                Recover(mark);
                return null;
            }
        }

        private Stat? ParseStatementOrRecover()
        {
            int mark = _pos;
            int depth = _depth;
            bool vararg = _inVarargFunction, inDefault = _inDefault;
            int blockDepth = _blockDepth;
            try
            {
                return ParseStatement();
            }
            catch (SyntaxError)
            {
                _depth = depth;
                _inVarargFunction = vararg;
                _inDefault = inDefault;
                _blockDepth = blockDepth;
                Recover(mark);
                return null;
            }
        }

        /// <summary>
        /// Skips the broken statement from its first token, keeping block keywords balanced, so the 'end' of a construct
        /// whose header failed is skipped with it and never closes the enclosing block. Stops at a token that starts a
        /// statement on a new line, after ';', or at a block end that belongs to the enclosing block.
        /// </summary>
        private void Recover(int mark)
        {
            _pos = mark;
            int depth = 0;
            bool first = true;
            while (Kind != TokenKind.EndOfFile)
            {
                Token t = Current;
                if (!first && depth == 0)
                {
                    if (t.Kind == TokenKind.End || t.Kind == TokenKind.Until || t.Kind == TokenKind.Else ||
                        t.Kind == TokenKind.ElseIf)
                        return;
                    if (t.StartsLine && StartsStatement(t.Kind)) return;
                    if (t.Kind == TokenKind.Semicolon)
                    {
                        Advance();
                        return;
                    }
                }
                first = false;
                Advance();
                switch (t.Kind)
                {
                    case TokenKind.Do:
                    case TokenKind.Function:
                    case TokenKind.Repeat:
                    case TokenKind.If:
                        depth++;
                        break;
                    case TokenKind.End:
                        if (depth > 0 && --depth == 0) return;
                        break;
                    case TokenKind.Until:
                        if (depth > 0) depth--; // its condition follows: keep skipping to the next statement
                        break;
                }
            }
        }

        private static bool StartsStatement(TokenKind kind) =>
            kind == TokenKind.Local || kind == TokenKind.Function || kind == TokenKind.If || kind == TokenKind.For ||
            kind == TokenKind.While || kind == TokenKind.Do || kind == TokenKind.Repeat || kind == TokenKind.Return ||
            kind == TokenKind.End || kind == TokenKind.Name || kind == TokenKind.ColonColon || kind == TokenKind.Goto ||
            kind == TokenKind.Break || kind == TokenKind.Else || kind == TokenKind.ElseIf || kind == TokenKind.Until ||
            kind == TokenKind.At;

        // ------------------------------------------------------------ statements

        private Stat ParseStatement()
        {
            Enter();
            try
            {
                int start = Current.Span.Start;
                switch (Kind)
                {
                    case TokenKind.Semicolon:
                        Advance();
                        return new EmptyStat(From(start));
                    case TokenKind.If:
                        return ParseIf();
                    case TokenKind.While:
                    {
                        Token open = Advance();
                        Expr cond = ParseExpr();
                        Expect(TokenKind.Do);
                        Block body = ParseBlock();
                        ExpectMatch(TokenKind.End, open);
                        return new WhileStat(From(start), cond, body);
                    }
                    case TokenKind.Do:
                    {
                        Token open = Advance();
                        Block body = ParseBlock();
                        ExpectMatch(TokenKind.End, open);
                        return new DoStat(From(start), body);
                    }
                    case TokenKind.For:
                        return ParseFor();
                    case TokenKind.Repeat:
                    {
                        Token open = Advance();
                        Block body = ParseBlock();
                        ExpectMatch(TokenKind.Until, open);
                        Expr cond = ParseExpr();
                        return new RepeatStat(From(start), body, cond);
                    }
                    case TokenKind.Function:
                        return ParseFunctionStat();
                    case TokenKind.Local:
                        return ParseLocal();
                    case TokenKind.ColonColon:
                    {
                        Advance();
                        NameNode name = ExpectName();
                        Expect(TokenKind.ColonColon);
                        return new LabelStat(From(start), name);
                    }
                    case TokenKind.Break:
                        Advance();
                        return new BreakStat(From(start));
                    case TokenKind.Goto:
                    {
                        Advance();
                        NameNode label = ExpectName();
                        return new GotoStat(From(start), label);
                    }
                    case TokenKind.At when Lluna:
                        return ParseAttributedDeclaration();
                    case TokenKind.Name:
                    {
                        if (IsWord("global") && IsGlobalStart(PeekToken()))
                            return ParseGlobal();
                        if (Lluna && IsWord("match") && MayStartMatch() && TryParseMatch(start) is MatchStat match)
                            return match;
                        if (Lluna && IsWord("continue") && !ContinuesExpression())
                        {
                            Advance();
                            return new ContinueStat(From(start));
                        }
                        if (Lluna)
                        {
                            Stat? decl = TryParseDeclaration(start, Array.Empty<AttributeNode>());
                            if (decl != null) return decl;
                        }
                        return ParseExprStat();
                    }
                    default:
                        return ParseExprStat();
                }
            }
            finally
            {
                Leave();
            }
        }

        /// <summary>
        /// After a name at statement start: whether the next token continues an expression statement (assignment, call,
        /// field, index, method, <c>!</c>, explicit type arguments). Otherwise the name alone is no Lua statement, so a
        /// contextual word there (<c>continue</c>) is the Lluna statement.
        /// </summary>
        private bool ContinuesExpression()
        {
            Token next = PeekToken();
            switch (next.Kind)
            {
                case TokenKind.Equal:
                case TokenKind.Comma:
                case TokenKind.OpenParen:
                case TokenKind.Dot:
                case TokenKind.OpenBracket:
                case TokenKind.Colon:
                case TokenKind.String:
                case TokenKind.OpenBrace:
                case TokenKind.Bang:
                case TokenKind.Question:
                    return true;
                case TokenKind.ColonColon:
                    return PeekToken(2).Kind == TokenKind.Less;
                default:
                    return TokenKinds.CompoundOperator(next.Kind) != TokenKind.BadToken;
            }
        }

        /// <summary>
        /// <c>match</c> followed by a token that cannot start its subject is an expression statement (<c>match = 1</c>,
        /// <c>match.x()</c>); <c>match (x)</c>, <c>match "s"</c> and <c>match {…}</c> may be either (a call in Lua).
        /// </summary>
        private bool MayStartMatch()
        {
            switch (PeekToken().Kind)
            {
                case TokenKind.Equal:
                case TokenKind.Comma:
                case TokenKind.Dot:
                case TokenKind.OpenBracket:
                case TokenKind.Colon:
                case TokenKind.Bang:
                case TokenKind.Question:
                    return false;
                case TokenKind.ColonColon:
                    return PeekToken(2).Kind != TokenKind.Less;
                default:
                    return TokenKinds.CompoundOperator(PeekToken().Kind) == TokenKind.BadToken;
            }
        }

        /// <summary>
        /// <c>match exp {when case {',' case} then block} [else block] end</c>, <c>case ::= exp | 'is' type</c>. The
        /// subject is parsed speculatively: when no <c>when</c> follows it, everything is undone and null returned
        /// (the statement is Lua's: <c>match(x)</c>).
        /// </summary>
        private MatchStat? TryParseMatch(int start)
        {
            int pos = _pos, diagnostics = _diagnostics.Count, erasures = _erasures.Count, lowerings = _lowerings.Count, separators = _separators.Count;
            Token open = Advance();
            Expr? subject = null;
            try { subject = ParseExpr(); }
            catch (SyntaxError) { }
            if (subject == null || !IsWord("when"))
            {
                _pos = pos;
                _diagnostics.Truncate(diagnostics);
                _erasures.RemoveRange(erasures, _erasures.Count - erasures);
                _lowerings.RemoveRange(lowerings, _lowerings.Count - lowerings);
                _separators.RemoveRange(separators, _separators.Count - separators);
                return null;
            }
            var arms = new List<MatchArm>();
            while (IsWord("when"))
            {
                int armStart = Current.Span.Start;
                Advance();
                var cases = new List<MatchCase>();
                do
                {
                    int caseStart = Current.Span.Start;
                    if (IsWord("is") && StartsType(PeekToken()))
                    {
                        Advance();
                        TypeNode type = ParseType();
                        cases.Add(new MatchCase(From(caseStart), null, new IsExpr(From(caseStart), subject, type)));
                    }
                    else
                    {
                        cases.Add(new MatchCase(From(caseStart), ParseExpr(), null));
                    }
                } while (Accept(TokenKind.Comma));
                Expect(TokenKind.Then);
                TextSpan head = From(armStart);
                int outer = _armDepth;
                _armDepth = _blockDepth + 1;
                Block body;
                try { body = ParseBlock(); }
                finally { _armDepth = outer; }
                arms.Add(new MatchArm(From(armStart), cases, head, body));
            }
            Block? elseBody = null;
            if (Accept(TokenKind.Else)) elseBody = ParseBlock();
            ExpectMatch(TokenKind.End, open);
            return new MatchStat(From(start), subject, arms, elseBody);
        }

        /// <summary>The blocks of a match arm end at the next <c>when</c> (unless it starts an assignment: <c>when = 1</c>).</summary>
        /// <summary>
        /// <c>when</c> starts the next arm (R13): at the arm's own statement level and followed, on the same line, by a token
        /// that can start a case (so <c>when = 1</c>, <c>t.when</c> and <c>return when</c> keep the name).
        /// </summary>
        private bool ArmEnds() => _blockDepth == _armDepth && IsWord("when") && !PeekToken().StartsLine && StartsCase(PeekToken().Kind);

        private static bool StartsCase(TokenKind k)
        {
            switch (k)
            {
                case TokenKind.Name: case TokenKind.Number: case TokenKind.String: case TokenKind.Nil: case TokenKind.True: case TokenKind.False:
                case TokenKind.OpenParen: case TokenKind.OpenBrace: case TokenKind.Minus: case TokenKind.Not: case TokenKind.Hash: case TokenKind.Tilde:
                case TokenKind.Function: case TokenKind.DotDotDot:
                    return true;
                default:
                    return false;
            }
        }

        private Stat ParseIf()
        {
            int start = Current.Span.Start;
            Token open = Current;
            var clauses = new List<IfClause>();
            do
            {
                int clauseStart = Current.Span.Start;
                Advance(); // if / elseif
                Expr cond = ParseExpr();
                Expect(TokenKind.Then);
                Block body = ParseBlock();
                clauses.Add(new IfClause(From(clauseStart), cond, body));
            } while (Kind == TokenKind.ElseIf);
            Block? elseBody = null;
            if (Accept(TokenKind.Else))
                elseBody = ParseBlock();
            ExpectMatch(TokenKind.End, open);
            return new IfStat(From(start), clauses, elseBody);
        }

        private Stat ParseFor()
        {
            int start = Current.Span.Start;
            Token open = Advance();
            TypedName first = ParseTypedName();
            if (Kind == TokenKind.Equal)
            {
                Advance();
                Expr from = ParseExpr();
                Expect(TokenKind.Comma);
                Expr limit = ParseExpr();
                Expr? step = Accept(TokenKind.Comma) ? ParseExpr() : null;
                Expect(TokenKind.Do);
                Block body = ParseBlock();
                ExpectMatch(TokenKind.End, open);
                return new NumericForStat(From(start), first, from, limit, step, body);
            }
            if (Kind != TokenKind.Comma && Kind != TokenKind.In)
                throw Error(1010, Current.Span, "Expected '=' or 'in', found " + Describe(Current) + ".");
            var names = new List<TypedName> { first };
            while (Accept(TokenKind.Comma))
                names.Add(ParseTypedName());
            Expect(TokenKind.In);
            List<Expr> values = ParseExprList();
            Expect(TokenKind.Do);
            Block loop = ParseBlock();
            ExpectMatch(TokenKind.End, open);
            return new GenericForStat(From(start), names, values, loop);
        }

        private TypedName ParseTypedName()
        {
            int start = Current.Span.Start;
            NameNode name = ExpectName();
            TypeNode? type = ParseOptionalAnnotation();
            return new TypedName(From(start), name, type);
        }

        /// <summary><c>[: type]</c> after a name; erased. In a .lua file the annotation is an error (LN1020).</summary>
        private TypeNode? ParseOptionalAnnotation()
        {
            if (Kind != TokenKind.Colon) return null;
            int colon = Current.Span.Start;
            if (!Lluna)
                throw Error(1020, Current.Span, "Type syntax is not allowed in a .lua file.");
            Advance();
            TypeNode type = ParseType();
            Erase(colon, LastEnd);
            return type;
        }

        private Stat ParseFunctionStat()
        {
            int start = Current.Span.Start;
            Advance(); // function
            var path = new List<NameNode> { ExpectName() };
            NameNode? method = null;
            while (Kind == TokenKind.Dot)
            {
                Advance();
                path.Add(ExpectName());
            }
            if (Accept(TokenKind.Colon))
                method = ExpectName();
            FunctionBody body = ParseFunctionBody(start);
            return new FunctionStat(From(start), path, method, body);
        }

        private Stat ParseLocal()
        {
            int start = Current.Span.Start;
            Advance(); // local
            if (Kind == TokenKind.Function)
            {
                Advance();
                NameNode name = ExpectName();
                FunctionBody body = ParseFunctionBody(start);
                return new NamedFunctionStat(From(start), false, name, body);
            }
            if (Lluna && Kind == TokenKind.Name && IsDeclarationWord(0) && IsNameOnSameLine(1))
                return ParseDeclarationBody(start, Array.Empty<AttributeNode>(), ExportMode.Local);
            if (Lluna && Kind == TokenKind.OpenBrace)
                return ParseLocalPattern(start);
            return ParseVarDecl(start, false);
        }

        /// <summary><c>local '{' Name [':' type] {',' Name [':' type]} '}' '=' exp</c> (v0.10): fields of one value.</summary>
        private Stat ParseLocalPattern(int start)
        {
            Token open = Advance(); // {
            var names = new List<AttName>();
            do
            {
                if (Kind == TokenKind.CloseBrace) break; // trailing comma
                int nameStart = Current.Span.Start;
                NameNode name = ExpectName();
                TypeNode? type = ParseOptionalAnnotation();
                names.Add(new AttName(From(nameStart), name, null, type));
            } while (Accept(TokenKind.Comma));
            ExpectMatch(TokenKind.CloseBrace, open);
            TextSpan pattern = From(open.Span.Start);
            if (names.Count == 0) throw Error(1040, pattern, "A destructuring 'local { … }' needs at least one name.");
            Expect(TokenKind.Equal);
            Expr value = ParseExpr();
            if (Kind == TokenKind.Comma)
                throw Error(1040, Current.Span, "A destructuring 'local { … } = e' takes exactly one value.");
            var decl = new VarDeclStat(From(start), false, null, names, new[] { value }, true) { Pattern = pattern };
            _lowerings.Add(decl);
            return decl;
        }

        private bool IsGlobalStart(Token next) =>
            next.Kind == TokenKind.Less || next.Kind == TokenKind.Name || next.Kind == TokenKind.Star ||
            next.Kind == TokenKind.Function;

        private Stat ParseGlobal()
        {
            int start = Current.Span.Start;
            Advance(); // global
            if (Kind == TokenKind.Function)
            {
                Advance();
                NameNode name = ExpectName();
                FunctionBody body = ParseFunctionBody(start);
                return new NamedFunctionStat(From(start), true, name, body);
            }
            if (Kind == TokenKind.Less && PeekToken(3).Kind == TokenKind.Star || Kind == TokenKind.Star)
            {
                AttribNode? attrib = Kind == TokenKind.Less ? ParseAttrib() : null;
                CheckGlobalAttrib(true, attrib);
                Expect(TokenKind.Star);
                return new GlobalAllStat(From(start), attrib);
            }
            return ParseVarDecl(start, true);
        }

        private AttribNode? ParseOptionalAttrib() => Kind == TokenKind.Less ? ParseAttrib() : null;

        private AttribNode ParseAttrib()
        {
            int start = Current.Span.Start;
            Expect(TokenKind.Less);
            NameNode name = ExpectName();
            Expect(TokenKind.Greater);
            string text = _source.ToString(name.Span);
            if (text != "const" && text != "close")
                _diagnostics.Error(1015, name.Span, "Unknown attribute '" + text + "' (Lua 5.5 has 'const' and 'close').");
            return new AttribNode(From(start), name);
        }

        private void CheckGlobalAttrib(bool isGlobal, AttribNode? attrib)
        {
            if (isGlobal && attrib != null && _source.ToString(attrib.Name.Span) == "close")
                _diagnostics.Error(1016, attrib.Span, "Global variables cannot be to-be-closed.");
        }

        private Stat ParseVarDecl(int start, bool isGlobal)
        {
            AttribNode? defaultAttrib = ParseOptionalAttrib();
            CheckGlobalAttrib(isGlobal, defaultAttrib);
            var names = new List<AttName>();
            do
            {
                int nameStart = Current.Span.Start;
                NameNode name = ExpectName();
                AttribNode? attrib = ParseOptionalAttrib();
                CheckGlobalAttrib(isGlobal, attrib);
                TypeNode? type = ParseOptionalAnnotation();
                if (type is NamedType nt && nt.TypeArgs.Count == 1 && nt.TypeArgs[0] is NamedType arg &&
                    arg.Path.Count == 1 && arg.TypeArgs.Count == 0)
                {
                    string a = _source.ToString(arg.Path[0].Span);
                    if (a == "const" || a == "close")
                        _diagnostics.Error(1021, nt.Span,
                            "Attribute must come before the type: write 'local " + _source.ToString(name.Span) + " <" + a + ">: T'.");
                }
                names.Add(new AttName(From(nameStart), name, attrib, type));
            } while (Accept(TokenKind.Comma));
            bool hasAssign = Accept(TokenKind.Equal);
            IReadOnlyList<Expr> values = hasAssign ? ParseExprList() : (IReadOnlyList<Expr>)Array.Empty<Expr>();
            return new VarDeclStat(From(start), isGlobal, defaultAttrib, names, values, hasAssign);
        }

        private ReturnStat ParseReturn()
        {
            int start = Current.Span.Start;
            Advance(); // return
            IReadOnlyList<Expr> values = BlockFollow(Kind, true) || ArmEnds() || Kind == TokenKind.Semicolon
                ? (IReadOnlyList<Expr>)Array.Empty<Expr>()
                : ParseExprList();
            Accept(TokenKind.Semicolon);
            var ret = new ReturnStat(From(start), values);
            if (!BlockFollow(Kind, true) && !ArmEnds())
                throw Error(1010, Current.Span, "Expected <eof>, found " + Describe(Current) + "."); // return must end a block
            return ret;
        }

        private Stat ParseExprStat()
        {
            int start = Current.Span.Start;
            Expr first = ParseSuffixedExpr();
            if (Kind == TokenKind.Equal || Kind == TokenKind.Comma)
            {
                var targets = new List<Expr> { CheckAssignable(first) };
                while (Accept(TokenKind.Comma))
                    targets.Add(CheckAssignable(ParseSuffixedExpr()));
                Expect(TokenKind.Equal);
                List<Expr> values = ParseExprList();
                return new AssignStat(From(start), targets, values);
            }
            TokenKind op = TokenKinds.CompoundOperator(Kind);
            if (op != TokenKind.BadToken)
            {
                Expr target = CheckAssignable(first);
                if (_source.GetLinePosition(target.Span.Start).Line != _source.GetLinePosition(target.Span.End).Line)
                    _diagnostics.Error(1036, target.Span, "The target of a compound assignment must be written on one line (it is read again there).");
                Token opToken = Advance();
                Expr value = ParseExpr();
                return new CompoundAssignStat(From(start), new BinaryExpr(From(start), op, target, value), opToken.Span);
            }
            if (first is CallExpr)
                return new CallStat(From(start), first);
            throw Error(1014, Current.Span, "Syntax error near " + Describe(Current) + ".");
        }

        private Expr CheckAssignable(Expr e)
        {
            if ((e is IndexExpr || e is FieldExpr) && OptionalChain.Has(e))
                throw Error(1039, e.Span, "An optional chain ('?.') cannot be assigned to.");
            if (e is NameExpr || e is IndexExpr || e is FieldExpr) return e;
            throw Error(1014, e.Span, "Syntax error near '" + _source.ToString(e.Span) + "'.");
        }

        // ------------------------------------------------------------ functions

        /// <summary><paramref name="start"/> is the 'function' or 'local'/'global' keyword, named when 'end' is missing.</summary>
        private FunctionBody ParseFunctionBody(int start)
        {
            Token open = _tokens[IndexAt(start)];
            IReadOnlyList<TypeParam> typeParams = Lluna && Kind == TokenKind.Less ? ParseErasedTypeParams() : Array.Empty<TypeParam>();
            Expect(TokenKind.OpenParen);
            List<Param> parameters = ParseParamList(typeOnly: false);
            Expect(TokenKind.CloseParen);
            ReturnType? returns = null;
            if (Kind == TokenKind.Colon)
            {
                int colon = Current.Span.Start;
                if (!Lluna) throw Error(1020, Current.Span, "Type syntax is not allowed in a .lua file.");
                Advance();
                returns = ParseReturnType();
                Erase(colon, LastEnd);
            }
            int headerEnd = LastEnd;
            bool outer = _inVarargFunction, outerDefault = _inDefault;
            _inVarargFunction = parameters.Count > 0 && parameters[parameters.Count - 1].IsVararg;
            _inDefault = false;
            Block body;
            try
            {
                body = ParseBlock();
                ExpectMatch(TokenKind.End, open);
            }
            finally
            {
                _inVarargFunction = outer;
                _inDefault = outerDefault;
            }
            return new FunctionBody(From(start), typeParams, parameters, returns, body) { HeaderEnd = headerEnd };
        }

        private IReadOnlyList<TypeParam> ParseErasedTypeParams()
        {
            int start = Current.Span.Start;
            List<TypeParam> list = ParseTypeParams();
            Erase(start, LastEnd);
            return list;
        }

        /// <summary>
        /// Function parameters. <paramref name="typeOnly"/> = signature in a type or declaration (<c>ftparams</c>):
        /// names are optional there and nothing is erased (the enclosing construct is).
        /// </summary>
        private List<Param> ParseParamList(bool typeOnly)
        {
            var list = new List<Param>();
            if (Kind == TokenKind.CloseParen) return list;
            while (true)
            {
                int start = Current.Span.Start;
                if (Kind == TokenKind.DotDotDot)
                {
                    Advance();
                    NameNode? vname = Kind == TokenKind.Name && !typeOnly ? ExpectName() : null;
                    TypeNode? vtype = typeOnly ? ParseTypeOnlyColon() : ParseOptionalAnnotation();
                    list.Add(new Param(From(start), vname, true, false, vtype));
                    break; // '...' is always last
                }
                if (typeOnly)
                {
                    Param p = ParseSignatureParam();
                    list.Add(p);
                    if (Lluna && Kind == TokenKind.Equal && p.Name != null)
                    {
                        Advance();
                        bool outerDefault = _inDefault;
                        _inDefault = true;
                        Expr value;
                        try { value = ParseExpr(); } // nothing runs it: only a function with a body sets a default
                        finally { _inDefault = outerDefault; }
                        NoBodyDefault(p.Name, value.Span);
                    }
                }
                else
                {
                    NameNode name = ExpectName();
                    bool optional = false;
                    if (Kind == TokenKind.Question)
                    {
                        if (!Lluna) throw Error(1020, Current.Span, "Type syntax is not allowed in a .lua file.");
                        Erase(Current.Span.Start, Current.Span.End);
                        Advance();
                        optional = true;
                    }
                    TypeNode? type = ParseOptionalAnnotation();
                    Expr? defaultValue = null;
                    if (Lluna && Kind == TokenKind.Equal)
                    {
                        int equal = Current.Span.Start;
                        Advance();
                        bool outerDefault = _inDefault;
                        _inDefault = true;
                        try { defaultValue = ParseExpr(); }
                        finally { _inDefault = outerDefault; }
                        Erase(equal, LastEnd); // the lowering sets it after the header (plan §12.6 D2)
                        if (optional)
                            _diagnostics.Error(1034, TextSpan.FromBounds(equal, LastEnd), "Parameter '" + _source.ToString(name.Span) +
                                                                                    "' has a default: write it without '?'.");
                        if (_source.GetLinePosition(defaultValue.Span.Start).Line != _source.GetLinePosition(defaultValue.Span.End).Line)
                            _diagnostics.Error(1032, defaultValue.Span, "A parameter default must be written on one line.");
                    }
                    list.Add(new Param(From(start), name, false, optional, type, defaultValue));
                }
                if (!Accept(TokenKind.Comma)) break;
            }
            return list;
        }

        private void NoBodyDefault(NameNode name, TextSpan span) =>
            _diagnostics.Error(1033, span, "Parameter '" + _source.ToString(name.Span) + "' has a default but its function has no body: write '" +
                                           _source.ToString(name.Span) + "?' instead.");

        private TypeNode? ParseTypeOnlyColon() => Accept(TokenKind.Colon) ? ParseType() : null;

        /// <summary><c>ftparam ::= [Name ['?'] ':'] type</c>.</summary>
        private Param ParseSignatureParam()
        {
            int start = Current.Span.Start;
            if (Kind == TokenKind.Name)
            {
                TokenKind next = PeekToken().Kind;
                if (next == TokenKind.Colon || (next == TokenKind.Question && PeekToken(2).Kind == TokenKind.Colon))
                {
                    NameNode name = ExpectName();
                    bool optional = Accept(TokenKind.Question);
                    Expect(TokenKind.Colon);
                    TypeNode type = ParseType();
                    return new Param(From(start), name, false, optional, type);
                }
            }
            TypeNode anon = ParseType();
            return new Param(From(start), null, false, false, anon);
        }

        // ------------------------------------------------------------ expressions

        private List<Expr> ParseExprList()
        {
            var list = new List<Expr> { ParseExpr() };
            while (Accept(TokenKind.Comma))
                list.Add(ParseExpr());
            return list;
        }

        private Expr ParseExpr() => ParseSubExpr(0);

        // Priorities of lparser.c (left, right).
        private static bool BinaryPriority(TokenKind op, out int left, out int right)
        {
            switch (op)
            {
                case TokenKind.Plus: case TokenKind.Minus: left = right = 10; return true;
                case TokenKind.Star: case TokenKind.Percent: left = right = 11; return true;
                case TokenKind.Caret: left = 14; right = 13; return true;
                case TokenKind.Slash: case TokenKind.SlashSlash: left = right = 11; return true;
                case TokenKind.Ampersand: left = right = 6; return true;
                case TokenKind.Pipe: left = right = 4; return true;
                case TokenKind.Tilde: left = right = 5; return true;
                case TokenKind.LessLess: case TokenKind.GreaterGreater: left = right = 7; return true;
                case TokenKind.DotDot: left = 9; right = 8; return true;
                case TokenKind.EqualEqual: case TokenKind.Less: case TokenKind.LessEqual:
                case TokenKind.TildeEqual: case TokenKind.Greater: case TokenKind.GreaterEqual:
                    left = right = 3; return true;
                case TokenKind.And: left = right = 2; return true;
                case TokenKind.Or: left = right = 1; return true;
                case TokenKind.QuestionQuestion: left = right = 1; return true; // never mixed with 'and'/'or' (LN1038)
                default: left = right = 0; return false;
            }
        }

        private const int UnaryPriority = 12;

        private Expr ParseSubExpr(int limit)
        {
            Enter();
            try
            {
                int start = Current.Span.Start;
                Expr left;
                TokenKind k = Kind;
                if (k == TokenKind.Not || k == TokenKind.Minus || k == TokenKind.Hash || k == TokenKind.Tilde)
                {
                    Advance();
                    Expr operand = ParseSubExpr(UnaryPriority);
                    left = new UnaryExpr(From(start), k, operand);
                }
                else
                {
                    left = ParseCasts(ParseSimpleExpr());
                }
                while (BinaryPriority(Kind, out int lp, out int rp) && lp > limit)
                {
                    TokenKind op = Advance().Kind;
                    Expr right = ParseSubExpr(rp);
                    left = new BinaryExpr(From(start), op, left, right);
                    if (op == TokenKind.QuestionQuestion || op == TokenKind.And || op == TokenKind.Or) Coalescing((BinaryExpr)left);
                }
                return left;
            }
            finally
            {
                Leave();
            }
        }

        /// <summary>LN1038: <c>??</c> next to <c>and</c>/<c>or</c> without parentheses (which one binds first is not obvious).</summary>
        private void Coalescing(BinaryExpr b)
        {
            bool coalesce = b.Op == TokenKind.QuestionQuestion;
            foreach (Expr side in new[] { b.Left, b.Right })
            {
                if (!(side is BinaryExpr o)) continue;
                bool mixed = coalesce ? o.Op == TokenKind.And || o.Op == TokenKind.Or : o.Op == TokenKind.QuestionQuestion;
                if (mixed)
                    _diagnostics.Error(1038, b.Span, "Cannot mix '??' with 'and'/'or' without parentheses: write '(a ?? b) or c' or 'a ?? (b or c)'.");
            }
        }

        /// <summary><c>e as T</c> / <c>e is T</c> (R3, R11): after an operand, tighter than any operator.</summary>
        private Expr ParseCasts(Expr e)
        {
            if (!Lluna) return e;
            while (Kind == TokenKind.Name && !Current.StartsLine) // R3: on the line where the operand ends
            {
                bool isAs = IsWord("as");
                if (!isAs && !IsWord("is")) break;
                int opStart = Current.Span.Start;
                Advance();
                TypeNode type = ParsePostfixType();
                if (isAs)
                {
                    Erase(opStart, LastEnd);
                    e = new CastExpr(TextSpan.FromBounds(e.Span.Start, LastEnd), e, type);
                }
                else
                {
                    e = new IsExpr(TextSpan.FromBounds(e.Span.Start, LastEnd), e, type);
                    _lowerings.Add(e);
                }
            }
            return e;
        }

        private Expr ParseSimpleExpr()
        {
            int start = Current.Span.Start;
            switch (Kind)
            {
                case TokenKind.Number:
                    Advance();
                    return new LiteralExpr(From(start), LiteralKind.Number);
                case TokenKind.String:
                    Advance();
                    return new LiteralExpr(From(start), LiteralKind.String);
                case TokenKind.Nil:
                    Advance();
                    return new LiteralExpr(From(start), LiteralKind.Nil);
                case TokenKind.True:
                    Advance();
                    return new LiteralExpr(From(start), LiteralKind.True);
                case TokenKind.False:
                    Advance();
                    return new LiteralExpr(From(start), LiteralKind.False);
                case TokenKind.DotDotDot:
                    if (_inDefault)
                        _diagnostics.Error(1035, Current.Span, "A parameter default cannot use '...' (the default is set inside the function).");
                    else if (!_inVarargFunction)
                        throw Error(1013, Current.Span, "Cannot use '...' outside a vararg function.");
                    Advance();
                    return new LiteralExpr(From(start), LiteralKind.Vararg);
                case TokenKind.OpenBrace:
                    return ParseTable();
                case TokenKind.Function:
                {
                    Advance();
                    FunctionBody body = ParseFunctionBody(start);
                    return new FunctionExpr(From(start), body);
                }
                case TokenKind.TemplateString:
                case TokenKind.TemplateHead:
                    return ParseTemplate();
                case TokenKind.OpenParen when Lluna:
                    return TryParseArrow() ?? ParseSuffixedExpr();
                default:
                    return ParseSuffixedExpr();
            }
        }

        /// <summary><c>`text{exp}text`</c> (v0.10).</summary>
        private Expr ParseTemplate()
        {
            int start = Current.Span.Start;
            var pieces = new List<TextSpan>();
            var values = new List<Expr>();
            Token first = Advance();
            pieces.Add(first.Span);
            if (first.Kind == TokenKind.TemplateHead)
            {
                while (true)
                {
                    if (Kind == TokenKind.TemplateMiddle || Kind == TokenKind.TemplateTail)
                        throw Error(1037, TextSpan.FromBounds(LastEnd - 1, Current.Span.Start + 1),
                            "Empty '{}' in an interpolated string: write '\\{' for a brace.");
                    values.Add(ParseExpr());
                    if (Kind == TokenKind.TemplateMiddle)
                    {
                        pieces.Add(Advance().Span);
                        continue;
                    }
                    if (Kind == TokenKind.TemplateTail)
                    {
                        pieces.Add(Advance().Span);
                        break;
                    }
                    throw Error(1010, Current.Span, "Expected '}' to end the expression in the interpolated string, found " + Describe(Current) + ".");
                }
            }
            var e = new TemplateExpr(From(start), pieces, values);
            _lowerings.Add(e);
            return e;
        }

        /// <summary>
        /// <c>'(' [parlist] ')' [':' rettype] '=>' exp</c> (v0.10), a function returning <c>exp</c>; null (nothing read)
        /// when the parenthesis does not start one (it is then a parenthesized expression).
        /// </summary>
        private Expr? TryParseArrow()
        {
            int close = MatchingParen(_pos);
            if (close < 0) return null;
            TokenKind after = _tokens[close + 1].Kind;
            if (after != TokenKind.Arrow && after != TokenKind.Colon) return null;
            int pos = _pos, diagnostics = _diagnostics.Count, erasures = _erasures.Count, lowerings = _lowerings.Count, separators = _separators.Count;
            int start = Current.Span.Start;
            List<Param> parameters;
            ReturnType? returns = null;
            Token open = Advance();
            try
            {
                parameters = ParseParamList(typeOnly: false);
                ExpectMatch(TokenKind.CloseParen, open);
                if (Kind == TokenKind.Colon)
                {
                    int colon = Current.Span.Start;
                    Advance();
                    returns = ParseReturnType();
                    Erase(colon, LastEnd);
                }
                if (Kind != TokenKind.Arrow) throw new SyntaxError();
            }
            catch (SyntaxError) when (after == TokenKind.Colon)
            {
                // '(x):m()': a method call on a parenthesized expression
                _pos = pos;
                _diagnostics.Truncate(diagnostics);
                _erasures.RemoveRange(erasures, _erasures.Count - erasures);
                _lowerings.RemoveRange(lowerings, _lowerings.Count - lowerings);
                _separators.RemoveRange(separators, _separators.Count - separators);
                return null;
            }
            int headerEnd = LastEnd;
            Token arrow = Expect(TokenKind.Arrow);
            bool outer = _inVarargFunction, outerDefault = _inDefault;
            _inVarargFunction = parameters.Count > 0 && parameters[parameters.Count - 1].IsVararg;
            _inDefault = false;
            Expr value;
            try { value = ParseExpr(); }
            finally
            {
                _inVarargFunction = outer;
                _inDefault = outerDefault;
            }
            var ret = new ReturnStat(value.Span, new[] { value });
            var block = new Block(value.Span, Array.Empty<Stat>(), ret);
            var body = new FunctionBody(From(start), Array.Empty<TypeParam>(), parameters, returns, block) { HeaderEnd = headerEnd };
            var f = new FunctionExpr(From(start), body) { ArrowAt = arrow.Span.Start };
            _lowerings.Add(f);
            return f;
        }

        /// <summary>Index of the ')' that closes the '(' at token <paramref name="open"/>; -1 when there is none.</summary>
        private int MatchingParen(int open)
        {
            int depth = 0;
            for (int i = open; i < _tokens.Count - 1; i++)
            {
                TokenKind k = _tokens[i].Kind;
                if (k == TokenKind.OpenParen) depth++;
                else if (k == TokenKind.CloseParen && --depth == 0) return i;
            }
            return -1;
        }

        private Expr ParsePrimaryExpr()
        {
            int start = Current.Span.Start;
            if (Kind == TokenKind.Name)
                return new NameExpr(ExpectName());
            if (Kind == TokenKind.OpenParen)
            {
                Token open = Advance();
                Expr inner = ParseExpr();
                ExpectMatch(TokenKind.CloseParen, open);
                return new ParenExpr(From(start), inner);
            }
            throw Error(1012, Current.Span, "Unexpected symbol " + Describe(Current) + ".");
        }

        private Expr ParseSuffixedExpr()
        {
            int start = Current.Span.Start;
            Expr e = ParsePrimaryExpr();
            while (true)
            {
                switch (Kind)
                {
                    case TokenKind.Question when Lluna && Adjacent(Current, PeekToken()) &&
                                                 (PeekToken().Kind == TokenKind.Dot || PeekToken().Kind == TokenKind.Colon):
                    {
                        // v0.10 optional chain: '?.name', '?.[key]', '?:m(args)'
                        int q = Current.Span.Start;
                        Advance(); // ?
                        if (Kind == TokenKind.Colon)
                        {
                            e = ParseMethodCall(start, e, q);
                            break;
                        }
                        Advance(); // .
                        if (Kind == TokenKind.OpenBracket)
                        {
                            Advance();
                            Expr key = ParseExpr();
                            Expect(TokenKind.CloseBracket);
                            e = new IndexExpr(From(start), e, key) { OptionalAt = q };
                        }
                        else
                        {
                            NameNode name = ExpectFieldName();
                            e = new FieldExpr(From(start), e, name) { DotAt = q, OptionalAt = q };
                        }
                        _lowerings.Add(e);
                        break;
                    }
                    case TokenKind.Dot:
                    {
                        int dot = Advance().Span.Start;
                        NameNode name = ExpectFieldName();
                        e = new FieldExpr(From(start), e, name) { DotAt = dot };
                        break;
                    }
                    case TokenKind.OpenBracket:
                    {
                        Advance();
                        Expr key = ParseExpr();
                        Expect(TokenKind.CloseBracket);
                        e = new IndexExpr(From(start), e, key);
                        break;
                    }
                    case TokenKind.Colon:
                        e = ParseMethodCall(start, e, -1);
                        break;
                    case TokenKind.ColonColon when Lluna && PeekToken().Kind == TokenKind.Less:
                    {
                        IReadOnlyList<TypeNode> typeArgs = ParseOptionalCallTypeArgs();
                        int argsStart = Current.Span.Start;
                        List<Expr> args = ParseCallArgs();
                        e = new CallExpr(From(start), e, null, typeArgs, args) { ArgsSpan = From(argsStart) };
                        break;
                    }
                    case TokenKind.OpenParen:
                    case TokenKind.String:
                    case TokenKind.OpenBrace:
                    {
                        int argsStart = Current.Span.Start;
                        List<Expr> args = ParseCallArgs();
                        e = new CallExpr(From(start), e, null, Array.Empty<TypeNode>(), args) { ArgsSpan = From(argsStart) };
                        break;
                    }
                    case TokenKind.Bang when Lluna:
                        Erase(Current.Span.Start, Current.Span.End);
                        Advance();
                        e = new NonNilExpr(From(start), e);
                        break;
                    default:
                        return e;
                }
            }
        }

        /// <summary><c>':' Name [typeargs] args</c>; <paramref name="optional"/> is the position of the <c>?</c> of <c>?:</c> (or -1).</summary>
        private CallExpr ParseMethodCall(int start, Expr target, int optional)
        {
            int colon = Advance().Span.Start;
            NameNode method = ExpectFieldName();
            IReadOnlyList<TypeNode> typeArgs = ParseOptionalCallTypeArgs();
            int argsStart = Current.Span.Start;
            List<Expr> args = ParseCallArgs();
            var call = new CallExpr(From(start), target, method, typeArgs, args)
                { ColonAt = optional >= 0 ? optional : colon, OptionalAt = optional, ArgsSpan = From(argsStart) };
            if (optional >= 0 || TokenKinds.IsReservedWord(_tokens[IndexAt(method.Span.Start)].Kind)) _lowerings.Add(call);
            return call;
        }

        /// <summary><c>::&lt;T, U&gt;</c> before call arguments; erased.</summary>
        private IReadOnlyList<TypeNode> ParseOptionalCallTypeArgs()
        {
            if (!Lluna || Kind != TokenKind.ColonColon || PeekToken().Kind != TokenKind.Less)
                return Array.Empty<TypeNode>();
            int start = Current.Span.Start;
            Advance(); // ::
            List<TypeNode> list = ParseTypeArgs();
            Erase(start, LastEnd);
            return list;
        }

        private List<Expr> ParseCallArgs()
        {
            int start = Current.Span.Start;
            switch (Kind)
            {
                case TokenKind.String:
                    Advance();
                    return new List<Expr> { new LiteralExpr(From(start), LiteralKind.String) };
                case TokenKind.OpenBrace:
                    return new List<Expr> { ParseTable() };
                case TokenKind.OpenParen:
                {
                    Token open = Advance();
                    var args = Kind == TokenKind.CloseParen ? new List<Expr>() : ParseExprList();
                    ExpectMatch(TokenKind.CloseParen, open);
                    return args;
                }
                default:
                    throw Error(1010, Current.Span, "Expected function arguments, found " + Describe(Current) + ".");
            }
        }

        private TableExpr ParseTable()
        {
            int start = Current.Span.Start;
            Token open = Expect(TokenKind.OpenBrace);
            var fields = new List<TableField>();
            while (Kind != TokenKind.CloseBrace)
            {
                int fieldStart = Current.Span.Start;
                if (Kind == TokenKind.OpenBracket)
                {
                    Advance();
                    Expr key = ParseExpr();
                    Expect(TokenKind.CloseBracket);
                    Expect(TokenKind.Equal);
                    Expr value = ParseExpr();
                    fields.Add(new TableField(From(fieldStart), TableFieldKind.Keyed, key, null, value));
                }
                else if ((Kind == TokenKind.Name || Lluna && TokenKinds.IsReservedWord(Kind)) && PeekToken().Kind == TokenKind.Equal)
                {
                    NameNode name = ExpectFieldName();
                    Advance(); // =
                    Expr value = ParseExpr();
                    fields.Add(new TableField(From(fieldStart), TableFieldKind.Named, null, name, value));
                }
                else
                {
                    Expr value = ParseExpr();
                    fields.Add(new TableField(From(fieldStart), TableFieldKind.Positional, null, null, value));
                }
                if (!Accept(TokenKind.Comma) && !Accept(TokenKind.Semicolon))
                    break;
            }
            ExpectMatch(TokenKind.CloseBrace, open);
            return new TableExpr(From(start), fields);
        }

        // ------------------------------------------------------------ types

        private TypeNode ParseType()
        {
            Enter();
            try
            {
                int start = Current.Span.Start;
                bool leading = Accept(TokenKind.Pipe);
                TypeNode first = ParseIntersectionType();
                if (Kind != TokenKind.Pipe)
                    return leading ? new UnionType(From(start), new[] { first }) : first;
                var members = new List<TypeNode> { first };
                while (Accept(TokenKind.Pipe))
                    members.Add(ParseIntersectionType());
                return new UnionType(From(start), members);
            }
            finally
            {
                Leave();
            }
        }

        private TypeNode ParseIntersectionType()
        {
            int start = Current.Span.Start;
            TypeNode first = ParsePostfixType();
            if (Kind != TokenKind.Ampersand) return first;
            var members = new List<TypeNode> { first };
            while (Accept(TokenKind.Ampersand))
                members.Add(ParsePostfixType());
            return new IntersectionType(From(start), members);
        }

        private TypeNode ParsePostfixType()
        {
            Enter();
            try
            {
                int start = Current.Span.Start;
                return ParsePostfixTail(start, ParsePrimaryType());
            }
            finally
            {
                Leave();
            }
        }

        private TypeNode ParsePostfixTail(int start, TypeNode t)
        {
            while (true)
            {
                if (Kind == TokenKind.Question)
                {
                    Advance();
                    t = new OptionalType(From(start), t);
                }
                else if (Kind == TokenKind.OpenBracket && !Current.StartsLine) // R10
                {
                    Advance();
                    if (Accept(TokenKind.CloseBracket))
                    {
                        t = new ArrayType(From(start), t);
                    }
                    else
                    {
                        TypeNode key = ParseType();
                        Expect(TokenKind.CloseBracket);
                        t = new IndexedAccessType(From(start), t, key);
                    }
                }
                else
                {
                    return t;
                }
            }
        }

        private TypeNode ParsePrimaryType()
        {
            int start = Current.Span.Start;
            switch (Kind)
            {
                case TokenKind.Nil:
                    Advance();
                    return new LiteralType(From(start), LiteralKind.Nil);
                case TokenKind.True:
                    Advance();
                    return new LiteralType(From(start), LiteralKind.True);
                case TokenKind.False:
                    Advance();
                    return new LiteralType(From(start), LiteralKind.False);
                case TokenKind.Number:
                    Advance();
                    return new LiteralType(From(start), LiteralKind.Number);
                case TokenKind.Minus when PeekToken().Kind == TokenKind.Number:
                    Advance();
                    Advance();
                    return new LiteralType(From(start), LiteralKind.Number);
                case TokenKind.String:
                    Advance();
                    return new LiteralType(From(start), LiteralKind.String);
                case TokenKind.OpenBrace:
                    return ParseShapeType();
                case TokenKind.OpenBracket:
                {
                    Advance();
                    var elements = new List<TypeNode> { ParseType() };
                    while (Accept(TokenKind.Comma))
                        elements.Add(ParseType());
                    Expect(TokenKind.CloseBracket);
                    return new TupleType(From(start), elements);
                }
                case TokenKind.OpenParen:
                {
                    Token open = Advance();
                    if (Accept(TokenKind.CloseParen))
                        return new ParenType(From(start), null);
                    TypeNode inner = ParseType();
                    ExpectMatch(TokenKind.CloseParen, open);
                    return new ParenType(From(start), inner);
                }
                case TokenKind.Function:
                    // 'function' is a reserved word, so it can only mean Lua's 'function' type.
                    Advance();
                    return new NamedType(From(start), new[] { new NameNode(TextSpan.FromBounds(start, LastEnd)) },
                        Array.Empty<TypeNode>());
                case TokenKind.Name:
                {
                    Token next = PeekToken();
                    if (IsWord("fun") && (next.Kind == TokenKind.OpenParen || next.Kind == TokenKind.Less))
                        return ParseFunctionType();
                    if (IsWord("readonly") && StartsType(next))
                    {
                        Advance();
                        return new OperatorType(From(start), TypeOperator.Readonly, ParsePostfixType());
                    }
                    if (IsWord("keyof") && StartsType(next))
                    {
                        Advance();
                        return new OperatorType(From(start), TypeOperator.Keyof, ParsePostfixType());
                    }
                    if (IsWord("distinct") && StartsType(next))
                    {
                        Advance();
                        bool opaque = IsWord("opaque") && StartsType(PeekToken()) && AcceptWord("opaque");
                        TypeNode operand = ParseType();
                        return new OperatorType(From(start), opaque ? TypeOperator.DistinctOpaque : TypeOperator.Distinct, operand);
                    }
                    if (IsWord("typeof") && next.Kind == TokenKind.Name)
                    {
                        Advance();
                        var path = new List<NameNode> { ExpectName() };
                        while (Accept(TokenKind.Dot))
                            path.Add(ExpectName());
                        return new TypeofType(From(start), path);
                    }
                    NamedType named = ParseNamedType();
                    if (IsWord("range") && !Current.StartsLine && StartsBound(PeekToken()))
                    {
                        Advance();
                        LiteralType low = ParseBound();
                        Expect(TokenKind.DotDot);
                        LiteralType high = ParseBound();
                        return new RangeType(From(start), named, low, high);
                    }
                    return named;
                }
                default:
                    throw Error(1022, Current.Span, "Expected a type, found " + Describe(Current) + ".");
            }
        }

        private static bool StartsBound(Token t) => t.Kind == TokenKind.Number || t.Kind == TokenKind.Minus;

        /// <summary>A bound of a range: <c>['-'] Number</c>.</summary>
        private LiteralType ParseBound()
        {
            int start = Current.Span.Start;
            Accept(TokenKind.Minus);
            Expect(TokenKind.Number);
            return new LiteralType(From(start), LiteralKind.Number);
        }

        private static bool StartsType(Token t)
        {
            switch (t.Kind)
            {
                case TokenKind.Name: case TokenKind.Nil: case TokenKind.True: case TokenKind.False:
                case TokenKind.Number: case TokenKind.String: case TokenKind.OpenBrace: case TokenKind.OpenBracket:
                case TokenKind.OpenParen: case TokenKind.Minus: case TokenKind.Function:
                    return true;
                default:
                    return false;
            }
        }

        private NamedType ParseNamedType()
        {
            int start = Current.Span.Start;
            var path = new List<NameNode> { ExpectName() };
            while (Kind == TokenKind.Dot && PeekToken().Kind == TokenKind.Name)
            {
                Advance();
                path.Add(ExpectName());
            }
            IReadOnlyList<TypeNode> args = Kind == TokenKind.Less ? ParseTypeArgs() : (IReadOnlyList<TypeNode>)Array.Empty<TypeNode>();
            return new NamedType(From(start), path, args);
        }

        private List<TypeNode> ParseTypeArgs()
        {
            Expect(TokenKind.Less);
            var list = new List<TypeNode> { ParseType() };
            while (Accept(TokenKind.Comma))
                list.Add(ParseType());
            ExpectCloseAngle();
            return list;
        }

        private List<TypeParam> ParseTypeParams()
        {
            Expect(TokenKind.Less);
            var list = new List<TypeParam>();
            do
            {
                int start = Current.Span.Start;
                Variance variance = Variance.Inferred;
                if (Kind == TokenKind.In && PeekToken().Kind == TokenKind.Name)
                {
                    Advance();
                    variance = Variance.In;
                }
                else if (IsWord("out") && PeekToken().Kind == TokenKind.Name)
                {
                    Advance();
                    variance = Variance.Out;
                }
                NameNode name = ExpectName();
                TypeNode? constraint = Accept(TokenKind.Colon) ? ParseType() : null;
                TypeNode? def = Accept(TokenKind.Equal) ? ParseType() : null;
                list.Add(new TypeParam(From(start), name, variance, constraint, def));
            } while (Accept(TokenKind.Comma));
            ExpectCloseAngle();
            return list;
        }

        private FunctionType ParseFunctionType()
        {
            int start = Current.Span.Start;
            Advance(); // fun
            IReadOnlyList<TypeParam> typeParams = Kind == TokenKind.Less ? ParseTypeParams() : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
            Expect(TokenKind.OpenParen);
            List<Param> parameters = ParseParamList(typeOnly: true);
            Expect(TokenKind.CloseParen);
            ReturnType? returns = Accept(TokenKind.Colon) ? ParseReturnType() : null;
            return new FunctionType(From(start), typeParams, parameters, returns);
        }

        /// <summary><c>rettype ::= type | '(' [rtlist] ')'</c>; a parenthesised single type is a one-value list.</summary>
        private ReturnType ParseReturnType()
        {
            int start = Current.Span.Start;
            if (Kind != TokenKind.OpenParen)
            {
                TypeNode single = ParseType();
                return new ReturnType(From(start), new[] { single }, null, false);
            }
            ReturnType first = ParsePack();
            if (Kind != TokenKind.Pipe) return first;
            // '(A) | (B, C)': linked results (plan §12.3); '(A) | B' and '(A) | (B)' stay one union type
            var alternatives = new List<ReturnType> { first };
            while (Accept(TokenKind.Pipe))
            {
                int at = Current.Span.Start;
                alternatives.Add(Kind == TokenKind.OpenParen ? ParsePack() : new ReturnType(From(at), new[] { ParseIntersectionType() }, null, false));
            }
            bool values = true;
            foreach (ReturnType r in alternatives) if (r.Types.Count != 1 || r.HasVararg) values = false;
            if (!values) return new ReturnType(From(start), alternatives);
            var members = new List<TypeNode>();
            foreach (ReturnType r in alternatives) members.Add(r.Types[0]);
            return new ReturnType(From(start), new TypeNode[] { new UnionType(From(start), members) }, null, false);
        }

        /// <summary>One parenthesized result list; <c>(A)[]</c>, <c>(A)?</c> and <c>(A) &amp; B</c> are a single type.</summary>
        private ReturnType ParsePack()
        {
            int start = Current.Span.Start;
            Token open = Advance();
            var types = new List<TypeNode>();
            TypeNode? varargType = null;
            bool hasVararg = false;
            if (Kind != TokenKind.CloseParen)
            {
                while (true)
                {
                    if (Accept(TokenKind.DotDotDot))
                    {
                        hasVararg = true;
                        varargType = Accept(TokenKind.Colon) ? ParseType() : null;
                        break;
                    }
                    types.Add(ParseType());
                    if (!Accept(TokenKind.Comma)) break;
                }
            }
            ExpectMatch(TokenKind.CloseParen, open);
            // '(A)' followed by type operators, e.g. '(A | B)[]', is a single type after all: continue it.
            if (types.Count == 1 && !hasVararg && (Kind == TokenKind.OpenBracket && !Current.StartsLine ||
                                                   Kind == TokenKind.Question || Kind == TokenKind.Ampersand))
            {
                TypeNode t = ParsePostfixTail(start, new ParenType(From(start), types[0]));
                if (Kind == TokenKind.Ampersand)
                {
                    var parts = new List<TypeNode> { t };
                    while (Accept(TokenKind.Ampersand)) parts.Add(ParsePostfixType());
                    t = new IntersectionType(From(start), parts);
                }
                return new ReturnType(From(start), new[] { t }, null, false);
            }
            return new ReturnType(From(start), types, varargType, hasVararg);
        }

        /// <summary>Finishes a type whose first operand is already parsed: postfix, then '&amp;', then '|'.</summary>
        private TypeNode ContinueType(int start, TypeNode first)
        {
            TypeNode t = ParsePostfixTail(start, first);
            if (Kind == TokenKind.Ampersand)
            {
                var parts = new List<TypeNode> { t };
                while (Accept(TokenKind.Ampersand))
                    parts.Add(ParsePostfixType());
                t = new IntersectionType(From(start), parts);
            }
            if (Kind == TokenKind.Pipe)
            {
                var members = new List<TypeNode> { t };
                while (Accept(TokenKind.Pipe))
                    members.Add(ParseIntersectionType());
                t = new UnionType(From(start), members);
            }
            return t;
        }

        private ShapeType ParseShapeType()
        {
            int start = Current.Span.Start;
            Token open = Expect(TokenKind.OpenBrace);
            var members = new List<MemberNode>();
            while (Kind != TokenKind.CloseBrace)
            {
                int memberStart = Current.Span.Start;
                if (Kind == TokenKind.OpenBracket)
                {
                    Advance();
                    TypeNode key = ParseType();
                    Expect(TokenKind.CloseBracket);
                    Expect(TokenKind.Colon);
                    TypeNode value = ParseType();
                    members.Add(Member(memberStart, MemberKind.IndexSignature, Modifiers.None, null, false, value, key));
                }
                else
                {
                    Modifiers mods = IsWord("readonly") && (PeekToken().Kind == TokenKind.Name || TokenKinds.IsReservedWord(PeekToken().Kind)) &&
                                     AcceptWord("readonly")
                        ? Modifiers.Readonly
                        : Modifiers.None;
                    NameNode name = ExpectFieldName();
                    bool optional = Accept(TokenKind.Question);
                    Expect(TokenKind.Colon);
                    TypeNode type = ParseType();
                    members.Add(Member(memberStart, MemberKind.Field, mods, name, optional, type, null));
                }
                if (!Accept(TokenKind.Comma) && !Accept(TokenKind.Semicolon))
                    break;
            }
            ExpectMatch(TokenKind.CloseBrace, open);
            return new ShapeType(From(start), members);
        }

        private MemberNode Member(int start, MemberKind kind, Modifiers mods, NameNode? name, bool optional, TypeNode? type,
            TypeNode? key) =>
            new MemberNode(From(start), kind, mods, name, optional, Array.Empty<TypeParam>(), Array.Empty<Param>(), type, key,
                null, null);

        // ------------------------------------------------------------ declarations

        /// <summary>Is the token at <paramref name="offset"/> from the current one a declaration word?</summary>
        private bool IsDeclarationWord(int offset)
        {
            Token t = PeekToken(offset);
            return IsWord(t, "type") || IsWord(t, "interface") || IsWord(t, "class") || IsWord(t, "enum") ||
                   IsWord(t, "abstract") && IsWord(PeekToken(offset + 1), "class") && !PeekToken(offset + 1).StartsLine;
        }

        /// <summary>R1/R2: the declared name follows on the same line (after 'abstract class' when that is the word).</summary>
        private bool IsNameOnSameLine(int offset)
        {
            if (IsWord(PeekToken(offset - 1), "abstract")) offset++;
            Token t = PeekToken(offset);
            return t.Kind == TokenKind.Name && !t.StartsLine;
        }

        private Stat ParseAttributedDeclaration()
        {
            int start = Current.Span.Start;
            List<AttributeNode> attributes = ParseAttributeList();
            if (Kind == TokenKind.Local && IsDeclarationWord(1))
            {
                Advance();
                return ParseDeclarationBody(start, attributes, ExportMode.Local);
            }
            if (Kind == TokenKind.Function || (Kind == TokenKind.Local && PeekToken().Kind == TokenKind.Function) ||
                (IsWord("global") && PeekToken().Kind == TokenKind.Function))
            {
                int attributesEnd = LastEnd;
                Stat f = ParseStatement();
                Erase(start, attributesEnd); // attributes are compile-time only
                if (f is FunctionStat fs) fs.Attributes = attributes;
                else if (f is NamedFunctionStat nf) nf.Attributes = attributes;
                return f;
            }
            Stat? decl = Kind == TokenKind.Name ? TryParseDeclaration(start, attributes) : null;
            if (decl == null)
                throw Error(1010, Current.Span, "Expected a declaration after an attribute, found " + Describe(Current) + ".");
            return decl;
        }

        /// <summary>Attributes before a member of a class, interface or declared class (erased; plan §12.5 '@deprecated').</summary>
        private IReadOnlyList<AttributeNode> ParseMemberAttributes()
        {
            if (Kind != TokenKind.At) return Array.Empty<AttributeNode>();
            int start = Current.Span.Start;
            List<AttributeNode> attributes = ParseAttributeList();
            Erase(start, LastEnd);
            return attributes;
        }

        private List<AttributeNode> ParseAttributeList()
        {
            var attributes = new List<AttributeNode>();
            while (Kind == TokenKind.At)
            {
                int attrStart = Current.Span.Start;
                Advance();
                NameNode name = ExpectName();
                IReadOnlyList<Expr> args = Array.Empty<Expr>();
                if (Kind == TokenKind.OpenParen && !Current.StartsLine)
                {
                    Token open = Advance();
                    args = Kind == TokenKind.CloseParen ? new List<Expr>() : ParseExprList();
                    ExpectMatch(TokenKind.CloseParen, open);
                }
                attributes.Add(new AttributeNode(From(attrStart), name, args));
            }
            return attributes;
        }

        /// <summary>R1: a contextual word followed by the right token starts a declaration; otherwise null.</summary>
        private Stat? TryParseDeclaration(int start, IReadOnlyList<AttributeNode> attributes)
        {
            Token next = PeekToken();
            if (IsWord("export") && !next.StartsLine && IsDeclarationWord(1) && IsNameOnSameLine(2))
            {
                Advance();
                return ParseDeclarationBody(start, attributes, ExportMode.Export);
            }
            if (IsWord("declare") && !next.StartsLine && (next.Kind == TokenKind.Function || IsWord(next, "global") || IsWord(next, "type") ||
                                      IsWord(next, "class") || IsWord(next, "enum") || IsWord(next, "extension") ||
                                      IsWord(next, "module")))
                return ParseDeclare(start, attributes);
            if (IsDeclarationWord(0) && IsNameOnSameLine(1))
                return ParseDeclarationBody(start, attributes, ExportMode.Default);
            return null;
        }

        private void CheckTopLevel(Token word)
        {
            if (_blockDepth > 1)
                _diagnostics.Error(1023, word.Span,
                    "Declarations ('" + _source.ToString(word.Span) + "') are only allowed at the top level of a chunk.");
        }

        /// <summary>At <c>type</c>/<c>interface</c>/<c>class</c>/<c>abstract class</c>/<c>enum</c>.</summary>
        private Stat ParseDeclarationBody(int start, IReadOnlyList<AttributeNode> attributes, ExportMode export)
        {
            Token word = Current;
            CheckTopLevel(word);
            if (AcceptWord("type"))
            {
                NameNode name = ExpectName();
                IReadOnlyList<TypeParam> tps = Kind == TokenKind.Less ? ParseTypeParams() : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
                Expect(TokenKind.Equal);
                TypeNode type = ParseType();
                Erase(start, LastEnd);
                return new TypeAliasDecl(From(start), attributes, export, name, tps, type);
            }
            if (AcceptWord("interface"))
            {
                NameNode name = ExpectName();
                IReadOnlyList<TypeParam> tps = Kind == TokenKind.Less ? ParseTypeParams() : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
                var extends = new List<TypeNode>();
                if (AcceptWord("extends"))
                {
                    do extends.Add(ParseNamedType());
                    while (Accept(TokenKind.Comma));
                }
                List<MemberNode> members = ParseSignatureMembers(word);
                Erase(start, LastEnd);
                return new InterfaceDecl(From(start), attributes, export, name, tps, extends, members);
            }
            if (AcceptWord("enum"))
                return ParseEnum(start, word, attributes, export, declared: false);
            bool isAbstract = AcceptWord("abstract");
            if (!AcceptWord("class"))
                throw Error(1010, Current.Span, "Expected 'class', found " + Describe(Current) + ".");
            return ParseClass(start, word, attributes, export, isAbstract);
        }

        private Stat ParseEnum(int start, Token word, IReadOnlyList<AttributeNode> attributes, ExportMode export, bool declared)
        {
            NameNode name = ExpectName();
            NameNode? baseType = null;
            if (Accept(TokenKind.Colon))
            {
                if (!IsWord("integer") && !IsWord("string"))
                    throw Error(1010, Current.Span, "Expected 'integer' or 'string', found " + Describe(Current) + ".");
                baseType = ExpectName();
            }
            var items = new List<EnumItem>();
            do
            {
                int itemStart = Current.Span.Start;
                NameNode itemName = ExpectName();
                Expr? value = null;
                if (Accept(TokenKind.Equal))
                {
                    int valueStart = Current.Span.Start;
                    if (Kind == TokenKind.String)
                    {
                        Advance();
                        value = new LiteralExpr(From(valueStart), LiteralKind.String);
                    }
                    else
                    {
                        bool negative = Accept(TokenKind.Minus);
                        Token number = Expect(TokenKind.Number);
                        Expr literal = new LiteralExpr(number.Span, LiteralKind.Number);
                        value = negative ? new UnaryExpr(From(valueStart), TokenKind.Minus, literal) : literal;
                    }
                }
                items.Add(new EnumItem(From(itemStart), itemName, value));
                Accept(TokenKind.Comma);
            } while (Kind != TokenKind.End);
            ExpectMatch(TokenKind.End, word);
            var decl = new EnumDecl(From(start), attributes, export, name, declared, baseType, items);
            if (declared) Erase(start, LastEnd);
            else _lowerings.Add(decl);
            return decl;
        }

        private Stat ParseClass(int start, Token word, IReadOnlyList<AttributeNode> attributes, ExportMode export, bool isAbstract)
        {
            NameNode name = ExpectName();
            IReadOnlyList<TypeParam> tps = Kind == TokenKind.Less ? ParseTypeParams() : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
            TypeNode? extends = AcceptWord("extends") ? ParseNamedType() : null;
            var implements = new List<TypeNode>();
            if (AcceptWord("implements"))
            {
                do implements.Add(ParseNamedType());
                while (Accept(TokenKind.Comma));
            }
            int headerEnd = LastEnd;
            var members = new List<MemberNode>();
            while (Kind != TokenKind.End)
            {
                if (Kind == TokenKind.EndOfFile)
                    break;
                IReadOnlyList<AttributeNode> memberAttributes = ParseMemberAttributes();
                MemberNode member = ParseClassMember();
                member.Attributes = memberAttributes;
                members.Add(member);
            }
            ExpectMatch(TokenKind.End, word);
            var decl = new ClassDecl(From(start), attributes, export, name, isAbstract, false, tps, extends, implements, members) { HeaderEnd = headerEnd };
            _lowerings.Add(decl);
            return decl;
        }

        private Modifiers ParseModifiers()
        {
            Modifiers mods = Modifiers.None;
            while (Kind == TokenKind.Name && PeekToken().Kind == TokenKind.Name)
            {
                Modifiers m = IsWord("private") ? Modifiers.Private
                    : IsWord("protected") ? Modifiers.Protected
                    : IsWord("public") ? Modifiers.Public
                    : IsWord("static") ? Modifiers.Static
                    : IsWord("readonly") ? Modifiers.Readonly
                    : IsWord("override") ? Modifiers.Override
                    : IsWord("abstract") ? Modifiers.Abstract
                    : Modifiers.None;
                if (m == Modifiers.None) break;
                Advance();
                mods |= m;
            }
            return mods;
        }

        private MemberNode ParseClassMember()
        {
            int start = Current.Span.Start;
            Modifiers mods = ParseModifiers();
            Token next = PeekToken();
            if (IsWord("new") && next.Kind == TokenKind.OpenParen)
            {
                Token opener = Advance();
                return ParseMethodLike(start, MemberKind.Constructor, mods, null, withBody: true, opener);
            }
            if ((IsWord("get") || IsWord("set")) && next.Kind == TokenKind.Name && PeekToken(2).Kind == TokenKind.OpenParen)
            {
                MemberKind kind = IsWord("get") ? MemberKind.Getter : MemberKind.Setter;
                Token opener = Advance();
                NameNode accessor = ExpectName();
                return ParseMethodLike(start, kind, mods, accessor, withBody: true, opener);
            }
            Token nameToken = Current;
            NameNode name = ExpectName();
            if (Kind == TokenKind.OpenParen || Kind == TokenKind.Less)
                return ParseMethodLike(start, MemberKind.Method, mods, name, withBody: (mods & Modifiers.Abstract) == 0, nameToken);
            bool optional = Accept(TokenKind.Question);
            Expect(TokenKind.Colon);
            TypeNode type = ParseType();
            Expr? value = Accept(TokenKind.Equal) ? ParseExpr() : null;
            return new MemberNode(From(start), MemberKind.Field, mods, name, optional, Array.Empty<TypeParam>(),
                Array.Empty<Param>(), type, null, value, null);
        }

        /// <summary>Method, constructor, getter or setter of a class: real parameters and, with a body, a block.</summary>
        private MemberNode ParseMethodLike(int start, MemberKind kind, Modifiers mods, NameNode? name, bool withBody, Token opener)
        {
            IReadOnlyList<TypeParam> tps = kind == MemberKind.Method && Kind == TokenKind.Less
                ? ParseErasedTypeParams()
                : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
            int openParen = Current.Span.Start;
            Expect(TokenKind.OpenParen);
            List<Param> parameters = ParseParamList(typeOnly: false);
            Expect(TokenKind.CloseParen);
            int closeParen = LastEnd;
            if (kind == MemberKind.Getter && parameters.Count != 0)
                throw Error(1010, parameters[0].Span, "Expected ')', found " + Describe(_tokens[IndexAt(parameters[0].Span.Start)]) + ".");
            if (kind == MemberKind.Setter && (parameters.Count != 1 || parameters[0].IsVararg))
                throw Error(1010, TextSpan.FromBounds(start, LastEnd), "Expected one parameter in a setter.");
            ReturnType? returns = null;
            TypeNode? type = null;
            if (kind == MemberKind.Getter)
            {
                int colon = Current.Span.Start;
                Expect(TokenKind.Colon);
                type = ParseType();
                Erase(colon, LastEnd);
            }
            else if (Kind == TokenKind.Colon)
            {
                if (kind != MemberKind.Method)
                    throw Error(1010, Current.Span, "Expected a body, found ':' (constructors and setters have no return type).");
                int colon = Current.Span.Start;
                Advance();
                returns = ParseReturnType();
                Erase(colon, LastEnd);
            }
            int headerEnd = LastEnd;
            Block? body = null;
            if (!withBody)
                foreach (Param p in parameters)
                    if (p.Default != null)
                        NoBodyDefault(p.Name!, p.Default.Span);
            if (withBody)
            {
                bool outer = _inVarargFunction;
                _inVarargFunction = parameters.Count > 0 && parameters[parameters.Count - 1].IsVararg;
                try
                {
                    body = ParseBlock();
                    ExpectMatch(TokenKind.End, opener);
                }
                finally
                {
                    _inVarargFunction = outer;
                }
            }
            var member = new MemberNode(From(start), kind, mods, name, false, tps, parameters, type, null, null, body, returns)
            {
                OpenParen = openParen,
                CloseParen = closeParen,
            };
            if (body != null)
                member.Function = new FunctionBody(TextSpan.FromBounds(openParen, LastEnd), tps, parameters,
                    kind == MemberKind.Getter ? new ReturnType(type!.Span, new[] { type }, null, false) : returns, body) { HeaderEnd = headerEnd };
            return member;
        }

        /// <summary>Index of the first token that starts at or after <paramref name="position"/> (binary search).</summary>
        private int IndexAt(int position)
        {
            int lo = 0, hi = _tokens.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (_tokens[mid].Span.Start < position) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        /// <summary>Members of an interface, declared class or extension (no bodies), up to the matching <c>end</c>.</summary>
        private List<MemberNode> ParseSignatureMembers(Token open)
        {
            var members = new List<MemberNode>();
            IReadOnlyList<AttributeNode> attributes = Array.Empty<AttributeNode>();
            int attributed = -1; // the member the attributes belong to
            while (true)
            {
                if (attributed >= 0 && attributed < members.Count) members[attributed].Attributes = attributes;
                if (Kind == TokenKind.End || Kind == TokenKind.EndOfFile) break;
                attributes = ParseMemberAttributes();
                attributed = members.Count;
                int start = Current.Span.Start;
                if (Kind == TokenKind.OpenBracket)
                {
                    Advance();
                    TypeNode key = ParseType();
                    Expect(TokenKind.CloseBracket);
                    Expect(TokenKind.Colon);
                    TypeNode value = ParseType();
                    members.Add(Member(start, MemberKind.IndexSignature, Modifiers.None, null, false, value, key));
                    continue;
                }
                if (Kind == TokenKind.OpenParen)
                {
                    FunctionType call = ParseSignatureTail(start);
                    members.Add(new MemberNode(From(start), MemberKind.CallSignature, Modifiers.None, null, false,
                        call.TypeParams, call.Parameters, call, null, null, null));
                    continue;
                }
                Modifiers mods = IsWord("readonly") && PeekToken().Kind == TokenKind.Name && AcceptWord("readonly")
                    ? Modifiers.Readonly
                    : Modifiers.None;
                NameNode name = ExpectName();
                if (Kind == TokenKind.OpenParen || Kind == TokenKind.Less)
                {
                    if (mods != Modifiers.None)
                        throw Error(1010, Current.Span, "Expected ':', found " + Describe(Current) + " ('readonly' is for fields).");
                    FunctionType sig = ParseSignatureTail(start);
                    members.Add(new MemberNode(From(start), MemberKind.Method, mods, name, false, sig.TypeParams,
                        sig.Parameters, sig, null, null, null));
                    continue;
                }
                bool optional = Accept(TokenKind.Question);
                Expect(TokenKind.Colon);
                TypeNode type = ParseType();
                members.Add(Member(start, MemberKind.Field, mods, name, optional, type, null));
            }
            ExpectMatch(TokenKind.End, open);
            return members;
        }

        /// <summary><c>[typeparams] '(' [ftparams] ')' [':' rettype]</c> as a function type.</summary>
        private FunctionType ParseSignatureTail(int start)
        {
            IReadOnlyList<TypeParam> tps = Kind == TokenKind.Less ? ParseTypeParams() : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
            Expect(TokenKind.OpenParen);
            List<Param> parameters = ParseParamList(typeOnly: true);
            Expect(TokenKind.CloseParen);
            ReturnType? returns = Accept(TokenKind.Colon) ? ParseReturnType() : null;
            return new FunctionType(From(start), tps, parameters, returns);
        }

        private Stat ParseDeclare(int start, IReadOnlyList<AttributeNode> attributes)
        {
            Token word = Advance(); // declare
            CheckTopLevel(word);
            Stat result;
            if (Kind == TokenKind.Function)
            {
                Advance();
                var path = new List<NameNode> { ExpectName() };
                NameNode? method = null;
                while (Accept(TokenKind.Dot))
                    path.Add(ExpectName());
                if (Accept(TokenKind.Colon))
                    method = ExpectName();
                FunctionType sig = ParseSignatureTail(Current.Span.Start);
                result = new DeclareFunctionDecl(From(start), attributes, path, method, sig);
            }
            else if (AcceptWord("global"))
            {
                NameNode name = ExpectName();
                Expect(TokenKind.Colon);
                TypeNode type = ParseType();
                result = new DeclareGlobalDecl(From(start), attributes, name, type);
            }
            else if (AcceptWord("type"))
            {
                NameNode name = ExpectName();
                IReadOnlyList<TypeParam> tps = Kind == TokenKind.Less ? ParseTypeParams() : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
                Expect(TokenKind.Equal);
                TypeNode type = ParseType();
                result = new TypeAliasDecl(From(start), attributes, ExportMode.Default, name, tps, type);
            }
            else if (IsWord("class"))
            {
                Token cls = Advance();
                NameNode name = ExpectName();
                IReadOnlyList<TypeParam> tps = Kind == TokenKind.Less ? ParseTypeParams() : (IReadOnlyList<TypeParam>)Array.Empty<TypeParam>();
                TypeNode? extends = AcceptWord("extends") ? ParseNamedType() : null;
                List<MemberNode> members = ParseSignatureMembers(cls);
                result = new ClassDecl(From(start), attributes, ExportMode.Default, name, false, true, tps, extends,
                    Array.Empty<TypeNode>(), members);
            }
            else if (IsWord("enum"))
            {
                Token en = Advance();
                return ParseEnum(start, en, attributes, ExportMode.Default, declared: true);
            }
            else if (IsWord("extension"))
            {
                Token ext = Advance();
                NamedType target = ParseNamedType();
                List<MemberNode> members = ParseSignatureMembers(ext);
                result = new DeclareExtensionDecl(From(start), attributes, target, members);
            }
            else
            {
                Token module = Advance(); // module (checked by TryParseDeclaration)
                Token name = Expect(TokenKind.String);
                var decls = new List<Stat>();
                while (Kind != TokenKind.End && Kind != TokenKind.EndOfFile)
                {
                    int declStart = Current.Span.Start;
                    if (!IsWord("declare"))
                        throw Error(1025, Current.Span, "A .d.lluna file may only contain declarations.");
                    decls.Add(ParseDeclare(declStart, Array.Empty<AttributeNode>()));
                }
                ExpectMatch(TokenKind.End, module);
                result = new DeclareModuleDecl(From(start), attributes, new NameNode(name.Span), decls);
            }
            Erase(start, LastEnd);
            return result;
        }
    }
}
