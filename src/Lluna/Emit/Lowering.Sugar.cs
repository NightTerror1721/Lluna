#nullable enable

using System.Collections.Generic;
using System.Text;
using Lluna.Checking;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Emit
{
    /// <summary>
    /// The v0.10 constructs (plan §12.6 D5, D6, D8): optional chains, <c>??</c>, short functions, interpolated strings,
    /// destructuring <c>local</c> and reserved words as field names. All are written in place, so lines do not move.
    /// </summary>
    internal sealed partial class Lowering
    {
        private bool _needsGet, _needsCall, _needsInvoke, _needsSend, _needsCoalesce, _needsFields;

        /// <summary>Text of an expression for use again on its first line: lowered, comments dropped, line breaks as spaces.</summary>
        private string Inline(Expr e) => JoinLines(LoweredText(e)).Trim();

        /// <summary>
        /// Lua text on one line: comments removed (a <c>--</c> comment would hide the rest of the line) and line breaks
        /// outside strings turned into spaces. Long strings keep their text; a line break inside a quoted string (after
        /// <c>\</c>) becomes <c>\n</c>.
        /// </summary>
        internal static string JoinLines(string text)
        {
            if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0 && text.IndexOf("--", System.StringComparison.Ordinal) < 0) return text;
            var sb = new StringBuilder(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    int level = LongBracket(text, i + 2);
                    if (level >= 0) i = LongEnd(text, i + 2, level);
                    else
                    {
                        while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
                    }
                    sb.Append(' ');
                    continue;
                }
                if (c == '[' && LongBracket(text, i) is int lv && lv >= 0)
                {
                    int end = LongEnd(text, i, lv);
                    sb.Append(text, i, end - i);
                    i = end;
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    sb.Append(c);
                    i++;
                    while (i < text.Length && text[i] != c)
                    {
                        if (text[i] == '\\' && i + 1 < text.Length)
                        {
                            char n = text[i + 1];
                            if (n == '\r' || n == '\n')
                            {
                                sb.Append("\\n");
                                i += n == '\r' && i + 2 < text.Length && text[i + 2] == '\n' ? 3 : 2;
                                continue;
                            }
                            sb.Append(text, i, 2);
                            i += 2;
                            continue;
                        }
                        sb.Append(text[i++]);
                    }
                    if (i < text.Length) sb.Append(text[i++]);
                    continue;
                }
                sb.Append(c == '\n' || c == '\r' ? ' ' : c);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>The level of a long bracket <c>[==[</c> at <paramref name="at"/>, or -1.</summary>
        private static int LongBracket(string text, int at)
        {
            if (at >= text.Length || text[at] != '[') return -1;
            int j = at + 1, level = 0;
            while (j < text.Length && text[j] == '=') { level++; j++; }
            return j < text.Length && text[j] == '[' ? level : -1;
        }

        /// <summary>The position after the long bracket of <paramref name="level"/> opened at <paramref name="at"/> closes.</summary>
        private static int LongEnd(string text, int at, int level)
        {
            string close = "]" + new string('=', level) + "]";
            int end = text.IndexOf(close, at + level + 2, System.StringComparison.Ordinal);
            return end < 0 ? text.Length : end + close.Length;
        }

        private static string KeywordKey(string name) => "[\"" + name + "\"]";

        private bool IsKeyword(NameNode n) => TokenKinds.IsReservedWord(Text(n));

        // ------------------------------------------------------------------ reserved words as names (D8)

        /// <summary><c>t.end</c> → <c>t["end"]</c>.</summary>
        private void KeywordField(FieldExpr f)
        {
            if (IsKeyword(f.Name)) Replace(f.Target.Span.End, f.Name.Span.End, KeywordKey(Text(f.Name)));
        }

        /// <summary><c>t:end(a)</c> → <c>t["end"](t, a)</c>, or <c>__lluna_send(e, "end", a)</c> when <c>t</c> cannot be read twice.</summary>
        private bool KeywordMethod(CallExpr c)
        {
            if (c.Method == null || !IsKeyword(c.Method) || OptionalChain.Has(c)) return false;
            string name = Text(c.Method);
            if (SimpleExpr.Is(c.Callee))
            {
                string self = Inline(c.Callee);
                Expr(c.Callee);
                ReceiverArgs(c, self);
                return true;
            }
            _needsSend = true;
            Replace(c.Span.Start, c.Span.Start, "__lluna_send(");
            Expr(c.Callee);
            ArgsAfterName(c, Quote(name));
            return true;
        }

        /// <summary><c>:end(a)</c> → <c>["end"](self, a)</c>: the method's name quoted, the receiver passed first.</summary>
        private void ReceiverArgs(CallExpr c, string self)
        {
            bool parens = _src.Bytes[c.ArgsSpan.Start] == (byte)'(';
            Replace(c.Callee.Span.End, c.Method!.Span.End, KeywordKey(Text(c.Method)));
            if (parens) Replace(c.ArgsSpan.Start, c.ArgsSpan.Start + 1, "(" + self + (c.Arguments.Count > 0 ? ", " : ""));
            else Replace(c.ArgsSpan.Start, c.ArgsSpan.Start, "(" + self + ", ");
            Exprs(c.Arguments);
            if (!parens) Replace(c.ArgsSpan.End, c.ArgsSpan.End, ")");
        }

        /// <summary>
        /// The arguments of a call written as a helper call that already has its callee: from the end of the callee
        /// (<c>:m(</c>, <c>(</c>…) to the arguments, <paramref name="lead"/> (the quoted name, or null) is passed first.
        /// </summary>
        private void ArgsAfterName(CallExpr c, string? lead)
        {
            bool parens = _src.Bytes[c.ArgsSpan.Start] == (byte)'(';
            string head = lead == null ? "" : ", " + lead;
            if (parens)
            {
                Replace(c.Callee.Span.End, c.ArgsSpan.Start + 1, head + (c.Arguments.Count > 0 ? ", " : ""));
                Exprs(c.Arguments);
            }
            else
            {
                Replace(c.Callee.Span.End, c.ArgsSpan.Start, head + ", ");
                Exprs(c.Arguments);
                Replace(c.ArgsSpan.End, c.ArgsSpan.End, ")");
            }
        }

        // ------------------------------------------------------------------ optional chains (D5)

        /// <summary>
        /// An optional chain, <paramref name="top"/> its last link. While each optional link applies to a value that can
        /// be read again, the chain is <c>(a and a.b and a.b.c)</c>; from the first one that cannot (a call), the links
        /// are helper calls that pass nil on: <c>__lluna_get(f(), "b")</c>. As a statement, <c>if a then a:m() end</c>.
        /// </summary>
        private void Chain(Expr top, bool statement)
        {
            var links = new List<Expr>();
            Expr baseExpr = top;
            for (Expr? x = top; x != null; x = OptionalChain.TargetOf(x))
            {
                // a 'super' call is the chain's base: it is written as 'B.m(self, …)', never as links
                if (OptionalChain.TargetOf(x) == null || (x is CallExpr sc && !sc.Optional && IsSuperCall(sc))) { baseExpr = x; break; }
                links.Add(x);
            }
            links.Reverse();
            // the guards (prefixes tested for nil) and the first link written as a helper call
            var guards = new List<string>();
            string? plain = SimpleExpr.Is(baseExpr) ? Inline(baseExpr) : null;
            int helperFrom = links.Count;
            for (int i = 0; i < links.Count; i++)
            {
                Expr link = links[i];
                bool keywordMethod = link is CallExpr km && km.Method != null && IsKeyword(km.Method);
                if (OptionalChain.IsOptional(link) || keywordMethod)
                {
                    if (plain == null) { helperFrom = i; break; }
                    if (OptionalChain.IsOptional(link)) guards.Add(plain);
                }
                plain = PlainLink(plain, link);
            }
            // helper links evaluate their arguments and keys even when the chain stops: only without calls (LN4109)
            for (int i = helperFrom; i < links.Count; i++)
            {
                Expr? eager = links[i] is IndexExpr ix && HasCall(ix.Key) ? ix.Key : null;
                if (links[i] is CallExpr hc)
                    foreach (Expr a in hc.Arguments)
                        if (HasCall(a)) { eager = a; break; }
                if (eager == null) continue;
                _diagnostics.Error(4109, eager.Span, "This optional chain starts from a call, so this part would run even when the chain stops: " +
                                                     "put the call's result in a local first.");
                break;
            }
            // openers at the start, outermost first
            var open = new StringBuilder();
            if (guards.Count > 0) open.Append(statement ? "if " : "(").Append(string.Join(" and ", guards)).Append(statement ? " then " : " and ");
            else if (!statement) open.Append('(');
            for (int i = links.Count - 1; i >= helperFrom; i--) open.Append(HelperName(links[i])).Append('(');
            if (open.Length > 0) Replace(baseExpr.Span.Start, baseExpr.Span.Start, open.ToString());
            Expr(baseExpr);
            string? self = SimpleExpr.Is(baseExpr) ? Inline(baseExpr) : null; // the receiver text of the next method link
            for (int i = 0; i < links.Count; i++)
            {
                if (i >= helperFrom) HelperLink(links[i]);
                else PlainLinkEdits(links[i], self!);
                self = self == null ? null : PlainLink(self, links[i]);
            }
            if (guards.Count > 0) Replace(top.Span.End, top.Span.End, statement ? " end" : ")");
            else if (!statement) Replace(top.Span.End, top.Span.End, ")");
        }

        private bool IsSuperCall(CallExpr c) =>
            c.Method != null ? c.Callee is NameExpr sn && IsSuper(sn) : c.Callee is FieldExpr f && f.Target is NameExpr n && IsSuper(n);

        /// <summary>The text of a prefix after one more link, when it can still be read again (null otherwise).</summary>
        private string? PlainLink(string? prefix, Expr link)
        {
            if (prefix == null) return null;
            switch (link)
            {
                case FieldExpr f:
                    return prefix + (IsKeyword(f.Name) ? KeywordKey(Text(f.Name)) : "." + Text(f.Name));
                case IndexExpr x when x.Key is LiteralExpr || x.Key is NameExpr:
                    return prefix + "[" + Inline(x.Key) + "]";
                default:
                    return null;
            }
        }

        private string HelperName(Expr link)
        {
            switch (link)
            {
                case CallExpr c when c.Method != null:
                    _needsCall = true;
                    return "__lluna_call";
                case CallExpr _:
                    _needsInvoke = true;
                    return "__lluna_invoke";
                default:
                    _needsGet = true;
                    return "__lluna_get";
            }
        }

        /// <summary>A link before the first helper link: <c>?</c> dropped, a reserved word quoted, a keyword method given its receiver.</summary>
        private void PlainLinkEdits(Expr link, string self)
        {
            switch (link)
            {
                case FieldExpr f:
                    if (IsKeyword(f.Name)) KeywordField(f); // one edit over '?.end' (two at one position would clash)
                    else if (f.Optional) Replace(f.OptionalAt, f.OptionalAt + 1, "");
                    return;
                case IndexExpr x:
                    if (x.Optional) Replace(x.OptionalAt, x.OptionalAt + 2, ""); // '?.' before '['
                    Expr(x.Key);
                    return;
                case CallExpr c:
                    if (c.Method != null && IsKeyword(c.Method))
                    {
                        ReceiverArgs(c, self);
                        return;
                    }
                    if (c.Optional) Replace(c.OptionalAt, c.OptionalAt + 1, "");
                    Exprs(c.Arguments);
                    return;
            }
        }

        /// <summary>A link from the first helper link on: its opener is at the chain's start, this closes it.</summary>
        private void HelperLink(Expr link)
        {
            switch (link)
            {
                case FieldExpr f:
                    Replace(f.Target.Span.End, f.Name.Span.End, ", " + Quote(Text(f.Name)) + ")");
                    return;
                case IndexExpr x:
                    Replace(x.Target.Span.End, x.Key.Span.Start, ", ");
                    Expr(x.Key);
                    Replace(x.Key.Span.End, x.Span.End, ")");
                    return;
                case CallExpr c:
                    ArgsAfterName(c, c.Method != null ? Quote(Text(c.Method)) : null);
                    return;
            }
        }

        // ------------------------------------------------------------------ x ?? y (D5)

        private void Coalesce(BinaryExpr b)
        {
            int q = OperatorAt(b, "??");
            CoalesceForm? form = _check != null && _check.Coalescing.TryGetValue(b, out CoalesceForm f) ? f
                : _check != null ? (CoalesceForm?)null
                : Checker.FormOf(b, true, true, Checker.ReadEarlySyntax(b.Right));
            if (form == null)
            {
                if (_check == null) _diagnostics.Error(4108, b.Span, Checker.CoalesceMessage);
                Expr(b.Left);
                Expr(b.Right);
                return;
            }
            switch (form.Value)
            {
                case CoalesceForm.Or:
                    Replace(b.Span.Start, b.Span.Start, "(");
                    Expr(b.Left);
                    Replace(q, q + 2, "or");
                    Expr(b.Right);
                    Replace(b.Span.End, b.Span.End, ")");
                    return;
                case CoalesceForm.Helper:
                    _needsCoalesce = true;
                    Replace(b.Span.Start, b.Span.Start, "__lluna_coalesce(");
                    Expr(b.Left);
                    Replace(q, q + 2, ",");
                    Expr(b.Right);
                    Replace(b.Span.End, b.Span.End, ")");
                    return;
                default: // NilTest
                {
                    string x = Inline(b.Left);
                    Replace(b.Span.Start, b.Span.Start, "((");
                    Expr(b.Left);
                    Replace(q, q + 2, ") == nil and");
                    Expr(b.Right);
                    Replace(b.Span.End, b.Span.End, " or (" + x + "))");
                    return;
                }
            }
        }

        /// <summary>Position of a binary operator's token (between its operands, after any comment).</summary>
        private int OperatorAt(BinaryExpr b, string op)
        {
            System.ReadOnlySpan<byte> src = _src.Bytes;
            int i = b.Left.Span.End;
            while (i + op.Length <= b.Right.Span.Start)
            {
                if (src[i] == '-' && i + 1 < src.Length && src[i + 1] == '-') { i = CommentEnd(i); continue; }
                bool match = true;
                for (int k = 0; k < op.Length && match; k++) match = src[i + k] == op[k];
                if (match) return i;
                i++;
            }
            return b.Left.Span.End;
        }

        private int CommentEnd(int i)
        {
            foreach (Comment c in _tree.Comments)
                if (c.Span.Start == i) return c.Span.End;
            return i + 2;
        }

        // ------------------------------------------------------------------ (x) => e (D6)

        /// <summary><c>(x) =&gt; e</c> → <c>function(x) return e end</c>.</summary>
        private void Arrow(FunctionExpr f)
        {
            Replace(f.Span.Start, f.Span.Start, "function");
            ParamChecks(f.Body, "anonymous function");
            Replace(f.ArrowAt, f.ArrowAt + 2, "return");
            Nested(f.Body.Body);
            Replace(f.Span.End, f.Span.End, " end");
        }

        // ------------------------------------------------------------------ `text{e}` (D8)

        /// <summary>
        /// <c>`a{x}b`</c> → <c>("a" .. __lluna_tostring(x) .. "b")</c>; strings and numbers are concatenated as they are.
        /// A line break in the text becomes <c>\</c> + the same line break (Lua's escaped newline).
        /// </summary>
        private void Template(TemplateExpr t)
        {
            if (t.Values.Count == 0)
            {
                Piece(t.Pieces[0], "", "");
                return;
            }
            bool onlyValue = t.Values.Count == 1 && Empty(t.Pieces[0]) && Empty(t.Pieces[1]);
            for (int i = 0; i < t.Pieces.Count; i++)
            {
                TextSpan piece = t.Pieces[i];
                bool last = i == t.Pieces.Count - 1;
                string opener = last ? "" : Opener(t.Values[i], onlyValue);
                if (i == 0) Piece(piece, "(", Empty(piece) ? opener : " .. " + opener, emptyText: "(" + opener);
                else if (last) Piece(piece, ") .. ", ")", emptyText: "))");
                else Piece(piece, ") .. ", " .. " + opener, emptyText: ") .. " + opener);
                if (!last) Expr(t.Values[i]);
            }
        }

        private static bool Empty(TextSpan piece) => piece.Length <= 2;

        private string Opener(Expr value, bool onlyValue)
        {
            bool raw = _check != null && _check.RawValues.TryGetValue(value, out bool isString) && (isString || !onlyValue);
            return raw ? "(" : G("tostring") + "(";
        }

        /// <summary>
        /// One token of an interpolated string, its delimiters dropped: <paramref name="before"/> + the text as a Lua
        /// string + <paramref name="after"/>, or <paramref name="emptyText"/> when it has no text.
        /// </summary>
        private void Piece(TextSpan token, string before, string after, string? emptyText = null)
        {
            System.ReadOnlySpan<byte> src = _src.Bytes;
            int from = token.Start + 1, to = token.End - 1;
            if (to <= from)
            {
                Replace(token.Start, token.End, emptyText ?? before + "\"\"" + after);
                return;
            }
            var bytes = new List<byte>();
            foreach (char ch in before + "\"") bytes.Add((byte)ch);
            int segment = token.Start;
            bool skipping = false; // after '\z': raw line breaks are skipped by Lua itself
            for (int i = from; i < to; i++)
            {
                byte c = src[i];
                if (c == '\n' || c == '\r')
                {
                    if (!skipping) bytes.Add((byte)'\\');
                    Replace(segment, i, Utf8(bytes));
                    bytes.Clear();
                    int next = i + 1;
                    if (next < to && (src[next] == '\n' || src[next] == '\r') && src[next] != c) next++;
                    segment = next;
                    i = next - 1;
                    continue;
                }
                if (skipping && c != ' ' && c != '\t' && c != '\v' && c != '\f') skipping = false;
                if (c == '\\' && i + 1 < to)
                {
                    byte d = src[i + 1];
                    if (d == '`' || d == '{' || d == '}')
                    {
                        bytes.Add(d);
                        i++;
                        continue;
                    }
                    if (d == '\n' || d == '\r')
                    {
                        bytes.Add((byte)'\\'); // an escaped line break stays one (written by the line-break branch)
                        Replace(segment, i + 1, Utf8(bytes));
                        bytes.Clear();
                        int next = i + 2;
                        if (next < to && (src[next] == '\n' || src[next] == '\r') && src[next] != d) next++;
                        segment = next;
                        i = next - 1;
                        continue;
                    }
                    bytes.Add(c);
                    bytes.Add(d);
                    if (d == 'z') skipping = true;
                    i++;
                    continue;
                }
                if (c == '"') bytes.Add((byte)'\\');
                bytes.Add(c);
            }
            bytes.Add((byte)'"');
            foreach (char ch in after) bytes.Add((byte)ch);
            Replace(segment, token.End, Utf8(bytes));
        }

        /// <summary>Bytes as edit text: valid UTF-8 as it is, otherwise bytes ≥ 0x80 as <c>\ddd</c> escapes.</summary>
        private static string Utf8(List<byte> bytes)
        {
            byte[] array = bytes.ToArray();
            try
            {
                return new UTF8Encoding(false, true).GetString(array);
            }
            catch (System.ArgumentException)
            {
                var sb = new StringBuilder();
                foreach (byte b in array)
                    if (b < 0x80) sb.Append((char)b);
                    else sb.Append('\\').Append(((int)b).ToString("D3", System.Globalization.CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        // ------------------------------------------------------------------ local { x, z } = e (D8)

        /// <summary>
        /// <c>local { x, z } = e</c> → <c>local x, z = e.x, e.z</c> when <c>e</c> can be read again, else
        /// <c>local x, z = __lluna_fields(e, "x", "z")</c>.
        /// </summary>
        private void Pattern(VarDeclStat s)
        {
            var names = new StringBuilder();
            foreach (AttName n in s.Names) names.Append(names.Length > 0 ? ", " : "").Append(Text(n.Name));
            Replace(s.Pattern, names.ToString());
            Expr value = s.Values[0];
            var rest = new StringBuilder();
            if (SimpleExpr.Is(value))
            {
                bool prefix = value is NameExpr || value is FieldExpr || value is IndexExpr || value is ParenExpr;
                string again = prefix ? Inline(value) : "(" + Inline(value) + ")";
                if (!prefix) Replace(value.Span.Start, value.Span.Start, "(");
                Expr(value);
                if (!prefix) rest.Append(')');
                for (int i = 0; i < s.Names.Count; i++)
                    rest.Append(i > 0 ? ", " + again : "").Append('.').Append(Text(s.Names[i].Name));
            }
            else
            {
                _needsFields = true;
                Replace(value.Span.Start, value.Span.Start, "__lluna_fields(");
                Expr(value);
                foreach (AttName n in s.Names) rest.Append(", ").Append(Quote(Text(n.Name)));
                rest.Append(')');
            }
            Replace(value.Span.End, value.Span.End, rest.ToString());
        }

        // ------------------------------------------------------------------ helpers (line 1)

        private string SugarHelpers()
        {
            var sb = new StringBuilder();
            if (_needsGet) sb.Append("local function __lluna_get(v, k) if v == nil then return nil end return v[k] end ");
            if (_needsCall) sb.Append("local function __lluna_call(v, k, ...) if v == nil then return nil end return v[k](v, ...) end ");
            if (_needsInvoke) sb.Append("local function __lluna_invoke(f, ...) if f == nil then return nil end return f(...) end ");
            if (_needsSend) sb.Append("local function __lluna_send(v, k, ...) return v[k](v, ...) end ");
            if (_needsCoalesce) sb.Append("local function __lluna_coalesce(v, d) if v == nil then return d end return v end ");
            if (_needsFields)
                sb.Append("local function __lluna_fields(t, k, ...) if k == nil then return end return t[k], __lluna_fields(t, ...) end ");
            return sb.ToString();
        }
    }
}
