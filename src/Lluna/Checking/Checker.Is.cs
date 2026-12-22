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
            Expr(i.Operand);
            TypeId target = IsTarget(i);
            if (_isTests.ContainsKey(i)) return _t.Boolean;
            var tests = new List<IsTest>();
            bool ok = true;
            foreach (TypeId m in _t.MembersOf(target))
                if (!TestFor(m, tests, i.Type.Span)) ok = false;
            if (!ok) return _t.Boolean;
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
                    if (!_classByNode.TryGetValue(r.Index, out ClassInfo? ci)) return false;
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
