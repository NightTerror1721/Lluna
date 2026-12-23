#nullable enable

using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Binding
{
    /// <summary>Result of binding: what every name refers to.</summary>
    public sealed class BindResult
    {
        internal BindResult(Dictionary<NameNode, Reference> references, Dictionary<NameNode, Symbol> declarations,
            Dictionary<string, Symbol> freeGlobals, List<FunctionBody?> functions, Dictionary<FunctionBody, Symbol> selfParameters,
            HashSet<NameNode> supers, HashSet<Stat> continuedLoops)
        {
            _continuedLoops = continuedLoops;
            Supers = supers;
            SelfParameters = selfParameters;
            References = references;
            Declarations = declarations;
            FreeGlobals = freeGlobals;
            Functions = functions;
        }

        /// <summary>Name uses (expressions, function-statement roots, <c>typeof</c> roots) and what they resolve to.</summary>
        public IReadOnlyDictionary<NameNode, Reference> References { get; }

        /// <summary>Declaring name nodes (locals, parameters, loop variables, declared globals).</summary>
        public IReadOnlyDictionary<NameNode, Symbol> Declarations { get; }

        /// <summary>One shared symbol per free global name used in the file.</summary>
        public IReadOnlyDictionary<string, Symbol> FreeGlobals { get; }

        /// <summary>The implicit <c>self</c> parameter of each method body (<c>function a:b()</c>).</summary>
        public IReadOnlyDictionary<FunctionBody, Symbol> SelfParameters { get; }

        /// <summary><c>super</c> names inside the methods of a class that extends another (they stand for the base class).</summary>
        public IReadOnlyCollection<NameNode> Supers { get; }

        /// <summary>Function bodies by index; index 0 is the main chunk (null).</summary>
        public IReadOnlyList<FunctionBody?> Functions { get; }

        private readonly HashSet<Stat> _continuedLoops;

        /// <summary>Whether a Lluna <c>continue</c> statement targets <paramref name="loop"/>.</summary>
        public bool IsContinued(Stat loop) => _continuedLoops.Contains(loop);
    }

    /// <summary>
    /// Resolves names with the scope rules of Lua 5.5 (lparser.c) and reports the errors Lua's compiler reports
    /// after parsing: 'break' outside a loop, goto/label rules, several to-be-closed variables, assignment to
    /// read-only variables, undeclared names under a 'global' declaration and the 200-locals limit.
    /// Runs on .lua and .lluna files (these are errors in plain Lua too), never on declaration files.
    /// </summary>
    public sealed class Binder
    {
        /// <summary>Lua 5.5 MAXVARS: locals in registers per function.</summary>
        public const int MaxLocals = 200;

        private const string ForState = "(for state)";
        private const string VarargTable = "(vararg table)";

        private readonly SourceText _source;
        private readonly DiagnosticBag _diagnostics;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<Label> _labels = new List<Label>();
        private readonly List<Goto> _gotos = new List<Goto>();
        private readonly Dictionary<NameNode, Reference> _references = new Dictionary<NameNode, Reference>();
        private readonly Dictionary<NameNode, Symbol> _declarations = new Dictionary<NameNode, Symbol>();
        private readonly Dictionary<string, Symbol> _free = new Dictionary<string, Symbol>();
        private readonly HashSet<NameNode> _supers = new HashSet<NameNode>();
        private int _classesWithBase;
        private readonly List<FunctionBody?> _functions = new List<FunctionBody?>();
        private readonly Dictionary<FunctionBody, Symbol> _self = new Dictionary<FunctionBody, Symbol>();
        private Func _fs = null!;

        /// <summary>Enclosing loop statements; null marks a function boundary ('continue' does not cross it).</summary>
        private readonly List<Stat?> _loops = new List<Stat?>();
        private readonly HashSet<Stat> _continued = new HashSet<Stat>();

        /// <summary>While binding the 'until' of a loop with 'continue': the body's locals, which it must not use (LN1031).</summary>
        private HashSet<Symbol>? _untilBody;

        private Binder(SourceText source, DiagnosticBag diagnostics)
        {
            _source = source;
            _diagnostics = diagnostics;
        }

        /// <summary>An active variable or global declaration (Lua's Vardesc). Name null = collective 'global *'.</summary>
        private readonly struct Entry
        {
            public Entry(string? name, Symbol? symbol, bool isGlobal, VarAttrib attrib)
            {
                Name = name;
                Symbol = symbol;
                IsGlobal = isGlobal;
                Attrib = attrib;
            }

            public readonly string? Name;
            public readonly Symbol? Symbol;
            public readonly bool IsGlobal;
            public readonly VarAttrib Attrib;

            public bool InRegister => !IsGlobal && Attrib != VarAttrib.CompileTimeConstant;
        }

        private sealed class Label
        {
            public Label(string name, int line, int nactvar, string[] scope)
            {
                Name = name;
                Line = line;
                NActVar = nactvar;
                Scope = scope;
            }

            public readonly string Name;
            public readonly int Line;
            public readonly int NActVar;

            /// <summary>Names of the function's active entries when the label was created (for LN1026).</summary>
            public readonly string[] Scope;
        }

        private sealed class Goto
        {
            public Goto(string name, TextSpan span, int line, int nactvar)
            {
                Name = name;
                Span = span;
                Line = line;
                NActVar = nactvar;
            }

            public readonly string Name;
            public readonly TextSpan Span;
            public readonly int Line;
            public int NActVar;
        }

        private sealed class BlockCnt
        {
            public BlockCnt(BlockCnt? previous, int nactvar, int firstLabel, int firstGoto, bool isLoop, int end)
            {
                End = end;
                Previous = previous;
                NActVar = nactvar;
                FirstLabel = firstLabel;
                FirstGoto = firstGoto;
                IsLoop = isLoop;
            }

            public readonly BlockCnt? Previous;
            public readonly int NActVar;
            public readonly int FirstLabel;
            public readonly int FirstGoto;
            public readonly bool IsLoop;

            /// <summary>Byte offset where the block's names go out of scope.</summary>
            public readonly int End;
        }

        private sealed class Func
        {
            public Func(Func? previous, int index, int firstEntry, int firstLabel, TextSpan span)
            {
                Previous = previous;
                Index = index;
                FirstEntry = firstEntry;
                FirstLabel = firstLabel;
                Span = span;
            }

            public readonly Func? Previous;
            public readonly int Index;
            public readonly int FirstEntry;
            public readonly int FirstLabel;
            public readonly TextSpan Span;
            public BlockCnt? Block;
            public bool LimitReported;
        }

        public static BindResult Bind(SyntaxTree tree, DiagnosticBag diagnostics)
        {
            var b = new Binder(tree.Source, diagnostics);
            b.MainFunction(tree.Root);
            return new BindResult(b._references, b._declarations, b._free, b._functions, b._self, b._supers, b._continued);
        }

        // ------------------------------------------------------------------ functions and blocks

        private void MainFunction(Chunk chunk)
        {
            _functions.Add(null);
            OpenFunction(0, chunk.Span);
            StatList(chunk.Body, repeatBody: false);
            CloseFunction();
        }

        private void OpenFunction(int index, TextSpan span)
        {
            _fs = new Func(_fs, index, _entries.Count, _labels.Count, span);
            EnterBlock(isLoop: false, span.End);
            _loops.Add(null);
        }

        private void CloseFunction()
        {
            _loops.RemoveAt(_loops.Count - 1);
            LeaveBlock();
            _fs = _fs.Previous!;
        }

        private int NActVar => _entries.Count - _fs.FirstEntry;

        private void EnterBlock(bool isLoop, int end = -1) =>
            _fs.Block = new BlockCnt(_fs.Block, NActVar, _labels.Count, _gotos.Count, isLoop,
                end >= 0 ? end : _fs.Block?.End ?? _fs.Span.End);

        private void LeaveBlock()
        {
            BlockCnt bl = _fs.Block!;
            for (int i = _fs.FirstEntry + bl.NActVar; i < _entries.Count; i++)
                if (_entries[i].Symbol != null && (bl.Previous != null || _fs.Previous != null)) // main chunk's: to the end of the file
                    _entries[i].Symbol!.ScopeEnd = bl.End;
            _entries.RemoveRange(_fs.FirstEntry + bl.NActVar, NActVar - bl.NActVar);
            // solvegotos: pending gotos of this block either match one of its labels or move out
            int igt = bl.FirstGoto;
            while (igt < _gotos.Count)
            {
                Goto gt = _gotos[igt];
                Label? lb = FindLabel(gt.Name, bl.FirstLabel);
                if (lb != null)
                {
                    if (gt.NActVar < lb.NActVar)
                    {
                        string var = gt.NActVar < lb.Scope.Length ? lb.Scope[gt.NActVar] : "?";
                        _diagnostics.Error(1026, gt.Span,
                            "'goto " + gt.Name + "' at line " + gt.Line + " jumps into the scope of local '" + var + "'.");
                    }
                    _gotos.RemoveAt(igt);
                }
                else
                {
                    gt.NActVar = bl.NActVar;
                    igt++;
                }
            }
            _labels.RemoveRange(bl.FirstLabel, _labels.Count - bl.FirstLabel);
            if (bl.Previous == null)
            {
                for (int i = bl.FirstGoto; i < _gotos.Count; i++)
                    _diagnostics.Error(1018, _gotos[i].Span,
                        "No visible label '" + _gotos[i].Name + "' for goto at line " + _gotos[i].Line + ".");
                _gotos.RemoveRange(bl.FirstGoto, _gotos.Count - bl.FirstGoto);
            }
            _fs.Block = bl.Previous;
        }

        private Label? FindLabel(string name, int from)
        {
            for (int i = from; i < _labels.Count; i++)
                if (_labels[i].Name == name) return _labels[i];
            return null;
        }

        private void Body(FunctionBody body, bool isMethod, TextSpan span)
        {
            int index = _functions.Count;
            _functions.Add(body);
            OpenFunction(index, span);
            if (isMethod)
            {
                var self = new Symbol("self", SymbolKind.Parameter, VarAttrib.Regular, null, index);
                _self[body] = self;
                Activate(new Entry("self", self, false, VarAttrib.Regular));
            }
            foreach (Param p in body.Parameters)
            {
                if (p.IsVararg)
                {
                    if (p.Name != null) Declare(p.Name, SymbolKind.VarargParameter, VarAttrib.Regular, false);
                    else Activate(new Entry(VarargTable, null, false, VarAttrib.Regular));
                }
                else if (p.Name != null)
                {
                    Declare(p.Name, SymbolKind.Parameter, VarAttrib.Regular, false);
                }
                BindType(p.Type);
            }
            foreach (Param p in body.Parameters)
                if (p.Default != null) Expr(p.Default); // runs first in the body, with every parameter in scope
            BindReturn(body.Returns);
            StatList(body.Body, repeatBody: false);
            CloseFunction();
        }

        // ------------------------------------------------------------------ variables

        private Symbol Declare(NameNode name, SymbolKind kind, VarAttrib attrib, bool isGlobal)
        {
            string text = _source.ToString(name.Span);
            var symbol = new Symbol(text, kind, attrib, name, _fs.Index);
            _declarations[name] = symbol;
            Activate(new Entry(text, symbol, isGlobal, attrib));
            return symbol;
        }

        private void Activate(Entry entry)
        {
            _entries.Add(entry);
            if (!entry.InRegister || _fs.LimitReported) return;
            int registers = 0;
            for (int i = _fs.FirstEntry; i < _entries.Count; i++)
                if (_entries[i].InRegister) registers++;
            if (registers > MaxLocals)
            {
                _fs.LimitReported = true;
                _diagnostics.Error(9005, _fs.Span, "Too many local variables (limit is " + MaxLocals + ") in function.");
            }
        }

        private void ActivateHidden(int count)
        {
            for (int i = 0; i < count; i++)
                Activate(new Entry(ForState, null, false, VarAttrib.Regular));
        }

        /// <summary>searchvar/buildvar of lparser.c, through every enclosing function.</summary>
        private Reference? Resolve(NameNode name, bool report)
        {
            string text = _source.ToString(name.Span);
            int collective = -1; // -1: preambular 'global *' active; -2: invalidated; >= 0: innermost collective entry
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (e.IsGlobal)
                {
                    if (e.Name == null)
                    {
                        if (collective < 0) collective = i;
                    }
                    else if (e.Name == text)
                    {
                        return Use(name, new Reference(e.Symbol!, e.Symbol!.IsReadOnly));
                    }
                    else if (collective == -1)
                    {
                        collective = -2;
                    }
                }
                else if (e.Name == text)
                {
                    return Use(name, new Reference(e.Symbol!, e.Symbol!.IsReadOnly));
                }
            }
            if (collective == -2 && text != "_ENV") // _ENV is the chunk's upvalue: never a global name
            {
                if (report) _diagnostics.Error(1029, name.Span, "Variable '" + text + "' is not declared (a 'global' declaration is in scope).");
                return null;
            }
            if (!_free.TryGetValue(text, out Symbol? free))
            {
                free = new Symbol(text, SymbolKind.FreeGlobal, VarAttrib.Regular, null, -1);
                _free.Add(text, free);
            }
            bool readOnly = collective >= 0 && _entries[collective].Attrib == VarAttrib.Const;
            return Use(name, new Reference(free, readOnly));
        }

        private Reference Use(NameNode name, Reference reference)
        {
            if (_untilBody != null && _untilBody.Remove(reference.Symbol))
                _diagnostics.Error(1031, name.Span, "'until' cannot use '" + reference.Symbol.Name +
                                                    "', declared in the loop body, in a loop with 'continue'.");
            _references[name] = reference;
            return reference;
        }

        private void CheckAssignable(NameNode name, Reference? reference)
        {
            if (reference is Reference r && r.ReadOnly)
                _diagnostics.Error(1028, name.Span, "Attempt to assign to const variable '" + r.Symbol.Name + "'.");
        }

        private static VarAttrib AttribOf(SourceText source, AttribNode? attrib, VarAttrib fallback)
        {
            if (attrib == null) return fallback;
            string text = source.ToString(attrib.Name.Span);
            return text == "const" ? VarAttrib.Const : text == "close" ? VarAttrib.Close : fallback;
        }

        // ------------------------------------------------------------------ statements

        private void StatList(Block block, bool repeatBody)
        {
            IReadOnlyList<Stat> stats = block.Statements;
            int lastReal = -1; // labels after the last real statement are "last" (locals already out of scope)
            for (int i = 0; i < stats.Count; i++)
                if (!(stats[i] is EmptyStat) && !(stats[i] is LabelStat)) lastReal = i;
            bool tailIsFollow = !repeatBody && block.Return == null;
            for (int i = 0; i < stats.Count; i++)
                Statement(stats[i], tailIsFollow && i > lastReal);
            if (block.Return != null)
                Exprs(block.Return.Values);
        }

        private void Block(Block block, bool isLoop)
        {
            EnterBlock(isLoop, block.Span.End);
            StatList(block, repeatBody: false);
            LeaveBlock();
        }

        private void Statement(Stat stat, bool lastInBlock)
        {
            switch (stat)
            {
                case EmptyStat _:
                    break;
                case AssignStat s:
                    foreach (Expr target in s.Targets)
                    {
                        if (target is NameExpr n) CheckAssignable(n.Name, Resolve(n.Name, true));
                        else Expr(target);
                    }
                    Exprs(s.Values);
                    break;
                case CompoundAssignStat s:
                    if (s.Target is NameExpr cn) CheckAssignable(cn.Name, Resolve(cn.Name, true));
                    else Expr(s.Target);
                    Expr(s.Value);
                    break;
                case CallStat s:
                    Expr(s.Call);
                    break;
                case LabelStat s:
                    LabelStatement(s, lastInBlock);
                    break;
                case BreakStat s:
                    if (!InLoop()) _diagnostics.Error(1017, s.Span, "'break' outside a loop.");
                    break;
                case ContinueStat s:
                    if (_loops[_loops.Count - 1] is Stat loop) _continued.Add(loop);
                    else _diagnostics.Error(1030, s.Span, "'continue' outside a loop.");
                    break;
                case GotoStat s:
                    _gotos.Add(new Goto(_source.ToString(s.Label.Span), s.Span, Line(s.Span), NActVar));
                    break;
                case DoStat s:
                    Block(s.Body, isLoop: false);
                    break;
                case WhileStat s:
                    Expr(s.Condition);
                    _loops.Add(s);
                    Block(s.Body, isLoop: true);
                    _loops.RemoveAt(_loops.Count - 1);
                    break;
                case RepeatStat s:
                {
                    EnterBlock(isLoop: true, s.Span.End);
                    EnterBlock(isLoop: false);
                    int bodyFirst = _entries.Count;
                    _loops.Add(s);
                    StatList(s.Body, repeatBody: true);
                    _loops.RemoveAt(_loops.Count - 1);
                    HashSet<Symbol>? outerUntil = _untilBody;
                    if (_continued.Contains(s))
                    {
                        // the lowering moves the body into 'do … end' (before the label 'continue' jumps to)
                        _untilBody = new HashSet<Symbol>();
                        for (int i = bodyFirst; i < _entries.Count; i++) // a 'global' declaration's scope ends there too
                            if (_entries[i].Symbol != null) _untilBody.Add(_entries[i].Symbol!);
                    }
                    Expr(s.Condition); // 'until' sees the body's locals
                    _untilBody = outerUntil;
                    LeaveBlock();
                    LeaveBlock();
                    break;
                }
                case IfStat s:
                    foreach (IfClause c in s.Clauses)
                    {
                        Expr(c.Condition);
                        Block(c.Body, isLoop: false);
                    }
                    if (s.Else != null) Block(s.Else, isLoop: false);
                    break;
                case MatchStat s:
                    Expr(s.Subject);
                    foreach (MatchArm arm in s.Arms)
                    {
                        foreach (MatchCase c in arm.Cases)
                        {
                            if (c.Value != null) Expr(c.Value);
                            if (c.Test != null) BindType(c.Test.Type);
                        }
                        Block(arm.Body, isLoop: false);
                    }
                    if (s.Else != null) Block(s.Else, isLoop: false);
                    break;
                case NumericForStat s:
                    EnterBlock(isLoop: true, s.Span.End);
                    Expr(s.Start);
                    Expr(s.Limit);
                    if (s.Step != null) Expr(s.Step);
                    ActivateHidden(2);
                    EnterBlock(isLoop: false);
                    Declare(s.Variable.Name, SymbolKind.ForVariable, VarAttrib.Const, false);
                    BindType(s.Variable.Type);
                    _loops.Add(s);
                    Block(s.Body, isLoop: false);
                    _loops.RemoveAt(_loops.Count - 1);
                    LeaveBlock();
                    LeaveBlock();
                    break;
                case GenericForStat s:
                    EnterBlock(isLoop: true, s.Span.End);
                    Exprs(s.Values);
                    ActivateHidden(3);
                    EnterBlock(isLoop: false);
                    for (int i = 0; i < s.Variables.Count; i++)
                    {
                        Declare(s.Variables[i].Name, SymbolKind.ForVariable, i == 0 ? VarAttrib.Const : VarAttrib.Regular, false);
                        BindType(s.Variables[i].Type);
                    }
                    _loops.Add(s);
                    Block(s.Body, isLoop: false);
                    _loops.RemoveAt(_loops.Count - 1);
                    LeaveBlock();
                    LeaveBlock();
                    break;
                case FunctionStat s:
                {
                    Reference? root = Resolve(s.Path[0], true);
                    if (s.Path.Count == 1 && s.Method == null) CheckAssignable(s.Path[0], root);
                    Body(s.Body, s.Method != null, s.Span);
                    break;
                }
                case NamedFunctionStat s:
                    Declare(s.Name, s.IsGlobal ? SymbolKind.DeclaredGlobal : SymbolKind.Local, VarAttrib.Regular, s.IsGlobal);
                    Body(s.Body, false, s.Span);
                    break;
                case VarDeclStat s:
                    VarDecl(s);
                    break;
                case GlobalAllStat s:
                    Activate(new Entry(null, null, true, AttribOf(_source, s.Attrib, VarAttrib.Regular)));
                    break;
                case ReturnStat s:
                    Exprs(s.Values);
                    break;
                case TypeAliasDecl s:
                    BindType(s.Type); // 'typeof x' in an alias refers to the values visible here
                    break;
                case EnumDecl s:
                    if (!s.IsDeclared) Declare(s.Name, SymbolKind.Local, VarAttrib.Const, false); // its table, when used as a value
                    break;
                case ClassDecl s:
                    if (!s.IsDeclared) Class(s);
                    break;
                case InterfaceDecl s:
                    foreach (TypeNode b in s.Extends) BindType(b);
                    foreach (MemberNode m in s.Members)
                    {
                        BindType(m.Key);
                        BindType(m.Type);
                        foreach (Param p in m.Parameters) BindType(p.Type);
                        BindReturn(m.Returns);
                    }
                    break;
                case DeclStat _:
                    break; // other type-level declarations: the checker reads them (L3+)
            }
        }

        /// <summary>A class: its name is a local (the class table); members' defaults and bodies see it.</summary>
        private void Class(ClassDecl c)
        {
            Declare(c.Name, SymbolKind.Local, VarAttrib.Const, false);
            BindType(c.Extends);
            foreach (TypeNode t in c.Implements) BindType(t);
            if (c.Extends != null) _classesWithBase++;
            try
            {
                foreach (MemberNode m in c.Members)
                {
                    BindType(m.Type);
                    if (m.DefaultValue != null) Expr(m.DefaultValue);
                    if (m.Function != null)
                        Body(m.Function, (m.Modifiers & Modifiers.Static) == 0, m.Span);
                    else
                        foreach (Param p in m.Parameters) BindType(p.Type);
                }
            }
            finally
            {
                if (c.Extends != null) _classesWithBase--;
            }
        }

        private bool LocalNamed(string name)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
                if (!_entries[i].IsGlobal && _entries[i].Name == name) return true;
            return false;
        }

        private bool InLoop()
        {
            for (BlockCnt? bl = _fs.Block; bl != null; bl = bl.Previous)
                if (bl.IsLoop) return true;
            return false;
        }

        private void LabelStatement(LabelStat s, bool last)
        {
            string name = _source.ToString(s.Name.Span);
            Label? previous = FindLabel(name, _fs.FirstLabel);
            if (previous != null)
                _diagnostics.Error(1019, s.Name.Span, "Label '" + name + "' already defined on line " + previous.Line + ".");
            int nactvar = last ? _fs.Block!.NActVar : NActVar;
            var scope = new string[nactvar];
            for (int i = 0; i < nactvar; i++)
                scope[i] = _entries[_fs.FirstEntry + i].Name ?? "*";
            _labels.Add(new Label(name, Line(s.Span), nactvar, scope));
        }

        private void VarDecl(VarDeclStat s)
        {
            VarAttrib fallback = AttribOf(_source, s.DefaultAttrib, VarAttrib.Regular);
            var attribs = new VarAttrib[s.Names.Count];
            bool hasClose = false;
            for (int i = 0; i < s.Names.Count; i++)
            {
                attribs[i] = AttribOf(_source, s.Names[i].Attrib, fallback);
                if (attribs[i] == VarAttrib.Close && !s.IsGlobal)
                {
                    if (hasClose)
                        _diagnostics.Error(1027, s.Names[i].Name.Span, "Multiple to-be-closed variables in local list.");
                    hasClose = true;
                }
                BindType(s.Names[i].Type);
            }
            Exprs(s.Values); // the new names are not visible in their own initialisers
            int last = s.Names.Count - 1;
            if (!s.IsGlobal && attribs[last] == VarAttrib.Const && s.Values.Count == s.Names.Count &&
                IsCompileTimeConstant(s.Values[last]))
                attribs[last] = VarAttrib.CompileTimeConstant;
            for (int i = 0; i < s.Names.Count; i++)
                Declare(s.Names[i].Name, s.IsGlobal ? SymbolKind.DeclaredGlobal : SymbolKind.Local, attribs[i], s.IsGlobal);
        }

        /// <summary>Approximates luaK_exp2const (only decides whether the variable takes a register).</summary>
        private bool IsCompileTimeConstant(Expr e)
        {
            switch (e)
            {
                case LiteralExpr l:
                    return l.Kind != LiteralKind.Vararg;
                case ParenExpr p:
                    return IsCompileTimeConstant(p.Inner);
                case CastExpr c:
                    return IsCompileTimeConstant(c.Operand);
                case UnaryExpr u when u.Op == TokenKind.Minus || u.Op == TokenKind.Tilde:
                    return IsNumericConstant(u.Operand);
                case BinaryExpr b when IsArithmetic(b.Op):
                    return IsNumericConstant(b.Left) && IsNumericConstant(b.Right);
                case NameExpr n:
                    return _references.TryGetValue(n.Name, out Reference r) && r.Symbol.Attrib == VarAttrib.CompileTimeConstant;
                default:
                    return false;
            }
        }

        private bool IsNumericConstant(Expr e) =>
            e is LiteralExpr l ? l.Kind == LiteralKind.Number :
            e is ParenExpr p ? IsNumericConstant(p.Inner) :
            e is UnaryExpr || e is BinaryExpr ? IsCompileTimeConstant(e) : false;

        private static bool IsArithmetic(TokenKind op) =>
            op == TokenKind.Plus || op == TokenKind.Minus || op == TokenKind.Star || op == TokenKind.Slash ||
            op == TokenKind.SlashSlash || op == TokenKind.Percent || op == TokenKind.Caret;

        // ------------------------------------------------------------------ expressions

        private void Exprs(IReadOnlyList<Expr> exprs)
        {
            foreach (Expr e in exprs) Expr(e);
        }

        private void Expr(Expr e)
        {
            switch (e)
            {
                case NameExpr n:
                    if (_classesWithBase > 0 && _source.ToString(n.Name.Span) == "super" && !LocalNamed("super"))
                        _supers.Add(n.Name); // the base class (lowered to its name)
                    else
                        Resolve(n.Name, true);
                    break;
                case IndexExpr x:
                    Expr(x.Target);
                    Expr(x.Key);
                    break;
                case FieldExpr f:
                    Expr(f.Target);
                    break;
                case CallExpr c:
                    Expr(c.Callee);
                    foreach (TypeNode t in c.TypeArgs) BindType(t);
                    Exprs(c.Arguments);
                    break;
                case FunctionExpr f:
                    Body(f.Body, false, f.Span);
                    break;
                case TableExpr t:
                    foreach (TableField field in t.Fields)
                    {
                        if (field.Key != null) Expr(field.Key);
                        Expr(field.Value);
                    }
                    break;
                case BinaryExpr b:
                    Expr(b.Left);
                    Expr(b.Right);
                    break;
                case UnaryExpr u:
                    Expr(u.Operand);
                    break;
                case ParenExpr p:
                    Expr(p.Inner);
                    break;
                case CastExpr c:
                    Expr(c.Operand);
                    BindType(c.Type);
                    break;
                case IsExpr i:
                    Expr(i.Operand);
                    BindType(i.Type);
                    break;
                case NonNilExpr n:
                    Expr(n.Operand);
                    break;
                case TemplateExpr t:
                    foreach (Expr v in t.Values) Expr(v);
                    break;
            }
        }

        // ------------------------------------------------------------------ types (only 'typeof' names values)

        private void BindReturn(ReturnType? r)
        {
            if (r == null) return;
            if (r.Alternatives != null) foreach (ReturnType a in r.Alternatives) BindReturn(a);
            foreach (TypeNode t in r.Types) BindType(t);
            BindType(r.VarargType);
        }

        private void BindType(TypeNode? type)
        {
            switch (type)
            {
                case null:
                    return;
                case TypeofType t:
                    Resolve(t.Path[0], false); // type positions emit no code: no Lua 'global' error here
                    return;
                case NamedType n:
                    foreach (TypeNode a in n.TypeArgs) BindType(a);
                    return;
                case ArrayType a:
                    BindType(a.Element);
                    return;
                case RangeType r:
                    BindType(r.Element);
                    return;
                case OptionalType o:
                    BindType(o.Inner);
                    return;
                case IndexedAccessType x:
                    BindType(x.Target);
                    BindType(x.Key);
                    return;
                case UnionType u:
                    foreach (TypeNode m in u.Members) BindType(m);
                    return;
                case IntersectionType i:
                    foreach (TypeNode m in i.Members) BindType(m);
                    return;
                case OperatorType o:
                    BindType(o.Operand);
                    return;
                case FunctionType f:
                    foreach (Param p in f.Parameters) BindType(p.Type);
                    BindReturn(f.Returns);
                    return;
                case ShapeType s:
                    foreach (MemberNode m in s.Members)
                    {
                        BindType(m.Key);
                        BindType(m.Type);
                        foreach (Param p in m.Parameters) BindType(p.Type);
                        BindReturn(m.Returns);
                    }
                    return;
                case TupleType t:
                    foreach (TypeNode m in t.Elements) BindType(m);
                    return;
                case ParenType p:
                    BindType(p.Inner);
                    return;
            }
        }

        private int Line(TextSpan span) => _source.GetLinePosition(span.Start).Line;
    }
}
