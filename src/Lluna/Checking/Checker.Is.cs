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
    }

    /// <summary>One run-time check of an <c>is</c> test (a union tests several, joined with <c>or</c>).</summary>
    public readonly struct IsTest
    {
        public IsTest(IsTestKind kind, string text)
        {
            Kind = kind;
            Text = text;
        }

        public IsTestKind Kind { get; }

        /// <summary>The class name, the Lua type name or the literal's Lua text.</summary>
        public string Text { get; }
    }

    /// <summary><c>x is T</c> (plan §4.8, §4.11): what it tests at run time, and how it narrows <c>x</c>.</summary>
    public sealed partial class Checker
    {
        private readonly Dictionary<IsExpr, IsTest[]> _isTests = new Dictionary<IsExpr, IsTest[]>();
        private readonly Dictionary<IsExpr, TypeId> _isTargets = new Dictionary<IsExpr, TypeId>();

        private TypeId Is(IsExpr i)
        {
            TypeId operand = Expr(i.Operand);
            TypeId target = IsTarget(i);
            if (_isTests.ContainsKey(i)) return _t.Boolean;
            var tests = new List<IsTest>();
            bool ok = true;
            _isWritten = i.Type is NamedType written ? _src.ToString(written.Span) : null;
            foreach (TypeId m in _t.MembersOf(target))
                if (!TestFor(m, tests, i.Type.Span)) ok = false;
            _isWritten = null;
            if (!ok) return _t.Boolean;
            if (Indistinct(operand, target, tests) is TypeId alike)
            {
                Error(4017, i.Type.Span, "'is' cannot tell '" + Show(alike) + "' from '" + Show(target) + "' at run time: both pass the same test.");
                return _t.Boolean;
            }
            if (tests.Count > 1 && !IsSimple(i.Operand))
            {
                Error(4018, i.Operand.Span, "'is' with a union type tests its operand several times: use a local variable or a field.");
                return _t.Boolean;
            }
            _isTests[i] = tests.ToArray();
            return _t.Boolean;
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
            if (a.Kind == IsTestKind.Class || b.Kind == IsTestKind.Class) return false;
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

        private string? _isWritten; // the target as written, when it is one named type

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
                        Error(4017, span, "'is' cannot test host class '" + Show(r) + "' at run time (it is declared, not a Lluna class).");
                        return false;
                    }
                    if (!ReferenceEquals(ci.Source, _src))
                    {
                        // a class of another module: its table is reached the way the test names it ('squads.Squad')
                        if (_isWritten == null)
                        {
                            Error(4017, span, "'is' with class '" + ci.Name + "' of another module must name it alone ('x is mod." + ci.Name + "').");
                            return false;
                        }
                        tests.Add(new IsTest(IsTestKind.Class, _isWritten));
                        return true;
                    }
                    tests.Add(new IsTest(IsTestKind.Class, ci.Name));
                    return true;
                }
                case TypeKind.Distinct:
                    return TestFor(info.Element, tests, span); // nominal types are their base at run time
                default:
                    Error(4017, span, "'is' cannot test '" + Show(r) + "' at run time: test a class, a primitive type or a literal.");
                    return false;
            }
        }

        /// <summary>Narrowing by <c>x is T</c>: the members of x that fit T (or T where it refines a member), or the others.</summary>
        private Flow NarrowIs(IsExpr i, bool truth, Flow input)
        {
            Symbol? s = Target(i.Operand, input);
            if (s == null) return input.Clone();
            TypeId t = CurrentOf(s, input);
            if (t == _unassigned) return input.Clone();
            TypeId target = IsTarget(i);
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
            Flow f = input.Clone();
            f.Set(s, kept.Count == 0 ? _t.Never : _t.Union(kept));
            return f;
        }
    }
}
