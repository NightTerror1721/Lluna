#nullable enable

using System.Collections.Generic;
using System.Text;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Syntax;
using Lluna.Types;

namespace Lluna.Emit
{
    /// <summary>
    /// Checked mode (plan §6.4): run-time checks a development build adds to checked files. At the start of a function
    /// body (on the line of its <c>)</c>), each annotated parameter whose type Lua can test (primitives, tables,
    /// functions, unions and optionals of those) is checked; <c>e!</c> fails on nil; <c>assertNever(x)</c> raises an error.
    /// </summary>
    internal sealed partial class Lowering
    {
        private CheckResult? _checked;
        private bool _needsArgHelper, _needsNonNilHelper, _needsNeverHelper, _needsBoundsHelper;

        /// <summary>
        /// The bounds of a parameter whose type is a range, maybe optional (<c>0, 255</c>): checked after its Lua type.
        /// Null for any other type (a range inside a wider union is only tested for its base).
        /// </summary>
        private static string? RangeBounds(TypeTable table, TypeId t)
        {
            TypeId r = table.Resolve(table.RemoveNil(t));
            while (table[r].Kind == TypeKind.Distinct && !table.IsClass(r) && !table[r].Element.IsNone) r = table.Resolve(table[r].Element);
            TypeInfo info = table[r];
            if (info.Kind != TypeKind.Range) return null;
            return Bound(table, info.Members[0]) + ", " + Bound(table, info.Members[1]);
        }

        private static string Bound(TypeTable table, TypeId literal)
        {
            TypeInfo b = table[literal];
            if (b.Kind == TypeKind.IntLiteral)
                return b.Int == long.MinValue ? "(-9223372036854775807 - 1)" : b.Int.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return TypeTable.FormatFloat(b.Float);
        }

        /// <summary>Inserts the parameter checks of <paramref name="f"/>, named <paramref name="name"/> in messages.</summary>
        private void ParamChecks(FunctionBody f, string name)
        {
            Defaults(f);
            if (_checked == null || f.HeaderEnd < 0) return;
            var sb = new StringBuilder();
            int index = 0;
            foreach (Param p in f.Parameters)
            {
                if (p.IsVararg || p.Name == null) continue;
                index++;
                if (p.Type == null || !_bind.Declarations.TryGetValue(p.Name, out Symbol? sym) || !_checked.Symbols.TryGetValue(sym, out TypeId t))
                    continue;
                string? mask = Mask(_checked.Table, t, 0);
                if (mask == null || mask.Length == 0) continue;
                if (_checked.Strictness != Strictness.Strict && mask.IndexOf('n') < 0) mask += "n"; // nil fits every type in nonstrict files
                _needsArgHelper = true;
                sb.Append(" __lluna_arg(").Append(Text(p.Name)).Append(", \"").Append(mask).Append("\", ").Append(index).Append(", ")
                  .Append(Quote(name)).Append(", ").Append(Quote(_checked.Table.Display(t))).Append(')');
                if (RangeBounds(_checked.Table, t) is string bounds)
                {
                    _needsBoundsHelper = true;
                    sb.Append(" __lluna_bounds(").Append(Text(p.Name)).Append(", ").Append(bounds).Append(", ").Append(index).Append(", ")
                      .Append(Quote(name)).Append(", ").Append(Quote(_checked.Table.Display(t))).Append(')');
                }
            }
            if (sb.Length > 0) Replace(f.HeaderEnd, f.HeaderEnd, sb.Append(';').ToString());
        }

        /// <summary>
        /// The Lua types a value of <paramref name="t"/> may have, one letter each: <c>n</c> nil, <c>b</c> boolean,
        /// <c>i</c> integer, <c>f</c> float, <c>N</c> any number, <c>s</c> string, <c>t</c> table, <c>F</c> function,
        /// <c>T</c> thread, <c>u</c> userdata. Null when it cannot be tested (any, generics, classes, intersections).
        /// </summary>
        private static string? Mask(TypeTable table, TypeId t, int depth)
        {
            if (depth > 16) return null;
            t = table.Resolve(t);
            TypeInfo info = table[t];
            switch (info.Kind)
            {
                case TypeKind.Nil: return "n";
                case TypeKind.Boolean:
                case TypeKind.BoolLiteral: return "b";
                case TypeKind.Integer:
                case TypeKind.IntLiteral: return "i";
                case TypeKind.Float:
                case TypeKind.FloatLiteral: return "f";
                case TypeKind.Number: return "N";
                case TypeKind.String:
                case TypeKind.StringLiteral: return "s";
                case TypeKind.Table:
                case TypeKind.Shape: return "tu"; // a host object (userdata) may fit a record type or 'table'
                case TypeKind.Array:
                case TypeKind.Map:
                case TypeKind.Tuple: return "t";
                case TypeKind.Function:
                case TypeKind.Func: return "F";
                case TypeKind.Thread: return "T";
                case TypeKind.Userdata: return "u";
                case TypeKind.Range:
                    return Mask(table, info.Element, depth + 1);
                case TypeKind.Distinct:
                    // a class instance may be a host object (userdata): not tested; enums and ids are their base
                    if (table.IsClass(t) || info.Element.IsNone) return null;
                    return Mask(table, info.Element, depth + 1);
                case TypeKind.Union:
                {
                    var sb = new StringBuilder();
                    foreach (TypeId m in info.Members)
                    {
                        string? part = Mask(table, m, depth + 1);
                        if (part == null) return null;
                        foreach (char c in part)
                            if (sb.ToString().IndexOf(c) < 0) sb.Append(c);
                    }
                    return sb.ToString();
                }
                default:
                    return null;
            }
        }

        private static string Quote(string text)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in text)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c == '\n' || c == '\r') sb.Append(' ');
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        /// <summary><c>e!</c> → <c>__lluna_nonnil(e)</c> in checked mode; true when done.</summary>
        private bool NonNilCheck(NonNilExpr nn)
        {
            if (_checked == null) return false;
            _needsNonNilHelper = true;
            Replace(nn.Operand.Span.Start, nn.Operand.Span.Start, "__lluna_nonnil(");
            Expr(nn.Operand);
            Replace(nn.Operand.Span.End, nn.Span.End, ")");
            return true;
        }

        /// <summary>Checked-mode cast helpers by target: name, tests and the type's display.</summary>
        private readonly Dictionary<string, (string Name, IsTest[] Tests, string Display)> _casts =
            new Dictionary<string, (string, IsTest[], string)>(System.StringComparer.Ordinal);

        /// <summary>
        /// <c>x as T</c> in checked mode, when it narrows and T can be tested (plan §12.4): <c>__lluna_asN(x)</c> returns x
        /// or raises "cast to 'T' failed". True when done.
        /// </summary>
        private bool CastCheck(CastExpr c)
        {
            if (_checked == null || !_checked.CastTests.TryGetValue(c, out CastTest? test)) return false;
            IsTest[] tests = test.Tests;
            string display = test.Display;
            var key = new StringBuilder(display);
            foreach (IsTest t in tests) key.Append('|').Append(t.Kind).Append(':').Append(t.Text);
            if (!_casts.TryGetValue(key.ToString(), out var cast))
            {
                cast = ("__lluna_as" + (_casts.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), tests, display);
                _casts[key.ToString()] = cast;
                foreach (IsTest t in tests)
                    if (t.IsStructured) Helper(t);
            }
            Replace(c.Operand.Span.Start, c.Operand.Span.Start, cast.Name + "(");
            Expr(c.Operand);
            Replace(c.Operand.Span.End, c.Span.End, ClassList(tests, false) + ")");
            return true;
        }

        private string CastDefinitions()
        {
            if (_casts.Count == 0) return "";
            var sb = new StringBuilder("local ");
            int i = 0;
            foreach (var cast in _casts.Values) sb.Append(i++ > 0 ? ", " : "").Append(cast.Name);
            sb.Append(' ');
            foreach (var cast in _casts.Values)
                sb.Append(cast.Name).Append(" = function(v").Append(ClassList(cast.Tests, true)).Append(") if ").Append(IsCondition(cast.Tests, "v", inHelper: true))
                  .Append(" then return v end ").Append(G("error")).Append('(').Append(Quote("cast to '" + cast.Display + "' failed (got "))
                  .Append(" .. ").Append(G("type")).Append("(v) .. \")\", 2) end ");
            return sb.ToString();
        }

        /// <summary><c>assertNever(x)</c> → <c>__lluna_never(x)</c> in checked mode; true when done.</summary>
        private bool NeverCheck(CallExpr c)
        {
            if (_checked == null) return false;
            _needsNeverHelper = true;
            Replace(c.Callee.Span, "__lluna_never");
            Exprs(c.Arguments);
            return true;
        }

        private string CheckedHelpers()
        {
            var sb = new StringBuilder();
            if (_needsArgHelper)
            {
                string type = G("type"), find = G("string.find");
                sb.Append("local function __lluna_arg(v, m, i, f, t) local k = ").Append(type).Append("(v) ")
                  .Append("if k == \"number\" then if ").Append(find).Append("(m, \"N\", 1, true) then return end k = ")
                  .Append(G("math.type")).Append("(v) == \"integer\" and \"i\" or \"f\" ")
                  .Append("else k = k == \"nil\" and \"n\" or k == \"boolean\" and \"b\" or k == \"string\" and \"s\" or k == \"table\" and \"t\" or ")
                  .Append("k == \"function\" and \"F\" or k == \"thread\" and \"T\" or \"u\" end ")
                  .Append("if not ").Append(find).Append("(m, k, 1, true) then ").Append(G("error"))
                  .Append("(\"bad argument #\" .. i .. \" to '\" .. f .. \"' (\" .. t .. \" expected, got \" .. ").Append(type)
                  .Append("(v) .. \")\", 3) end end ");
            }
            if (_needsBoundsHelper)
                sb.Append("local function __lluna_bounds(v, lo, hi, i, f, t) if v ~= nil and not (v >= lo and v <= hi) then ").Append(G("error"))
                  .Append("(\"bad argument #\" .. i .. \" to '\" .. f .. \"' (\" .. t .. \" expected, got \" .. ").Append(G("tostring"))
                  .Append("(v) .. \")\", 3) end end ");
            if (_needsNonNilHelper)
                sb.Append("local function __lluna_nonnil(v) if v == nil then ").Append(G("error"))
                  .Append("(\"non-nil assertion failed\", 2) end return v end ");
            if (_needsNeverHelper)
                sb.Append("local function __lluna_never(v) ").Append(G("error")).Append("(\"assertNever reached with \" .. ")
                  .Append(G("tostring")).Append("(v), 2) end ");
            return sb.ToString();
        }
    }
}
