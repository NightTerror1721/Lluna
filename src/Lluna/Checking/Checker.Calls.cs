#nullable enable

using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    public sealed partial class Checker
    {
        // ------------------------------------------------------------------ calls

        private TypePack Call(CallExpr c, TypeId expected)
        {
            string? intrinsic = IntrinsicPath(c);
            if (intrinsic != null) return Intrinsic(intrinsic, c);
            if (ClassCall(c, expected, out TypePack classResult)) return classResult;
            if (Required(c) is Modules.ModuleInfo module)
            {
                Expr(c.Arguments[0]);
                return new TypePack(new[] { module.Value }, TypeId.None);
            }
            TypeId fn;
            TypeId self = TypeId.None;
            bool shorts;
            if (c.Method != null)
            {
                self = LinkTarget(c.Callee, c.Optional, out shorts);
                Deprecation(c.Callee, self, Text(c.Method), c.Method.Span);
                fn = Member(self, Text(c.Method), c.Method.Span);
                self = _t.RemoveNil(self); // a nil receiver was reported by Member
            }
            else
            {
                fn = LinkTarget(c.Callee, false, out shorts);
            }
            return ChainResult(c, Invoke(fn, c, self, expected), shorts);
        }

        /// <summary>
        /// <c>setmetatable(t, mt)</c> where <c>mt.__index</c> is a table: the result also has that table's fields
        /// (methods of the class idiom <c>C.__index = C</c>). Metamethods (<c>__*</c>) are not copied.
        /// </summary>
        private TypeId WithIndex(TypeId t, TypeId mt, Expr? mtExpr)
        {
            TypeInfo ti = _t.Info(t), mi = _t.Info(mt);
            if (ti.Kind != TypeKind.Shape || mi.Kind != TypeKind.Shape) return t;
            int at = Relations.FindField(mi.Fields, "__index");
            if (at < 0) return t;
            TypeId index = _t.Resolve(mi.Fields[at].Type);
            // 'C.__index = C' not checked yet (pending 'any'): the module table itself
            if (_t.IsAnyLike(index) && mtExpr is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r) && _expando.Contains(r.Symbol))
                index = _t.Resolve(mt);
            TypeInfo ii = _t.Info(index);
            if (ii.Kind != TypeKind.Shape) return t;
            var fields = new List<ShapeField>(ti.Fields);
            foreach (ShapeField f in ii.Fields)
                if (!f.Name.StartsWith("__", System.StringComparison.Ordinal) && Relations.FindField(ti.Fields, f.Name) < 0) fields.Add(f);
            return _t.Shape(fields.ToArray(), ti.Key, ti.Value);
        }

        private bool AllCallable(TypeId[] members)
        {
            foreach (TypeId m in members)
            {
                TypeKind k = _t.Info(m).Kind;
                if (k != TypeKind.Func && k != TypeKind.Intersection && k != TypeKind.Function) return false;
            }
            return true;
        }

        /// <summary>No argument is a function or table literal (whose type depends on the parameter it goes to).</summary>
        private static bool ContextFree(IReadOnlyList<Expr> args)
        {
            foreach (Expr a in args)
            {
                Expr e = a;
                while (e is ParenExpr p) e = p.Inner;
                if (e is FunctionExpr || e is TableExpr) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ generic calls (plan §4.10)

        /// <summary>
        /// The signature of a call to a generic function: type arguments given with <c>f::&lt;T&gt;()</c>, or inferred
        /// from the arguments (function literals last, once the other arguments fixed what their parameters get), then
        /// from the type the call's result is expected to have. Arguments that need no expected type are checked here,
        /// once, and their types left in <paramref name="pre"/> (nested generic calls stay linear).
        /// </summary>
        private TypeId InstantiateCall(TypeId fn, TypeInfo info, CallExpr c, TypeId self, TypeId expected, Dictionary<Expr, TypePack> pre)
        {
            TypeId[] tps = info.TypeParams;
            var map = new Dictionary<int, TypeId>();
            if (c.TypeArgs.Count > 0)
            {
                int required = 0;
                for (int i = 0; i < tps.Length; i++)
                    if (_t[tps[i]].Value.IsNone) required = i + 1;
                if (c.TypeArgs.Count > tps.Length || c.TypeArgs.Count < required)
                    Error(4203, c.Span, "Generic function '" + _src.ToString(c.Callee.Span) + "' expects " +
                        (required == tps.Length ? tps.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : required + " to " + tps.Length) +
                        " type arguments, got " + c.TypeArgs.Count + ".");
                for (int i = 0; i < tps.Length; i++)
                {
                    TypeId given = i < c.TypeArgs.Count ? _resolver.Resolve(c.TypeArgs[i]) : TypeId.None;
                    map[tps[i].Index] = !given.IsNone ? given : DefaultOf(tps[i], map);
                }
            }
            else
            {
                var candidates = NewCandidates(tps);
                FuncParam[] ps = info.Params;
                int slot = 0;
                if (!self.IsNone && ps.Length > 0)
                {
                    _t.Infer(ps[0].Type, self, candidates);
                    slot = 1;
                }
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 0; i < c.Arguments.Count; i++)
                    {
                        Expr arg = c.Arguments[i];
                        Expr bare = arg;
                        while (bare is ParenExpr pe) bare = pe.Inner;
                        bool literal = bare is FunctionExpr;
                        if (literal != (pass == 1)) continue;
                        int at = slot + i;
                        TypeId param = at < ps.Length ? ps[at].Type : info.VarargParam;
                        bool table = bare is TableExpr;
                        if (i == c.Arguments.Count - 1 && IsMulti(arg))
                        {
                            TypePack pack = ValuesOf(arg, TypeId.None);
                            pre[arg] = pack;
                            for (int k = 0; k < pack.Count; k++)
                                _t.Infer(at + k < ps.Length ? ps[at + k].Type : info.VarargParam, pack.Types[k], candidates);
                            if (pack.HasTail)
                            {
                                for (int k = at + pack.Count; k < ps.Length; k++) _t.Infer(ps[k].Type, pack.Tail, candidates);
                                _t.Infer(info.VarargParam, pack.Tail, candidates);
                            }
                            continue;
                        }
                        if (!literal && !table)
                        {
                            TypeId value = Expr(arg);
                            pre[arg] = One(value);
                            if (!param.IsNone) _t.Infer(param, value, candidates);
                            continue;
                        }
                        if (param.IsNone) continue;
                        TypeId type = _t.Error;
                        if (table && bare is TableExpr te && _t.KindOf(_t.Resolve(param)) == TypeKind.Tuple && AllPositional(te))
                        {
                            // { 1, "a" } for [A, B]: element by element (as a table it would be (integer | string)[])
                            Speculate(() =>
                            {
                                var elements = new TypeId[te.Fields.Count];
                                for (int k = 0; k < elements.Length; k++) elements[k] = Expr(te.Fields[k].Value);
                                type = _t.Tuple(elements, false);
                            });
                            _t.Infer(param, type, candidates);
                            continue;
                        }
                        // a function literal is typed against its parameter with what is known so far
                        TypeId context = literal ? _t.Substitute(param, Bound(tps, candidates)) : TypeId.None;
                        _inferResults = literal; // its results are what we infer: do not check them against 'U'
                        Speculate(() => type = Expr(arg, context));
                        _inferResults = false;
                        _t.Infer(param, type, candidates);
                    }
                }
                if (!expected.IsNone && info.Results.Count > 0)
                {
                    // what the result must be fixes the parameters the arguments left open: local xs: integer[] = make()
                    var fromResult = NewCandidates(tps);
                    _t.Infer(info.Results.Types[0], expected, fromResult);
                    foreach (TypeId p in tps)
                        if (Usable(TypeTable.Found(candidates, p), tps) == null && Usable(TypeTable.Found(fromResult, p), tps) is List<TypeId> r)
                            candidates[p.Index].AddRange(r);
                }
                Bind(tps, candidates, map, info, c.Span);
            }
            CheckTypeArguments(tps, map, c.Span);
            return _t.InstantiateFunc(fn, map);
        }

        private static Dictionary<int, List<TypeId>> NewCandidates(TypeId[] tps)
        {
            var candidates = new Dictionary<int, List<TypeId>>();
            foreach (TypeId p in tps) candidates[p.Index] = new List<TypeId>();
            return candidates;
        }

        /// <summary>
        /// The candidates that do not mention the call's own type parameters (a function literal checked against
        /// <c>fun(x: T): T</c> before T is known returns T itself: it must not bind T).
        /// </summary>
        private List<TypeId>? Usable(List<TypeId>? found, TypeId[] tps)
        {
            if (found == null) return null;
            var probe = new Dictionary<int, TypeId>();
            foreach (TypeId p in tps) probe[p.Index] = _t.Never;
            List<TypeId>? usable = null;
            foreach (TypeId t in found)
                if (!_t.Mentions(t, probe)) (usable ??= new List<TypeId>()).Add(t);
            return usable;
        }

        /// <summary>The parameters inferred so far (the rest stay as they are).</summary>
        private Dictionary<int, TypeId> Bound(TypeId[] tps, Dictionary<int, List<TypeId>> candidates)
        {
            var map = new Dictionary<int, TypeId>();
            foreach (TypeId p in tps)
                if (Usable(TypeTable.Found(candidates, p), tps) is List<TypeId> found) map[p.Index] = Candidate(p, found, map);
            return map;
        }

        private static bool AllPositional(TableExpr t)
        {
            foreach (TableField f in t.Fields)
                if (f.Kind != TableFieldKind.Positional) return false;
            return t.Fields.Count > 0;
        }

        /// <summary>
        /// The type argument for <paramref name="p"/>: its candidates' union, with literals widened unless the constraint
        /// asks for literals (<c>K: keyof C</c> takes <c>"x"</c>).
        /// </summary>
        private TypeId Candidate(TypeId p, List<TypeId> found, Dictionary<int, TypeId> map)
        {
            var widened = new List<TypeId>(found.Count);
            foreach (TypeId t in found) widened.Add(Widen(t));
            TypeId wide = _t.Union(widened);
            TypeId constraint = _t[p].Element;
            if (constraint.IsNone) return wide;
            TypeId bound = _t.Substitute(constraint, map);
            if (_rel.IsAssignable(wide, bound)) return wide;
            TypeId exact = _t.Union(found);
            return _rel.IsAssignable(exact, bound) ? exact : wide;
        }

        private TypeId DefaultOf(TypeId param, Dictionary<int, TypeId> map)
        {
            TypeId d = _t[param].Value;
            return d.IsNone ? _t.Unknown : _t.Substitute(d, map);
        }

        /// <summary>Final type arguments: the candidates' union, else the default, else <c>unknown</c> (LN4202 when the results need it).</summary>
        private void Bind(TypeId[] tps, Dictionary<int, List<TypeId>> candidates, Dictionary<int, TypeId> map, TypeInfo info, TextSpan span)
        {
            foreach (TypeId p in tps)
            {
                List<TypeId>? found = Usable(TypeTable.Found(candidates, p), tps);
                if (found != null)
                {
                    map[p.Index] = Candidate(p, found, map);
                    continue;
                }
                map[p.Index] = DefaultOf(p, map);
                if (_t[p].Value.IsNone && _strict && MentionsInResults(info, p))
                    Error(4202, span, "Cannot infer type argument '" + _t.Display(p) + "': give it with '::<...>'.");
            }
        }

        private bool MentionsInResults(TypeInfo info, TypeId p)
        {
            var probe = new Dictionary<int, TypeId> { [p.Index] = _t.Never };
            foreach (TypeId r in info.Results.Types)
                if (_t.Mentions(r, probe)) return true;
            return !info.Results.Tail.IsNone && _t.Mentions(info.Results.Tail, probe);
        }

        private void CheckTypeArguments(TypeId[] tps, Dictionary<int, TypeId> map, TextSpan span)
        {
            foreach (TypeId p in tps)
            {
                TypeId constraint = _t[p].Element;
                if (constraint.IsNone) continue;
                TypeId bound = _t.Substitute(constraint, map);
                if (!_rel.IsAssignable(map[p.Index], bound))
                    Error(4201, span, "Type argument '" + Show(map[p.Index]) + "' does not satisfy the constraint '" + Show(bound) + "'.");
            }
        }

        /// <summary>A generic overload instantiated from argument types already checked (the context-free overload path).</summary>
        private TypeId InstantiateByTypes(TypeId overload, TypeId self, TypePack args)
        {
            TypeInfo info = _t.Info(overload);
            if (info.TypeParams.Length == 0) return overload;
            var candidates = NewCandidates(info.TypeParams);
            var values = new List<TypeId>(args.Count + 1);
            if (!self.IsNone) values.Add(self);
            values.AddRange(args.Types);
            for (int i = 0; i < values.Count; i++)
                _t.Infer(i < info.Params.Length ? info.Params[i].Type : info.VarargParam, values[i], candidates);
            if (args.HasTail)
            {
                for (int k = values.Count; k < info.Params.Length; k++) _t.Infer(info.Params[k].Type, args.Tail, candidates);
                _t.Infer(info.VarargParam, args.Tail, candidates);
            }
            var map = new Dictionary<int, TypeId>();
            foreach (TypeId p in info.TypeParams)
                map[p.Index] = Usable(TypeTable.Found(candidates, p), info.TypeParams) is List<TypeId> found ? Candidate(p, found, map) : DefaultOf(p, map);
            foreach (TypeId p in info.TypeParams)
            {
                TypeId constraint = _t[p].Element;
                if (!constraint.IsNone && !_rel.IsAssignable(map[p.Index], _t.Substitute(constraint, map))) return TypeId.None;
            }
            return _t.InstantiateFunc(overload, map);
        }

        /// <summary>Whether already-checked argument types fit an overload (arity included).</summary>
        private bool Fits(TypeId overload, TypeId self, TypePack args)
        {
            overload = InstantiateByTypes(overload, self, args);
            if (overload.IsNone) return false;
            TypeInfo info = _t.Info(overload);
            FuncParam[] ps = info.Params;
            var values = new List<TypeId>(args.Count + 1);
            if (!self.IsNone) values.Add(self);
            values.AddRange(args.Types);
            for (int i = 0; i < ps.Length; i++)
            {
                TypeId v = i < values.Count ? values[i] : args.HasTail ? args.Tail : TypeId.None;
                if (v.IsNone)
                {
                    if (!ps[i].Optional && !_rel.IsAssignable(_t.Nil, ps[i].Type)) return false;
                    continue;
                }
                if (!_rel.IsAssignable(v, ps[i].Type)) return false;
            }
            for (int i = ps.Length; i < values.Count; i++)
            {
                if (info.VarargParam.IsNone) return !_strict;
                if (!_rel.IsAssignable(values[i], info.VarargParam)) return false;
            }
            if (args.HasTail && !info.VarargParam.IsNone && !_rel.IsAssignable(args.Tail, info.VarargParam)) return false;
            return true;
        }

        private TypePack Invoke(TypeId fn, CallExpr c, TypeId self, TypeId expected)
        {
            TypeId callee = fn;
            if (_t.ContainsNil(fn) && _t.MembersOf(fn).Count > 1)
            {
                if (_strict) Error(2201, c.Callee.Span, "Value may be nil: '" + _src.ToString(c.Callee.Span) + "' has type '" + Show(fn) + "'.");
                callee = _t.RemoveNil(fn);
            }
            TypeInfo info = _t.Info(callee);
            switch (info.Kind)
            {
                case TypeKind.Func:
                    return Signature(callee, c, self, expected);
                case TypeKind.Intersection:
                {
                    var overloads = new List<TypeId>();
                    foreach (TypeId m in info.Members)
                        if (_t.Info(m).Kind == TypeKind.Func) overloads.Add(m);
                    if (overloads.Count == 0) goto default;
                    if (overloads.Count == 1) return Signature(overloads[0], c, self, expected);
                    if (ContextFree(c.Arguments) && c.TypeArgs.Count == 0)
                    {
                        // arguments need no expected type: check them once and match by type (nested overloaded calls stay linear)
                        TypePack argPack = List(c.Arguments, null, TypeId.None);
                        foreach (TypeId o in overloads)
                            if (Fits(o, self, argPack))
                            {
                                TypePack results = _t.Info(InstantiateByTypes(o, self, argPack)).Results;
                                return KeepsMeasure(c, o, argPack) is TypeId unit ? One(unit) : results;
                            }
                        var shown = new List<string>();
                        if (!self.IsNone) shown.Add(Show(self));
                        foreach (TypeId a in argPack.Types) shown.Add(Show(a));
                        if (argPack.HasTail) shown.Add("..." + Show(argPack.Tail));
                        Error(2013, c.Span, "No overload matches this call: (" + string.Join(", ", shown) + ").");
                        return _t[_t.Resolve(overloads[0])].Results;
                    }
                    foreach (TypeId o in overloads)
                    {
                        TypeId candidate = o;
                        if (Speculate(() => Signature(candidate, c, self, expected)) == 0)
                            return Signature(o, c, self, expected);
                    }
                    var args = new List<string>();
                    if (!self.IsNone) args.Add(Show(self));
                    foreach (Expr a in c.Arguments) args.Add(Show(Expr(a)));
                    Error(2013, c.Span, "No overload matches this call: (" + string.Join(", ", args) + ").");
                    return _t[_t.Resolve(overloads[0])].Results;
                }
                case TypeKind.Union when AllCallable(info.Members):
                {
                    // a union of functions: the call must suit every member; the results are their union
                    TypeId failing = TypeId.None;
                    foreach (TypeId m in info.Members)
                    {
                        TypeId member = m;
                        if (Speculate(() => Invoke(member, c, self, expected)) > 0) { failing = m; break; }
                    }
                    if (!failing.IsNone) return Invoke(failing, c, self, expected);
                    var results = new List<TypePack>();
                    foreach (TypeId m in info.Members)
                    {
                        TypeId member = m;
                        TypePack r = TypePack.Empty;
                        Speculate(() => r = Invoke(member, c, self, expected));
                        results.Add(r);
                    }
                    foreach (Expr a in c.Arguments) Expr(a); // record the argument types once, outside speculation
                    return MergeReturns(results, false);
                }
                case TypeKind.Any: case TypeKind.Error: case TypeKind.Function: case TypeKind.Table: case TypeKind.Never:
                    foreach (Expr a in c.Arguments) Expr(a);
                    return info.Kind == TypeKind.Never ? new TypePack(new[] { _t.Never }, TypeId.None) : _t.AnyPack;
                case TypeKind.Unknown:
                    Error(2303, c.Callee.Span, "'unknown' must be narrowed before use.");
                    foreach (Expr a in c.Arguments) Expr(a);
                    return _t.AnyPack;
                default:
                    foreach (Expr a in c.Arguments) Expr(a);
                    Error(2004, c.Callee.Span, "Value of type '" + Show(fn) + "' is not callable.");
                    return new TypePack(new[] { _t.Error }, TypeId.None);
            }
        }

        /// <summary>Checks the arguments of a call against one signature.</summary>
        private TypePack Signature(TypeId fn, CallExpr c, TypeId self, TypeId expected)
        {
            TypeInfo info = _t.Info(fn);
            var pre = new Dictionary<Expr, TypePack>();
            if (info.TypeParams.Length > 0)
            {
                fn = InstantiateCall(fn, info, c, self, expected, pre);
                info = _t.Info(fn);
            }
            else if (c.TypeArgs.Count > 0)
            {
                Error(4203, c.Span, "Function '" + _src.ToString(c.Callee.Span) + "' is not generic: it expects 0 type arguments, got " + c.TypeArgs.Count + ".");
            }
            FuncParam[] ps = info.Params;
            int slot = 0;
            bool noSelf = false;
            if (!self.IsNone)
            {
                if (ps.Length > 0) CheckArgument(self, ps[0], 0, c.Callee.Span);
                else if (info.VarargParam.IsNone && (noSelf = true))
                    Error(2016, c.Method!.Span, "'" + Text(c.Method) + "' takes no 'self': write '" + _src.ToString(c.Callee.Span) + "." +
                        Text(c.Method) + "(...)'.");
                slot = 1;
            }
            int given = slot;
            bool open = false; // the last argument is a multi-value with a variadic tail
            for (int i = 0; i < c.Arguments.Count; i++)
            {
                Expr arg = c.Arguments[i];
                bool last = i == c.Arguments.Count - 1;
                if (last && IsMulti(arg))
                {
                    if (!pre.TryGetValue(arg, out TypePack p)) p = ValuesOf(arg, slot < ps.Length ? ps[slot].Type : info.VarargParam);
                    foreach (TypeId v in p.Types) Argument(v, info, ref slot, arg.Span);
                    given = slot;
                    if (p.HasTail)
                    {
                        open = true;
                        for (int k = slot; k < ps.Length; k++) CheckArgument(_t.Optional(p.Tail), ps[k], k, arg.Span, lenient: true);
                        if (!info.VarargParam.IsNone && !_rel.IsAssignable(p.Tail, info.VarargParam))
                            NotAssignable(p.Tail, info.VarargParam, arg.Span, "Argument " + (slot + 1) + ": ");
                    }
                    continue;
                }
                TypeId paramType = slot < ps.Length ? (ps[slot].Optional ? _t.Optional(ps[slot].Type) : ps[slot].Type) : info.VarargParam;
                TypeId value = pre.TryGetValue(arg, out TypePack checkedOnce) ? (checkedOnce.Count > 0 ? checkedOnce.Types[0] : _t.Nil) : Expr(arg, paramType);
                Argument(value, info, ref slot, arg.Span);
                given = slot;
            }
            if (given > ps.Length && info.VarargParam.IsNone && _strict && !noSelf)
                Error(2003, c.Span, "Expected " + (ps.Length - (self.IsNone ? 0 : 1)) + " arguments, got " + (given - (self.IsNone ? 0 : 1)) + ".");
            if (!open)
            {
                int required = 0;
                for (int k = 0; k < ps.Length; k++)
                    if (!ps[k].Optional && !_t.ContainsNil(ps[k].Type) && !_t.IsAnyLike(ps[k].Type)) required = k + 1;
                if (given < required)
                    Error(2003, c.Span, "Expected " + (required == ps.Length ? "" : "at least ") + (required - (self.IsNone ? 0 : 1)) +
                        " arguments, got " + (given - (self.IsNone ? 0 : 1)) + ".");
            }
            return info.Results;
        }

        private void Argument(TypeId value, TypeInfo info, ref int slot, TextSpan span)
        {
            if (slot < info.Params.Length) CheckArgument(value, info.Params[slot], slot, span);
            else if (!info.VarargParam.IsNone)
            {
                if (!_rel.IsAssignable(value, info.VarargParam)) NotAssignable(value, info.VarargParam, span, "Argument " + (slot + 1) + ": ");
            }
            slot++;
        }

        private void CheckArgument(TypeId value, FuncParam p, int index, TextSpan span, bool lenient = false)
        {
            TypeId target = p.Optional || lenient ? _t.Optional(p.Type) : p.Type;
            if (!_rel.IsAssignable(value, target)) NotAssignable(value, target, span, "Argument " + (index + 1) + ": ");
        }

        // ------------------------------------------------------------------ intrinsics (library functions typed by argument kind)

        /// <summary>
        /// <c>math.max(a, b)</c>, <c>math.abs(t)</c>...: when every argument is the same measure (a numeric distinct type)
        /// and the overload maps its numeric parameter type to itself, the result keeps the unit (plan §12.5).
        /// </summary>
        private TypeId? KeepsMeasure(CallExpr c, TypeId overload, TypePack args)
        {
            if (c.Method != null || !(c.Callee is FieldExpr f) || !(f.Target is NameExpr root) || Text(root.Name) != "math" || !IsFreeGlobal(root.Name)) return null;
            if (args.Count == 0 || !IsMeasure(args.Types[0])) return null;
            TypeId unit = _t.Resolve(args.Types[0]);
            foreach (TypeId a in args.Types) if (_t.Resolve(a) != unit) return null;
            if (args.HasTail && _t.Resolve(args.Tail) != unit) return null;
            TypeInfo fn = _t.Info(overload);
            if (fn.Results.Count != 1) return null;
            TypeId result = _t.Resolve(fn.Results.Types[0]);
            foreach (FuncParam p in fn.Params) if (_t.Resolve(p.Type) != result) return null;
            if (!fn.VarargParam.IsNone && _t.Resolve(fn.VarargParam) != result) return null;
            return unit;
        }

        private string? IntrinsicPath(CallExpr c)
        {
            if (c.Method != null) return null;
            string? path = null;
            if (c.Callee is NameExpr n && IsFreeGlobal(n.Name)) path = Text(n.Name);
            else if (c.Callee is FieldExpr f && f.Target is NameExpr root && IsFreeGlobal(root.Name)) path = Text(root.Name) + "." + Text(f.Name);
            return path != null && _env.Intrinsics.Contains(path) ? path : null;
        }

        private bool IsFreeGlobal(NameNode n) =>
            _bind.References.TryGetValue(n, out Reference r) && r.Symbol.Kind == SymbolKind.FreeGlobal && !_flow.TryGet(r.Symbol, out _);

        private TypePack One(TypeId t) => new TypePack(new[] { t }, TypeId.None);

        private TypePack Intrinsic(string path, CallExpr c)
        {
            IReadOnlyList<Expr> args = c.Arguments;
            TypeId Arg(int i) => i < args.Count ? Expr(args[i]) : _t.Nil;
            switch (path)
            {
                case "assertNever":
                {
                    if (args.Count != 1)
                    {
                        foreach (Expr a in args) Expr(a);
                        Error(2003, c.Span, "Expected 1 arguments, got " + args.Count + ".");
                        return One(_t.Never);
                    }
                    TypeId x = Expr(args[0]);
                    if (_t.KindOf(_t.Resolve(x)) != TypeKind.Never && !_t.IsAnyLike(x))
                        Error(4104, c.Span, "assertNever: '" + _src.ToString(args[0].Span) + "' is not exhaustive, missing " + Show(x) + ".");
                    return One(_t.Never);
                }
                case "assert":
                {
                    if (args.Count == 0)
                    {
                        Error(2003, c.Span, "Expected at least 1 arguments, got 0.");
                        return TypePack.Empty;
                    }
                    TypePack all = List(args, null, TypeId.None);
                    var types = (TypeId[])all.Types.Clone();
                    if (types.Length > 0) types[0] = _t.RemoveNil(types[0], falsy: true);
                    return new TypePack(types, all.Tail);
                }
                case "ipairs":
                {
                    TypeId t = Arg(0);
                    TypeId element = ElementOf(t, c, "ipairs");
                    TypeId iterator = _t.Func(new[] { new FuncParam("t", _t.Any, false), new FuncParam("i", _t.Integer, false) },
                        TypeId.None, new TypePack(new[] { _t.Optional(_t.Integer), element }, TypeId.None));
                    return new TypePack(new[] { iterator, t, _t.IntLiteral(0) }, TypeId.None);
                }
                case "pairs":
                case "next":
                {
                    TypeId t = Arg(0);
                    if (path == "next" && args.Count > 1) Expr(args[1]);
                    (TypeId key, TypeId value) = KeyValueOf(t, c, path);
                    if (path == "next") return new TypePack(new[] { _t.Optional(key), _t.Optional(value) }, TypeId.None);
                    TypeId iterator = _t.Func(new[] { new FuncParam("t", _t.Any, false), new FuncParam("k", _t.Any, true) },
                        TypeId.None, new TypePack(new[] { _t.Optional(key), value }, TypeId.None));
                    return new TypePack(new[] { iterator, t, _t.Nil }, TypeId.None);
                }
                case "select":
                {
                    TypeId n = Arg(0);
                    for (int i = 1; i < args.Count; i++) Expr(args[i]);
                    TypeInfo ni = _t.Info(n);
                    if (ni.Kind == TypeKind.StringLiteral && ni.Text == "#") return One(_t.Integer);
                    if (!_rel.IsAssignable(n, _t.Union(_t.Integer, _t.StringLiteral("#"))))
                        NotAssignable(n, _t.Union(_t.Integer, _t.StringLiteral("#")), args.Count > 0 ? args[0].Span : c.Span, "Argument 1: ");
                    return _t.AnyPack;
                }
                case "setmetatable":
                {
                    TypeId t = Arg(0);
                    TypeId mt = Arg(1);
                    if (!_rel.IsAssignable(t, _t.Table)) NotAssignable(t, _t.Table, args.Count > 0 ? args[0].Span : c.Span, "Argument 1: ");
                    if (!_rel.IsAssignable(mt, _t.Optional(_t.Table))) NotAssignable(mt, _t.Optional(_t.Table), args.Count > 1 ? args[1].Span : c.Span, "Argument 2: ");
                    return One(WithIndex(t, mt, args.Count > 1 ? args[1] : null));
                }
                case "table.insert":
                {
                    TypeId t = Arg(0);
                    TypeId element = ElementOf(t, c, path);
                    if (args.Count == 2)
                        CheckAssignable(Expr(args[1], element), element, args[1].Span);
                    else if (args.Count == 3)
                    {
                        CheckAssignable(Expr(args[1], _t.Integer), _t.Integer, args[1].Span);
                        CheckAssignable(Expr(args[2], element), element, args[2].Span);
                    }
                    else
                    {
                        for (int i = 1; i < args.Count; i++) Expr(args[i]);
                        Error(2003, c.Span, "Expected 2 or 3 arguments, got " + args.Count + ".");
                    }
                    return TypePack.Empty;
                }
                case "table.remove":
                {
                    TypeId t = Arg(0);
                    TypeId element = ElementOf(t, c, path);
                    if (args.Count > 1) CheckAssignable(Expr(args[1], _t.Integer), _t.Integer, args[1].Span);
                    return One(_t.Optional(element));
                }
                case "table.unpack":
                {
                    TypeId t = Arg(0);
                    for (int i = 1; i < args.Count; i++) CheckAssignable(Expr(args[i], _t.Integer), _t.Integer, args[i].Span);
                    TypeInfo info = _t.Info(t);
                    if (info.Kind == TypeKind.Tuple && args.Count == 1) return new TypePack(info.Members, TypeId.None);
                    return new TypePack(System.Array.Empty<TypeId>(), ElementOf(t, c, path));
                }
                default:
                    foreach (Expr a in args) Expr(a);
                    return _t.AnyPack;
            }
        }

        /// <summary>Element type of a sequence (array, tuple); <c>any</c> for untyped tables.</summary>
        private TypeId ElementOf(TypeId t, CallExpr c, string function)
        {
            var elements = new List<TypeId>();
            foreach (TypeId m in _t.MembersOf(t))
            {
                TypeInfo info = _t.Info(m);
                switch (info.Kind)
                {
                    case TypeKind.Array: elements.Add(info.Element); break;
                    case TypeKind.Tuple: elements.Add(_t.Union(info.Members)); break;
                    case TypeKind.Shape when !info.Key.IsNone && _rel.IsAssignable(_t.Integer, info.Key): elements.Add(info.Value); break;
                    case TypeKind.Shape when info.Fields.Length == 0 && info.Key.IsNone: elements.Add(_t.Any); break;
                    case TypeKind.Map when _rel.IsAssignable(_t.Integer, info.Key): elements.Add(info.Element); break;
                    case TypeKind.Any: case TypeKind.Error: case TypeKind.Table: elements.Add(_t.Any); break;
                    case TypeKind.Nil:
                        if (_strict) Error(2201, c.Span, "Value may be nil: '" + function + "' needs a table, got '" + Show(t) + "'.");
                        break;
                    default:
                        Error(2002, c.Arguments.Count > 0 ? c.Arguments[0].Span : c.Span,
                            "Argument 1: type '" + Show(t) + "' is not assignable to parameter of type 'any[]'.");
                        return _t.Error;
                }
            }
            return elements.Count == 0 ? _t.Error : _t.Union(elements);
        }

        private (TypeId Key, TypeId Value) KeyValueOf(TypeId t, CallExpr c, string function)
        {
            var keys = new List<TypeId>();
            var values = new List<TypeId>();
            foreach (TypeId m in _t.MembersOf(t))
            {
                TypeInfo info = _t.Info(m);
                switch (info.Kind)
                {
                    case TypeKind.Map: keys.Add(info.Key); values.Add(info.Element); break;
                    case TypeKind.Array: keys.Add(_t.Integer); values.Add(info.Element); break;
                    case TypeKind.Tuple: keys.Add(_t.Integer); values.Add(_t.Union(info.Members)); break;
                    case TypeKind.Shape:
                        foreach (ShapeField f in info.Fields) { keys.Add(_t.String); values.Add(f.Type); }
                        if (!info.Key.IsNone) { keys.Add(info.Key); values.Add(info.Value); }
                        if (info.Fields.Length == 0 && info.Key.IsNone) { keys.Add(_t.Any); values.Add(_t.Any); }
                        break;
                    case TypeKind.Any: case TypeKind.Error: case TypeKind.Table: keys.Add(_t.Any); values.Add(_t.Any); break;
                    case TypeKind.Nil:
                        if (_strict) Error(2201, c.Span, "Value may be nil: '" + function + "' needs a table, got '" + Show(t) + "'.");
                        break;
                    default:
                        Error(2002, c.Arguments.Count > 0 ? c.Arguments[0].Span : c.Span,
                            "Argument 1: type '" + Show(t) + "' is not assignable to parameter of type 'table'.");
                        return (_t.Error, _t.Error);
                }
            }
            if (keys.Count == 0) return (_t.Error, _t.Error);
            return (_t.Union(keys), _t.Union(values));
        }

        // ------------------------------------------------------------------ function bodies

        /// <summary>
        /// Checks a function body and returns its type. <paramref name="expected"/> gives contextual parameter and
        /// result types; <paramref name="self"/> is the type of the implicit <c>self</c> of a method.
        /// </summary>
        private TypeId Function(FunctionBody body, TypeId expected, TypeId self, TextSpan span, Symbol? recursive = null, Symbol? owner = null, string? field = null,
            ClassMember? method = null)
        {
            TypeInfo? context = null;
            bool untyped = false; // expected 'function' or 'any': parameters are 'any' without a strict-mode error
            if (!expected.IsNone)
                foreach (TypeId m in _t.MembersOf(expected))
                {
                    TypeKind k = _t.Info(m).Kind;
                    if (k == TypeKind.Func)
                    {
                        context = _t.Info(m);
                        break;
                    }
                    if (k == TypeKind.Function || k == TypeKind.Any) untyped = true;
                }
            TypeId[] typeParams = _resolver.PushTypeParams(body.TypeParams);
            if (typeParams.Length == 0 && context != null && context.TypeParams.Length > 0)
                typeParams = context.TypeParams; // 'local id: fun<T>(x: T): T = function(x) return x end'
            var ps = new List<FuncParam>();
            var paramSymbols = new List<(Symbol Symbol, TypeId Type)>();
            int contextIndex = 0;
            if (!self.IsNone)
            {
                ps.Add(new FuncParam("self", self, false));
                contextIndex = 1;
                if (_bind.SelfParameters.TryGetValue(body, out Symbol? selfSymbol)) _types[selfSymbol] = self; // defaults may read it
            }
            TypeId vararg = TypeId.None;
            foreach (Param p in body.Parameters)
            {
                TypeId type;
                if (p.Type != null) type = _resolver.Resolve(p.Type);
                else if (context != null)
                    type = p.IsVararg ? (context.VarargParam.IsNone ? _t.Any : context.VarargParam)
                        : contextIndex < context.Params.Length ? context.Params[contextIndex].Type
                        : context.VarargParam.IsNone ? _t.Any : context.VarargParam;
                else if (p.Default != null)
                    type = DefaultType(p.Default, paramSymbols);
                else
                {
                    if (_strict && !p.IsVararg && !untyped)
                        Error(2301, p.Span, "Implicit 'any' for parameter '" + (p.Name != null ? Text(p.Name) : "...") + "' (strict mode).");
                    type = _t.Any;
                }
                if (p.IsVararg)
                {
                    vararg = type;
                    if (p.Name != null && _bind.Declarations.TryGetValue(p.Name, out Symbol? vs))
                        paramSymbols.Add((vs, _t.Shape(new[] { new ShapeField("n", _t.Integer, false, false) }, _t.Integer, type)));
                    continue;
                }
                bool optional = p.Optional || p.Default != null ||
                    (context != null && contextIndex < context.Params.Length && context.Params[contextIndex].Optional) ||
                    (p.Type == null && context == null && !_strict); // --!nonstrict: untyped parameters may be omitted, as in Lua
                ps.Add(new FuncParam(p.Name != null ? Text(p.Name) : null, type, optional));
                if (p.Name != null && _bind.Declarations.TryGetValue(p.Name, out Symbol? sym))
                {
                    TypeId inside = optional ? _t.Optional(type) : type;
                    if (p.Default != null)
                    {
                        _defaulted[sym] = type;
                        inside = DefaultedInside(inside, p.Type == null && context == null ? type : DefaultType(p.Default, paramSymbols));
                    }
                    paramSymbols.Add((sym, inside));
                }
                contextIndex++;
            }
            bool inferResults = _inferResults;
            _inferResults = false; // only the literal being inferred, not the functions inside it
            TypePack? declared = body.Returns != null ? _resolver.Pack(body.Returns) : inferResults ? null : context?.Results;
            if (body.Returns == null && declared is TypePack ctx && IsVoid(ctx)) declared = null; // a callback may return a value where void is expected
            FuncParam[] parameters = ps.ToArray();
            var shape = new BodyShape(body, declared, vararg, self, paramSymbols, span, _ctorPending) { Prepass = method != null && _methodPrepass > 0 };
            _ctorPending = null;
            Recursion? self2 = null;
            if (recursive != null) self2 = new Recursion(recursive);
            else if (method != null)
            {
                // a class method without written results (plan §12.1): its type is pending until this body gives them
                Symbol? selfSymbol = null;
                if (!self.IsNone) _bind.SelfParameters.TryGetValue(body, out selfSymbol);
                _bind.Declarations.TryGetValue(method.Owner.Decl.Name, out Symbol? classSymbol);
                self2 = new Recursion(classSymbol, method.Name, selfSymbol, method.Type);
            }
            else if (owner != null && field != null)
            {
                // 'function M:f()' calls itself as 'self:f()': 'self' follows the table while its type is assumed
                Symbol? selfSymbol = null;
                if (!self.IsNone) _bind.SelfParameters.TryGetValue(body, out selfSymbol);
                self2 = new Recursion(owner, field, selfSymbol);
            }
            if (self2 != null)
            {
                TypePack assumed = declared ?? _t.AnyPack;
                if (declared == null && _strict && Mentions(body.Body, self2))
                {
                    if (self2.Self != null && self2.Pending.IsNone) shape.SelfOwner = self2.Owner;
                    assumed = RecursiveResults(shape, self2, parameters, typeParams);
                }
                if (recursive != null) _types[recursive] = _t.Func(parameters, vararg, assumed, typeParams);
                else Assume(self2, _t.Func(parameters, vararg, assumed, typeParams));
            }
            TypePack results = Body(shape, null)!.Value;
            if (self2 != null && self2.Owner != null && self2.Pending.IsNone) AddField(self2.Owner, self2.Field!, _t.Any); // pending again: the caller refines it
            _resolver.PopTypeParams();
            TypeId fn = _t.Func(parameters, vararg, results, typeParams);
            _functionTypes[body] = fn;
            return fn;
        }

        /// <summary>What <see cref="Body"/> needs to check a function body (again, for a recursive one).</summary>
        /// <summary>
        /// The type of an unannotated parameter with a default: the default's widened type, read with the parameters
        /// before it in scope (checked again, reporting, when the body is checked).
        /// </summary>
        private TypeId DefaultType(Expr value, List<(Symbol Symbol, TypeId Type)> earlier)
        {
            foreach (var (s, t) in earlier) _types[s] = t;
            TypeId d = _t.Error;
            Speculate(() => d = Expr(value));
            return Widen(d);
        }

        /// <summary>The declared type (with nil: the argument may be omitted) of each parameter with a default.</summary>
        private readonly Dictionary<Symbol, TypeId> _defaulted = new Dictionary<Symbol, TypeId>();

        /// <summary>
        /// Inside the function a defaulted parameter is never nil, unless its default may be nil (or nil is all its type allows).
        /// </summary>
        private TypeId DefaultedInside(TypeId type, TypeId defaultType)
        {
            if (!_t.IsAnyLike(defaultType) && _t.ContainsNil(defaultType)) return type;
            TypeId noNil = _t.RemoveNil(type);
            return _t.KindOf(_t.Resolve(noNil)) == TypeKind.Never ? type : noNil;
        }

        private sealed class BodyShape
        {
            public BodyShape(FunctionBody body, TypePack? declared, TypeId vararg, TypeId self, List<(Symbol, TypeId)> parameters, TextSpan span, ClassInfo? constructor)
            {
                Body = body;
                Declared = declared;
                Vararg = vararg;
                Self = self;
                Parameters = parameters;
                Span = span;
                Constructor = constructor;
            }

            public readonly FunctionBody Body;
            public readonly TypePack? Declared;
            public readonly TypeId Vararg;
            public readonly TypeId Self;
            public readonly List<(Symbol Symbol, TypeId Type)> Parameters;
            public readonly TextSpan Span;
            public readonly ClassInfo? Constructor;

            /// <summary>A class method's first passes (<see cref="Checker.CheckClass"/>): returns of unknown results do not count.</summary>
            public bool Prepass;

            /// <summary>A method of a module table whose results are being inferred: <c>self</c> is the table as it is now.</summary>
            public Symbol? SelfOwner;
        }

        /// <summary>
        /// Checks a function body and gives its results: the declared ones, or the merge of its returns. With
        /// <paramref name="recursion"/>, only the returns that do not come from a call of that (recursive) function count,
        /// and null means there are none (plan §12.1).
        /// </summary>
        private TypePack? Body(BodyShape b, Recursion? recursion)
        {
            FuncCtx outerFn = _fn;
            Flow outerFlow = _flow;
            List<Flow>? outerBreaks = _breaks, outerContinues = _continues;
            _breaks = null;
            _continues = null;
            _fn = new FuncCtx(outerFn, b.Declared, b.Vararg.IsNone ? _t.Nil : b.Vararg) { Constructor = b.Constructor, Recursion = recursion };
            _flow = new Flow();
            foreach (var pair in outerFlow.Narrowings)
                if (!_reassigned.Contains(pair.Key) && pair.Value != _unassigned && pair.Key.Kind != SymbolKind.Hidden)
                    _flow.Set(pair.Key, pair.Value); // closures keep the narrowings of variables nobody reassigns
            if (!b.Self.IsNone && _bind.SelfParameters.TryGetValue(b.Body, out Symbol? selfSymbol))
                _types[selfSymbol] = b.SelfOwner != null ? DeclaredType(b.SelfOwner) : b.Self;
            foreach (var (s, t) in b.Parameters) _types[s] = t;
            foreach (Param p in b.Body.Parameters)
                if (p.Default != null && p.Name != null && _bind.Declarations.TryGetValue(p.Name, out Symbol? ds))
                {
                    TypeId declared = _defaulted.TryGetValue(ds, out TypeId dt) ? dt : DeclaredType(ds);
                    CheckAssignable(Expr(p.Default, declared), declared, p.Default.Span);
                }
            Block(b.Body.Body);
            TypePack? results;
            if (b.Declared is TypePack d2)
            {
                results = d2;
                if (!_flow.Unreachable && RequiresValue(d2))
                    Error(2011, b.Span, "Not all code paths return a value.");
            }
            else if (recursion != null)
            {
                // a return that names the function uses its result; one with an 'any' or an error (its result is an error
                // here) probably does too, unless it is all there is ('return x' with 'x: any')
                var kept = new List<TypePack>();
                var vague = new List<TypePack>();
                for (int i = 0; i < _fn.Returns.Count; i++)
                    if (!_fn.Tainted.Contains(i)) (AnyLike(_fn.Returns[i]) ? vague : kept).Add(_fn.Returns[i]);
                if (kept.Count == 0 && _flow.Unreachable) kept = vague;
                results = kept.Count == 0 && _flow.Unreachable ? (TypePack?)null : MergeReturns(kept, !_flow.Unreachable);
            }
            else if (b.Prepass)
            {
                // a sibling method whose results are not known yet gives an error: such returns wait for the next pass
                var kept = new List<TypePack>();
                foreach (TypePack r in _fn.Returns) if (!HasError(r)) kept.Add(r);
                results = kept.Count == 0 && _fn.Returns.Count > 0 ? UnknownResults : MergeReturns(kept, !_flow.Unreachable);
            }
            else
            {
                results = _strict ? MergeReturns(_fn.Returns, !_flow.Unreachable) : _t.AnyPack;
            }
            _fn = outerFn;
            _breaks = outerBreaks;
            _continues = outerContinues;
            _flow = outerFlow;
            return results;
        }

        /// <summary>
        /// The results of a recursive function without written ones (plan §12.1): first from the returns that do not
        /// use its own result, then once more assuming those, so that <c>return n * fact(n - 1)</c> counts too. When
        /// every return uses its own result, LN2020 asks for the annotation.
        /// </summary>
        /// <summary>
        /// While a recursive function's results are inferred (its body is checked thrice), the results inferred for the
        /// recursive functions nested in it, so that each is inferred once and nesting does not multiply the passes.
        /// </summary>
        private Dictionary<FunctionBody, TypePack>? _nestedRecursion;

        private TypePack RecursiveResults(BodyShape b, Recursion recursive, FuncParam[] parameters, TypeId[] typeParams)
        {
            bool outermost = _nestedRecursion == null;
            if (!outermost && _nestedRecursion!.TryGetValue(b.Body, out TypePack known)) return known;
            if (outermost) _nestedRecursion = new Dictionary<FunctionBody, TypePack>();
            try
            {
                TypePack results = RecursiveResultsCore(b, recursive, parameters, typeParams);
                if (!outermost && !AnyLike(results)) _nestedRecursion![b.Body] = results; // a vague guess may depend on the outer one
                return results;
            }
            finally
            {
                if (outermost) _nestedRecursion = null;
            }
        }

        private TypePack RecursiveResultsCore(BodyShape b, Recursion recursive, FuncParam[] parameters, TypeId[] typeParams)
        {
            TypeId vararg = b.Vararg;
            Assume(recursive, _t.Func(parameters, vararg, new TypePack(System.Array.Empty<TypeId>(), _t.Error), typeParams));
            TypePack? guess = null;
            Speculate(() => guess = Body(b, recursive));
            if (!(guess is TypePack first))
            {
                Error(2020, recursive.Local?.Declaration?.Span ?? b.Span, "Cannot infer the results of recursive function '" + recursive.Name +
                    "': every return uses its own result. Write them: 'function " + recursive.Name + "(...): T'.");
                return _t.AnyPack;
            }
            Assume(recursive, _t.Func(parameters, vararg, first, typeParams));
            TypePack again = first;
            Speculate(() => again = Body(b, null)!.Value);
            return SamePack(again, first) ? first : again;
        }

        /// <summary>The results of a pending class method before its first pass gives them.</summary>
        private TypePack UnknownResults => new TypePack(System.Array.Empty<TypeId>(), _t.Error);

        private bool IsUnknownResults(TypePack p) => p.Count == 0 && p.Tail == _t.Error;

        private bool HasError(TypePack p)
        {
            foreach (TypeId t in p.Types) if (_t.Resolve(t) == _t.Error) return true;
            return p.HasTail && _t.Resolve(p.Tail) == _t.Error;
        }

        private bool AnyLike(TypePack p)
        {
            foreach (TypeId t in p.Types) if (_t.IsAnyLike(t)) return true;
            return p.HasTail && _t.IsAnyLike(p.Tail);
        }

        private static bool SamePack(TypePack a, TypePack b)
        {
            if (a.Count != b.Count || a.Tail != b.Tail) return false;
            for (int i = 0; i < a.Count; i++) if (a.Types[i] != b.Types[i]) return false;
            return true;
        }

        /// <summary>A function whose results are inferred while it calls itself: a local one, or a field of a module table (<c>function M.f</c>).</summary>
        private sealed class Recursion
        {
            public Recursion(Symbol local)
            {
                Local = local;
                Name = local.Name;
            }

            public Recursion(Symbol owner, string field, Symbol? self)
            {
                Owner = owner;
                Field = field;
                Self = self;
                Name = owner.Name + "." + field;
            }

            /// <summary>A class method (<c>self:m()</c>, <c>C.m()</c>) whose pending function type <paramref name="pending"/> takes the results.</summary>
            public Recursion(Symbol? owner, string field, Symbol? self, TypeId pending)
            {
                Owner = owner;
                Field = field;
                Self = self;
                Pending = pending;
                Name = (owner?.Name ?? "self") + ":" + field;
            }

            public readonly TypeId Pending = TypeId.None;
            public readonly Symbol? Local;
            public readonly Symbol? Owner;
            public readonly Symbol? Self;
            public readonly string? Field;
            public readonly string Name;
        }

        private void Assume(Recursion r, TypeId fn)
        {
            if (!r.Pending.IsNone) SetPendingResults(r.Pending, _t[fn].Results);
            else if (r.Local != null) _types[r.Local] = fn;
            else AddField(r.Owner!, r.Field!, fn);
        }

        /// <summary>The results of a class method being inferred; relations computed with the old ones are dropped.</summary>
        private void SetPendingResults(TypeId fn, TypePack results)
        {
            _t.SetPendingResults(fn, results);
            _rel.Clear();
        }

        /// <summary>Whether <paramref name="node"/> names the function anywhere inside (also in nested functions).</summary>
        private bool Mentions(Node node, Recursion symbol)
        {
            var w = new MentionWalker(_bind, _src, symbol);
            w.Walk(node);
            return w.Found;
        }

        private bool Mentions(IReadOnlyList<Expr> exprs, Recursion symbol)
        {
            var w = new MentionWalker(_bind, _src, symbol);
            foreach (Expr e in exprs)
            {
                w.Walk(e);
                if (w.Found) return true;
            }
            return false;
        }

        private sealed class MentionWalker : Lint.SyntaxWalker
        {
            private readonly BindResult _bind;
            private readonly SourceText _src;
            private readonly Recursion _symbol;

            public MentionWalker(BindResult bind, SourceText src, Recursion symbol)
            {
                _bind = bind;
                _src = src;
                _symbol = symbol;
            }

            public bool Found { get; private set; }

            protected override bool Enter(Node node)
            {
                if (Found) return false;
                if (_symbol.Local != null ? node is NameExpr n && Is(n, _symbol.Local)
                    : node is FieldExpr f && f.Target is NameExpr t && _symbol.Owner != null && Is(t, _symbol.Owner) && _src.ToString(f.Name.Span) == _symbol.Field ||
                      node is CallExpr c && c.Method != null && c.Callee is NameExpr m &&
                      (_symbol.Owner != null && Is(m, _symbol.Owner) || _symbol.Self != null && Is(m, _symbol.Self)) &&
                      _src.ToString(c.Method.Span) == _symbol.Field)
                {
                    Found = true;
                    return false;
                }
                return true;
            }

            private bool Is(NameExpr n, Symbol s) => _bind.References.TryGetValue(n.Name, out Reference r) && r.Symbol == s;
        }

        private bool RequiresValue(TypePack p)
        {
            foreach (TypeId t in p.Types)
                if (!_t.ContainsNil(t) && !_t.IsAnyLike(t) && _t.KindOf(_t.Resolve(t)) != TypeKind.Unknown) return true;
            return false;
        }

        private TypePack MergeReturns(List<TypePack> returns, bool fallsOff)
        {
            if (fallsOff) returns.Add(TypePack.Empty);
            if (returns.Count == 0) return new TypePack(new[] { _t.Never }, TypeId.None);
            int n = 0;
            bool tail = false;
            foreach (TypePack p in returns)
            {
                if (p.Count > n) n = p.Count;
                if (p.HasTail) tail = true;
            }
            var types = new TypeId[n];
            for (int i = 0; i < n; i++)
            {
                var at = new List<TypeId>();
                foreach (TypePack p in returns) at.Add(Widen(At(p, i)));
                types[i] = _t.Union(at);
            }
            TypeId tailType = TypeId.None;
            if (tail)
            {
                var tails = new List<TypeId>();
                foreach (TypePack p in returns) if (p.HasTail) tails.Add(Widen(p.Tail));
                tailType = _t.Union(tails);
            }
            if (n == 1 && !tail && _t.KindOf(types[0]) == TypeKind.Nil && returns.Count > 0)
            {
                bool allEmpty = true;
                foreach (TypePack p in returns) if (p.Count > 0) allEmpty = false;
                if (allEmpty) return TypePack.Empty;
            }
            return new TypePack(types, tailType);
        }
    }
}
