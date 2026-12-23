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
        private bool _needsIsHelper, _needsRangeHelper;
        private IReadOnlyDictionary<IsExpr, IsTest[]>? _isTests;

        /// <summary>The tests of <paramref name="i"/> (from the checker, or syntactic without one); null after reporting.</summary>
        private IsTest[]? TestsOf(IsExpr i)
        {
            IsTest[]? tests = null;
            if (_isTests != null) _isTests.TryGetValue(i, out tests);
            else tests = SyntacticTests(i);
            if (tests != null && tests.Length > 0) return tests;
            if (_isTests == null)
                _diagnostics.Error(4017, i.Type.Span, "'is' needs the type checker for this type (the file is not checked).");
            return null;
        }

        /// <summary>The Lua condition of <paramref name="tests"/> on a simple operand (written once per test); "true" for none.</summary>
        private string IsCondition(IReadOnlyList<IsTest> tests, string operand, bool inHelper = false)
        {
            if (tests.Count == 0) return "true";
            var sb = new StringBuilder();
            if (tests.Count > 1) sb.Append('(');
            for (int k = 0; k < tests.Count; k++)
            {
                (string prefix, string suffix) = Wrap(tests[k], inHelper);
                sb.Append(k > 0 ? " or " : "").Append(prefix).Append(operand).Append(suffix);
            }
            if (tests.Count > 1) sb.Append(')');
            return sb.ToString();
        }

        private void IsTest(IsExpr i)
        {
            IsTest[]? tests = TestsOf(i);
            if (tests == null)
            {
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
            Replace(i.Span, IsCondition(tests, LoweredText(i.Operand).Trim()));
        }

        /// <summary>
        /// The text around an operand that tests it. Inside a helper (<paramref name="inHelper"/>) classes are the helper's
        /// parameters; at a use site a structured test passes the classes its helpers need (only those).
        /// </summary>
        private (string Prefix, string Suffix) Wrap(IsTest t, bool inHelper = false)
        {
            switch (t.Kind)
            {
                case IsTestKind.Class:
                    _needsIsHelper = true;
                    return ("__lluna_is(", ", " + (inHelper ? ClassParam(t.Text) : t.Text) + ")");
                case IsTestKind.Shape:
                case IsTestKind.Array:
                case IsTestKind.Map:
                case IsTestKind.Tuple:
                    return (Helper(t) + "(", ClassList(new[] { t }, inHelper) + ")");
                case IsTestKind.Host:
                {
                    string fn = G(t.Text);
                    if (t.Parts!.Count == 1) return ("(" + fn + "(", ") == " + EnumLayout.Quote(t.Parts[0].Name!) + ")");
                    return ("(" + TagSet(t) + "[" + fn + "(", ")] == true)");
                }
                case IsTestKind.LuaType:
                    return ("(" + G("type") + "(", ") == \"" + t.Text + "\")");
                case IsTestKind.MathType:
                    return ("(" + G("math.type") + "(", ") == \"" + t.Text + "\")");
                case IsTestKind.Range:
                    _needsRangeHelper = true;
                    return ("__lluna_inrange(", ", " + t.Text + ")");
                default:
                    return ("(", " == " + t.Text + ")");
            }
        }

        // ------------------------------------------------------------------ structured tests (plan §12.4)

        /// <summary>Helpers by test key: their names and full tests, in the order they were first used.</summary>
        private readonly Dictionary<string, (string Name, IsTest Test)> _helpers = new Dictionary<string, (string, IsTest)>();
        /// <summary>Every class a helper tests, in first-use order: <c>__lluna_cN</c> is the parameter of the N-th.</summary>
        private readonly List<string> _helperClasses = new List<string>();
        private readonly Dictionary<string, string> _tagSets = new Dictionary<string, string>(System.StringComparer.Ordinal);

        private string Helper(IsTest t)
        {
            string name;
            if (_helpers.TryGetValue(t.Text, out var h))
            {
                if (h.Test.Parts != null || t.Parts == null) return h.Name;
                name = h.Name; // the full test, met after a reference to it
            }
            else
            {
                name = "__lluna_is" + (_helpers.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            _helpers[t.Text] = (name, t); // a recursive reference (no parts) appears inside its own full test, met first
            if (t.Parts != null)
                foreach (IsTestPart p in t.Parts)
                    foreach (IsTest a in p.Tests)
                        if (a.IsStructured) Helper(a);
            return name;
        }

        private string ClassParam(string cls)
        {
            int at = _helperClasses.IndexOf(cls);
            if (at < 0)
            {
                at = _helperClasses.Count;
                _helperClasses.Add(cls);
            }
            return "__lluna_c" + (at + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// <c>, A, B</c>: the classes <paramref name="tests"/> need (directly or in their helpers, each once), as the
        /// helper's parameters or, at a use site, as the class tables.
        /// </summary>
        private string ClassList(IReadOnlyList<IsTest> tests, bool asParameters)
        {
            var classes = new List<string>();
            CollectClasses(tests, classes, new HashSet<string>(System.StringComparer.Ordinal));
            var sb = new StringBuilder();
            foreach (string c in classes) sb.Append(", ").Append(asParameters ? ClassParam(c) : c);
            return sb.ToString();
        }

        private void CollectClasses(IReadOnlyList<IsTest> tests, List<string> into, HashSet<string> seen)
        {
            foreach (IsTest t in tests)
            {
                if (t.Kind == IsTestKind.Class)
                {
                    if (!into.Contains(t.Text)) into.Add(t.Text);
                    continue;
                }
                if (!t.IsStructured || !seen.Add(t.Text)) continue;
                IReadOnlyList<IsTestPart>? parts = t.Parts ?? (_helpers.TryGetValue(t.Text, out var h) ? h.Test.Parts : null);
                if (parts == null) continue;
                foreach (IsTestPart p in parts) CollectClasses(p.Tests, into, seen);
            }
        }

        private string TagSet(IsTest t)
        {
            var sb = new StringBuilder("{ ");
            for (int i = 0; i < t.Parts!.Count; i++) sb.Append(i > 0 ? ", " : "").Append(t.Parts[i].Name).Append(" = true");
            string set = sb.Append(" }").ToString();
            if (!_tagSets.TryGetValue(set, out string? name))
                _tagSets[set] = name = "__lluna_tags" + (_tagSets.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return name;
        }

        /// <summary>The helpers' definitions (after forward declarations, so they may call each other).</summary>
        private string HelperDefinitions()
        {
            if (_helpers.Count == 0) return "";
            var bodies = new List<string>();
            var all = new List<(string Name, IsTest Test)>(_helpers.Values);
            for (int i = 0; i < all.Count; i++) bodies.Add(all[i].Name + " = " + HelperBody(all[i].Test));
            var sb = new StringBuilder("local ");
            for (int i = 0; i < all.Count; i++) sb.Append(i > 0 ? ", " : "").Append(all[i].Name);
            sb.Append(' ');
            foreach (string b in bodies) sb.Append(b).Append(' ');
            return sb.ToString();
        }

        private string HelperBody(IsTest t)
        {
            string type = G("type");
            var sb = new StringBuilder("function(v").Append(ClassList(new[] { t }, true)).Append(") ");
            if (t.Parts == null) return sb.Append("return ").Append(type).Append("(v) == \"table\" end").ToString(); // not met: the checker gives every helper its full test
            IReadOnlyList<IsTestPart> parts = t.Parts;
            switch (t.Kind)
            {
                case IsTestKind.Shape:
                    sb.Append("return ").Append(type).Append("(v) == \"table\"");
                    foreach (IsTestPart p in parts)
                    {
                        string field = Field("v", p.Name!);
                        string test = IsCondition(p.Tests, field, inHelper: true);
                        sb.Append(" and ").Append(p.Optional ? "(" + field + " == nil or " + test + ")" : test);
                    }
                    sb.Append(" end");
                    break;
                case IsTestKind.Array: // every key a positive integer (holes allowed), every element of the type
                    sb.Append("if ").Append(type).Append("(v) ~= \"table\" then return false end for k, e in ").Append(G("next"))
                      .Append(", v do if ").Append(G("math.type")).Append("(k) ~= \"integer\" or k < 1");
                    if (parts[0].Tests.Length > 0) sb.Append(" or not ").Append(IsCondition(parts[0].Tests, "e", inHelper: true));
                    sb.Append(" then return false end end return true end");
                    break;
                case IsTestKind.Map:
                {
                    if (parts[0].Tests.Length == 0 && parts[1].Tests.Length == 0)
                    {
                        sb.Append("return ").Append(type).Append("(v) == \"table\" end");
                        break;
                    }
                    sb.Append("if ").Append(type).Append("(v) ~= \"table\" then return false end for k, e in ").Append(G("next"))
                      .Append(", v do if not ").Append(IsCondition(parts[0].Tests, "k", inHelper: true)).Append(" or not ")
                      .Append(IsCondition(parts[1].Tests, "e", inHelper: true)).Append(" then return false end end return true end");
                    break;
                }
                default:
                {
                    int min = 0;
                    for (int i = 0; i < parts.Count; i++)
                        if (!parts[i].Optional) min = i + 1;
                    sb.Append("if ").Append(type).Append("(v) ~= \"table\" then return false end local n = #v if n < ")
                      .Append(min).Append(" or n > ").Append(parts.Count).Append(" then return false end return ");
                    bool first = true;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        if (parts[i].Tests.Length == 0) continue;
                        string slot = "v[" + (i + 1) + "]";
                        string test = IsCondition(parts[i].Tests, slot, inHelper: true);
                        sb.Append(first ? "" : " and ").Append(parts[i].Optional ? "(" + slot + " == nil or " + test + ")" : test);
                        first = false;
                    }
                    sb.Append(first ? "true end" : " end");
                    break;
                }
            }
            return sb.ToString();
        }

        /// <summary><c>v.name</c>, or <c>v["name"]</c> when the name is not a Lua identifier.</summary>
        private static string Field(string v, string name)
        {
            bool ident = name.Length > 0 && !(name[0] >= '0' && name[0] <= '9');
            foreach (char c in name)
                if (!(c == '_' || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))) ident = false;
            if (ident && LuaKeywords.Contains(name)) ident = false;
            return ident ? v + "." + name : v + "[" + EnumLayout.Quote(name) + "]";
        }

        private static readonly HashSet<string> LuaKeywords = new HashSet<string>(System.StringComparer.Ordinal)
        {
            "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if", "in", "local", "nil", "not",
            "or", "repeat", "return", "then", "true", "until", "while",
        };

        /// <summary>Without types (<c>--!nocheck</c>): classes of this file, primitive names and literals.</summary>
        private IsTest[]? SyntacticTests(IsExpr i)
        {
            var tests = new List<IsTest>();
            if (!Syntactic(i.Type, tests)) return null;
            if (tests.Count > 1 && !Checker.IsSimple(i.Operand)) return null;
            return tests.ToArray();
        }

        /// <summary>A bound as Lua text, without the spaces a negative one may have (<c>- 1</c> → <c>-1</c>).</summary>
        private string BoundText(LiteralType bound)
        {
            string text = _src.ToString(bound.Span);
            return text.Length > 0 && text[0] == '-' ? "-" + text.Substring(1).Trim() : text;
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
                case RangeType r when r.Element is NamedType b && b.Path.Count == 1 && b.TypeArgs.Count == 0:
                {
                    string name = Text(b.Path[0]);
                    if (name != "integer" && name != "float" && name != "number") return false;
                    string kind = name == "number" ? "nil" : "\"" + name + "\"";
                    tests.Add(new IsTest(IsTestKind.Range, BoundText(r.Low) + ", " + BoundText(r.High) + ", " + kind));
                    return true;
                }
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

        /// <summary>
        /// Line 1 (after a byte order mark and a shebang line): the local aliases of the standard functions the generated
        /// code uses, and the <c>is</c> helper. The helper stops on metatable cycles (at most 64 steps).
        /// </summary>
        private void InsertPrelude()
        {
            string casts = CastDefinitions(); // first: they may need helpers, the class helper and standard aliases
            string structured = HelperDefinitions();
            string helper = !_needsIsHelper ? "" :
                "local function __lluna_is(v, c) local m, i = " + G("getmetatable") + "(v), 0 while m and i < 64 do if m == c then return true end " +
                "local p = " + G("getmetatable") + "(m) m = p and " + G("rawget") + "(p, \"__index\") i = i + 1 end return false end ";
            string checks = CheckedHelpers();
            if (_needsRangeHelper)
                helper += "local function __lluna_inrange(v, lo, hi, k) if k then if " + G("math.type") + "(v) ~= k then return false end " +
                    "elseif " + G("type") + "(v) ~= \"number\" then return false end return v >= lo and v <= hi end ";
            helper += structured + casts + checks + SugarHelpers();
            if (_runtime.Count == 0 && helper.Length == 0) return;
            var sb = new StringBuilder();
            foreach (var pair in _runtime) sb.Append("local ").Append(pair.Key).Append(" = ").Append(pair.Value).Append(' ');
            foreach (var pair in _tagSets) sb.Append("local ").Append(pair.Value).Append(" = ").Append(pair.Key).Append(' ');
            sb.Append(helper);
            System.ReadOnlySpan<byte> src = _src.Bytes;
            int at = src.Length >= 3 && src[0] == 0xEF && src[1] == 0xBB && src[2] == 0xBF ? 3 : 0;
            if (at < src.Length && src[at] == (byte)'#')
            {
                while (at < src.Length && src[at] != (byte)'\n') at++;
                if (at >= src.Length)
                {
                    _edits.Add(new Edit(src.Length, src.Length, "\n" + sb, -1));
                    return;
                }
                at++;
            }
            _edits.Add(new Edit(at, at, sb.ToString(), -1)); // before any other insertion there
        }
    }
}
