#nullable enable

using System.Collections.Generic;
using System.Text;
using Lluna.Checking;
using Lluna.Syntax;

namespace Lluna.Emit
{
    /// <summary>
    /// <c>x is T</c> (plan §4.8): a class walks the metatable chain with one helper per file (<c>__lluna_is</c>, written
    /// at the start of line 1, or of line 2 after a shebang); primitive types use <c>type</c>/<c>math.type</c>, literals <c>==</c>.
    /// </summary>
    internal sealed partial class Lowering
    {
        private const string IsHelper =
            "local function __lluna_is(v, c) local m = getmetatable(v) while m do if m == c then return true end " +
            "local p = getmetatable(m) m = p and rawget(p, \"__index\") end return false end ";

        private bool _needsIsHelper;
        private IReadOnlyDictionary<IsExpr, IsTest[]>? _isTests;

        private void IsTest(IsExpr i)
        {
            IsTest[]? tests = null;
            if (_isTests != null) _isTests.TryGetValue(i, out tests);
            else tests = SyntacticTests(i);
            if (tests == null || tests.Length == 0)
            {
                if (_isTests == null)
                    _diagnostics.Error(4017, i.Type.Span, "'is' needs the type checker for this type (the file is not checked).");
                Expr(i.Operand);
                return;
            }
            if (tests.Length == 1)
            {
                (string prefix, string suffix) = Wrap(tests[0]);
                Replace(i.Span.Start, i.Span.Start, prefix);
                Expr(i.Operand);
                Replace(i.Operand.Span.End, i.Span.End, suffix);
                return;
            }
            // a union: the operand is a name or a field (checked), so it can be written once per test
            string operand = _src.ToString(i.Operand.Span);
            var sb = new StringBuilder("(");
            for (int k = 0; k < tests.Length; k++)
            {
                (string prefix, string suffix) = Wrap(tests[k]);
                sb.Append(k > 0 ? " or " : "").Append(prefix).Append(operand).Append(suffix);
            }
            Replace(i.Span, sb.Append(')').ToString());
        }

        private (string Prefix, string Suffix) Wrap(IsTest t)
        {
            switch (t.Kind)
            {
                case IsTestKind.Class:
                    _needsIsHelper = true;
                    return ("__lluna_is(", ", " + t.Text + ")");
                case IsTestKind.LuaType:
                    return ("(type(", ") == \"" + t.Text + "\")");
                case IsTestKind.MathType:
                    return ("(math.type(", ") == \"" + t.Text + "\")");
                default:
                    return ("(", " == " + t.Text + ")");
            }
        }

        /// <summary>Without types (<c>--!nocheck</c>): classes of this file, primitive names and literals.</summary>
        private IsTest[]? SyntacticTests(IsExpr i)
        {
            var tests = new List<IsTest>();
            if (!Syntactic(i.Type, tests)) return null;
            if (tests.Count > 1 && !Checker.IsSimple(i.Operand)) return null;
            return tests.ToArray();
        }

        private bool Syntactic(TypeNode type, List<IsTest> tests)
        {
            switch (type)
            {
                case UnionType u:
                    foreach (TypeNode m in u.Members)
                        if (!Syntactic(m, tests)) return false;
                    return true;
                case ParenType p when p.Inner != null:
                    return Syntactic(p.Inner, tests);
                case LiteralType l:
                    tests.Add(new IsTest(IsTestKind.Equals, _src.ToString(l.Span)));
                    return true;
                case NamedType n when n.Path.Count == 1 && n.TypeArgs.Count == 0:
                {
                    string name = Text(n.Path[0]);
                    switch (name)
                    {
                        case "integer": case "float":
                            tests.Add(new IsTest(IsTestKind.MathType, name));
                            return true;
                        case "boolean": case "number": case "string": case "table": case "function": case "thread": case "userdata":
                            tests.Add(new IsTest(IsTestKind.LuaType, name));
                            return true;
                        case "nil":
                            tests.Add(new IsTest(IsTestKind.Equals, "nil"));
                            return true;
                    }
                    if (_classesInFile.TryGetValue(name, out ClassDecl? c) && c.TypeParams.Count == 0)
                    {
                        tests.Add(new IsTest(IsTestKind.Class, name));
                        return true;
                    }
                    return false;
                }
                default:
                    return false;
            }
        }

        private void InsertIsHelper()
        {
            if (!_needsIsHelper) return;
            System.ReadOnlySpan<byte> src = _src.Bytes;
            int at = 0;
            if (src.Length > 0 && src[0] == (byte)'#')
            {
                while (at < src.Length && src[at] != (byte)'\n') at++;
                if (at >= src.Length)
                {
                    Replace(src.Length, src.Length, "\n" + IsHelper);
                    return;
                }
                at++;
            }
            Replace(at, at, IsHelper);
        }
    }
}
