#nullable enable

using System.Collections.Generic;

namespace Lluna.Types
{
    /// <summary>
    /// Assignability (plan §4.17), memoised per pair. Recursive types are handled by assuming a pair holds while it
    /// is being checked (coinduction).
    /// </summary>
    public sealed class Relations
    {
        private readonly TypeTable _t;
        private readonly Dictionary<long, bool> _cache = new Dictionary<long, bool>();
        private readonly HashSet<long> _assumed = new HashSet<long>();

        public Relations(TypeTable table) => _t = table;

        /// <summary>Forgets the relations computed so far (a pending function type got its results).</summary>
        public void Clear() => _cache.Clear();

        /// <summary>When true (<c>--!nonstrict</c>), function parameters are compared bivariantly.</summary>
        public bool BivariantParameters { get; set; }

        /// <summary>When true (<c>--!nonstrict</c>), <c>nil</c> fits every type (no nil safety).</summary>
        public bool NilAssignable { get; set; }

        /// <summary>When true (<c>--!strictIndex</c>), values of a variadic tail may be missing (<c>T?</c>); else they are <c>T</c>.</summary>
        public bool OptionalTails { get; set; }

        public bool IsAssignable(TypeId source, TypeId target)
        {
            source = _t.Resolve(source);
            target = _t.Resolve(target);
            if (source == target) return true;
            long key = ((long)source.Index << 32) | (uint)target.Index;
            if (_cache.TryGetValue(key, out bool known)) return known;
            if (!_assumed.Add(key)) return true;
            bool result = Compute(source, target);
            _assumed.Remove(key);
            // assumptions only ever make a relation hold: a 'false' is final, a 'true' only without pending assumptions
            if (!result || _assumed.Count == 0) _cache[key] = result;
            return result;
        }

        /// <summary>
        /// Whether <c>source as target</c> can be valid at run time: one fits the other, also through the base of a
        /// distinct type (<c>raw as UnitId</c>).
        /// </summary>
        public bool IsCastable(TypeId source, TypeId target)
        {
            if (IsAssignable(source, target) || IsAssignable(target, source)) return true;
            TypeId sb = _t.EraseDistinct(source), tb = _t.EraseDistinct(target);
            return (sb != source || tb != target) && (IsAssignable(sb, tb) || IsAssignable(tb, sb));
        }

        /// <summary>Whether the literal <paramref name="literal"/> lies within the bounds of the range <paramref name="range"/>.</summary>
        public bool InRange(TypeId literal, TypeId range)
        {
            TypeInfo ri = _t[_t.Resolve(range)];
            if (ri.Kind != TypeKind.Range) return true;
            TypeInfo li = _t[literal];
            TypeInfo lo = _t[ri.Members[0]], hi = _t[ri.Members[1]];
            if (li.Kind == TypeKind.IntLiteral && lo.Kind == TypeKind.IntLiteral && hi.Kind == TypeKind.IntLiteral)
                return lo.Int <= li.Int && li.Int <= hi.Int; // exact for every 64-bit integer
            double v = _t.BoundValue(literal);
            return _t.BoundValue(ri.Members[0]) <= v && v <= _t.BoundValue(ri.Members[1]);
        }

        /// <summary>
        /// Whether every value of <paramref name="source"/> surely has type <paramref name="target"/>: assignable, and not
        /// only through the unchecked rule of ranges (an <c>integer</c> is assignable to <c>integer range 0 .. 9</c> but may be 12).
        /// </summary>
        public bool SurelyAssignable(TypeId source, TypeId target)
        {
            if (!IsAssignable(source, target)) return false;
            bool ranged = false;
            foreach (TypeId m in _t.MembersOf(target))
                if (_t.KindOf(_t.Resolve(m)) == TypeKind.Range) ranged = true;
            if (!ranged) return true;
            foreach (TypeId m in _t.MembersOf(target))
            {
                TypeId r = _t.Resolve(m);
                if (_t.KindOf(r) != TypeKind.Range) { if (IsAssignable(source, m)) return true; continue; }
                if (Within(source, r)) return true;
            }
            return false;
        }

        /// <summary>Whether every value of <paramref name="source"/> lies within the range <paramref name="range"/>.</summary>
        private bool Within(TypeId source, TypeId range)
        {
            TypeId s = _t.Resolve(source);
            TypeInfo si = _t[s];
            switch (si.Kind)
            {
                case TypeKind.IntLiteral: case TypeKind.FloatLiteral: return IsAssignable(s, range);
                case TypeKind.Range:
                {
                    TypeInfo ri = _t[range];
                    return IsAssignable(si.Element, ri.Element) && InRange(si.Members[0], range) && InRange(si.Members[1], range);
                }
                case TypeKind.Union:
                    foreach (TypeId m in si.Members) if (!Within(m, range)) return false;
                    return true;
                case TypeKind.Never: return true;
                default: return false;
            }
        }

        /// <summary>Both ways (used for invariant positions: mutable array elements, map keys and values).</summary>
        public bool IsEquivalent(TypeId a, TypeId b) => IsAssignable(a, b) && IsAssignable(b, a);

        /// <summary>The base of a distinct type; for a class, its instance shape with <c>self</c> as the class.</summary>
        private TypeId DistinctBase(TypeId s, TypeInfo si) =>
            si.Int == TypeTable.ClassMarker && _t.SelfUsed ? _t.SubstituteSelf(si.Element, s) : si.Element;

        private bool Compute(TypeId s, TypeId t)
        {
            TypeInfo si = _t[s], ti = _t[t];
            TypeKind sk = si.Kind, tk = ti.Kind;
            if (sk == TypeKind.Any || tk == TypeKind.Any || sk == TypeKind.Error || tk == TypeKind.Error) return true;
            if (sk == TypeKind.Never || tk == TypeKind.Unknown) return true;
            if (sk == TypeKind.Nil && NilAssignable) return true;
            if (sk == TypeKind.Unknown) return false;
            if (_t.SelfUsed)
            {
                // 'self' (plan §12.1): in a class's members it is the instance; in a structural type it is the value
                // compared, so both sides share a stand-in when both mention it
                if (sk == TypeKind.Distinct && si.Int == TypeTable.ClassMarker && tk != TypeKind.Distinct && _t.MentionsSelf(t))
                    return IsAssignable(s, _t.SubstituteSelf(t, s));
                bool ss = sk == TypeKind.Shape && _t.MentionsSelf(s), ts = tk == TypeKind.Shape && _t.MentionsSelf(t);
                if (ss || ts)
                {
                    TypeId standIn = ss && ts ? _t.SelfStandIn : ss ? t : s;
                    return IsAssignable(ss ? _t.SubstituteSelf(s, standIn) : s, ts ? _t.SubstituteSelf(t, standIn) : t);
                }
            }
            if (sk == TypeKind.Union)
            {
                foreach (TypeId m in si.Members)
                    if (!IsAssignable(m, t)) return false;
                return true;
            }
            // NonNil<T> is T without nil: it fits where T fits and where T's constraint without nil fits
            if (sk == TypeKind.Deferred && si.Text == "NonNil" && si.Members.Length == 1)
            {
                if (IsAssignable(si.Members[0], t)) return true;
                TypeId behaviour = _t.Behaviour(s);
                return behaviour != _t.Resolve(s) && IsAssignable(behaviour, t);
            }
            if (tk == TypeKind.Union)
            {
                foreach (TypeId m in ti.Members)
                    if (IsAssignable(s, m)) return true;
                // boolean fits 'true | false' members spread over a union with other members, e.g. true | false | nil
                if (sk == TypeKind.Boolean) return IsAssignable(_t.True, t) && IsAssignable(_t.False, t);
                if (sk == TypeKind.Number) return IsAssignable(_t.Integer, t) && IsAssignable(_t.Float, t);
                // K: string | integer fits string | integer through its constraint (no single member takes it)
                if (sk == TypeKind.TypeParam) return !si.Element.IsNone && IsAssignable(si.Element, t);
                if (sk == TypeKind.Distinct) return !si.Bool && IsAssignable(DistinctBase(s, si), t);
                return false;
            }
            if (tk == TypeKind.Intersection)
            {
                foreach (TypeId m in ti.Members)
                    if (!IsAssignable(s, m)) return false;
                return true;
            }
            // ranges (plan §12.6): a literal fits when inside the bounds; any other value of the base fits unchecked
            // (checked mode tests it at run time), and a range fits wherever its base fits
            if (tk == TypeKind.Range)
            {
                if (sk == TypeKind.IntLiteral || sk == TypeKind.FloatLiteral) return IsAssignable(s, ti.Element) && InRange(s, t);
                if (sk == TypeKind.Range) return IsAssignable(si.Element, ti.Element);
                return IsAssignable(s, ti.Element);
            }
            if (sk == TypeKind.Range) return IsAssignable(si.Element, t);
            // classes are nominal: an instance fits its own class and its bases (generic classes are invariant)
            if (tk == TypeKind.Distinct && ti.Int == TypeTable.ClassMarker)
            {
                if (sk == TypeKind.TypeParam) return !si.Element.IsNone && IsAssignable(si.Element, t); // T: Unit fits Unit
                return sk == TypeKind.Distinct && si.Int == TypeTable.ClassMarker && (_t.DerivesFrom(s, t) || _t.DerivesFromThroughAny(s, t));
            }
            // nominal and generic types: a type parameter fits where its constraint fits; only T itself fits T
            if (tk == TypeKind.TypeParam || tk == TypeKind.Distinct || tk == TypeKind.Deferred || sk == TypeKind.Deferred) return false;
            if (sk == TypeKind.TypeParam) return IsAssignable(si.Element.IsNone ? _t.Unknown : si.Element, t);
            if (sk == TypeKind.Distinct) return !si.Bool && IsAssignable(DistinctBase(s, si), t);
            if (sk == TypeKind.Intersection)
            {
                foreach (TypeId m in si.Members)
                    if (IsAssignable(m, t)) return true;
                // { a } & { b } fits { a, b }: the members together provide the fields
                TypeId merged = tk == TypeKind.Shape ? _t.MergedShape(s) : s;
                return merged != s && IsAssignable(merged, t);
            }
            switch (tk)
            {
                case TypeKind.Boolean: return sk == TypeKind.BoolLiteral;
                case TypeKind.Number: return sk == TypeKind.Integer || sk == TypeKind.Float || sk == TypeKind.IntLiteral || sk == TypeKind.FloatLiteral;
                case TypeKind.Integer: return sk == TypeKind.IntLiteral;
                case TypeKind.Float: return sk == TypeKind.FloatLiteral;
                case TypeKind.String: return sk == TypeKind.StringLiteral;
                case TypeKind.Table: return sk == TypeKind.Array || sk == TypeKind.Map || sk == TypeKind.Tuple || sk == TypeKind.Shape;
                case TypeKind.Function: return sk == TypeKind.Func;
                case TypeKind.Array: return sk == TypeKind.Table || ToArray(si, ti); // 'table' is the any-table escape hatch
                case TypeKind.Map: return sk == TypeKind.Table || ToMap(si, ti);
                case TypeKind.Tuple: return sk == TypeKind.Table || ToTuple(si, ti);
                case TypeKind.Shape: return sk == TypeKind.Table || ToShape(si, ti);
                case TypeKind.Func: return sk == TypeKind.Func && ToFunc(si, ti);
                default: return false; // distinct literals, primitives of other kinds
            }
        }

        private bool Element(TypeId source, TypeId target, bool covariant) =>
            covariant ? IsAssignable(source, target) : IsEquivalent(source, target);

        private bool ToArray(TypeInfo s, TypeInfo t)
        {
            switch (s.Kind)
            {
                case TypeKind.Array:
                    if (s.Readonly && !t.Readonly) return false;
                    return Element(s.Element, t.Element, t.Readonly);
                case TypeKind.Tuple:
                    if (s.Readonly && !t.Readonly) return false;
                    foreach (TypeId m in s.Members)
                        if (!Element(m, t.Element, t.Readonly)) return false;
                    return true;
                case TypeKind.Shape:
                    // the empty table literal {} fits any array
                    return s.Fields.Length == 0 && s.Key.IsNone;
                default:
                    return false;
            }
        }

        private bool ToMap(TypeInfo s, TypeInfo t)
        {
            switch (s.Kind)
            {
                case TypeKind.Map:
                    if (s.Readonly && !t.Readonly) return false;
                    return Element(s.Key, t.Key, t.Readonly) && Element(s.Element, t.Element, t.Readonly);
                case TypeKind.Array:
                    if (s.Readonly && !t.Readonly) return false;
                    return Element(_t.Integer, t.Key, true) && Element(s.Element, t.Element, t.Readonly);
                case TypeKind.Tuple:
                    if (s.Readonly && !t.Readonly) return false;
                    if (!Element(_t.Integer, t.Key, true)) return false;
                    foreach (TypeId m in s.Members)
                        if (!Element(m, t.Element, t.Readonly)) return false;
                    return true;
                case TypeKind.Shape:
                    // a record fits a string-keyed map when every field fits the value type
                    if (s.Fields.Length > 0 && !IsAssignable(_t.String, t.Key)) return false;
                    foreach (ShapeField f in s.Fields)
                        if (!IsAssignable(f.Type, t.Element)) return false;
                    if (!s.Key.IsNone)
                        return Element(s.Key, t.Key, t.Readonly) && Element(s.Value, t.Element, t.Readonly);
                    return true;
                default:
                    return false;
            }
        }

        private bool ToTuple(TypeInfo s, TypeInfo t)
        {
            if (s.Kind != TypeKind.Tuple) return false;
            if (s.Readonly && !t.Readonly) return false;
            if (s.Members.Length != t.Members.Length) return false;
            for (int i = 0; i < s.Members.Length; i++)
                if (!IsAssignable(s.Members[i], t.Members[i])) return false;
            return true;
        }

        private bool ToShape(TypeInfo s, TypeInfo t)
        {
            if (s.Kind != TypeKind.Shape) return false;
            foreach (ShapeField tf in t.Fields)
            {
                int i = FindField(s.Fields, tf.Name);
                if (i < 0)
                {
                    if (tf.Optional) continue;
                    return false;
                }
                ShapeField sf = s.Fields[i];
                if (sf.Optional && !tf.Optional) return false;
                if (sf.Readonly && !tf.Readonly) return false;
                if (!IsAssignable(sf.Type, tf.Type)) return false;
            }
            if (!t.Key.IsNone)
            {
                foreach (ShapeField sf in s.Fields)
                    if (FindField(t.Fields, sf.Name) < 0 &&
                        (!IsAssignable(_t.String, t.Key) || !IsAssignable(sf.Type, t.Value))) return false;
                if (!s.Key.IsNone && !(IsAssignable(s.Key, t.Key) && IsAssignable(s.Value, t.Value))) return false;
            }
            return true;
        }

        public static int FindField(ShapeField[] fields, string name)
        {
            int lo = 0, hi = fields.Length - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int c = string.CompareOrdinal(fields[mid].Name, name);
                if (c == 0) return mid;
                if (c < 0) lo = mid + 1;
                else hi = mid - 1;
            }
            return -1;
        }

        private bool ToFunc(TypeInfo s, TypeInfo t)
        {
            if (s.TypeParams.Length > 0)
            {
                // a generic source fits when some instantiation fits: inferred from the target's parameters and
                // results (or the target's own type parameters, matched in order), and satisfying the constraints
                var map = new Dictionary<int, TypeId>();
                if (t.TypeParams.Length == s.TypeParams.Length)
                {
                    for (int i = 0; i < s.TypeParams.Length; i++) map[s.TypeParams[i].Index] = t.TypeParams[i];
                }
                else
                {
                    var candidates = new Dictionary<int, List<TypeId>>();
                    foreach (TypeId p in s.TypeParams) candidates[p.Index] = new List<TypeId>();
                    for (int i = 0; i < s.Params.Length && i < t.Params.Length; i++) _t.Infer(s.Params[i].Type, t.Params[i].Type, candidates);
                    for (int i = 0; i < s.Results.Count && i < t.Results.Count; i++) _t.Infer(s.Results.Types[i], t.Results.Types[i], candidates);
                    if (s.Results.HasTail && t.Results.HasTail) _t.Infer(s.Results.Tail, t.Results.Tail, candidates);
                    foreach (TypeId p in s.TypeParams)
                    {
                        List<TypeId>? found = TypeTable.Found(candidates, p);
                        map[p.Index] = found == null ? _t.Unknown : _t.Union(found);
                    }
                }
                foreach (TypeId p in s.TypeParams)
                {
                    TypeId constraint = _t[p].Element;
                    if (!constraint.IsNone && !IsAssignable(map[p.Index], _t.Substitute(constraint, map))) return false;
                }
                s = _t[_t.InstantiateFunc(_t.Func(s.Params, s.VarargParam, s.Results, s.TypeParams), map)];
            }
            // every parameter the source requires must be supplied by the target's callers
            int sRequired = 0;
            for (int i = 0; i < s.Params.Length; i++)
                if (!s.Params[i].Optional && !_t.ContainsNil(s.Params[i].Type)) sRequired = i + 1;
            if (sRequired > t.Params.Length && t.VarargParam.IsNone) return false;
            int n = System.Math.Max(s.Params.Length, t.Params.Length);
            for (int i = 0; i < n; i++)
            {
                TypeId sp = i < s.Params.Length ? s.Params[i].Type : s.VarargParam;
                TypeId tp = i < t.Params.Length ? t.Params[i].Type : t.VarargParam;
                if (sp.IsNone || tp.IsNone) continue; // the source ignores extra arguments / the target never passes it
                if (i < t.Params.Length && t.Params[i].Optional) tp = _t.Optional(tp);
                if (i < s.Params.Length && s.Params[i].Optional) sp = _t.Optional(sp);
                if (!Param(tp, sp)) return false;
            }
            // extra arguments the target's callers may pass: a source without varargs simply ignores them
            if (!t.VarargParam.IsNone && !s.VarargParam.IsNone && !Param(t.VarargParam, s.VarargParam)) return false;
            return IsPackAssignable(s.Results, t.Results);
        }

        private bool Param(TypeId targetParam, TypeId sourceParam) =>
            IsAssignable(targetParam, sourceParam) || (BivariantParameters && IsAssignable(sourceParam, targetParam));

        /// <summary>Results: value i of the source must fit slot i of the target; missing values are nil, tail values its type.</summary>
        public bool IsPackAssignable(TypePack s, TypePack t)
        {
            if (t.Alternatives != null)
            {
                // linked results: each way the source can return fits one of the target's alternatives
                if (s.Alternatives != null)
                {
                    foreach (TypePack a in s.Alternatives)
                        if (!IsPackAssignable(a, t)) return false;
                    return true;
                }
                foreach (TypePack b in t.Alternatives)
                    if (IsPackAssignable(s, b)) return true;
                return false;
            }
            int n = System.Math.Max(s.Count, t.Count);
            for (int i = 0; i < n; i++)
            {
                TypeId tt = i < t.Count ? t.Types[i] : t.Tail;
                if (tt.IsNone) break; // the target does not use more values
                TypeId st = i < s.Count ? s.Types[i] : s.HasTail ? (OptionalTails ? _t.Optional(s.Tail) : s.Tail) : _t.Nil;
                if (!IsAssignable(st, tt)) return false;
            }
            if (t.HasTail && s.HasTail && !IsAssignable(s.Tail, t.Tail)) return false;
            return true;
        }
    }
}
