#nullable enable

using System.Collections.Generic;
using System.Text;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Emit
{
    /// <summary>A replacement of source bytes [Start, End) by <see cref="Text"/>; the line breaks of the range are kept after it.</summary>
    public readonly struct Edit
    {
        public Edit(int start, int end, string text, int order = 0)
        {
            Start = start;
            End = end;
            Text = text;
            Order = order;
        }

        public int Start { get; }
        public int End { get; }
        public string Text { get; }

        /// <summary>Creation order: breaks ties between edits of the same range (insertions at one position).</summary>
        public int Order { get; }
    }

    /// <summary>
    /// The constructs that emit code (plan §4.8, §4.9, §5.5): enum members become literals, enum tables appear only
    /// when the enum is used as a value, <c>assertNever(x)</c> statements disappear. The generated code is written on
    /// the construct's own lines, so line numbers do not move (P3).
    /// </summary>
    internal sealed partial class Lowering
    {
        private readonly SyntaxTree _tree;
        private readonly SourceText _src;
        private readonly BindResult _bind;
        private readonly DiagnosticBag _diagnostics;
        private readonly List<Edit> _edits = new List<Edit>();
        private readonly Dictionary<Symbol, EnumLayout> _enums = new Dictionary<Symbol, EnumLayout>();
        private readonly HashSet<Symbol> _enumValues = new HashSet<Symbol>();

        /// <summary>The file's types (null without them: <c>--!nocheck</c>, or a caller that passes none).</summary>
        private CheckResult? _check;

        private Lowering(SyntaxTree tree, BindResult bind, DiagnosticBag diagnostics)
        {
            _tree = tree;
            _src = tree.Source;
            _bind = bind;
            _diagnostics = diagnostics;
        }

        /// <summary>The edits for <paramref name="tree"/>, in no particular order and never overlapping.</summary>
        public static List<Edit> Lower(SyntaxTree tree, BindResult bind, DiagnosticBag diagnostics,
            IReadOnlyDictionary<IsExpr, IsTest[]>? isTests = null, IReadOnlyDictionary<string, EnumLayout>? hostEnums = null,
            IReadOnlyDictionary<ClassDecl, string>? baseExpressions = null, CheckResult? checkedMode = null, CheckResult? check = null)
        {
            var l = new Lowering(tree, bind, diagnostics)
                { _isTests = isTests, _hostEnums = hostEnums, _baseExpressions = baseExpressions, _checked = checkedMode, _check = check ?? checkedMode };
            l.Run();
            return l._edits;
        }

        private void Run()
        {
            IndexClasses();
            foreach (Stat s in _tree.Root.Body.Statements)
                if (s is EnumDecl e && !e.IsDeclared && _bind.Declarations.TryGetValue(e.Name, out Symbol? sym))
                    _enums[sym] = EnumLayout.Read(e, _src, null);
            Block(_tree.Root.Body);
            foreach (Stat s in _tree.Root.Body.Statements)
                if (s is EnumDecl e && !e.IsDeclared) EnumDeclaration(e);
            InsertPrelude();
        }

        private string Text(Node n) => _src.ToString(n.Span);

        private void Replace(TextSpan span, string text) => Replace(span.Start, span.End, text);

        private void Replace(int start, int end, string text) => _edits.Add(new Edit(start, end, text, _order++));

        private int _order;

        /// <summary>The Lua text of an expression on its own (lowered, type syntax blanked); its edits are not kept.</summary>
        private string LoweredText(Expr e)
        {
            int mark = _edits.Count;
            Expr(e);
            List<Edit> own = _edits.GetRange(mark, _edits.Count - mark);
            _edits.RemoveRange(mark, _edits.Count - mark);
            return Encoding.UTF8.GetString(Emitter.Write(_tree, own, e.Span.Start, e.Span.End));
        }

        // ------------------------------------------------------------------ run-time names

        private readonly SortedDictionary<string, string> _runtime = new SortedDictionary<string, string>(System.StringComparer.Ordinal);

        /// <summary>
        /// A local alias of a standard function the generated code calls (<c>setmetatable</c> → <c>__lluna_setmetatable</c>),
        /// declared on line 1: the file's own locals and <c>global</c> declarations cannot hide it.
        /// </summary>
        private string G(string name)
        {
            string alias = "__lluna_" + name.Replace(".", "");
            _runtime[alias] = name;
            return alias;
        }

        // ------------------------------------------------------------------ walk

        private void Block(Block b)
        {
            foreach (Stat s in b.Statements) Statement(s);
            if (b.Return != null) Exprs(b.Return.Values);
        }

        private void Statement(Stat stat)
        {
            switch (stat)
            {
                case AssignStat s:
                    if (s.Targets.Count > 0 && LeadingParen(s.Targets[0])) Replace(s.Span.Start, s.Span.Start, ";");
                    Exprs(s.Targets);
                    Exprs(s.Values);
                    break;
                case CompoundAssignStat s:
                    if (LeadingParen(s.Target)) Replace(s.Span.Start, s.Span.Start, ";");
                    CompoundAssignment(s);
                    break;
                case CallStat s:
                    if (OptionalChain.Has(s.Call))
                    {
                        Chain(s.Call, statement: true);
                        break;
                    }
                    if (s.Call is CallExpr sc && SuperCall(sc, statement: true)) break;
                    if (LeadingParen(s.Call)) Replace(s.Span.Start, s.Span.Start, ";");
                    if (!CallStatement(s)) Expr(s.Call);
                    break;
                case DoStat s:
                    Block(s.Body);
                    break;
                case WhileStat s:
                    Expr(s.Condition);
                    LoopBody(s, s.Body);
                    break;
                case RepeatStat s:
                    LoopBody(s, s.Body);
                    Expr(s.Condition);
                    break;
                case ContinueStat s:
                    if (_loopLabels.Count > 0 && _loopLabels[_loopLabels.Count - 1] > 0)
                        Replace(s.Span, "goto " + ContinueLabel(_loopLabels[_loopLabels.Count - 1]));
                    break;
                case IfStat s:
                    foreach (IfClause c in s.Clauses)
                    {
                        Expr(c.Condition);
                        Block(c.Body);
                    }
                    if (s.Else != null) Block(s.Else);
                    break;
                case MatchStat s:
                    Match(s);
                    break;
                case NumericForStat s:
                    Expr(s.Start);
                    Expr(s.Limit);
                    if (s.Step != null) Expr(s.Step);
                    LoopBody(s, s.Body);
                    break;
                case GenericForStat s:
                    Exprs(s.Values);
                    LoopBody(s, s.Body);
                    break;
                case FunctionStat s:
                    ParamChecks(s.Body, FunctionName(s));
                    Nested(s.Body.Body);
                    break;
                case NamedFunctionStat s:
                    ParamChecks(s.Body, Text(s.Name));
                    Nested(s.Body.Body);
                    break;
                case VarDeclStat s:
                    if (s.IsPattern) Pattern(s);
                    else Exprs(s.Values);
                    break;
                case ReturnStat s:
                    Exprs(s.Values);
                    break;
                case ClassDecl c:
                    ClassBodies(c);
                    break;
            }
        }

        /// <summary>
        /// Whether the lowered statement starting with <paramref name="e"/> starts with a generated <c>(</c> (an optional
        /// chain or an interpolated string at its start): after a statement that ends in an expression, Lua would read it
        /// as a call of that expression, so the statement gets a <c>;</c> first.
        /// </summary>
        private static bool LeadingParen(Expr e)
        {
            for (int depth = 0; depth < 256; depth++)
            {
                if (OptionalChain.Has(e) || e is TemplateExpr) return true;
                switch (e)
                {
                    case FieldExpr f: e = f.Target; continue;
                    case IndexExpr x: e = x.Target; continue;
                    case CallExpr c: e = c.Callee; continue;
                    case NonNilExpr n: e = n.Operand; continue;
                    case CastExpr c: e = c.Operand; continue;
                    default: return false;
                }
            }
            return false;
        }

        private void Exprs(IReadOnlyList<Expr> list)
        {
            foreach (Expr e in list) Expr(e);
        }

        private void Expr(Expr? e)
        {
            switch (e)
            {
                case null:
                    return;
                case NameExpr n:
                    if (EnumOf(n) is Symbol en)
                    {
                        _enumValues.Add(en); // the enum itself as a value: its table is needed
                        if (en.Kind == SymbolKind.FreeGlobal) Replace(n.Span, "(" + EnumTable(_enums[en]) + ")"); // a host enum has no table: build one
                    }
                    else if (_class?.BaseName != null && IsSuper(n)) Replace(n.Span, _class.BaseName);
                    return;
                case FieldExpr f:
                    if (OptionalChain.Has(f))
                    {
                        Chain(f, statement: false);
                        return;
                    }
                    if (EnumConstant(f)) return;
                    Expr(f.Target);
                    KeywordField(f);
                    return;
                case IndexExpr x:
                    if (OptionalChain.Has(x))
                    {
                        Chain(x, statement: false);
                        return;
                    }
                    Expr(x.Target);
                    Expr(x.Key);
                    return;
                case CallExpr c:
                    if (OptionalChain.Has(c))
                    {
                        Chain(c, statement: false);
                        return;
                    }
                    if (IsAssertNever(c))
                    {
                        if (!NeverCheck(c)) Replace(c.Span, "nil"); // never returns: a compile-time check only
                        return;
                    }
                    if (EnumMethod(c) || SuperCall(c, statement: false) || KeywordMethod(c)) return;
                    Expr(c.Callee);
                    Exprs(c.Arguments);
                    return;
                case FunctionExpr f when f.IsArrow:
                    Arrow(f);
                    return;
                case TemplateExpr te:
                    Template(te);
                    return;
                case FunctionExpr f:
                    ParamChecks(f.Body, "anonymous function");
                    Nested(f.Body.Body);
                    return;
                case TableExpr t:
                    foreach (TableField f in t.Fields)
                    {
                        if (f.Name != null && IsKeyword(f.Name)) Replace(f.Name.Span, KeywordKey(Text(f.Name)));
                        Expr(f.Key);
                        Expr(f.Value);
                    }
                    return;
                case BinaryExpr b when b.Op == TokenKind.QuestionQuestion:
                    Coalesce(b);
                    return;
                case BinaryExpr b:
                    Expr(b.Left);
                    Expr(b.Right);
                    return;
                case UnaryExpr u:
                    Expr(u.Operand);
                    return;
                case ParenExpr p:
                    Expr(p.Inner);
                    return;
                case CastExpr c:
                    if (!CastCheck(c)) Expr(c.Operand);
                    return;
                case IsExpr i:
                    IsTest(i);
                    return;
                case NonNilExpr nn:
                    if (!NonNilCheck(nn)) Expr(nn.Operand);
                    return;
            }
        }

        private string FunctionName(FunctionStat s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Path.Count; i++)
            {
                if (i > 0) sb.Append('.');
                sb.Append(Text(s.Path[i]));
            }
            if (s.Method != null) sb.Append(':').Append(Text(s.Method));
            return sb.ToString();
        }

        private void Nested(Block body)
        {
            bool outer = _inNested;
            _inNested = true;
            _loopLabels.Add(0); // 'continue' does not cross a function
            try { Block(body); }
            finally
            {
                _loopLabels.RemoveAt(_loopLabels.Count - 1);
                _inNested = outer;
            }
        }

        // ------------------------------------------------------------------ match (§12.6 D1)

        /// <summary>
        /// <c>match e when A, B then X when is C then Y else Z end</c> →
        /// <c>do local __lluna_m = e if __lluna_m == A or __lluna_m == B then X elseif &lt;C test&gt; then Y else Z end end</c>;
        /// a name subject is tested directly, without the local and the <c>do … end</c>.
        /// </summary>
        private void Match(MatchStat s)
        {
            string operand;
            bool local = !(s.Subject is NameExpr);
            if (local)
            {
                operand = "__lluna_m";
                Replace(s.Span.Start, s.Subject.Span.Start, "do local __lluna_m = ");
                Expr(s.Subject);
            }
            else
            {
                operand = LoweredText(s.Subject).Trim();
                Replace(s.Span.Start, s.Subject.Span.End, "");
            }
            for (int a = 0; a < s.Arms.Count; a++)
            {
                // the cases stay where they are (lowered in place, so their lines do not move): 'when 1, is T then' →
                // 'if m == (1) or <T test on m> then'
                MatchArm arm = s.Arms[a];
                string keyword = a == 0 ? "if " : "elseif ";
                int at = arm.Head.Start;
                bool open = false; // a value case's '(' waits for its ')'
                for (int k = 0; k < arm.Cases.Count; k++)
                {
                    MatchCase c = arm.Cases[k];
                    string lead = (open ? ")" : "") + (k == 0 ? keyword : " or ");
                    if (c.Test != null)
                    {
                        IsTest[]? tests = TestsOf(c.Test);
                        Replace(at, c.Span.End, lead + (tests != null ? IsCondition(tests, operand) : "false"));
                        at = c.Span.End;
                        open = false;
                    }
                    else
                    {
                        bool parens = c.Value is BinaryExpr b && (b.Op == TokenKind.And || b.Op == TokenKind.Or || b.Op == TokenKind.EqualEqual ||
                                                                 b.Op == TokenKind.TildeEqual || b.Op == TokenKind.Less || b.Op == TokenKind.LessEqual ||
                                                                 b.Op == TokenKind.Greater || b.Op == TokenKind.GreaterEqual);
                        Replace(at, c.Value!.Span.Start, lead + operand + (parens ? " == (" : " == "));
                        Expr(c.Value);
                        at = c.Value.Span.End;
                        open = parens;
                    }
                }
                Replace(at, arm.Head.End, (open ? ")" : "") + " then");
                Block(arm.Body);
            }
            if (s.Else != null) Block(s.Else);
            if (local)
            {
                int end = s.Span.End - "end".Length;
                Replace(end, s.Span.End, "end end");
            }
        }

        // ------------------------------------------------------------------ parameter defaults (§12.6 D2)

        /// <summary><c>n: integer = 1</c> → <c>if n == nil then n = 1 end</c> just after the header, before the checked-mode checks.</summary>
        private void Defaults(FunctionBody f)
        {
            if (f.HeaderEnd < 0) return;
            StringBuilder? sb = null;
            foreach (Param p in f.Parameters)
            {
                if (p.Default == null || p.Name == null) continue;
                string name = Text(p.Name);
                (sb ??= new StringBuilder()).Append(" if ").Append(name).Append(" == nil then ").Append(name).Append(" = ")
                    .Append(LoweredText(p.Default)).Append(" end");
            }
            if (sb != null) Replace(f.HeaderEnd, f.HeaderEnd, sb.ToString());
        }

        // ------------------------------------------------------------------ compound assignment (§12.6 D4)

        /// <summary>
        /// <c>x += e</c> → <c>x = x + (e)</c>. A field or index target with a call in it is computed once:
        /// <c>do local __lluna_o, __lluna_k = t, k() __lluna_o[__lluna_k] = __lluna_o[__lluna_k] + (e) end</c>.
        /// </summary>
        private void CompoundAssignment(CompoundAssignStat s)
        {
            string op = TokenKinds.Text(s.Operation.Op)!;
            Expr target = s.Target;
            if ((target is FieldExpr || target is IndexExpr) && HasCall(target))
            {
                string head, place;
                if (target is FieldExpr f)
                {
                    head = "do local __lluna_o = " + OneLine(LoweredText(f.Target)) + " ";
                    place = "__lluna_o" + (TokenKinds.IsReservedWord(Text(f.Name)) ? KeywordKey(Text(f.Name)) : "." + Text(f.Name));
                }
                else
                {
                    var x = (IndexExpr)target;
                    head = "do local __lluna_o, __lluna_k = " + OneLine(LoweredText(x.Target)) + ", " + OneLine(LoweredText(x.Key)) + " ";
                    place = "__lluna_o[__lluna_k]";
                }
                Replace(target.Span.Start, s.Value.Span.Start, head + place + " = " + place + " " + op + " (");
                Expr(s.Value);
                Replace(s.Value.Span.End, s.Value.Span.End, ") end");
                return;
            }
            string read = OneLine(LoweredText(target));
            Expr(target);
            Replace(s.OperatorSpan.Start, s.Value.Span.Start, "= " + read + " " + op + " (");
            Expr(s.Value);
            Replace(s.Value.Span.End, s.Value.Span.End, ")");
        }

        /// <summary>Generated text goes on the statement's line: a target written over several lines is joined.</summary>
        private static string OneLine(string text) => JoinLines(text);

        private static bool HasCall(Expr? e)
        {
            switch (e)
            {
                case CallExpr _: return true;
                case FieldExpr f: return HasCall(f.Target);
                case IndexExpr x: return HasCall(x.Target) || HasCall(x.Key);
                case ParenExpr p: return HasCall(p.Inner);
                case BinaryExpr b: return HasCall(b.Left) || HasCall(b.Right);
                case UnaryExpr u: return HasCall(u.Operand);
                case CastExpr c: return HasCall(c.Operand);
                case NonNilExpr n: return HasCall(n.Operand);
                case IsExpr i: return HasCall(i.Operand);
                case TableExpr t:
                    foreach (TableField tf in t.Fields)
                        if (HasCall(tf.Key) || HasCall(tf.Value)) return true;
                    return false;
                case TemplateExpr te:
                    foreach (Expr v in te.Values)
                        if (HasCall(v)) return true;
                    return false;
                default: return false;
            }
        }

        // ------------------------------------------------------------------ continue (§12.6 D3)

        /// <summary>Per enclosing loop: the number of its 'continue' label, 0 when it has none (or for a function boundary).</summary>
        private readonly List<int> _loopLabels = new List<int>();
        private int _continues;

        private static string ContinueLabel(int n) => "__continue" + n;

        /// <summary>
        /// A loop body; with a 'continue', the label it jumps to goes last in the body (<c>::__continueN::</c> before
        /// <c>end</c>), where Lua lets a goto skip the body's locals. A final <c>return</c> is wrapped in <c>do … end</c>
        /// (a label cannot follow it). A <c>repeat</c> body moves into <c>do … end</c>: a label before <c>until</c> is
        /// still in the scope of the body's locals (so 'until' must not use them, LN1031).
        /// </summary>
        private void LoopBody(Stat loop, Block body)
        {
            int n = _bind.IsContinued(loop) ? ++_continues : 0;
            _loopLabels.Add(n);
            try { Block(body); }
            finally { _loopLabels.RemoveAt(_loopLabels.Count - 1); }
            if (n == 0) return;
            if (body.Return != null)
            {
                Replace(body.Return.Span.Start, body.Return.Span.Start, "do ");
                Replace(body.Return.Span.End, body.Return.Span.End, " end");
            }
            if (loop is RepeatStat)
            {
                int afterRepeat = loop.Span.Start + "repeat".Length;
                Replace(afterRepeat, afterRepeat, " do");
                Replace(body.Span.End, body.Span.End, " ::" + ContinueLabel(n) + ":: end");
            }
            else
            {
                int end = loop.Span.End - "end".Length;
                Replace(end, end, "::" + ContinueLabel(n) + ":: ");
            }
        }

        /// <summary>Statements that lower as a whole; false to walk the call normally.</summary>
        private bool CallStatement(CallStat s)
        {
            if (s.Call is CallExpr c && IsAssertNever(c))
            {
                if (!NeverCheck(c)) Replace(s.Span, ""); // a compile-time check only (an error in checked mode)
                return true;
            }
            if (s.Call is CallExpr m && m.Method != null && m.Callee is NameExpr en && EnumOf(en) != null)
            {
                if (m.Arguments.Count == 0 || IsPure(m.Arguments[0]))
                {
                    Replace(s.Span, ""); // E:values() or E:name(x) as a statement does nothing
                    return true;
                }
                // E:name(f()) still calls f
                Replace(s.Span.Start, s.Span.Start, "do local _ = ");
                Expr(m);
                Replace(s.Span.End, s.Span.End, " end");
                return true;
            }
            return false;
        }

        private bool IsAssertNever(CallExpr c) =>
            c.Method == null && c.Callee is NameExpr n && _src.ToString(n.Name.Span) == "assertNever" &&
            _bind.References.TryGetValue(n.Name, out Reference r) && r.Symbol.Kind == SymbolKind.FreeGlobal;

        /// <summary>Evaluating it has no effect (a literal, a name or a field of names).</summary>
        private static bool IsPure(Expr e) =>
            e is LiteralExpr || e is NameExpr || (e is FieldExpr f && IsPure(f.Target)) || (e is ParenExpr p && IsPure(p.Inner));

        // ------------------------------------------------------------------ enums

        private IReadOnlyDictionary<string, EnumLayout>? _hostEnums;

        /// <summary>The enum a name refers to: one of the file, or a host enum (<c>declare enum</c>, a global).</summary>
        private Symbol? EnumOf(NameExpr n)
        {
            if (!_bind.References.TryGetValue(n.Name, out Reference r)) return null;
            if (_enums.ContainsKey(r.Symbol)) return r.Symbol;
            if (r.Symbol.Kind != SymbolKind.FreeGlobal || _hostEnums == null || !_hostEnums.TryGetValue(r.Symbol.Name, out EnumLayout? layout)) return null;
            _enums[r.Symbol] = layout;
            return r.Symbol;
        }

        /// <summary><c>Stance.Guard</c> → <c>2</c>.</summary>
        private bool EnumConstant(FieldExpr f)
        {
            if (!(f.Target is NameExpr n) || !(EnumOf(n) is Symbol s)) return false;
            EnumLayout layout = _enums[s];
            int i = layout.IndexOf(Text(f.Name));
            if (i < 0)
            {
                _enumValues.Add(s); // 'E.values' as a value, or a missing member: the lookup needs the table
                if (s.Kind == SymbolKind.FreeGlobal) Replace(n.Span, "(" + EnumTable(layout) + ")");
                return true;
            }
            string lua = layout.Members[i].Lua;
            if (NextIsSuffix(f.Span.End)) lua = "(" + lua + ")"; // '"a":upper()', '2..x', '"a"[1]' need parentheses
            Replace(f.Span, lua);
            return true;
        }

        /// <summary>Whether the next significant byte after <paramref name="at"/> continues an expression as a suffix or call.</summary>
        private bool NextIsSuffix(int at)
        {
            System.ReadOnlySpan<byte> src = _src.Bytes;
            while (at < src.Length && (src[at] == (byte)' ' || src[at] == (byte)'\t' || src[at] == (byte)'\n' || src[at] == (byte)'\r')) at++;
            if (at >= src.Length) return false;
            byte b = src[at];
            return b == (byte)'.' || b == (byte)':' || b == (byte)'[' || b == (byte)'(' || b == (byte)'"' || b == (byte)'\'' || b == (byte)'{';
        }

        /// <summary><c>E:values()</c> → a table of the values; <c>E:name(v)</c> → a lookup in a table of names.</summary>
        private bool EnumMethod(CallExpr c)
        {
            if (c.Method == null || !(c.Callee is NameExpr n) || !(EnumOf(n) is Symbol s)) return false;
            EnumLayout layout = _enums[s];
            string method = Text(c.Method);
            if (method == "values")
            {
                Replace(c.Span, "(" + ValuesTable(layout) + ")");
                return true;
            }
            if (method == "name" && c.Arguments.Count == 1)
            {
                Expr arg = c.Arguments[0];
                Replace(c.Span.Start, arg.Span.Start, "(" + NamesTable(layout) + ")[");
                Replace(arg.Span.End, c.Span.End, "]");
                Expr(arg);
                return true;
            }
            return false; // the checker reports other methods
        }

        private static string ValuesTable(EnumLayout layout)
        {
            var sb = new StringBuilder("{ ");
            for (int i = 0; i < layout.Members.Count; i++) sb.Append(i > 0 ? ", " : "").Append(layout.Members[i].Lua);
            return sb.Append(layout.Members.Count > 0 ? " }" : "}").ToString();
        }

        private static string NamesTable(EnumLayout layout)
        {
            var sb = new StringBuilder("{ ");
            for (int i = 0; i < layout.Members.Count; i++)
                sb.Append(i > 0 ? ", " : "").Append("[ ").Append(layout.Members[i].Lua).Append(" ] = ").Append(EnumLayout.Quote(layout.Members[i].Name)); // '[ [[s]] ]'
            return sb.Append(layout.Members.Count > 0 ? " }" : "}").ToString();
        }

        /// <summary>The declaration: nothing, or (used as a value) its table with <c>values</c>/<c>name</c> behind <c>__index</c>.</summary>
        private void EnumDeclaration(EnumDecl e)
        {
            if (!_bind.Declarations.TryGetValue(e.Name, out Symbol? s) || !_enumValues.Contains(s))
            {
                Replace(e.Span, "");
                return;
            }
            EnumLayout layout = _enums[s];
            Replace(e.Span, "local " + layout.Name + " = " + EnumTable(layout) + ";");
        }

        /// <summary>The enum's table: its members, with <c>values</c>/<c>name</c> behind <c>__index</c>.</summary>
        private string EnumTable(EnumLayout layout)
        {
            var sb = new StringBuilder(G("setmetatable")).Append("({ ");
            for (int i = 0; i < layout.Members.Count; i++)
                sb.Append(i > 0 ? ", " : "").Append(layout.Members[i].Name).Append(" = ").Append(layout.Members[i].Lua);
            sb.Append(layout.Members.Count > 0 ? " }" : "}");
            sb.Append(", { __index = { values = function() return ").Append(ValuesTable(layout))
              .Append(" end, name = function(_, v) return (").Append(NamesTable(layout)).Append(")[v] end } })");
            return sb.ToString();
        }
    }
}
