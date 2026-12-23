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
        /// <paramref name="shorts"/>: the chain may stop before the link (not when an optional link's target is known not
        /// to be nil, as in <c>if a?.b then print(a?.b) end</c>).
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
                if (_t.ContainsNil(t) || _t.IsAnyLike(t) || _t.KindOf(_t.Resolve(t)) == TypeKind.Unknown) shorts = true;
                t = _t.RemoveNil(t);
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

        /// <summary>
        /// A call link: in an optional chain the call gives one value (the output is <c>(a and a:m())</c>), possibly nil
        /// when the chain may stop early.
        /// </summary>
        private TypePack ChainResult(CallExpr link, TypePack values, bool shorts)
        {
            if (!OptionalChain.Has(link) || IsVoid(values))
            {
                _chainInner.Remove(link);
                return values;
            }
            TypeId first = At(values, 0);
            if (!shorts)
            {
                _chainInner.Remove(link);
                return new TypePack(new[] { first }, TypeId.None);
            }
            _chainInner[link] = first;
            return new TypePack(new[] { _t.Optional(first) }, TypeId.None);
        }

        // ------------------------------------------------------------------ x ?? y (D5)

        private readonly Dictionary<BinaryExpr, CoalesceForm> _coalesce = new Dictionary<BinaryExpr, CoalesceForm>();

        /// <summary>The types of the expressions of the right side of the <c>??</c> being checked (see <see cref="ReadEarly"/>).</summary>
        private Dictionary<Expr, TypeId>? _seen;

        internal const string CoalesceMessage = "'??' cannot be written without a closure here: its left side may be 'false' and its right side " +
                                                "would run before the test (a call, or a field of a value that may be nil). Put one side in a local first.";

        private TypeId Coalesce(BinaryExpr b, TypeId expected)
        {
            TypeId left = Expr(b.Left, expected);
            Flow saved = _flow;
            _flow = Narrow(b.Left, false, saved); // the right side runs when the left is nil (so falsy)
            Dictionary<Expr, TypeId>? outer = _seen;
            _seen = new Dictionary<Expr, TypeId>();
            TypeId right = Expr(b.Right, expected);
            bool early = ReadEarly(b.Right);
            _seen = outer;
            _flow = saved;
            CoalesceForm? form = FormOf(b, MayBeFalse(left, 0), MayBeFalse(right, 0), early);
            if (form is CoalesceForm f) _coalesce[b] = f;
            else
            {
                _coalesce.Remove(b);
                Error(4108, b.Span, CoalesceMessage);
            }
            return _t.Union(_t.RemoveNil(left), right);
        }

        /// <summary>
        /// The Lua form of <c>x ?? y</c>; null when none keeps its meaning (LN4108). <paramref name="rightEarly"/>: the right
        /// side can be evaluated before the test (it calls nothing and cannot fail). Also used without types.
        /// </summary>
        public static CoalesceForm? FormOf(BinaryExpr b, bool leftMayBeFalse, bool rightMayBeFalse, bool rightEarly)
        {
            if (!leftMayBeFalse) return CoalesceForm.Or;
            if (rightEarly) return CoalesceForm.Helper;
            if (SimpleExpr.Is(b.Left) && !rightMayBeFalse) return CoalesceForm.NilTest;
            return null;
        }

        /// <summary>Without types: names, literals, <c>-n</c>, and <c>not</c> or parentheses of them can be read early.</summary>
        public static bool ReadEarlySyntax(Expr e)
        {
            for (int depth = 0; depth < 64; depth++)
            {
                switch (e)
                {
                    case NameExpr _: return true;
                    case LiteralExpr l: return l.Kind != LiteralKind.Vararg;
                    case UnaryExpr u when u.Op == TokenKind.Minus: return u.Operand is LiteralExpr;
                    case UnaryExpr u when u.Op == TokenKind.Not: e = u.Operand; continue;
                    case ParenExpr p: e = p.Inner; continue;
                    default: return false;
                }
            }
            return false;
        }

        /// <summary>
        /// Whether evaluating <paramref name="e"/> before the test keeps the program's meaning: what <see cref="ReadEarlySyntax"/>
        /// takes, plus field paths whose every table is never nil (in a strict file), a plain table type (no class, whose field
        /// may be a getter) and not asserted (<c>!</c>) or cast, and <c>?.</c> links.
        /// </summary>
        private bool ReadEarly(Expr e)
        {
            switch (e)
            {
                case FieldExpr f:
                    return (f.Optional || SafeTable(f.Target)) && ReadEarly(f.Target);
                case IndexExpr x:
                    return (x.Key is LiteralExpr || x.Key is NameExpr) && (x.Optional || SafeTable(x.Target)) && ReadEarly(x.Target) && ReadEarly(x.Key);
                case NonNilExpr n:
                    return ReadEarly(n.Operand);
                case CastExpr c:
                    return ReadEarly(c.Operand);
                case ParenExpr p:
                    return ReadEarly(p.Inner);
                case UnaryExpr u when u.Op == TokenKind.Not:
                    return ReadEarly(u.Operand);
                default:
                    return ReadEarlySyntax(e);
            }
        }

        private bool SafeTable(Expr target)
        {
            Expr bare = target;
            while (bare is ParenExpr p) bare = p.Inner;
            if (bare is NonNilExpr || bare is CastExpr || _rel.NilAssignable) return false;
            if (_seen == null || !_seen.TryGetValue(target, out TypeId t) || _t.ContainsNil(t)) return false;
            foreach (TypeId m in _t.Operands(t))
            {
                if (_t.IsClass(m)) return false;
                switch (_t.Info(m).Kind)
                {
                    case TypeKind.Shape: case TypeKind.Array: case TypeKind.Map: case TypeKind.Tuple: case TypeKind.Table:
                        continue;
                    default:
                        return false;
                }
            }
            return true;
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
