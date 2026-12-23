#nullable enable

using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>How <c>x ?? y</c> is written in Lua (v0.10, plan §12.6 D5).</summary>
    public enum CoalesceForm : byte
    {
        /// <summary><c>(x or y)</c>: x is never <c>false</c>.</summary>
        Or,
        /// <summary><c>__lluna_coalesce(x, y)</c>: y can be read early (a name, a literal, a field of one).</summary>
        Helper,
        /// <summary><c>(x == nil and y or x)</c>: x can be read twice and y is never <c>false</c>.</summary>
        NilTest,
    }

    /// <summary>The v0.10 constructs that the checker types and the lowering writes: <c>?.</c>, <c>??</c>, <c>`{}`</c>, <c>local { }</c>.</summary>
    public sealed partial class Checker
    {
        // ------------------------------------------------------------------ optional chains (D5)

        /// <summary>For a link of an optional chain that may stop early: its value when the chain does not stop.</summary>
        private readonly Dictionary<Expr, TypeId> _chainInner = new Dictionary<Expr, TypeId>();

        /// <summary>
        /// The value a link applies to: its target's type, without the nil that the target's chain adds when it stops
        /// early, and without nil when the link itself is optional (<c>a?.b</c>: <c>b</c> of a non-nil <c>a</c>).
        /// </summary>
        private TypeId LinkTarget(Expr target, bool optional, out bool shorts)
        {
            TypeId t = Expr(target);
            shorts = false;
            if (_chainInner.TryGetValue(target, out TypeId inner))
            {
                t = inner;
                shorts = true;
            }
            if (optional)
            {
                t = _t.RemoveNil(t);
                shorts = true;
            }
            return t;
        }

        /// <summary>A link's value as seen from outside its chain: nil added when the chain may stop before it.</summary>
        private TypeId ChainResult(Expr link, TypeId value, bool shorts)
        {
            if (!shorts)
            {
                _chainInner.Remove(link);
                return value;
            }
            _chainInner[link] = value;
            return _t.Optional(value);
        }

        /// <summary>A call link: when its chain may stop early the call gives one value, possibly nil.</summary>
        private TypePack ChainResult(CallExpr link, TypePack values, bool shorts)
        {
            if (!shorts || IsVoid(values))
            {
                _chainInner.Remove(link);
                return values;
            }
            TypeId first = At(values, 0);
            _chainInner[link] = first;
            return new TypePack(new[] { _t.Optional(first) }, TypeId.None);
        }

        // ------------------------------------------------------------------ x ?? y (D5)

        private readonly Dictionary<BinaryExpr, CoalesceForm> _coalesce = new Dictionary<BinaryExpr, CoalesceForm>();

        private TypeId Coalesce(BinaryExpr b, TypeId expected)
        {
            TypeId left = Expr(b.Left, expected);
            Flow saved = _flow;
            _flow = Narrow(b.Left, false, saved); // the right side runs when the left is nil (so falsy)
            TypeId right = Expr(b.Right, expected);
            _flow = saved;
            CoalesceForm? form = FormOf(b, MayBeFalse(left, 0), MayBeFalse(right, 0));
            if (form is CoalesceForm f) _coalesce[b] = f;
            else
            {
                _coalesce.Remove(b);
                Error(4108, b.Span, "'??' cannot be written without a closure here: its left side may be 'false' and its right side " +
                                    "calls a function. Put one side in a local first.");
            }
            return _t.Union(_t.RemoveNil(left), right);
        }

        /// <summary>The Lua form of <c>x ?? y</c>; null when none keeps its meaning (LN4108). Also used without types.</summary>
        public static CoalesceForm? FormOf(BinaryExpr b, bool leftMayBeFalse, bool rightMayBeFalse)
        {
            if (!leftMayBeFalse) return CoalesceForm.Or;
            if (SimpleExpr.Is(b.Right)) return CoalesceForm.Helper; // read early: no call, no new table or function
            if (SimpleExpr.Is(b.Left) && !rightMayBeFalse) return CoalesceForm.NilTest;
            return null;
        }

        /// <summary>Whether a value of <paramref name="t"/> may be <c>false</c> (any, unknown, booleans, unconstrained generics).</summary>
        private bool MayBeFalse(TypeId t, int depth)
        {
            if (depth > 16) return true;
            foreach (TypeId m in _t.Operands(t))
            {
                TypeInfo info = _t.Info(m);
                switch (info.Kind)
                {
                    case TypeKind.Boolean:
                    case TypeKind.Any:
                    case TypeKind.Unknown:
                    case TypeKind.Error:
                    case TypeKind.Intersection:
                        return true;
                    case TypeKind.BoolLiteral:
                        if (!info.Bool) return true;
                        break;
                    case TypeKind.TypeParam:
                        if (info.Element.IsNone || MayBeFalse(info.Element, depth + 1)) return true;
                        break;
                    case TypeKind.Distinct:
                        if (!_t.IsClass(m) && !info.Element.IsNone && MayBeFalse(info.Element, depth + 1)) return true;
                        break;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------ `text{e}` (D8)

        /// <summary>Embedded expressions that are strings or numbers: <c>..</c> takes them as they are (no <c>tostring</c>).</summary>
        private readonly Dictionary<Expr, bool> _rawValues = new Dictionary<Expr, bool>();

        private TypeId Template(TemplateExpr t)
        {
            foreach (Expr v in t.Values)
            {
                TypeId type = Expr(v);
                if (IsStringOrNumber(type, out bool isString)) _rawValues[v] = isString;
                else _rawValues.Remove(v);
            }
            return _t.String;
        }

        private bool IsStringOrNumber(TypeId t, out bool isString)
        {
            isString = true;
            if (_t.IsAnyLike(t)) return false;
            foreach (TypeId m in _t.Operands(t))
            {
                switch (_t.Info(m).Kind)
                {
                    case TypeKind.String: case TypeKind.StringLiteral:
                        continue;
                    case TypeKind.Integer: case TypeKind.Float: case TypeKind.Number: case TypeKind.IntLiteral: case TypeKind.FloatLiteral:
                        isString = false;
                        continue;
                    default:
                        return false;
                }
            }
            return true;
        }

        // ------------------------------------------------------------------ local { x, z } = e (D8)

        /// <summary>The values of a destructuring <c>local</c>: the field of each name in the one value.</summary>
        private TypePack PatternValues(VarDeclStat s)
        {
            TypeId whole = Expr(s.Values[0]);
            if (ReportNil(whole, s.Values[0].Span)) whole = _t.RemoveNil(whole);
            var types = new TypeId[s.Names.Count];
            for (int i = 0; i < types.Length; i++)
            {
                NameNode name = s.Names[i].Name;
                types[i] = Member(whole, Text(name), name.Span, s.Values[0].Span);
            }
            return new TypePack(types, TypeId.None);
        }
    }
}
