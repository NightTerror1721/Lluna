#nullable enable

using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    public sealed partial class Checker
    {
        // ------------------------------------------------------------------ blocks and flow joins

        private void Block(Block block)
        {
            (Block, int) saved = _position;
            for (int i = 0; i < block.Statements.Count; i++)
            {
                _position = (block, i);
                Statement(block.Statements[i]);
            }
            if (block.Return != null) Return(block.Return);
            _position = saved;
        }

        private TypeId CurrentOf(Symbol s, Flow flow) =>
            flow.TryGet(s, out TypeId t) ? t : DeclaredType(s);

        /// <summary>The state after two paths join.</summary>
        private Flow Merge(Flow a, Flow b)
        {
            if (a.Unreachable) return b.Clone();
            if (b.Unreachable) return a.Clone();
            var result = new Flow();
            var seen = new HashSet<Symbol>();
            foreach (var pair in a.Narrowings) seen.Add(pair.Key);
            foreach (var pair in b.Narrowings) seen.Add(pair.Key);
            foreach (Symbol s in seen)
            {
                TypeId ta = CurrentOf(s, a), tb = CurrentOf(s, b);
                if (ta == _unassigned || tb == _unassigned) result.Set(s, _unassigned);
                else if (ta == tb) result.Set(s, ta);
                else
                {
                    TypeId u = _t.Union(ta, tb);
                    if (u != DeclaredType(s)) result.Set(s, u);
                }
            }
            return result;
        }

        /// <summary>Loops (and labels) drop the narrowings of symbols the loop may change.</summary>
        private Flow LoopEntry(Flow flow, HashSet<Symbol>? assigned)
        {
            Flow f = flow.Clone();
            var drop = new List<Symbol>();
            foreach (var pair in f.Narrowings)
                if (assigned == null || assigned.Contains(pair.Key) || pair.Key.Kind == SymbolKind.Hidden) drop.Add(pair.Key);
            foreach (Symbol s in drop)
            {
                if (assigned != null && f.TryGet(s, out TypeId t) && t == _unassigned) continue; // still unassigned at entry
                f.Reset(s);
            }
            return f;
        }

        // ------------------------------------------------------------------ statements

        private void Statement(Stat stat)
        {
            switch (stat)
            {
                case EmptyStat _:
                    break;
                case VarDeclStat s:
                    VarDecl(s);
                    break;
                case AssignStat s:
                    Assign(s);
                    break;
                case CompoundAssignStat s:
                    CompoundAssign(s);
                    break;
                case CallStat s:
                {
                    TypePack results = s.Call is CallExpr c ? Call(c, TypeId.None) : new TypePack(new[] { Expr(s.Call) }, TypeId.None);
                    if (results.Count > 0 && _t.KindOf(_t.Resolve(results.Types[0])) == TypeKind.Never) _flow.Unreachable = true;
                    if (s.Call is CallExpr call && IntrinsicPath(call) == "assert" && call.Arguments.Count > 0)
                        _flow = Narrow(call.Arguments[0], true, _flow);
                    break;
                }
                case DoStat s:
                    Block(s.Body);
                    break;
                case IfStat s:
                    If(s);
                    break;
                case MatchStat s:
                    Match(s);
                    break;
                case WhileStat s:
                {
                    var assigned = new HashSet<Symbol>();
                    CollectAssigned(s.Body, assigned);
                    CollectAssignedExpr(s.Condition, assigned);
                    Flow entry = LoopEntry(_flow, assigned);
                    _flow = entry;
                    Expr(s.Condition);
                    var outer = EnterLoop();
                    _flow = Narrow(s.Condition, true, entry);
                    Block(s.Body);
                    _flow = ExitLoop(Narrow(s.Condition, false, entry), outer);
                    break;
                }
                case RepeatStat s:
                {
                    var assigned = new HashSet<Symbol>();
                    CollectAssigned(s.Body, assigned);
                    Flow entry = LoopEntry(_flow, assigned);
                    _flow = entry.Clone();
                    var outer = EnterLoop();
                    Block(s.Body);
                    foreach (Flow c in _continues!) _flow = Merge(_flow, c); // 'continue' jumps to the condition
                    Expr(s.Condition);
                    // the body ran from the widened entry, so its narrowings (and the condition's) hold at the exit
                    _flow = ExitLoop(Narrow(s.Condition, true, _flow), outer);
                    break;
                }
                case NumericForStat s:
                    NumericFor(s);
                    break;
                case GenericForStat s:
                    GenericFor(s);
                    break;
                case FunctionStat s:
                    DeprecateFunction(s.Attributes, s);
                    FunctionStatement(s);
                    break;
                case NamedFunctionStat s:
                {
                    DeprecateFunction(s.Attributes, s);
                    _bind.Declarations.TryGetValue(s.Name, out Symbol? sym);
                    TypeId fn = Function(s.Body, TypeId.None, TypeId.None, s.Span, sym);
                    if (sym != null)
                    {
                        _types[sym] = fn;
                        _flow.Reset(sym);
                    }
                    break;
                }
                case GlobalAllStat _:
                    break;
                case ReturnStat s:
                    Return(s);
                    break;
                case BreakStat _:
                    if (!_flow.Unreachable) _breaks?.Add(_flow.Clone());
                    _flow.Unreachable = true;
                    break;
                case ContinueStat _:
                    if (!_flow.Unreachable) _continues?.Add(_flow.Clone());
                    _flow.Unreachable = true;
                    break;
                case GotoStat _:
                    _flow.Unreachable = true;
                    break;
                case LabelStat _:
                    // gotos may arrive from anywhere in the function: forget what was narrowed
                    _flow = LoopEntry(_flow, null);
                    _flow.Unreachable = false;
                    break;
                case TypeAliasDecl _:
                case InterfaceDecl _:
                    if (_aliasOf.TryGetValue((DeclStat)stat, out TypeId alias)) _resolver.ResolveIfPending(alias); // aliases using 'typeof'
                    break;
                case ClassDecl s:
                    CheckClass(s);
                    break;
                case DeclStat _:
                    break; // type declarations were read before the statements
            }
        }

        private void VarDecl(VarDeclStat s)
        {
            int n = s.Names.Count;
            var annotated = new TypeId[n];
            for (int i = 0; i < n; i++)
                annotated[i] = s.Names[i].Type != null ? _resolver.Resolve(s.Names[i].Type) : TypeId.None;
            TypePack values = s.IsPattern ? PatternValues(s) : List(s.Values, annotated, TypeId.None);
            bool isConst = false;
            for (int i = 0; i < n; i++)
            {
                AttName name = s.Names[i];
                if (!_bind.Declarations.TryGetValue(name.Name, out Symbol? sym)) continue;
                isConst = sym.Attrib == VarAttrib.Const || sym.Attrib == VarAttrib.CompileTimeConstant;
                bool hasValue = i < values.Count || values.HasTail;
                TypeId value = At(values, i);
                TextSpan span = s.IsPattern ? name.Name.Span : i < s.Values.Count ? s.Values[i].Span : s.Values.Count > 0 ? s.Values[s.Values.Count - 1].Span : name.Span;
                if (!annotated[i].IsNone)
                {
                    TypeId declared = annotated[i];
                    _types[sym] = declared;
                    if (hasValue)
                    {
                        CheckAssignable(value, declared, span);
                        TypeId narrowed = NarrowByAssignment(declared, value);
                        if (narrowed != declared) _flow.Set(sym, narrowed);
                        else _flow.Reset(sym);
                    }
                    else if (!_t.ContainsNil(declared) && !_t.IsAnyLike(declared))
                    {
                        _flow.Set(sym, _unassigned);
                    }
                    continue;
                }
                if (s.IsGlobal && !hasValue && _env.Globals.TryGetValue(sym.Name, out TypeId known))
                {
                    _types[sym] = known; // 'global print' re-declares a library name
                    continue;
                }
                if (!hasValue || _t.KindOf(_t.Resolve(value)) == TypeKind.Nil)
                {
                    if (_strict)
                        Error(2305, name.Name.Span, "Variable '" + sym.Name + "' needs a type annotation or an initial value (strict mode).");
                    _types[sym] = _t.Any;
                    continue;
                }
                TypeId inferred = !_strict ? _t.Any : isConst ? value : Widen(value); // --!nonstrict: unannotated locals are 'any'
                _types[sym] = inferred;
                _flow.Reset(sym);
                if (!s.IsPattern && i < s.Values.Count && IsTableConstruction(s.Values[i]) && _t.Info(inferred).Kind == TypeKind.Shape)
                    MarkExpando(sym, s.Values[i]);
            }
            if (!s.IsPattern && values.Alternatives != null && n >= 2 && s.Values.Count == 1 && _strict) LinkLocals(s, values);
        }

        // ------------------------------------------------------------------ linked results (plan §12.3)

        /// <summary>Whether every value of <paramref name="values"/> from <paramref name="from"/> on is nil (<c>return true, nil</c> for <c>(true)</c>).</summary>
        private bool NilsAfter(TypePack values, int from)
        {
            if (values.HasTail && !_rel.IsAssignable(values.Tail, _t.Nil)) return false;
            for (int i = from; i < values.Count; i++)
                if (_t.KindOf(_t.Resolve(values.Types[i])) != TypeKind.Nil) return false;
            return true;
        }

        /// <summary>
        /// <c>return ok, why</c> with the locals of one link, in order: the link's alternatives that still fit their
        /// narrowed types, each narrowed (so a function can pass on a result it got); null otherwise.
        /// </summary>
        private TypePack? LinkedValues(IReadOnlyList<Expr> values)
        {
            if (_links.Count == 0 || values.Count < 2) return null;
            foreach (Link link in _links)
            {
                if (link.Symbols.Length != values.Count) continue;
                bool same = true;
                for (int i = 0; i < values.Count && same; i++)
                    if (!(Unparen(values[i]) is NameExpr n) || !_bind.References.TryGetValue(n.Name, out Reference r) || r.Symbol != link.Symbols[i]) same = false;
                if (!same) continue;
                var kept = new List<TypePack>();
                foreach (TypePack alt in link.Alternatives)
                {
                    var types = new TypeId[link.Symbols.Length];
                    bool fits = true;
                    for (int i = 0; i < types.Length && fits; i++)
                    {
                        TypeId current = CurrentOf(link.Symbols[i], _flow);
                        if (!Overlaps(At(alt, i), current)) fits = false;
                        else types[i] = Meet(At(alt, i), current);
                    }
                    if (!fits) continue;
                    // trailing nils that the alternative lacks are dropped: '(true)' stays '(true)'
                    int n = types.Length;
                    while (n > alt.Count && _t.KindOf(_t.Resolve(types[n - 1])) == TypeKind.Nil) n--;
                    var slots = new TypeId[n];
                    System.Array.Copy(types, slots, n);
                    kept.Add(new TypePack(slots, TypeId.None));
                }
                if (kept.Count == 0) return null;
                return kept.Count == 1 ? kept[0] : _t.Linked(kept.ToArray());
            }
            return null;
        }

        /// <summary>Locals declared together from one call with linked results: narrowing one narrows the others.</summary>
        private sealed class Link
        {
            public Link(Symbol[] symbols, TypePack[] alternatives)
            {
                Symbols = symbols;
                Alternatives = alternatives;
            }

            public readonly Symbol[] Symbols;
            public readonly TypePack[] Alternatives;
        }

        private readonly List<Link> _links = new List<Link>();

        private void LinkLocals(VarDeclStat s, TypePack values)
        {
            TypePack[] alternatives = values.Alternatives!;
            var symbols = new Symbol[s.Names.Count];
            for (int i = 0; i < symbols.Length; i++)
            {
                // a reassigned or annotated local no longer holds the call's value: no link
                if (s.Names[i].Type != null || !_bind.Declarations.TryGetValue(s.Names[i].Name, out Symbol? sym) || _reassigned.Contains(sym)) return;
                symbols[i] = sym;
            }
            _links.Add(new Link(symbols, alternatives));
            // the locals start as the call's own slots, not widened ('"a" | "b"', not 'string'): tests can rule alternatives out
            for (int i = 0; i < symbols.Length; i++)
            {
                TypeId slot = At(values, i);
                if (slot != _types[symbols[i]]) _flow.Set(symbols[i], slot);
            }
        }

        /// <summary>
        /// After a condition narrowed <paramref name="output"/> from <paramref name="input"/>: the alternatives of each
        /// link that still fit its narrowed locals narrow the other locals (<c>if not ok then</c> gives <c>why: Refusal</c>).
        /// </summary>
        private Flow FollowLinks(Flow output, Flow input)
        {
            if (_links.Count == 0 || output.Unreachable) return output;
            foreach (Link link in _links)
            {
                bool changed = false;
                foreach (Symbol s in link.Symbols)
                    if (CurrentOf(s, output) != CurrentOf(s, input)) changed = true;
                if (!changed) continue;
                var kept = new List<TypePack>();
                foreach (TypePack alt in link.Alternatives)
                {
                    bool fits = true;
                    for (int i = 0; i < link.Symbols.Length && fits; i++)
                        if (!Overlaps(At(alt, i), CurrentOf(link.Symbols[i], output))) fits = false;
                    if (fits) kept.Add(alt);
                }
                if (kept.Count == 0 || kept.Count == link.Alternatives.Length) continue;
                for (int i = 0; i < link.Symbols.Length; i++)
                {
                    TypeId current = CurrentOf(link.Symbols[i], output);
                    var slots = new List<TypeId>();
                    foreach (TypePack alt in kept) slots.Add(Meet(At(alt, i), current));
                    TypeId narrowed = _t.Union(slots);
                    if (narrowed != current) output.Set(link.Symbols[i], narrowed);
                }
            }
            return output;
        }

        /// <summary>Whether some value has both types.</summary>
        private bool Overlaps(TypeId a, TypeId b)
        {
            if (_t.IsAnyLike(a) || _t.IsAnyLike(b)) return true;
            foreach (TypeId m in _t.MembersOf(_t.Resolve(a)))
                if (_rel.IsAssignable(m, b)) return true;
            foreach (TypeId m in _t.MembersOf(_t.Resolve(b)))
                if (_rel.IsAssignable(m, a)) return true;
            return false;
        }

        /// <summary>The narrower of two overlapping types (their common members).</summary>
        private TypeId Meet(TypeId slot, TypeId current)
        {
            if (_rel.IsAssignable(slot, current)) return slot;
            if (_rel.IsAssignable(current, slot)) return current;
            var common = new List<TypeId>();
            foreach (TypeId m in _t.MembersOf(_t.Resolve(slot)))
                if (_rel.IsAssignable(m, current)) common.Add(m);
            return common.Count == 0 ? current : _t.Union(common);
        }

        /// <summary><c>{...}</c> or <c>setmetatable({...}, mt)</c>: a new table whose fields the following code may add.</summary>
        private bool IsTableConstruction(Expr e) =>
            e is TableExpr || (e is CallExpr c && c.Arguments.Count >= 1 && c.Arguments[0] is TableExpr && IntrinsicPath(c) == "setmetatable");

        private void MarkExpando(Symbol sym, Expr value)
        {
            _expando.Add(sym);
            if (_origins != null && (value as TableExpr ?? (value as CallExpr)?.Arguments[0] as TableExpr) is TableExpr table)
                foreach (TableField f in table.Fields)
                    if (f.Name != null) _fieldNames[(sym, Text(f.Name))] = DeclarationOf(f);
            // fields defined later in the same block (function M.f, M.x = v) exist from the start ('any' until defined)
            (Block block, int index) = _position;
            if (block == null) return;
            for (int k = index + 1; k < block.Statements.Count; k++)
            {
                Stat st = block.Statements[k];
                if (st is FunctionStat fs && fs.Path.Count >= 1 && (fs.Path.Count == 2 && fs.Method == null || fs.Path.Count == 1 && fs.Method != null) &&
                    Refers(fs.Path[0], sym))
                    AddPending(sym, fs.Method ?? fs.Path[1]);
                else if (st is AssignStat a)
                    foreach (Expr t in a.Targets)
                        if (t is FieldExpr f && f.Target is NameExpr root && Refers(root.Name, sym))
                            AddPending(sym, f.Name);
            }
        }

        private void AddPending(Symbol sym, NameNode field)
        {
            string name = Text(field);
            if (_origins != null && !_fieldNames.ContainsKey((sym, name))) _fieldNames[(sym, name)] = field;
            TypeInfo info = _t.Info(DeclaredType(sym));
            if (info.Kind == TypeKind.Shape && Relations.FindField(info.Fields, name) < 0) AddField(sym, name, _t.Any);
        }

        private bool Refers(NameNode n, Symbol sym) => _bind.References.TryGetValue(n, out Reference r) && r.Symbol == sym;

        private void Assign(AssignStat s)
        {
            var slots = new TypeId[s.Targets.Count];
            for (int i = 0; i < slots.Length; i++) slots[i] = Slot(s.Targets[i]);
            TypePack values = List(s.Values, slots, TypeId.None);
            for (int i = 0; i < slots.Length; i++)
                AssignTo(s.Targets[i], slots[i], At(values, i), i < s.Values.Count ? s.Values[i].Span : s.Targets[i].Span);
        }

        /// <summary>
        /// <c>x += e</c>: <c>x = x + e</c>, the target checked as a place and as a value (where both report, the
        /// place's diagnostic stays); the operator sees the value's type (narrowings included).
        /// </summary>
        private void CompoundAssign(CompoundAssignStat s)
        {
            int mark = _diagnostics.Count;
            TypeId slot = Slot(s.Target);
            var reported = new HashSet<TextSpan>();
            for (int i = mark; i < _diagnostics.Count; i++) reported.Add(_diagnostics[i].Span);
            DiagnosticBag saved = _diagnostics;
            var read = new DiagnosticBag();
            _diagnostics = read;
            TypeId current;
            try { current = Expr(s.Target); }
            finally { _diagnostics = saved; }
            foreach (Diagnostic d in read.Items)
                if (!reported.Contains(d.Span)) _diagnostics.Add(d);
            TypeId value = Operator(s.Operation, current, Expr(s.Value));
            AssignTo(s.Target, slot, value, s.Operation.Span);
        }

        private void AssignTo(Expr target, TypeId slot, TypeId value, TextSpan span)
        {
            CheckAssignable(value, slot, span);
            if (target is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r))
            {
                TypeId narrowed = NarrowByAssignment(DeclaredType(r.Symbol), value);
                if (narrowed != DeclaredType(r.Symbol)) _flow.Set(r.Symbol, narrowed);
                else _flow.Reset(r.Symbol);
                ResetPaths(r.Symbol);
            }
            else if (target is FieldExpr f)
            {
                RefineField(f.Target, Text(f.Name), value);
                if (Target(f) is Symbol path)
                {
                    ResetPaths(path);
                    TypeId narrowed = NarrowByAssignment(DeclaredType(path), value);
                    if (narrowed != DeclaredType(path)) _flow.Set(path, narrowed);
                    else _flow.Reset(path);
                }
            }
            else if (target is IndexExpr ix && Target(ix.Target) is Symbol owner)
            {
                ResetPaths(owner); // u["target"] = nil (or any key): forget what was narrowed under u
            }
        }

        private void If(IfStat s)
        {
            Flow end = new Flow { Unreachable = true };
            foreach (IfClause c in s.Clauses)
            {
                Expr(c.Condition);
                Flow otherwise = Narrow(c.Condition, false, _flow);
                _flow = Narrow(c.Condition, true, _flow);
                Block(c.Body);
                end = Merge(end, _flow);
                _flow = otherwise;
            }
            if (s.Else != null) Block(s.Else);
            _flow = Merge(end, _flow);
        }

        /// <summary>
        /// <c>match</c> (plan §12.6 D1): the subject is read once; each arm narrows it like <c>if s == A or s == B</c>
        /// (or <c>s is C</c>) would, the next arms see what is left. Without <c>else</c>, a subject of an enum or union
        /// type must be covered (LN4107), and then nothing falls through.
        /// </summary>
        private void Match(MatchStat s)
        {
            TypeId subject = Expr(s.Subject);
            TypeId remaining = subject;
            Flow rest = _flow;
            Flow end = new Flow { Unreachable = true };
            foreach (MatchArm arm in s.Arms)
            {
                Flow taken = new Flow { Unreachable = true };
                foreach (MatchCase c in arm.Cases)
                {
                    Expr cond;
                    if (c.Test != null)
                    {
                        IsTests(c.Test, subject, simpleOperand: true); // the lowering keeps the subject in a local
                        remaining = ByIs(remaining, IsTarget(c.Test), false);
                        cond = c.Test;
                    }
                    else
                    {
                        Expr(c.Value!);
                        TypeId literal = LiteralOf(c.Value!);
                        if (!literal.IsNone) remaining = ByLiteral(remaining, literal, false);
                        cond = c.Equality ??= new BinaryExpr(c.Span, TokenKind.EqualEqual, s.Subject, c.Value!);
                    }
                    taken = Merge(taken, Narrow(cond, true, rest));
                    rest = Narrow(cond, false, rest);
                }
                _flow = taken;
                Block(arm.Body);
                end = Merge(end, _flow);
            }
            _flow = rest;
            if (s.Else != null)
            {
                Block(s.Else);
            }
            else if (_t.KindOf(_t.Resolve(remaining)) == TypeKind.Never)
            {
                if (_speculating == 0) _exhaustive.Add(s);
                _flow.Unreachable = true;
            }
            else if (_strict && !_t.IsAnyLike(subject) &&
                     (_t.MembersOf(subject).Count > 1 || _t.KindOf(_t.Resolve(subject)) == TypeKind.Boolean)) // a union, an enum or a boolean
            {
                if (_speculating == 0) _exhaustive.Remove(s);
                Error(4107, s.Subject.Span, "'match' does not cover " + Show(remaining) + ": add 'when' cases for it or an 'else'.");
            }
            _flow = Merge(end, _flow);
        }

        private void NumericFor(NumericForStat s)
        {
            TypeId start = Expr(s.Start), limit = Expr(s.Limit);
            TypeId step = s.Step != null ? Expr(s.Step) : _t.Integer;
            foreach (var (t, e) in new[] { (start, s.Start), (limit, s.Limit), (step, s.Step ?? s.Start) })
                if (!IsNumeric(t)) NotAssignable(t, _t.Number, e.Span);
            TypeId var;
            if (NumericKind(start) == TypeKind.Integer && NumericKind(step) == TypeKind.Integer) var = _t.Integer;
            else if (NumericKind(start) == TypeKind.Float || NumericKind(step) == TypeKind.Float) var = _t.Float;
            else var = _t.Number;
            if ((_t.IsAnyLike(start) || _t.IsAnyLike(step)) && var == _t.Integer) var = _t.Number; // unknown at compile time
            // 'for t = start, limit do' over a measure ('Ticks'): the variable keeps the unit (plan §12.5)
            if (IsMeasure(start) && (IsMeasure(limit) ? _t.Resolve(limit) == _t.Resolve(start) : !_t.IsAnyLike(limit)) &&
                (s.Step == null || _t.Resolve(step) == _t.Resolve(start) ||
                 (_t.Info(step).Kind == TypeKind.IntLiteral || _t.Info(step).Kind == TypeKind.FloatLiteral) && KeepsUnit(start, step)))
                var = _t.Resolve(start);
            if (s.Variable.Type != null)
            {
                TypeId annotated = _resolver.Resolve(s.Variable.Type);
                CheckAssignable(var, annotated, s.Variable.Span);
                var = annotated;
            }
            if (_bind.Declarations.TryGetValue(s.Variable.Name, out Symbol? sym)) _types[sym] = var;
            LoopBody(s.Body);
        }

        private void GenericFor(GenericForStat s)
        {
            TypePack values = List(s.Values, null, TypeId.None);
            TypeId iterator = At(values, 0);
            TypePack results;
            TypeInfo info = _t.Info(_t.RemoveNil(iterator));
            if (info.Kind == TypeKind.Func) results = info.Results;
            else if (info.Kind == TypeKind.Intersection || _t.IsAnyLike(iterator) || info.Kind == TypeKind.Function || info.Kind == TypeKind.Table)
                results = _t.AnyPack;
            else
            {
                Error(2015, s.Values.Count > 0 ? s.Values[0].Span : s.Span,
                    "Value of type '" + Show(iterator) + "' is not iterable (a for-in loop needs an iterator function).");
                results = new TypePack(System.Array.Empty<TypeId>(), _t.Error);
            }
            for (int i = 0; i < s.Variables.Count; i++)
            {
                TypeId t = At(results, i);
                if (i == 0) t = _t.RemoveNil(t);
                TypedName v = s.Variables[i];
                if (v.Type != null)
                {
                    TypeId annotated = _resolver.Resolve(v.Type);
                    CheckAssignable(t, annotated, v.Span);
                    t = annotated;
                }
                if (_bind.Declarations.TryGetValue(v.Name, out Symbol? sym)) _types[sym] = t;
            }
            LoopBody(s.Body);
        }

        private void LoopBody(Block body)
        {
            var assigned = new HashSet<Symbol>();
            CollectAssigned(body, assigned);
            Flow entry = LoopEntry(_flow, assigned);
            _flow = entry.Clone();
            var outer = EnterLoop();
            Block(body);
            _flow = ExitLoop(entry, outer);
        }

        private bool IsPendingExpando(Expr containerExpr, string name)
        {
            if (!(containerExpr is NameExpr n) || !_bind.References.TryGetValue(n.Name, out Reference r) || !_expando.Contains(r.Symbol))
                return false;
            TypeInfo info = _t.Info(DeclaredType(r.Symbol));
            int i = info.Kind == TypeKind.Shape ? Relations.FindField(info.Fields, name) : -1;
            return i >= 0 && _t.IsAnyLike(info.Fields[i].Type);
        }

        private (List<Flow>? Breaks, List<Flow>? Continues) EnterLoop()
        {
            var outer = (_breaks, _continues);
            _breaks = new List<Flow>();
            _continues = new List<Flow>();
            return outer;
        }

        /// <summary>The state after a loop: its normal exit joined with every <c>break</c>.</summary>
        private Flow ExitLoop(Flow exit, (List<Flow>? Breaks, List<Flow>? Continues) outer)
        {
            foreach (Flow b in _breaks!) exit = Merge(exit, b);
            (_breaks, _continues) = outer;
            return exit;
        }

        private void FunctionStatement(FunctionStat s)
        {
            // function a.b.c:m() ... end: the container's field gives the contextual type
            TypeId expected = TypeId.None, self = TypeId.None;
            if (s.Path.Count == 1 && s.Method == null)
            {
                expected = Slot(new NameExpr(s.Path[0]));
                TypeId fn = Function(s.Body, expected, TypeId.None, s.Span);
                CheckAssignable(fn, expected, s.Path[0].Span);
                if (_bind.References.TryGetValue(s.Path[0], out Reference r)) _flow.Reset(r.Symbol);
                return;
            }
            Expr containerExpr = new NameExpr(s.Path[0]);
            TypeId container = Name(s.Path[0]);
            int last = s.Method != null ? s.Path.Count : s.Path.Count - 1;
            for (int i = 1; i < last; i++)
            {
                container = Member(container, Text(s.Path[i]), s.Path[i].Span);
                containerExpr = new FieldExpr(s.Path[i].Span, containerExpr, s.Path[i]);
            }
            NameNode field = s.Method ?? s.Path[s.Path.Count - 1];
            expected = MemberSlot(container, Text(field), field.Span, containerExpr);
            if (s.Method != null) self = container;
            // a new field of a module table ('function M.f(x)') gives no context: strict still wants typed parameters
            bool pending = IsPendingExpando(containerExpr, Text(field));
            TypeId context = pending ? TypeId.None : expected;
            Symbol? owner = pending && _bind.References.TryGetValue(s.Path[0], out Reference root) ? root.Symbol : null;
            TypeId fnType = Function(s.Body, context, self, s.Span, null, owner, owner != null ? Text(field) : null);
            CheckAssignable(fnType, expected, field.Span);
            RefineField(containerExpr, Text(field), fnType);
        }

        private void Return(ReturnStat s)
        {
            if (_fn.Declared is TypePack linked && linked.Alternatives != null)
            {
                // linked results: the values are one of the alternatives, as a whole
                TypePack values = List(s.Values, linked.Types, linked.Tail, forward: true);
                if (values.Alternatives == null && LinkedValues(s.Values) is TypePack held) values = held; // 'return ok, why'
                bool fits = values.Alternatives != null && _rel.IsPackAssignable(values, linked); // 'return move(x)'
                foreach (TypePack alt in linked.Alternatives)
                    if ((values.Count <= alt.Count || alt.HasTail || NilsAfter(values, alt.Count)) && _rel.IsPackAssignable(values, alt)) fits = true;
                if (!fits)
                    Error(2010, s.Span, "Function returns '" + _t.DisplayPack(values) + "' but is declared to return '" + _t.DisplayPack(linked) + "'.");
            }
            else if (_fn.Declared is TypePack declared)
            {
                TypePack values = List(s.Values, declared.Types, declared.Tail, forward: true);
                int count = values.Count;
                if (!declared.HasTail && count > declared.Count && !values.HasTail)
                    Error(2012, s.Span, "Wrong number of results: expected " + declared.Count + ", got " + count + ".");
                else if (declared.Count > 0 && s.Values.Count == 1 && Unparen(s.Values[0]) is CallExpr call && IsVoid(values) &&
                         !_rel.IsPackAssignable(values, declared))
                    VoidUsed(call); // 'return log(x)' where results are expected
                else if (!_rel.IsPackAssignable(values, declared))
                {
                    bool reported = false;
                    for (int i = 0; i < declared.Count; i++)
                    {
                        TypeId v = At(values, i);
                        if (_rel.IsAssignable(v, declared.Types[i])) continue;
                        if (i >= s.Values.Count && i >= values.Count)
                            Error(2012, s.Span, "Wrong number of results: expected " + declared.Count + ", got " + count + ".");
                        else
                            NotAssignable(v, declared.Types[i], i < s.Values.Count ? s.Values[i].Span : s.Span);
                        reported = true;
                        break;
                    }
                    if (!reported)
                        Error(2010, s.Span, "Function returns '" + _t.DisplayPack(values) + "' but is declared to return '" + _t.DisplayPack(declared) + "'.");
                }
            }
            else if (_fn.Outer == null && !_moduleType.IsNone)
            {
                // the host expects the chunk to return a given type (a script's hook table, plan §4.12)
                TypePack values = List(s.Values, new[] { _moduleType }, TypeId.None, forward: true);
                if (s.Values.Count == 0 && !values.HasTail) ModuleTypeMissing(s.Span);
                else
                {
                    TextSpan at = s.Values.Count > 0 ? s.Values[0].Span : s.Span;
                    CheckAssignable(At(values, 0), _moduleType, at);
                    // a table literal had its keys checked; any other table must not carry names the type lacks (a misspelt hook)
                    if (s.Values.Count == 0 || !(Unparen(s.Values[0]) is TableExpr)) UnknownFields(At(values, 0), _moduleType, at);
                }
                _fn.Returns.Add(values);
            }
            else
            {
                _fn.Returns.Add(List(s.Values, null, TypeId.None, forward: true));
                if (_fn.Recursion is Recursion rec && Mentions(s.Values, rec)) _fn.Tainted.Add(_fn.Returns.Count - 1);
            }
            _flow.Unreachable = true;
        }

        private static Expr Unparen(Expr e)
        {
            while (e is ParenExpr p) e = p.Inner;
            return e;
        }

        /// <summary>LN2007 for each field of <paramref name="value"/> (a shape or class instance) that a closed shape <paramref name="target"/> lacks.</summary>
        private void UnknownFields(TypeId value, TypeId target, TextSpan span)
        {
            TypeInfo t = _t.Info(_t.MergedShape(_t.Behaviour(target)));
            if (t.Kind != TypeKind.Shape || !t.Key.IsNone) return;
            var reported = new HashSet<string>(System.StringComparer.Ordinal);
            TypeId v = _t.RemoveNil(value);
            for (int guard = 0; guard < 32 && !v.IsNone; guard++)
            {
                TypeInfo info = _t.Info(_t.MergedShape(_t.Behaviour(v)));
                if (info.Kind == TypeKind.Shape)
                    foreach (ShapeField f in info.Fields)
                        if (Relations.FindField(t.Fields, f.Name) < 0 && reported.Add(f.Name))
                            Error(2007, span, "'" + f.Name + "' is not in type '" + Show(target) + "' (the host expects one: a misspelt name?).");
                v = _t.IsClass(v) ? _t.ClassBase(v) : TypeId.None;
            }
        }

        // ------------------------------------------------------------------ narrowing (plan §4.11)

        /// <summary>The state in which <paramref name="cond"/> evaluated to <paramref name="truth"/>.</summary>
        private Flow Narrow(Expr cond, bool truth, Flow input) => FollowLinks(NarrowCore(cond, truth, input), input);

        private Flow NarrowCore(Expr cond, bool truth, Flow input)
        {
            switch (cond)
            {
                case ParenExpr p:
                    return Narrow(p.Inner, truth, input);
                case UnaryExpr u when u.Op == TokenKind.Not:
                    return Narrow(u.Operand, !truth, input);
                case BinaryExpr b when b.Op == TokenKind.And:
                    return truth
                        ? Narrow(b.Right, true, Narrow(b.Left, true, input))
                        : Merge(Narrow(b.Left, false, input), Narrow(b.Right, false, Narrow(b.Left, true, input)));
                case BinaryExpr b when b.Op == TokenKind.Or:
                    return truth
                        ? Merge(Narrow(b.Left, true, input), Narrow(b.Right, true, Narrow(b.Left, false, input)))
                        : Narrow(b.Right, false, Narrow(b.Left, false, input));
                case BinaryExpr b when b.Op == TokenKind.EqualEqual || b.Op == TokenKind.TildeEqual:
                    return Equality(b, b.Op == TokenKind.EqualEqual ? truth : !truth, input);
                case IsExpr i:
                    return NarrowIs(i, truth, input);
                case LiteralExpr l:
                {
                    bool value = l.Kind != LiteralKind.Nil && l.Kind != LiteralKind.False;
                    if (value != truth && l.Kind != LiteralKind.Vararg)
                    {
                        Flow dead = input.Clone();
                        dead.Unreachable = true;
                        return dead;
                    }
                    return input.Clone();
                }
                default:
                {
                    Flow f = truth ? LinksPresent(cond, input) : input;
                    if (ReferenceEquals(f, input)) f = input.Clone();
                    Symbol? s = Target(cond, f);
                    if (s == null) return f;
                    TypeId t = CurrentOf(s, f);
                    if (t == _unassigned) return f;
                    f.Set(s, truth ? _t.RemoveNil(t, falsy: true) : _t.FalsyPart(t));
                    return f;
                }
            }
        }

        /// <summary>
        /// <paramref name="input"/> for when the value of <paramref name="e"/> is known not to be nil: if it is an optional
        /// chain (v0.10), every link ran, so the target of each <c>?.</c>, <c>?.[k]</c> and <c>?:</c> is not nil either
        /// (<c>if a?.b then a.b() end</c>); a new flow then, else <paramref name="input"/> itself.
        /// </summary>
        private Flow LinksPresent(Expr e, Flow input)
        {
            List<Expr>? targets = null;
            for (int depth = 0; depth < 64; depth++)
            {
                Expr? target;
                bool optional;
                switch (e)
                {
                    case FieldExpr fe: target = fe.Target; optional = fe.Optional; break;
                    case IndexExpr ie: target = ie.Target; optional = ie.Optional; break;
                    case CallExpr ce: target = ce.Callee; optional = ce.Optional; break;
                    case NonNilExpr nn: target = nn.Operand; optional = false; break;
                    case ParenExpr p: target = p.Inner; optional = false; break; // '(c?.d) ~= nil': the inner value is not nil
                    default: target = null; optional = false; break;
                }
                if (target == null) break;
                if (optional) (targets ??= new List<Expr>()).Add(target);
                e = target;
            }
            if (targets == null) return input;
            Flow f = input.Clone();
            for (int i = targets.Count - 1; i >= 0; i--) // the root first, so that a field path is read from its narrowed table
            {
                Symbol? s = Target(targets[i], f);
                if (s == null) continue;
                TypeId t = CurrentOf(s, f);
                if (t != _unassigned) f.Set(s, _t.RemoveNil(t));
            }
            return f;
        }

        /// <summary>A narrowable reference: a name (local, parameter, global).</summary>
        private Symbol? Target(Expr e) => Target(e, _flow);

        /// <summary>A narrowable reference; a field path's type is read in <paramref name="flow"/> (a condition's input).</summary>
        private Symbol? Target(Expr e, Flow flow)
        {
            while (e is ParenExpr p) e = p.Inner;
            if (e is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r)) return r.Symbol;
            if (e is FieldExpr f && Target(f.Target, flow) is Symbol owner) return PathSymbol(owner, Text(f.Name), f, flow);
            return null;
        }

        /// <summary>
        /// A field path (<c>u.target</c>, <c>a.b.c</c>) narrowed like a variable. Its declared type is the field's type
        /// when first seen; assignments to the root or the path reset it.
        /// </summary>
        private Symbol PathSymbol(Symbol owner, string field, FieldExpr expr, Flow flow)
        {
            var key = (owner, field);
            if (!_paths.TryGetValue(key, out Symbol? path))
            {
                path = new Symbol(owner.Name + "." + field, SymbolKind.Hidden, VarAttrib.Regular, null, owner.Function);
                _paths.Add(key, path);
                _pathRoots[path] = owner;
            }
            if (!flow.TryGet(path, out _))
            {
                DiagnosticBagSwap(() => _types[path] = Member(CurrentOf(owner, flow), field, expr.Name.Span));
            }
            return path;
        }

        private void DiagnosticBagSwap(System.Action action)
        {
            Diagnostics.DiagnosticBag saved = _diagnostics;
            _diagnostics = new Diagnostics.DiagnosticBag();
            try { action(); }
            finally { _diagnostics = saved; }
        }

        /// <summary>Forgets narrowings of field paths under <paramref name="root"/> (it, or one of its fields, was assigned).</summary>
        private void ResetPaths(Symbol root)
        {
            var drop = new List<Symbol>();
            foreach (var pair in _flow.Narrowings)
                for (Symbol? r = pair.Key; r != null && _pathRoots.TryGetValue(r, out Symbol? up); r = up)
                    if (up == root)
                    {
                        drop.Add(pair.Key);
                        break;
                    }
            foreach (Symbol d in drop) _flow.Reset(d);
        }

        private Flow Equality(BinaryExpr b, bool equal, Flow input)
        {
            Flow present = ChainsPresent(b.Left, b.Right, equal, input);
            if (ReferenceEquals(present, input)) present = ChainsPresent(b.Right, b.Left, equal, input);
            if (TryNarrowEquality(b.Left, b.Right, equal, present, out Flow? f) || TryNarrowEquality(b.Right, b.Left, equal, present, out f))
                return f!;
            return ReferenceEquals(present, input) ? input.Clone() : present;
        }

        /// <summary>
        /// <see cref="LinksPresent"/> when comparing <paramref name="subject"/> with <paramref name="other"/> (<c>==</c> when
        /// <paramref name="equal"/>) shows an optional chain ran to its end: <c>a?.b ~= nil</c>, <c>a?.kind == "x"</c>,
        /// <c>type(a?.b) == "table"</c>, <c>math.type(a?.n) == "integer"</c>.
        /// </summary>
        private Flow ChainsPresent(Expr subject, Expr other, bool equal, Flow input)
        {
            TypeId literal = LiteralOf(other);
            if (literal.IsNone) return input;
            while (subject is ParenExpr p) subject = p.Inner;
            if (subject is CallExpr call && call.Method == null && call.Arguments.Count == 1)
            {
                string? path = call.Callee is NameExpr cn && IsFreeGlobalIn(cn.Name, input) ? Text(cn.Name)
                    : call.Callee is FieldExpr cf && cf.Target is NameExpr root && IsFreeGlobalIn(root.Name, input) ? Text(root.Name) + "." + Text(cf.Name)
                    : null;
                TypeInfo li = _t.Info(literal);
                if (path == "type" && li.Kind == TypeKind.StringLiteral)
                    return (li.Text == "nil") != equal ? LinksPresent(call.Arguments[0], input) : input;
                if (path == "math.type" && li.Kind == TypeKind.StringLiteral)
                    return equal && (li.Text == "integer" || li.Text == "float") ? LinksPresent(call.Arguments[0], input) : input;
            }
            return (literal == _t.Nil) != equal ? LinksPresent(subject, input) : input;
        }

        private bool TryNarrowEquality(Expr subject, Expr other, bool equal, Flow input, out Flow? result)
        {
            result = null;
            TypeId literal = LiteralOf(other);
            if (literal.IsNone) return false;
            // type(x) == "string"
            if (subject is CallExpr call && call.Method == null && call.Arguments.Count == 1)
            {
                string? path = call.Callee is NameExpr cn && IsFreeGlobalIn(cn.Name, input) ? Text(cn.Name)
                    : call.Callee is FieldExpr cf && cf.Target is NameExpr root && IsFreeGlobalIn(root.Name, input) ? Text(root.Name) + "." + Text(cf.Name)
                    : null;
                Symbol? arg = Target(call.Arguments[0], input);
                TypeInfo li = _t.Info(literal);
                if (arg == null || li.Kind != TypeKind.StringLiteral) return false;
                if (path == "type") result = Apply(input, arg, t => ByLuaType(t, li.Text!, equal));
                else if (path == "math.type") result = Apply(input, arg, t => ByMathType(t, li.Text!, equal));
                return result != null;
            }
            // x.kind == "warrior" on a union of shapes (discriminated union)
            if (subject is FieldExpr field && Target(field.Target, input) is Symbol owner)
            {
                string name = Text(field.Name);
                result = Apply(input, owner, t => ByDiscriminant(t, name, literal, equal));
                // and the path itself: 'u.target ~= nil' makes u.target non-nil
                Symbol path = PathSymbol(owner, name, field, result);
                result = Apply(result, path, t => ByLiteral(t, literal, equal));
                return true;
            }
            Symbol? s = Target(subject, input);
            if (s == null) return false;
            result = Apply(input, s, t => ByLiteral(t, literal, equal));
            return true;
        }

        private bool IsFreeGlobalIn(NameNode n, Flow flow) =>
            _bind.References.TryGetValue(n, out Reference r) && r.Symbol.Kind == SymbolKind.FreeGlobal && !flow.TryGet(r.Symbol, out _);

        private Flow Apply(Flow input, Symbol s, System.Func<TypeId, TypeId> narrow)
        {
            TypeId t = CurrentOf(s, input);
            if (t == _unassigned) return input.Clone();
            Flow f = input.Clone();
            f.Set(s, narrow(t));
            return f;
        }

        /// <summary>The unit type of a literal expression (nil, true, false, number, string); None otherwise.</summary>
        private TypeId LiteralOf(Expr e)
        {
            while (e is ParenExpr p) e = p.Inner;
            if (e is UnaryExpr u && u.Op == TokenKind.Minus && u.Operand is LiteralExpr nl && nl.Kind == LiteralKind.Number)
            {
                TypeInfo info = _t.Info(Literal(nl));
                return info.Kind == TypeKind.IntLiteral ? _t.IntLiteral(unchecked(-info.Int)) : _t.FloatLiteral(-info.Float);
            }
            if (e is LiteralExpr l && l.Kind != LiteralKind.Vararg) return Literal(l);
            if (e is FieldExpr f && f.Target is NameExpr)
            {
                // an enum member (Stance.Guard) is a unit type too
                TypeId t = TypeId.None;
                Speculate(() => t = Expr(f));
                if (!t.IsNone && !_t.EnumOfMember(t).IsNone) return _t.Resolve(t);
            }
            return TypeId.None;
        }

        private TypeId ByLiteral(TypeId t, TypeId literal, bool equal)
        {
            var kept = new List<TypeId>();
            TypeId alternate = NumericTwin(literal);
            foreach (TypeId m in _t.MembersOf(t))
            {
                bool same = m == literal || m == alternate || (!_t.EnumOfMember(m).IsNone && _t.Behaviour(m) == literal); // e == 2 on an enum
                if (equal)
                {
                    if (same) kept.Add(m);
                    else if (_rel.IsAssignable(literal, m) && !IsUnit(m)) kept.Add(literal);
                    else if (!alternate.IsNone && _rel.IsAssignable(alternate, m) && !IsUnit(m)) kept.Add(alternate); // 0 == 0.0
                    else if (_t.KindOf(m) == TypeKind.Unknown) kept.Add(literal);
                }
                else if (!same)
                {
                    TypeInfo li = _t.Info(literal);
                    // b ~= true on a boolean: false
                    kept.Add(li.Kind == TypeKind.BoolLiteral && _t.KindOf(_t.Resolve(m)) == TypeKind.Boolean ? _t.BoolLiteral(!li.Bool) : m);
                }
            }
            return _t.Union(kept);
        }

        /// <summary>The same number as the other subtype (<c>0</c> ↔ <c>0.0</c>): Lua's == compares numbers by value.</summary>
        private TypeId NumericTwin(TypeId literal)
        {
            TypeInfo info = _t.Info(literal);
            if (info.Kind == TypeKind.IntLiteral) return _t.FloatLiteral(info.Int);
            if (info.Kind == TypeKind.FloatLiteral && info.Float >= -9.2233720368547758e18 && info.Float < 9.2233720368547758e18 &&
                System.Math.Floor(info.Float) == info.Float)
                return _t.IntLiteral((long)info.Float);
            return TypeId.None;
        }

        private bool IsUnit(TypeId t)
        {
            TypeKind k = _t.Info(t).Kind;
            return k == TypeKind.Nil || k == TypeKind.BoolLiteral || k == TypeKind.IntLiteral || k == TypeKind.FloatLiteral || k == TypeKind.StringLiteral;
        }

        private TypeId ByLuaType(TypeId t, string name, bool equal)
        {
            var kept = new List<TypeId>();
            foreach (TypeId m in _t.MembersOf(t))
            {
                string? luaType = _t.LuaTypeName(m);
                if (luaType == null)
                {
                    // any, unknown, intersections: equality proves the primitive, inequality proves nothing
                    kept.Add(equal ? (_t.Info(m).Kind == TypeKind.Intersection ? m : _t.PrimitiveOf(name)) : m);
                    continue;
                }
                if ((luaType == name) == equal) kept.Add(m);
            }
            return _t.Union(kept);
        }

        private TypeId ByMathType(TypeId t, string name, bool equal)
        {
            var kept = new List<TypeId>();
            foreach (TypeId m in _t.MembersOf(t))
            {
                TypeKind k = _t.Info(m).Kind;
                bool isInt = k == TypeKind.Integer || k == TypeKind.IntLiteral;
                bool isFloat = k == TypeKind.Float || k == TypeKind.FloatLiteral;
                if (k == TypeKind.Number || k == TypeKind.Any || k == TypeKind.Unknown)
                {
                    if (name == "integer") kept.Add(equal ? _t.Integer : k == TypeKind.Number ? _t.Float : m);
                    else if (name == "float") kept.Add(equal ? _t.Float : k == TypeKind.Number ? _t.Integer : m);
                    else if (!equal) kept.Add(m);
                    continue;
                }
                if (name == "integer") { if (isInt == equal) kept.Add(m); }
                else if (name == "float") { if (isFloat == equal) kept.Add(m); }
                else if (!equal) kept.Add(m); // math.type(x) == "other": only non-numbers... keep on inequality
            }
            return _t.Union(kept);
        }

        private TypeId ByDiscriminant(TypeId t, string field, TypeId literal, bool equal)
        {
            var kept = new List<TypeId>();
            foreach (TypeId m in _t.MembersOf(t))
            {
                TypeInfo info = _t.Info(m);
                if (info.Kind != TypeKind.Shape)
                {
                    kept.Add(m);
                    continue;
                }
                int i = Relations.FindField(info.Fields, field);
                bool isNil = _t.KindOf(literal) == TypeKind.Nil;
                if (i < 0)
                {
                    if (!equal || isNil) kept.Add(m); // a missing field reads as nil
                    continue;
                }
                TypeId ft = info.Fields[i].Optional ? _t.Optional(info.Fields[i].Type) : info.Fields[i].Type;
                TypeId twin = NumericTwin(literal);
                bool canEqual = _rel.IsAssignable(literal, ft) || (!twin.IsNone && _rel.IsAssignable(twin, ft)) || _t.IsAnyLike(ft) ||
                    _t.KindOf(_t.Resolve(ft)) == TypeKind.Unknown;
                bool alwaysEqual = _t.Resolve(ft) == literal;
                if (equal ? canEqual : !alwaysEqual) kept.Add(m);
            }
            return _t.Union(kept);
        }
    }
}
