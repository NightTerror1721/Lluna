#nullable enable

using System;
using System.Collections.Generic;
using System.Text;

namespace Lluna.Types
{
    /// <summary>
    /// Generics (plan §4.10) and nominal types (§4.6): type parameters, generic aliases and their instantiations,
    /// substitution, inference of type arguments from argument types, and distinct types.
    /// </summary>
    public sealed partial class TypeTable
    {
        private readonly List<TypeId> _incomplete = new List<TypeId>();
        private readonly HashSet<int> _completing = new HashSet<int>(); // templates being completed

        /// <summary>A fresh type parameter (never interned: two <c>T</c>s of different declarations differ).</summary>
        public TypeId NewTypeParam(string name) =>
            Add(new TypeInfo(TypeKind.TypeParam) { Text = name }, null);

        /// <summary>Sets the constraint (<c>T: C</c>) and default (<c>T = D</c>) once they are resolved (they may mention T).</summary>
        public void SetTypeParam(TypeId param, TypeId constraint, TypeId defaultType)
        {
            TypeInfo info = Own(param);
            info.Element = constraint;
            info.Value = defaultType;
        }

        /// <summary>A fresh nominal type over <paramref name="baseType"/> (<c>distinct</c>, or <c>distinct opaque</c>).</summary>
        public TypeId NewDistinct(string name, TypeId baseType, bool opaque) =>
            Add(new TypeInfo(TypeKind.Distinct) { Text = name, Element = baseType, Bool = opaque }, null);

        /// <summary>
        /// A member of a plain enum (<c>Phase.Grow</c>): a nominal type over its literal, display name <c>Enum.Member</c>;
        /// the enum it widens to is set with <see cref="SetEnumOf"/>.
        /// </summary>
        public TypeId NewEnumMember(string display, TypeId literal) =>
            Add(new TypeInfo(TypeKind.Distinct) { Text = display, Element = literal, Int = 1 }, null);

        /// <summary>Links an enum member to its enum type (the union of the members).</summary>
        public void SetEnumOf(TypeId member, TypeId enumType) => Own(member).Value = enumType;

        /// <summary>A <c>@flags</c> enum: a nominal integer whose values combine with <c>|</c>, <c>&amp;</c> and <c>~</c>.</summary>
        public TypeId NewFlagsEnum(string name) => Add(new TypeInfo(TypeKind.Distinct) { Text = name, Element = Integer, Int = 2 }, null);

        /// <summary>
        /// 1 for a plain enum or one of its members, 2 for a flags enum, 0 otherwise; <paramref name="name"/> is the enum's name.
        /// </summary>
        public int EnumKind(TypeId t, out string? name)
        {
            name = null;
            TypeId r = Resolve(t);
            TypeInfo info = Get(r.Index);
            if (info.Kind == TypeKind.Distinct && info.Int != 0)
            {
                name = info.Int == 1 && !info.Value.IsNone ? Display(info.Value) : info.Text;
                return (int)info.Int;
            }
            if (info.Kind != TypeKind.Union) return 0;
            int kind = 0;
            foreach (TypeId m in info.Members)
            {
                TypeInfo mi = Get(Resolve(m).Index);
                if (mi.Kind == TypeKind.Nil) continue;
                if (mi.Kind != TypeKind.Distinct || mi.Int != 1) return 0;
                kind = 1;
                name ??= !mi.Value.IsNone ? Display(mi.Value) : mi.Text;
            }
            return kind;
        }

        /// <summary>The enum an enum member widens to (<c>Phase.Grow</c> → <c>Phase</c>); None for other types.</summary>
        public TypeId EnumOfMember(TypeId t)
        {
            TypeInfo info = Get(Resolve(t).Index);
            return info.Kind == TypeKind.Distinct && info.Int == 1 ? info.Value : TypeId.None;
        }

        /// <summary>Makes an alias generic: its target may mention <paramref name="typeParams"/>.</summary>
        public void SetAliasTypeParams(TypeId alias, TypeId[] typeParams) => Own(alias).TypeParams = typeParams;

        private TypeInfo Own(TypeId id)
        {
            if (_frozen || id.Index < _offset) throw new InvalidOperationException("The type belongs to a frozen type table.");
            return _types[id.Index - _offset];
        }

        /// <summary>
        /// <c>Template&lt;args&gt;</c>: an interned alias whose target is the template's target with the arguments
        /// substituted, computed lazily (the template may still be resolving: recursive generic aliases). Missing
        /// trailing arguments take their defaults (or <c>unknown</c>).
        /// </summary>
        public TypeId Instantiate(TypeId template, IReadOnlyList<TypeId> args)
        {
            TypeInfo info = Get(template.Index);
            TypeId[] ps = info.TypeParams;
            if (ps.Length == 0) return template;
            var full = new TypeId[ps.Length];
            var map = new Dictionary<int, TypeId>();
            bool identity = true;
            for (int i = 0; i < ps.Length; i++)
            {
                TypeId a = i < args.Count ? args[i] : TypeId.None;
                if (a.IsNone)
                {
                    TypeId d = Get(ps[i].Index).Value;
                    a = d.IsNone ? Unknown : Substitute(d, map);
                }
                full[i] = a;
                map[ps[i].Index] = a;
                if (a != ps[i]) identity = false;
            }
            if (identity) return template; // Tree<T> inside Tree's own definition
            string key = "N" + template.Index + "<" + Join(full) + ">";
            if (_interned.TryGetValue(key, out TypeId existing)) return existing;
            if (_parent != null && _parent._interned.TryGetValue(key, out existing)) return existing;
            TypeId node = Add(new TypeInfo(TypeKind.Alias) { Text = info.Text, Key = template, Members = full }, key);
            _incomplete.Add(node); // expanded lazily by Resolve: 'A<T> = { next: A<T[]> }' would never end eagerly
            return node;
        }

        /// <summary>Computes an instantiation's target if its template is resolved; returns whether it is complete.</summary>
        private bool Complete(TypeId node)
        {
            TypeInfo info = Get(node.Index);
            if (!info.Element.IsNone) return true;
            TypeInfo template = Get(info.Key.Index);
            if (template.Element.IsNone) return false;
            // expanding recursion (A<T> = { next: A<T[]>? }) creates new instantiations while completing one: they stay
            // unexpanded (still correct: they expand when used)
            // re-entering the same template while completing it (A<T[]> inside A<T>) is left for later, as is a deep chain
            if (_completing.Count >= 8 || !_completing.Add(info.Key.Index)) return false;
            try
            {
                var map = new Dictionary<int, TypeId>();
                for (int i = 0; i < template.TypeParams.Length; i++) map[template.TypeParams[i].Index] = info.Members[i];
                TypeId target = Substitute(template.Element, map);
                if (info.Element.IsNone) info.Element = target == node ? Error : target;
            }
            finally { _completing.Remove(info.Key.Index); }
            return true;
        }

        /// <summary>Completes every pending instantiation (before freezing; instantiations of unresolved templates become errors).</summary>
        internal void CompleteAll()
        {
            // expanding aliases create new instantiations as they complete (A<T> = { l: A<T[]>?, r: A<{[string]: T}>? }
            // doubles each round): a budget bounds the work; what is left past it becomes 'error' (any-like)
            int budget = 4096;
            for (int round = 0; round < 64 && _incomplete.Count > 0 && budget > 0; round++)
            {
                var pending = new List<TypeId>(_incomplete);
                _incomplete.Clear();
                int done = 0;
                foreach (TypeId n in pending)
                {
                    if (budget > 0 && Complete(n)) { budget--; done++; }
                    else _incomplete.Add(n);
                }
                if (done == 0) break;
            }
            foreach (TypeId n in _incomplete) Get(n.Index).Element = Error;
            _incomplete.Clear();
        }

        /// <summary>
        /// <c>self</c> in the members of a class, interface or declared class (plan §12.1): a type parameter that a member
        /// access replaces by the receiver's type (<see cref="SubstituteSelf"/>), so that a subclass gets itself.
        /// </summary>
        public TypeId SelfType { get; }

        private TypeId _selfStandIn;

        /// <summary>What <c>self</c> becomes on both sides when two structural types that mention it are compared.</summary>
        internal TypeId SelfStandIn => _selfStandIn.IsNone ? (_selfStandIn = NewTypeParam("self")) : _selfStandIn;

        /// <summary>Whether some member mentions <see cref="SelfType"/> (else nothing needs substituting).</summary>
        public bool SelfUsed { get; set; }

        /// <summary><paramref name="t"/> with <c>self</c> replaced by <paramref name="receiver"/>.</summary>
        public TypeId SubstituteSelf(TypeId t, TypeId receiver)
        {
            if (!SelfUsed || t.IsNone || receiver.IsNone || !MentionsSelf(t)) return t;
            return Substitute(t, new Dictionary<int, TypeId> { [SelfType.Index] = receiver });
        }

        /// <summary>Whether <paramref name="t"/> contains <c>self</c> outside classes and named aliases (which keep their own).</summary>
        public bool MentionsSelf(TypeId t) => SelfUsed && MentionsSelf(t, 0);

        private bool MentionsSelf(TypeId t, int depth)
        {
            if (t.IsNone || depth > 24) return false;
            if (t == SelfType) return true;
            TypeInfo info = Get(t.Index);
            switch (info.Kind)
            {
                case TypeKind.Union: case TypeKind.Intersection: case TypeKind.Tuple:
                    foreach (TypeId m in info.Members) if (MentionsSelf(m, depth + 1)) return true;
                    return false;
                case TypeKind.Array:
                    return MentionsSelf(info.Element, depth + 1);
                case TypeKind.Map:
                    return MentionsSelf(info.Key, depth + 1) || MentionsSelf(info.Element, depth + 1);
                case TypeKind.Shape:
                    foreach (ShapeField f in info.Fields) if (MentionsSelf(f.Type, depth + 1)) return true;
                    return MentionsSelf(info.Key, depth + 1) || MentionsSelf(info.Value, depth + 1);
                case TypeKind.Func:
                    foreach (FuncParam p in info.Params) if (MentionsSelf(p.Type, depth + 1)) return true;
                    foreach (TypeId r in info.Results.Types) if (MentionsSelf(r, depth + 1)) return true;
                    if (info.Results.Alternatives != null)
                        foreach (TypePack alt in info.Results.Alternatives)
                        {
                            foreach (TypeId r in alt.Types) if (MentionsSelf(r, depth + 1)) return true;
                            if (MentionsSelf(alt.Tail, depth + 1)) return true;
                        }
                    return MentionsSelf(info.VarargParam, depth + 1) || MentionsSelf(info.Results.Tail, depth + 1);
                case TypeKind.Distinct when info.Int == ClassMarker:
                    // the arguments of a generic class ('Pool<self>'), not the class's own members
                    if (!info.Value.IsNone) foreach (TypeId m in info.Members) if (MentionsSelf(m, depth + 1)) return true;
                    return false;
                case TypeKind.Distinct:
                    return MentionsSelf(info.Element, depth + 1); // type Id<T> = distinct T
                case TypeKind.Deferred:
                    foreach (TypeId m in info.Members) if (MentionsSelf(m, depth + 1)) return true;
                    return false;
                case TypeKind.Alias:
                    if (!info.Key.IsNone) foreach (TypeId m in info.Members) if (MentionsSelf(m, depth + 1)) return true;
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>Replaces type parameters by the types in <paramref name="map"/> (keyed by parameter index).</summary>
        public TypeId Substitute(TypeId t, IReadOnlyDictionary<int, TypeId> map)
        {
            if (map.Count == 0 || t.IsNone) return t;
            return Substitute(t, map, new Dictionary<int, TypeId>());
        }

        private static readonly Dictionary<int, TypeId> NoMap = new Dictionary<int, TypeId>();
        private bool _erasing;

        /// <summary>
        /// The type with every distinct type replaced by its base, at any depth (<c>UnitId?</c> → <c>integer?</c>,
        /// <c>UnitId[]</c> → <c>integer[]</c>): what a cast can convert from or to.
        /// </summary>
        public TypeId EraseDistinct(TypeId t)
        {
            bool saved = _erasing;
            _erasing = true;
            try { return Substitute(t, NoMap, new Dictionary<int, TypeId>()); }
            finally { _erasing = saved; }
        }

        private TypeId Substitute(TypeId t, IReadOnlyDictionary<int, TypeId> map, Dictionary<int, TypeId> memo)
        {
            if (t.IsNone) return t;
            if (memo.TryGetValue(t.Index, out TypeId done)) return done;
            if (_erasing)
            {
                // looks through aliases (recursive ones meet themselves: the placeholder keeps them as they are)
                memo[t.Index] = t;
                TypeId r = Resolve(t);
                if (r != t)
                {
                    TypeId er = Substitute(r, map, memo);
                    memo[t.Index] = er == r ? t : er;
                    return memo[t.Index];
                }
            }
            TypeInfo info = Get(t.Index);
            TypeId result = t;
            switch (info.Kind)
            {
                case TypeKind.TypeParam:
                    if (map.TryGetValue(t.Index, out TypeId mapped)) result = mapped;
                    break;
                case TypeKind.Distinct when info.Int == ClassMarker:
                    result = SubstituteClass(t, info, map, memo);
                    break;
                case TypeKind.Distinct:
                {
                    TypeId b = Substitute(info.Element, map, memo);
                    if (_erasing) result = b;
                    else if (b != info.Element) result = NewDistinct(info.Text ?? "distinct", b, info.Bool); // type Id<T> = distinct T
                    break;
                }
                case TypeKind.Deferred:
                {
                    TypeId[] ms = SubstituteAll(info.Members, map, memo, out bool changed);
                    if (changed) result = ApplyOperator(info.Text!, ms, out _, out _);
                    break;
                }
                case TypeKind.Alias:
                    if (!info.Key.IsNone)
                    {
                        TypeId[] args = SubstituteAll(info.Members, map, memo, out bool changed);
                        if (changed) result = Instantiate(info.Key, args);
                    }
                    else if (info.TypeParams.Length > 0)
                    {
                        var args = new TypeId[info.TypeParams.Length];
                        bool changed = false;
                        for (int i = 0; i < args.Length; i++)
                        {
                            args[i] = map.TryGetValue(info.TypeParams[i].Index, out TypeId a) ? a : info.TypeParams[i];
                            if (args[i] != info.TypeParams[i]) changed = true;
                        }
                        if (changed) result = Instantiate(t, args);
                    }
                    break;
                case TypeKind.Union:
                {
                    TypeId[] ms = SubstituteAll(info.Members, map, memo, out bool changed);
                    if (changed) result = Union(ms);
                    break;
                }
                case TypeKind.Intersection:
                {
                    TypeId[] ms = SubstituteAll(info.Members, map, memo, out bool changed);
                    if (changed) result = Intersection(ms);
                    break;
                }
                case TypeKind.Array:
                {
                    TypeId e = Substitute(info.Element, map, memo);
                    if (e != info.Element) result = Array(e, info.Readonly);
                    break;
                }
                case TypeKind.Map:
                {
                    TypeId k = Substitute(info.Key, map, memo), v = Substitute(info.Element, map, memo);
                    if (k != info.Key || v != info.Element) result = Map(k, v, info.Readonly);
                    break;
                }
                case TypeKind.Tuple:
                {
                    TypeId[] ms = SubstituteAll(info.Members, map, memo, out bool changed);
                    if (changed) result = Tuple(ms, info.Readonly);
                    break;
                }
                case TypeKind.Shape:
                {
                    bool changed = false;
                    var fields = new ShapeField[info.Fields.Length];
                    for (int i = 0; i < fields.Length; i++)
                    {
                        ShapeField f = info.Fields[i];
                        TypeId ft = Substitute(f.Type, map, memo);
                        if (ft != f.Type) changed = true;
                        fields[i] = new ShapeField(f.Name, ft, f.Optional, f.Readonly);
                    }
                    TypeId k = Substitute(info.Key, map, memo), v = Substitute(info.Value, map, memo);
                    if (changed || k != info.Key || v != info.Value) result = Shape(fields, k, v);
                    break;
                }
                case TypeKind.Func:
                    result = SubstituteFunc(info, map, memo, info.TypeParams, out _);
                    if (result.IsNone) result = t;
                    else if (info.Pending) result = DerivePending(t, result, map);
                    break;
            }
            memo[t.Index] = result;
            return result;
        }

        /// <summary>The function with its parameters and results substituted; None when nothing changed.</summary>
        private TypeId SubstituteFunc(TypeInfo info, IReadOnlyDictionary<int, TypeId> map, Dictionary<int, TypeId> memo,
            TypeId[] keepTypeParams, out bool changed)
        {
            changed = false;
            if (keepTypeParams.Length > 0 && map.Count > 0)
            {
                // an inner generic function (put<U: T>): its parameters' constraints and defaults may mention the outer ones
                TypeId[]? fresh = null;
                for (int i = 0; i < keepTypeParams.Length; i++)
                {
                    TypeInfo tp = Get(keepTypeParams[i].Index);
                    TypeId c = Substitute(tp.Element, map, memo), d = Substitute(tp.Value, map, memo);
                    if (c == tp.Element && d == tp.Value) continue;
                    fresh ??= (TypeId[])keepTypeParams.Clone();
                    fresh[i] = NewTypeParam(tp.Text ?? "T");
                }
                if (fresh != null)
                {
                    var inner = new Dictionary<int, TypeId>();
                    foreach (var pair in map) inner[pair.Key] = pair.Value;
                    for (int i = 0; i < fresh.Length; i++) inner[keepTypeParams[i].Index] = fresh[i];
                    for (int i = 0; i < fresh.Length; i++)
                    {
                        if (fresh[i] == keepTypeParams[i]) continue;
                        TypeInfo tp = Get(keepTypeParams[i].Index);
                        SetTypeParam(fresh[i], Substitute(tp.Element, inner), Substitute(tp.Value, inner));
                    }
                    TypeId r = SubstituteFunc(info, inner, new Dictionary<int, TypeId>(), fresh, out _);
                    changed = true;
                    return r.IsNone ? Func(info.Params, info.VarargParam, info.Results, fresh) : r;
                }
            }
            var ps = new FuncParam[info.Params.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                FuncParam p = info.Params[i];
                TypeId pt = Substitute(p.Type, map, memo);
                if (pt != p.Type) changed = true;
                ps[i] = new FuncParam(p.Name, pt, p.Optional);
            }
            TypeId vararg = Substitute(info.VarargParam, map, memo);
            TypePack results = SubstitutePack(info.Results, map, memo, out bool rc);
            changed |= vararg != info.VarargParam || rc;
            if (!changed && keepTypeParams == info.TypeParams) return TypeId.None;
            return Func(ps, vararg, results, keepTypeParams);
        }

        private TypePack SubstitutePack(TypePack p, IReadOnlyDictionary<int, TypeId> map, Dictionary<int, TypeId> memo, out bool changed)
        {
            if (p.Alternatives != null)
            {
                var alts = new TypePack[p.Alternatives.Length];
                changed = false;
                for (int i = 0; i < alts.Length; i++)
                {
                    alts[i] = SubstitutePack(p.Alternatives[i], map, memo, out bool c);
                    changed |= c;
                }
                return changed ? Linked(alts) : p;
            }
            TypeId[] rs = SubstituteAll(p.Types, map, memo, out bool rc);
            TypeId tail = Substitute(p.Tail, map, memo);
            changed = rc || tail != p.Tail;
            return changed ? new TypePack(rs, tail) : p;
        }

        /// <summary>
        /// Linked results (plan §12.3): one of <paramref name="alternatives"/> as a whole, e.g. <c>(true) | (false, Refusal)</c>.
        /// The pack's own types merge them slot by slot (a missing value is nil).
        /// </summary>
        public TypePack Linked(TypePack[] alternatives)
        {
            if (alternatives.Length == 1) return alternatives[0];
            int n = 0;
            bool tail = false;
            foreach (TypePack a in alternatives)
            {
                if (a.Count > n) n = a.Count;
                if (a.HasTail) tail = true;
            }
            var types = new TypeId[n];
            var at = new List<TypeId>();
            for (int i = 0; i < n; i++)
            {
                at.Clear();
                foreach (TypePack a in alternatives) at.Add(i < a.Count ? a.Types[i] : a.HasTail ? Optional(a.Tail) : Nil);
                types[i] = Union(at);
            }
            TypeId tailType = TypeId.None;
            if (tail)
            {
                at.Clear();
                foreach (TypePack a in alternatives) at.Add(a.HasTail ? a.Tail : Nil);
                tailType = Union(at);
            }
            return new TypePack(types, tailType, alternatives);
        }

        /// <summary>A generic function with its type parameters replaced (the result is not generic).</summary>
        public TypeId InstantiateFunc(TypeId fn, IReadOnlyDictionary<int, TypeId> map)
        {
            TypeInfo info = Get(Resolve(fn).Index);
            if (info.Kind != TypeKind.Func) return fn;
            TypeId r = SubstituteFunc(info, map, new Dictionary<int, TypeId>(), System.Array.Empty<TypeId>(), out _);
            if (!r.IsNone && info.Pending) r = DerivePending(Resolve(fn), r, map);
            return r.IsNone ? fn : r;
        }

        // ------------------------------------------------------------------ pending results (class methods, plan §12.1)

        private Dictionary<int, List<(TypeId Node, Dictionary<int, TypeId> Map)>>? _pendingDerived;

        /// <summary>
        /// A function type whose results are inferred later (<see cref="SetPendingResults"/>): never interned, so that
        /// the shapes holding it see the results once known; substituted copies made meanwhile follow it.
        /// </summary>
        public TypeId PendingFunc(FuncParam[] parameters, TypeId varargParam, TypePack results, TypeId[] typeParams) =>
            Add(new TypeInfo(TypeKind.Func) { Params = parameters, VarargParam = varargParam, Results = results, TypeParams = typeParams, Pending = true }, null);

        /// <summary>A pending copy of <paramref name="source"/> with other type parameters (a method on its class value): it follows the source.</summary>
        public TypeId PendingCopy(TypeId source, TypeId[] typeParams)
        {
            TypeInfo s = Get(source.Index);
            TypeId copy = PendingFunc(s.Params, s.VarargParam, s.Results, typeParams);
            Follow(source, copy, new Dictionary<int, TypeId>());
            return copy;
        }

        private TypeId DerivePending(TypeId source, TypeId substituted, IReadOnlyDictionary<int, TypeId> map)
        {
            TypeInfo c = Get(substituted.Index);
            TypeId node = PendingFunc(c.Params, c.VarargParam, c.Results, c.TypeParams);
            var copy = new Dictionary<int, TypeId>();
            foreach (var pair in map) copy[pair.Key] = pair.Value;
            Follow(source, node, copy);
            return node;
        }

        private void Follow(TypeId source, TypeId node, Dictionary<int, TypeId> map)
        {
            _pendingDerived ??= new Dictionary<int, List<(TypeId, Dictionary<int, TypeId>)>>();
            if (!_pendingDerived.TryGetValue(source.Index, out var list)) _pendingDerived[source.Index] = list = new List<(TypeId, Dictionary<int, TypeId>)>();
            list.Add((node, map));
        }

        /// <summary>Sets the results of a pending function type and of the copies made from it (relations computed with the old ones are dropped).</summary>
        public void SetPendingResults(TypeId fn, TypePack results)
        {
            TypeInfo info = Get(fn.Index);
            if (!info.Pending || fn.Index < _offset) return;
            info.Results = results;
            if (_pendingDerived != null && _pendingDerived.TryGetValue(fn.Index, out var list))
                foreach (var (node, map) in list)
                    SetPendingResults(node, map.Count == 0 ? results : SubstitutePack(results, map, new Dictionary<int, TypeId>(), out _));
            _strictRelations?.Clear();
        }

        /// <summary>Ends the inference of a pending function type: later copies are ordinary functions.</summary>
        public void Settle(TypeId fn)
        {
            TypeInfo info = Get(fn.Index);
            if (!info.Pending || fn.Index < _offset) return;
            info.Pending = false;
            if (_pendingDerived != null && _pendingDerived.TryGetValue(fn.Index, out var list))
            {
                _pendingDerived.Remove(fn.Index);
                foreach (var (node, _) in list) Settle(node);
            }
        }

        private TypeId[] SubstituteAll(TypeId[] ids, IReadOnlyDictionary<int, TypeId> map, Dictionary<int, TypeId> memo, out bool changed)
        {
            changed = false;
            var result = new TypeId[ids.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                result[i] = Substitute(ids[i], map, memo);
                if (result[i] != ids[i]) changed = true;
            }
            return result;
        }

        /// <summary>Whether <paramref name="t"/> mentions one of the parameters (keys of <paramref name="params"/>).</summary>
        public bool Mentions(TypeId t, IReadOnlyDictionary<int, TypeId> @params)
        {
            var probe = new Dictionary<int, TypeId>();
            foreach (var pair in @params) probe[pair.Key] = Never; // any replacement works: substitution changes t iff it mentions one
            return Substitute(t, probe) != t;
        }

        // ------------------------------------------------------------------ inference

        /// <summary>
        /// Collects candidates for the type parameters (keys of <paramref name="candidates"/>) by matching a
        /// parameter type against the type of the argument given for it.
        /// </summary>
        /// <remarks>
        /// Candidates found in contravariant positions (parameters of a callback) are kept under the key
        /// <c>-(index + 1)</c>: they count only when no covariant candidate exists (see <see cref="Found"/>).
        /// </remarks>
        public void Infer(TypeId param, TypeId arg, Dictionary<int, List<TypeId>> candidates) => Infer(param, arg, candidates, 0, false);

        /// <summary>The candidates of <paramref name="p"/>: the covariant ones, else the contravariant ones; null when none.</summary>
        public static List<TypeId>? Found(Dictionary<int, List<TypeId>> candidates, TypeId p)
        {
            if (candidates.TryGetValue(p.Index, out List<TypeId>? co) && co.Count > 0) return co;
            if (candidates.TryGetValue(-(p.Index + 1), out List<TypeId>? contra) && contra.Count > 0) return contra;
            return null;
        }

        private void Infer(TypeId param, TypeId arg, Dictionary<int, List<TypeId>> candidates, int depth, bool contra)
        {
            if (depth > 12 || param.IsNone || arg.IsNone) return;
            TypeId p = Resolve(param);
            TypeInfo pi = Get(p.Index);
            if (pi.Kind == TypeKind.TypeParam)
            {
                if (!candidates.ContainsKey(p.Index)) return;
                int key = contra ? -(p.Index + 1) : p.Index;
                if (!candidates.TryGetValue(key, out List<TypeId>? list)) candidates[key] = list = new List<TypeId>();
                list.Add(arg);
                return;
            }
            TypeId a = Resolve(arg);
            TypeInfo ai = Get(a.Index);
            if (ai.Kind == TypeKind.Never) return;
            bool emptyTable = ai.Kind == TypeKind.Shape && ai.Fields.Length == 0 && ai.Key.IsNone && pi.Kind != TypeKind.Shape;
            if (ai.Kind == TypeKind.Table || ai.Kind == TypeKind.Any || ai.Kind == TypeKind.Error || emptyTable)
            {
                // nothing to learn ('any', the any-table escape hatch, '{}'): the parameter's type parameters become 'any'
                var mentioned = new List<int>();
                foreach (var pair in candidates)
                    if (pair.Key >= 0 && Mentions(p, new Dictionary<int, TypeId> { [pair.Key] = Never })) mentioned.Add(pair.Key);
                foreach (int k in mentioned) candidates[k].Add(Any);
                return;
            }
            switch (pi.Kind)
            {
                case TypeKind.Union:
                {
                    // T | nil, T | string ...: the argument's members not matched by a fixed member go to the naked parameter
                    TypeId naked = TypeId.None;
                    var fixedMembers = new HashSet<int>();
                    foreach (TypeId m in pi.Members)
                    {
                        if (Get(m.Index).Kind == TypeKind.TypeParam && candidates.ContainsKey(m.Index)) naked = m;
                        else fixedMembers.Add(m.Index);
                    }
                    var rest = new List<TypeId>();
                    foreach (TypeId am in MembersOf(a))
                        if (!fixedMembers.Contains(am.Index)) rest.Add(am);
                    if (!naked.IsNone)
                    {
                        if (rest.Count > 0) Infer(naked, Union(rest), candidates, depth + 1, contra);
                        return;
                    }
                    foreach (TypeId m in pi.Members) Infer(m, a, candidates, depth + 1, contra);
                    return;
                }
                case TypeKind.Intersection:
                    foreach (TypeId m in pi.Members) Infer(m, a, candidates, depth + 1, contra);
                    return;
                case TypeKind.Array:
                    if (ai.Kind == TypeKind.Array) Infer(pi.Element, ai.Element, candidates, depth + 1, contra);
                    else if (ai.Kind == TypeKind.Tuple) Infer(pi.Element, Union(ai.Members), candidates, depth + 1, contra);
                    return;
                case TypeKind.Map:
                    if (ai.Kind == TypeKind.Map)
                    {
                        Infer(pi.Key, ai.Key, candidates, depth + 1, contra);
                        Infer(pi.Element, ai.Element, candidates, depth + 1, contra);
                    }
                    else if (ai.Kind == TypeKind.Array || ai.Kind == TypeKind.Tuple)
                    {
                        Infer(pi.Key, Integer, candidates, depth + 1, contra);
                        Infer(pi.Element, ai.Kind == TypeKind.Array ? ai.Element : Union(ai.Members), candidates, depth + 1, contra);
                    }
                    else if (ai.Kind == TypeKind.Shape)
                    {
                        var values = new List<TypeId>();
                        foreach (ShapeField f in ai.Fields) values.Add(f.Type);
                        if (!ai.Key.IsNone) { Infer(pi.Key, ai.Key, candidates, depth + 1, contra); values.Add(ai.Value); }
                        if (ai.Fields.Length > 0) Infer(pi.Key, String, candidates, depth + 1, contra);
                        if (values.Count > 0) Infer(pi.Element, Union(values), candidates, depth + 1, contra);
                    }
                    return;
                case TypeKind.Tuple:
                    if (ai.Kind == TypeKind.Tuple)
                        for (int i = 0; i < pi.Members.Length && i < ai.Members.Length; i++) Infer(pi.Members[i], ai.Members[i], candidates, depth + 1, contra);
                    return;
                case TypeKind.Shape:
                    if (ai.Kind == TypeKind.Shape)
                    {
                        foreach (ShapeField f in pi.Fields)
                        {
                            int i = Relations.FindField(ai.Fields, f.Name);
                            if (i >= 0) Infer(f.Type, ai.Fields[i].Type, candidates, depth + 1, contra);
                        }
                        if (!pi.Key.IsNone && !ai.Key.IsNone)
                        {
                            Infer(pi.Key, ai.Key, candidates, depth + 1, contra);
                            Infer(pi.Value, ai.Value, candidates, depth + 1, contra);
                        }
                    }
                    else if (ai.Kind == TypeKind.Intersection)
                    {
                        foreach (TypeId m in ai.Members) Infer(p, m, candidates, depth + 1, contra);
                    }
                    return;
                case TypeKind.Distinct:
                    if (pi.Int == ClassMarker) InferClass(p, a, candidates, depth, contra);
                    return;
                case TypeKind.Func:
                    if (ai.Kind == TypeKind.Func)
                    {
                        for (int i = 0; i < pi.Params.Length && i < ai.Params.Length; i++)
                            Infer(pi.Params[i].Type, ai.Params[i].Type, candidates, depth + 1, !contra);
                        Infer(pi.VarargParam, ai.VarargParam, candidates, depth + 1, !contra);
                        for (int i = 0; i < pi.Results.Count; i++)
                        {
                            TypeId r = i < ai.Results.Count ? ai.Results.Types[i] : ai.Results.Tail;
                            Infer(pi.Results.Types[i], r, candidates, depth + 1, contra);
                        }
                        Infer(pi.Results.Tail, ai.Results.Tail, candidates, depth + 1, contra);
                    }
                    else if (ai.Kind == TypeKind.Intersection)
                    {
                        foreach (TypeId m in ai.Members)
                            if (Get(Resolve(m).Index).Kind == TypeKind.Func) { Infer(p, m, candidates, depth + 1, contra); break; }
                    }
                    return;
            }
        }

        /// <summary>
        /// <c>Pool&lt;T&gt;</c> against <c>Pool&lt;Unit&gt;</c> or a class derived from it: the type arguments pair up.
        /// </summary>
        private void InferClass(TypeId p, TypeId a, Dictionary<int, List<TypeId>> candidates, int depth, bool contra)
        {
            TypeId declaration = ClassDeclaration(p);
            for (int guard = 0; guard < 256 && !a.IsNone && IsClass(a); guard++)
            {
                if (ClassDeclaration(a) == declaration)
                {
                    TypeId[] wanted = ClassArguments(p), given = ClassArguments(a);
                    for (int i = 0; i < wanted.Length && i < given.Length; i++) Infer(wanted[i], given[i], candidates, depth + 1, contra);
                    return;
                }
                a = ClassBase(a);
            }
        }

        /// <summary>Display helper for diagnostics: <c>T, U</c>.</summary>
        public string DisplayList(IReadOnlyList<TypeId> types)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < types.Count; i++) sb.Append(i > 0 ? ", " : "").Append(Display(types[i]));
            return sb.ToString();
        }
    }
}
