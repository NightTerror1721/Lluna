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
        private readonly HashSet<int> _completing = new HashSet<int>();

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
            // expanding recursion (A<T> = { next: A<T[]>? }) creates new instantiations while completing one: a depth
            // bound leaves deeper ones unexpanded (still correct, they expand when used); re-entry is refused
            if (_completing.Count >= 8 || !_completing.Add(node.Index)) return false;
            try
            {
                var map = new Dictionary<int, TypeId>();
                for (int i = 0; i < template.TypeParams.Length; i++) map[template.TypeParams[i].Index] = info.Members[i];
                TypeId target = Substitute(template.Element, map);
                if (info.Element.IsNone) info.Element = target == node ? Error : target;
            }
            finally { _completing.Remove(node.Index); }
            return true;
        }

        /// <summary>Completes every pending instantiation (before freezing; instantiations of unresolved templates become errors).</summary>
        internal void CompleteAll()
        {
            for (int round = 0; round < 64 && _incomplete.Count > 0; round++)
            {
                var pending = new List<TypeId>(_incomplete);
                _incomplete.Clear();
                foreach (TypeId n in pending)
                    if (!Complete(n)) _incomplete.Add(n);
                if (_incomplete.Count == pending.Count) break;
            }
            foreach (TypeId n in _incomplete) Get(n.Index).Element = Error;
            _incomplete.Clear();
        }

        /// <summary>Replaces type parameters by the types in <paramref name="map"/> (keyed by parameter index).</summary>
        public TypeId Substitute(TypeId t, IReadOnlyDictionary<int, TypeId> map)
        {
            if (map.Count == 0 || t.IsNone) return t;
            return Substitute(t, map, new Dictionary<int, TypeId>());
        }

        private TypeId Substitute(TypeId t, IReadOnlyDictionary<int, TypeId> map, Dictionary<int, TypeId> memo)
        {
            if (t.IsNone) return t;
            if (memo.TryGetValue(t.Index, out TypeId done)) return done;
            TypeInfo info = Get(t.Index);
            TypeId result = t;
            switch (info.Kind)
            {
                case TypeKind.TypeParam:
                    if (map.TryGetValue(t.Index, out TypeId mapped)) result = mapped;
                    break;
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
            var ps = new FuncParam[info.Params.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                FuncParam p = info.Params[i];
                TypeId pt = Substitute(p.Type, map, memo);
                if (pt != p.Type) changed = true;
                ps[i] = new FuncParam(p.Name, pt, p.Optional);
            }
            TypeId vararg = Substitute(info.VarargParam, map, memo);
            TypeId[] rs = SubstituteAll(info.Results.Types, map, memo, out bool rc);
            TypeId tail = Substitute(info.Results.Tail, map, memo);
            changed |= vararg != info.VarargParam || rc || tail != info.Results.Tail;
            if (!changed && keepTypeParams == info.TypeParams) return TypeId.None;
            return Func(ps, vararg, new TypePack(rs, tail), keepTypeParams);
        }

        /// <summary>A generic function with its type parameters replaced (the result is not generic).</summary>
        public TypeId InstantiateFunc(TypeId fn, IReadOnlyDictionary<int, TypeId> map)
        {
            TypeInfo info = Get(Resolve(fn).Index);
            if (info.Kind != TypeKind.Func) return fn;
            TypeId r = SubstituteFunc(info, map, new Dictionary<int, TypeId>(), System.Array.Empty<TypeId>(), out _);
            return r.IsNone ? fn : r;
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
        public void Infer(TypeId param, TypeId arg, Dictionary<int, List<TypeId>> candidates) => Infer(param, arg, candidates, 0);

        private void Infer(TypeId param, TypeId arg, Dictionary<int, List<TypeId>> candidates, int depth)
        {
            if (depth > 12 || param.IsNone || arg.IsNone) return;
            TypeId p = Resolve(param);
            TypeInfo pi = Get(p.Index);
            if (pi.Kind == TypeKind.TypeParam)
            {
                if (candidates.TryGetValue(p.Index, out List<TypeId>? list)) list.Add(arg);
                return;
            }
            TypeId a = Resolve(arg);
            TypeInfo ai = Get(a.Index);
            if (ai.Kind == TypeKind.Any || ai.Kind == TypeKind.Error || ai.Kind == TypeKind.Never) return;
            if (ai.Kind == TypeKind.Table)
            {
                // the any-table escape hatch: whatever the parameter's structure, its type parameters become 'any'
                foreach (var pair in candidates)
                    if (Mentions(p, new Dictionary<int, TypeId> { [pair.Key] = Never })) pair.Value.Add(Any);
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
                        if (rest.Count > 0) Infer(naked, Union(rest), candidates, depth + 1);
                        return;
                    }
                    foreach (TypeId m in pi.Members) Infer(m, a, candidates, depth + 1);
                    return;
                }
                case TypeKind.Intersection:
                    foreach (TypeId m in pi.Members) Infer(m, a, candidates, depth + 1);
                    return;
                case TypeKind.Array:
                    if (ai.Kind == TypeKind.Array) Infer(pi.Element, ai.Element, candidates, depth + 1);
                    else if (ai.Kind == TypeKind.Tuple) Infer(pi.Element, Union(ai.Members), candidates, depth + 1);
                    return;
                case TypeKind.Map:
                    if (ai.Kind == TypeKind.Map)
                    {
                        Infer(pi.Key, ai.Key, candidates, depth + 1);
                        Infer(pi.Element, ai.Element, candidates, depth + 1);
                    }
                    else if (ai.Kind == TypeKind.Array)
                    {
                        Infer(pi.Key, Integer, candidates, depth + 1);
                        Infer(pi.Element, ai.Element, candidates, depth + 1);
                    }
                    else if (ai.Kind == TypeKind.Shape)
                    {
                        var values = new List<TypeId>();
                        foreach (ShapeField f in ai.Fields) values.Add(f.Type);
                        if (!ai.Key.IsNone) { Infer(pi.Key, ai.Key, candidates, depth + 1); values.Add(ai.Value); }
                        if (ai.Fields.Length > 0) Infer(pi.Key, String, candidates, depth + 1);
                        if (values.Count > 0) Infer(pi.Element, Union(values), candidates, depth + 1);
                    }
                    return;
                case TypeKind.Tuple:
                    if (ai.Kind == TypeKind.Tuple)
                        for (int i = 0; i < pi.Members.Length && i < ai.Members.Length; i++) Infer(pi.Members[i], ai.Members[i], candidates, depth + 1);
                    return;
                case TypeKind.Shape:
                    if (ai.Kind == TypeKind.Shape)
                    {
                        foreach (ShapeField f in pi.Fields)
                        {
                            int i = Relations.FindField(ai.Fields, f.Name);
                            if (i >= 0) Infer(f.Type, ai.Fields[i].Type, candidates, depth + 1);
                        }
                        if (!pi.Key.IsNone && !ai.Key.IsNone)
                        {
                            Infer(pi.Key, ai.Key, candidates, depth + 1);
                            Infer(pi.Value, ai.Value, candidates, depth + 1);
                        }
                    }
                    else if (ai.Kind == TypeKind.Intersection)
                    {
                        foreach (TypeId m in ai.Members) Infer(p, m, candidates, depth + 1);
                    }
                    return;
                case TypeKind.Func:
                    if (ai.Kind == TypeKind.Func)
                    {
                        for (int i = 0; i < pi.Params.Length && i < ai.Params.Length; i++)
                            Infer(pi.Params[i].Type, ai.Params[i].Type, candidates, depth + 1);
                        Infer(pi.VarargParam, ai.VarargParam, candidates, depth + 1);
                        for (int i = 0; i < pi.Results.Count; i++)
                        {
                            TypeId r = i < ai.Results.Count ? ai.Results.Types[i] : ai.Results.Tail;
                            Infer(pi.Results.Types[i], r, candidates, depth + 1);
                        }
                        Infer(pi.Results.Tail, ai.Results.Tail, candidates, depth + 1);
                    }
                    else if (ai.Kind == TypeKind.Intersection)
                    {
                        foreach (TypeId m in ai.Members)
                            if (Get(Resolve(m).Index).Kind == TypeKind.Func) { Infer(p, m, candidates, depth + 1); break; }
                    }
                    return;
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
