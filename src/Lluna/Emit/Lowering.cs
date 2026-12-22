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
        public Edit(int start, int end, string text)
        {
            Start = start;
            End = end;
            Text = text;
        }

        public int Start { get; }
        public int End { get; }
        public string Text { get; }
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

        private Lowering(SyntaxTree tree, BindResult bind, DiagnosticBag diagnostics)
        {
            _tree = tree;
            _src = tree.Source;
            _bind = bind;
            _diagnostics = diagnostics;
        }

        /// <summary>The edits for <paramref name="tree"/>, in no particular order and never overlapping.</summary>
        public static List<Edit> Lower(SyntaxTree tree, BindResult bind, DiagnosticBag diagnostics,
            IReadOnlyDictionary<IsExpr, IsTest[]>? isTests = null)
        {
            var l = new Lowering(tree, bind, diagnostics) { _isTests = isTests };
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
            InsertIsHelper();
        }

        private string Text(Node n) => _src.ToString(n.Span);

        private void Replace(TextSpan span, string text) => _edits.Add(new Edit(span.Start, span.End, text));

        private void Replace(int start, int end, string text) => _edits.Add(new Edit(start, end, text));

        // ------------------------------------------------------------------ walk

        private void Block(Block b)
        {
            foreach (Stat s in b.Statements) Statement(s);
            if (b.Return != null)
            {
                ConstructorReturn(b.Return);
                Exprs(b.Return.Values);
            }
        }

        private void Statement(Stat stat)
        {
            switch (stat)
            {
                case AssignStat s:
                    Exprs(s.Targets);
                    Exprs(s.Values);
                    break;
                case CallStat s:
                    if (s.Call is CallExpr sc && SuperCall(sc, statement: true)) break;
                    if (!CallStatement(s)) Expr(s.Call);
                    break;
                case DoStat s:
                    Block(s.Body);
                    break;
                case WhileStat s:
                    Expr(s.Condition);
                    Block(s.Body);
                    break;
                case RepeatStat s:
                    Block(s.Body);
                    Expr(s.Condition);
                    break;
                case IfStat s:
                    foreach (IfClause c in s.Clauses)
                    {
                        Expr(c.Condition);
                        Block(c.Body);
                    }
                    if (s.Else != null) Block(s.Else);
                    break;
                case NumericForStat s:
                    Expr(s.Start);
                    Expr(s.Limit);
                    if (s.Step != null) Expr(s.Step);
                    Block(s.Body);
                    break;
                case GenericForStat s:
                    Exprs(s.Values);
                    Block(s.Body);
                    break;
                case FunctionStat s:
                    Nested(s.Body.Body);
                    break;
                case NamedFunctionStat s:
                    Nested(s.Body.Body);
                    break;
                case VarDeclStat s:
                    Exprs(s.Values);
                    break;
                case ReturnStat s:
                    ConstructorReturn(s);
                    Exprs(s.Values);
                    break;
                case ClassDecl c:
                    ClassBodies(c);
                    break;
            }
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
                    if (EnumOf(n) is Symbol en) _enumValues.Add(en); // the enum itself as a value: its table is needed
                    else if (_class?.BaseName != null && IsSuper(n)) Replace(n.Span, _class.BaseName);
                    return;
                case FieldExpr f:
                    if (EnumConstant(f)) return;
                    Expr(f.Target);
                    return;
                case IndexExpr x:
                    Expr(x.Target);
                    Expr(x.Key);
                    return;
                case CallExpr c:
                    if (EnumMethod(c) || SuperCall(c, statement: false)) return;
                    Expr(c.Callee);
                    Exprs(c.Arguments);
                    return;
                case FunctionExpr f:
                    Nested(f.Body.Body);
                    return;
                case TableExpr t:
                    foreach (TableField f in t.Fields)
                    {
                        Expr(f.Key);
                        Expr(f.Value);
                    }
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
                    Expr(c.Operand);
                    return;
                case IsExpr i:
                    IsTest(i);
                    return;
                case NonNilExpr nn:
                    Expr(nn.Operand);
                    return;
            }
        }

        private void Nested(Block body)
        {
            bool outer = _inNested;
            _inNested = true;
            try { Block(body); }
            finally { _inNested = outer; }
        }

        /// <summary>Statements that lower as a whole; false to walk the call normally.</summary>
        private bool CallStatement(CallStat s)
        {
            if (s.Call is CallExpr c && c.Method == null && c.Callee is NameExpr n && _src.ToString(n.Name.Span) == "assertNever" &&
                _bind.References.TryGetValue(n.Name, out Reference r) && r.Symbol.Kind == SymbolKind.FreeGlobal)
            {
                Replace(s.Span, ""); // a compile-time check only (checked mode will make it an error() call)
                return true;
            }
            if (s.Call is CallExpr m && m.Method != null && m.Callee is NameExpr en && EnumOf(en) != null)
            {
                Replace(s.Span, ""); // E:values() as a statement does nothing
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ enums

        private Symbol? EnumOf(NameExpr n) =>
            _bind.References.TryGetValue(n.Name, out Reference r) && _enums.ContainsKey(r.Symbol) ? r.Symbol : null;

        /// <summary><c>Stance.Guard</c> → <c>2</c>.</summary>
        private bool EnumConstant(FieldExpr f)
        {
            if (!(f.Target is NameExpr n) || !(EnumOf(n) is Symbol s)) return false;
            EnumLayout layout = _enums[s];
            int i = layout.IndexOf(Text(f.Name));
            if (i < 0) return true; // the checker reports it; the output keeps the lookup
            string lua = layout.Members[i].Lua;
            if (f.Span.End < _src.Bytes.Length && _src.Bytes[f.Span.End] == (byte)'.') lua += " "; // '2..x' would be a malformed number
            Replace(f.Span, lua);
            return true;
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
                sb.Append(i > 0 ? ", " : "").Append('[').Append(layout.Members[i].Lua).Append("] = ").Append(EnumLayout.Quote(layout.Members[i].Name));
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
            var sb = new StringBuilder("local ").Append(layout.Name).Append(" = setmetatable({ ");
            for (int i = 0; i < layout.Members.Count; i++)
                sb.Append(i > 0 ? ", " : "").Append(layout.Members[i].Name).Append(" = ").Append(layout.Members[i].Lua);
            sb.Append(layout.Members.Count > 0 ? " }" : "}");
            sb.Append(", { __index = { values = function() return ").Append(ValuesTable(layout))
              .Append(" end, name = function(_, v) return (").Append(NamesTable(layout)).Append(")[v] end } })");
            Replace(e.Span, sb.ToString());
        }
    }
}
