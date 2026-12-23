#nullable enable

using System.Collections.Generic;
using System.Globalization;
using Lluna.Binding;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    public enum IsTestKind : byte
    {
        /// <summary><c>__lluna_is(x, C)</c>: the metatable chain reaches class <c>C</c>.</summary>
        Class,
        /// <summary><c>type(x) == "string"</c>.</summary>
        LuaType,
        /// <summary><c>math.type(x) == "integer"</c>.</summary>
        MathType,
        /// <summary><c>x == literal</c>.</summary>
        Equals,
        /// <summary>A table whose fields pass their tests (optional ones when present).</summary>
        Shape,
        /// <summary>A table whose elements <c>1..#x</c> pass the element's tests.</summary>
        Array,
        /// <summary>A table whose keys and values pass their tests.</summary>
        Map,
        /// <summary>A table of the tuple's length whose slots pass their tests.</summary>
        Tuple,
        /// <summary>A host object: the <c>@typetest</c> function's tag is one of the parts' names.</summary>
        Host,
    }

    /// <summary>One run-time check of an <c>is</c> test (a union tests several, joined with <c>or</c>).</summary>
    public readonly struct IsTest
    {
        public IsTest(IsTestKind kind, string text, IsTestPart[]? parts = null)
        {
            Kind = kind;
            Text = text;
            Parts = parts;
        }

        public IsTestKind Kind { get; }

        /// <summary>
        /// The class name, the Lua type name or the literal's Lua text; for a structured test (shape, array, map,
        /// tuple) the key of its helper function, one per type and form; for a host test the <c>@typetest</c> function.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// Shape: its fields; array: the element; map: the key and the value; tuple: the slots; host: the accepted tags
        /// (names). Null in a structured test met again inside itself (a recursive type): the helper of its key.
        /// </summary>
        public IReadOnlyList<IsTestPart>? Parts { get; }

        /// <summary>Shape, array, map and tuple tests are helper functions (they read fields or loop).</summary>
        public bool IsStructured => Kind == IsTestKind.Shape || Kind == IsTestKind.Array || Kind == IsTestKind.Map || Kind == IsTestKind.Tuple;
    }

    /// <summary>A field, element, key, value or slot of a structured test, or a tag of a host test.</summary>
    public readonly struct IsTestPart
    {
        public IsTestPart(string? name, bool optional, IsTest[] tests)
        {
            Name = name;
            Optional = optional;
            Tests = tests;
        }

        /// <summary>The field's name (or the tag); null for elements, keys, values and slots.</summary>
        public string? Name { get; }

        /// <summary>An optional field (tested when present), or a tuple slot that may be missing (it accepts nil).</summary>
        public bool Optional { get; }

        /// <summary>Alternatives, joined with <c>or</c>; empty: any value passes.</summary>
        public IsTest[] Tests { get; }
    }

    /// <summary><c>x is T</c> (plan §4.8, §4.11): what it tests at run time, and how it narrows <c>x</c>.</summary>
    public sealed partial class Checker
    {
        private readonly Dictionary<IsExpr, IsTest[]> _isTests = new Dictionary<IsExpr, IsTest[]>();
        private readonly Dictionary<IsExpr, TypeId> _isTargets = new Dictionary<IsExpr, TypeId>();

        private TypeId Is(IsExpr i) => IsTests(i, Expr(i.Operand), IsSimple(i.Operand));

        /// <summary>The run-time tests of <paramref name="i"/> for an operand of type <paramref name="operand"/> (a match case: its subject).</summary>
        private TypeId IsTests(IsExpr i, TypeId operand, bool simpleOperand)
        {
            TypeId target = IsTarget(i);
            if (_isTests.ContainsKey(i)) return _t.Boolean;
            var tests = new List<IsTest>();
            bool ok = true;
            foreach (TypeId m in _t.MembersOf(target))
            {
                if (Tag(m, operand) is IsTest tag) tests.Add(tag);
                else if (!TestFor(m, tests, i.Type.Span)) ok = false;
            }
            if (!ok) return _t.Boolean;
            if (Indistinct(operand, target, tests) is TypeId alike)
            {
                Error(4017, i.Type.Span, "'is' cannot tell '" + Show(alike) + "' from '" + Show(target) + "' at run time: both pass the same test.");
                return _t.Boolean;
            }
            if (tests.Count > 1 && !simpleOperand)
            {
                Error(4018, i.Operand.Span, "'is' with a union type tests its operand several times: use a local variable or a field.");
                return _t.Boolean;
            }
            _isTests[i] = tests.ToArray();
            return _t.Boolean;
        }

        private readonly Dictionary<CastExpr, CastTest> _castTests = new Dictionary<CastExpr, CastTest>();

        /// <summary>A narrowing <c>x as T</c>: what checked mode tests (nothing when T cannot be tested; no diagnostics).</summary>
        private void CastTests(CastExpr c, TypeId from, TypeId to)
        {
            if (_castTests.ContainsKey(c)) return;
            var tests = new List<IsTest>();
            bool ok = true;
            DiagnosticBagSwap(() =>
            {
                foreach (TypeId m in _t.MembersOf(to))
                {
                    if (Tag(m, from) is IsTest tag) tests.Add(tag);
                    else if (!TestFor(m, tests, c.Type.Span)) { ok = false; break; }
                }
            });
            if (ok && tests.Count > 0) _castTests[c] = new CastTest(tests.ToArray(), Show(to));
        }

        private TypeId IsTarget(IsExpr i)
        {
            if (!_isTargets.TryGetValue(i, out TypeId target)) _isTargets[i] = target = _resolver.Resolve(i.Type);
            return target;
        }

        /// <summary>A member of the operand that is not the target but passes its run-time test (<c>Meters | Seconds</c>, both numbers).</summary>
        private TypeId? Indistinct(TypeId operand, TypeId target, List<IsTest> tests)
        {
            var own = new List<IsTest>();
            foreach (TypeId m in _t.MembersOf(operand))
            {
                if (_t.IsAnyLike(m) || _rel.IsAssignable(m, target)) continue;
                bool refined = false;
                foreach (TypeId p in _t.MembersOf(target))
                    if (_rel.IsAssignable(p, m)) { refined = true; break; }
                if (refined) continue;
                own.Clear();
                if (!SilentTest(m, own)) continue;
                foreach (IsTest a in own)
                    foreach (IsTest b in tests)
                        if (Overlap(a, b)) return m;
            }
            return null;
        }

        /// <summary>The run-time test of a type, without reporting (false when it has none).</summary>
        private bool SilentTest(TypeId m, List<IsTest> into)
        {
            TypeInfo info = _t[_t.Resolve(m)];
            switch (info.Kind)
            {
                case TypeKind.Distinct when info.Int == TypeTable.ClassMarker: return false;
                case TypeKind.Distinct: return SilentTest(info.Element, into);
                case TypeKind.Nil: case TypeKind.BoolLiteral: case TypeKind.Boolean: case TypeKind.Integer: case TypeKind.Float: case TypeKind.Number:
                case TypeKind.String: case TypeKind.IntLiteral: case TypeKind.FloatLiteral: case TypeKind.StringLiteral:
                    return TestFor(m, into, default); // these kinds never report
                default: return false;
            }
        }

        /// <summary>Whether some value passes both tests: same Lua type, and no two different math types or literals.</summary>
        private static bool Overlap(IsTest a, IsTest b)
        {
            if (a.Kind == IsTestKind.Class || b.Kind == IsTestKind.Class || a.Kind == IsTestKind.Host || b.Kind == IsTestKind.Host ||
                a.IsStructured || b.IsStructured)
                return false;
            LuaClass(a, out string ta, out string? ma, out string? la);
            LuaClass(b, out string tb, out string? mb, out string? lb);
            if (ta != tb) return false;
            if (ma != null && mb != null && ma != mb) return false;
            return la == null || lb == null || la == lb;
        }

        private static void LuaClass(IsTest t, out string type, out string? math, out string? literal)
        {
            math = null;
            literal = null;
            switch (t.Kind)
            {
                case IsTestKind.LuaType: type = t.Text; return;
                case IsTestKind.MathType: type = "number"; math = t.Text; return;
                default:
                    literal = t.Text;
                    if (t.Text == "nil") type = "nil";
                    else if (t.Text == "true" || t.Text == "false") type = "boolean";
                    else if (t.Text.Length > 0 && (t.Text[0] == '"' || t.Text[0] == '\'')) type = "string";
                    else
                    {
                        type = "number";
                        math = "integer"; // integer literals are written in decimal digits; anything else is a float
                        foreach (char c in t.Text)
                            if ((c < '0' || c > '9') && c != '-') { math = "float"; break; }
                    }
                    return;
            }
        }

        internal static bool IsSimple(Expr e) => e is NameExpr || (e is FieldExpr f && IsSimple(f.Target));

        private bool TestFor(TypeId m, List<IsTest> tests, TextSpan span)
        {
            TypeId r = _t.Resolve(m);
            TypeInfo info = _t[r];
            switch (info.Kind)
            {
                case TypeKind.Nil: tests.Add(new IsTest(IsTestKind.Equals, "nil")); return true;
                case TypeKind.BoolLiteral: tests.Add(new IsTest(IsTestKind.Equals, info.Bool ? "true" : "false")); return true;
                case TypeKind.Boolean: tests.Add(new IsTest(IsTestKind.LuaType, "boolean")); return true;
                case TypeKind.Integer: tests.Add(new IsTest(IsTestKind.MathType, "integer")); return true;
                case TypeKind.Float: tests.Add(new IsTest(IsTestKind.MathType, "float")); return true;
                case TypeKind.Number: tests.Add(new IsTest(IsTestKind.LuaType, "number")); return true;
                case TypeKind.String: tests.Add(new IsTest(IsTestKind.LuaType, "string")); return true;
                case TypeKind.Table: tests.Add(new IsTest(IsTestKind.LuaType, "table")); return true;
                case TypeKind.Function: case TypeKind.Func: tests.Add(new IsTest(IsTestKind.LuaType, "function")); return true;
                case TypeKind.Thread: tests.Add(new IsTest(IsTestKind.LuaType, "thread")); return true;
                case TypeKind.Userdata: tests.Add(new IsTest(IsTestKind.LuaType, "userdata")); return true;
                case TypeKind.IntLiteral: tests.Add(new IsTest(IsTestKind.Equals, info.Int.ToString(CultureInfo.InvariantCulture))); return true;
                case TypeKind.FloatLiteral: tests.Add(new IsTest(IsTestKind.Equals, TypeTable.FormatFloat(info.Float))); return true;
                case TypeKind.StringLiteral: tests.Add(new IsTest(IsTestKind.Equals, EnumLayout.Quote(info.Text!))); return true;
                case TypeKind.Error: return false;
                case TypeKind.Distinct when info.Int == TypeTable.ClassMarker:
                {
                    if (!info.Value.IsNone || info.TypeParams.Length > 0)
                    {
                        Error(4017, span, "'is' cannot test the type arguments of '" + Show(r) + "' (they are erased): test a class that is not generic.");
                        return false;
                    }
                    if (!_classByNode.TryGetValue(r.Index, out ClassInfo? ci))
                    {
                        if (_env.TypeTest != null && _env.ClassTags.TryGetValue(r.Index, out string[]? tags))
                        {
                            var parts = new IsTestPart[tags.Length];
                            for (int k = 0; k < tags.Length; k++) parts[k] = new IsTestPart(tags[k], false, System.Array.Empty<IsTest>());
                            tests.Add(new IsTest(IsTestKind.Host, _env.TypeTest, parts));
                            return true;
                        }
                        Error(4017, span, "'is' cannot test host class '" + Show(r) + "' at run time: the host declarations mark no function '@typetest'.");
                        return false;
                    }
                    if (!ReferenceEquals(ci.Source, _src))
                    {
                        // a class of another module: its table is a field of the module's value ('squads.Squad')
                        if (!(ForeignClass(ci, span) is string expr)) return false;
                        tests.Add(new IsTest(IsTestKind.Class, expr));
                        return true;
                    }
                    tests.Add(new IsTest(IsTestKind.Class, ci.Name));
                    return true;
                }
                case TypeKind.Distinct:
                    return TestFor(info.Element, tests, span); // nominal types are their base at run time
                case TypeKind.Shape:
                case TypeKind.Array:
                case TypeKind.Map:
                case TypeKind.Tuple:
                    return Structured(r, info, tests, span);
                default:
                    Error(4017, span, "'is' cannot test '" + Show(r) + "' at run time: test a class, a primitive type, a literal, a table type or a union of them.");
                    return false;
            }
        }

        private readonly Dictionary<int, IsTest> _structured = new Dictionary<int, IsTest>();
        private readonly HashSet<int> _building = new HashSet<int>();

        /// <summary>
        /// A shape (each required field; optional ones when present; methods as functions), an array (each element),
        /// a map (each pair) or a tuple (its length, each slot): one helper per type. Index signatures of shapes are not tested.
        /// </summary>
        private bool Structured(TypeId r, TypeInfo info, List<IsTest> tests, TextSpan span)
        {
            IsTestKind kind = info.Kind == TypeKind.Shape ? IsTestKind.Shape : info.Kind == TypeKind.Array ? IsTestKind.Array
                : info.Kind == TypeKind.Map ? IsTestKind.Map : IsTestKind.Tuple;
            string key = "t" + r.Index.ToString(CultureInfo.InvariantCulture);
            if (_structured.TryGetValue(r.Index, out IsTest done)) { tests.Add(done); return true; }
            if (!_building.Add(r.Index)) { tests.Add(new IsTest(kind, key)); return true; } // recursive: its own helper
            var parts = new List<IsTestPart>();
            try
            {
                switch (kind)
                {
                    case IsTestKind.Shape:
                        foreach (ShapeField f in info.Fields)
                        {
                            if (!PartTests(f.Type, span, out IsTest[] alternatives)) return false;
                            if (alternatives.Length > 0) parts.Add(new IsTestPart(f.Name, f.Optional, alternatives));
                        }
                        break;
                    case IsTestKind.Array:
                    {
                        if (!PartTests(info.Element, span, out IsTest[] element)) return false;
                        parts.Add(new IsTestPart(null, false, element));
                        break;
                    }
                    case IsTestKind.Map:
                    {
                        if (!PartTests(info.Key, span, out IsTest[] k) || !PartTests(info.Element, span, out IsTest[] v)) return false;
                        parts.Add(new IsTestPart(null, false, k));
                        parts.Add(new IsTestPart(null, false, v));
                        break;
                    }
                    default:
                        foreach (TypeId slot in info.Members)
                        {
                            if (!PartTests(slot, span, out IsTest[] alternatives)) return false;
                            parts.Add(new IsTestPart(null, alternatives.Length == 0 || _t.ContainsNil(slot), alternatives));
                        }
                        break;
                }
            }
            finally
            {
                _building.Remove(r.Index);
            }
            var test = new IsTest(kind, key, parts.ToArray());
            _structured[r.Index] = test;
            tests.Add(test);
            return true;
        }

        /// <summary>The alternatives a part's value must pass (none: anything, for <c>any</c> and <c>unknown</c>); false after reporting.</summary>
        private bool PartTests(TypeId t, TextSpan span, out IsTest[] alternatives)
        {
            alternatives = System.Array.Empty<IsTest>();
            var list = new List<IsTest>();
            foreach (TypeId m in _t.MembersOf(t))
            {
                TypeKind k = _t.KindOf(_t.Resolve(m));
                if (k == TypeKind.Any || k == TypeKind.Unknown) return true;
                if (!TestFor(m, list, span)) return false;
            }
            alternatives = list.ToArray();
            return true;
        }

        /// <summary>
        /// A tagged shape of a discriminated union (every table member of <paramref name="operand"/> has the same required
        /// literal field): only that field is tested. Null otherwise.
        /// </summary>
        private IsTest? Tag(TypeId m, TypeId operand)
        {
            TypeInfo info = _t[_t.Resolve(m)];
            if (info.Kind != TypeKind.Shape) return null;
            IReadOnlyList<TypeId> others = _t.MembersOf(operand);
            int shapes = 0;
            foreach (TypeId o in others)
                if (_t.KindOf(_t.Resolve(o)) == TypeKind.Shape) shapes++;
            if (shapes < 2) return null;
            foreach (ShapeField f in info.Fields)
            {
                if (f.Optional || !IsUnit(_t.Resolve(f.Type)) || _t.KindOf(_t.Resolve(f.Type)) == TypeKind.Nil) continue;
                bool all = true;
                foreach (TypeId o in others)
                {
                    TypeInfo oi = _t[_t.Resolve(o)];
                    if (oi.Kind != TypeKind.Shape) continue;
                    int at = Relations.FindField(oi.Fields, f.Name);
                    if (at < 0 || oi.Fields[at].Optional || !IsUnit(_t.Resolve(oi.Fields[at].Type))) { all = false; break; }
                }
                if (!all) continue;
                var literal = new List<IsTest>();
                if (!TestFor(f.Type, literal, default)) return null;
                return new IsTest(IsTestKind.Shape, "g" + _t.Resolve(m).Index.ToString(CultureInfo.InvariantCulture),
                    new[] { new IsTestPart(f.Name, false, literal.ToArray()) });
            }
            return null;
        }

        /// <summary>Narrowing by <c>x is T</c>: the members of x that fit T (or T where it refines a member), or the others.</summary>
        private Flow NarrowIs(IsExpr i, bool truth, Flow input)
        {
            Symbol? s = Target(i.Operand, input);
            if (s == null) return input.Clone();
            TypeId t = CurrentOf(s, input);
            if (t == _unassigned) return input.Clone();
            Flow f = input.Clone();
            f.Set(s, ByIs(t, IsTarget(i), truth));
            return f;
        }

        /// <summary>What a value of <paramref name="t"/> is when <c>is target</c> gave <paramref name="truth"/>.</summary>
        private TypeId ByIs(TypeId t, TypeId target, bool truth)
        {
            var kept = new List<TypeId>();
            foreach (TypeId m in _t.MembersOf(t))
            {
                bool fits = _rel.IsAssignable(m, target) && !_t.IsAnyLike(m);
                if (truth)
                {
                    if (fits) { kept.Add(m); continue; }
                    // 'shape is Circle' where shape: Shape, or 'x is integer' where x: number | any: the refinement
                    foreach (TypeId p in _t.MembersOf(target))
                        if (_rel.IsAssignable(p, m) || _t.IsAnyLike(m) || _t.KindOf(_t.Resolve(m)) == TypeKind.Unknown) kept.Add(p);
                }
                else if (!fits)
                {
                    kept.Add(m);
                }
            }
            return kept.Count == 0 ? _t.Never : _t.Union(kept);
        }
    }
}
