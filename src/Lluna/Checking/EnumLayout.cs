#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Checking
{
    /// <summary>One member of an enum and its value.</summary>
    public readonly struct EnumMember
    {
        public EnumMember(string name, bool isString, long integer, string? text, string? source = null)
        {
            Name = name;
            IsString = isString;
            Integer = integer;
            Text = text;
            _source = source;
        }

        private readonly string? _source;

        public string Name { get; }
        public bool IsString { get; }
        public long Integer { get; }
        public string? Text { get; }

        /// <summary>The value as Lua source (<c>2</c>, <c>(-1)</c>, <c>"attack"</c>: the literal as written when there is one).</summary>
        public string Lua => IsString ? _source ?? EnumLayout.Quote(Text!)
            : Integer < 0 ? "(" + Integer.ToString(CultureInfo.InvariantCulture) + ")" : Integer.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The values of an enum (plan §4.9): integers auto-number from the previous value + 1 (the first from 1), string
    /// members without a value take their name. Shared by the checker (types) and the emitter (inlined literals).
    /// </summary>
    public sealed class EnumLayout
    {
        private EnumLayout(string name, bool isString, bool flags, EnumMember[] members)
        {
            Name = name;
            IsString = isString;
            IsFlags = flags;
            Members = members;
        }

        public string Name { get; }
        public bool IsString { get; }
        public bool IsFlags { get; }
        public IReadOnlyList<EnumMember> Members { get; }

        public int IndexOf(string member)
        {
            for (int i = 0; i < Members.Count; i++)
                if (Members[i].Name == member) return i;
            return -1;
        }

        /// <summary>Names a member may not have: they are the enum's own methods (<c>E:values()</c>, <c>E:name(v)</c>).</summary>
        public static bool IsReserved(string name) => name == "values" || name == "name";

        /// <summary>Reads the layout; reports problems when <paramref name="diagnostics"/> is given (the checker does, the emitter does not).</summary>
        public static EnumLayout Read(EnumDecl decl, SourceText source, DiagnosticBag? diagnostics)
        {
            string name = source.ToString(decl.Name.Span);
            bool flags = false;
            foreach (AttributeNode a in decl.Attributes)
                if (source.ToString(a.Name.Span) == "flags") flags = true;
            bool? isString = decl.BaseType == null ? (bool?)null : source.ToString(decl.BaseType.Span) == "string";
            if (isString == null)
                foreach (EnumItem item in decl.Items)
                    if (item.Value is LiteralExpr l && l.Kind == LiteralKind.String) { isString = true; break; }
                    else if (item.Value != null) { isString = false; break; }
            bool str = isString ?? false;
            var members = new List<EnumMember>(decl.Items.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            long next = 1;
            foreach (EnumItem item in decl.Items)
            {
                string member = source.ToString(item.Name.Span);
                if (IsReserved(member))
                    diagnostics?.Error(4105, item.Name.Span, "'" + member + "' cannot name an enum member: it is the enum's own method ('" + name + ":" + member + "(...)').");
                if (!seen.Add(member))
                    diagnostics?.Error(3003, item.Name.Span, "'" + member + "' is already declared in this scope.");
                EnumMember value;
                if (item.Value == null)
                {
                    value = str ? new EnumMember(member, true, 0, member) : new EnumMember(member, false, next, null);
                }
                else if (item.Value is LiteralExpr s && s.Kind == LiteralKind.String)
                {
                    if (!str) diagnostics?.Error(4102, item.Value.Span, "Enum '" + name + "' mixes integer and string values.");
                    value = new EnumMember(member, true, 0, Literals.DecodeString(source.Slice(s.Span)), SingleLine(source.ToString(s.Span)));
                }
                else
                {
                    if (str) diagnostics?.Error(4102, item.Value.Span, "Enum '" + name + "' mixes integer and string values.");
                    long v = 0;
                    if (!TryInteger(item.Value, source, out v))
                        diagnostics?.Error(4106, item.Value.Span, "The value of enum member '" + member + "' must be an integer or a string.");
                    value = str ? new EnumMember(member, true, 0, member) : new EnumMember(member, false, v, null);
                }
                if (!value.IsString) next = unchecked(value.Integer + 1);
                foreach (EnumMember m in members)
                    if (m.IsString == value.IsString && (m.IsString ? m.Text == value.Text : m.Integer == value.Integer))
                    {
                        if (!flags || value.IsString || value.Integer != 0)
                            diagnostics?.Error(4101, item.Span, "Duplicate enum value " + value.Lua + " in '" + name + "'.");
                        break;
                    }
                members.Add(value);
            }
            if (flags && str) diagnostics?.Error(4106, decl.Name.Span, "A '@flags' enum must have integer values.");
            return new EnumLayout(name, str, flags && !str, members.ToArray());
        }

        private static string? SingleLine(string literal) => literal.IndexOf('\n') < 0 && literal.IndexOf('\r') < 0 ? literal : null;

        private static bool TryInteger(Expr e, SourceText source, out long value)
        {
            value = 0;
            bool negative = false;
            if (e is UnaryExpr u && u.Op == TokenKind.Minus) { negative = true; e = u.Operand; }
            if (!(e is LiteralExpr l) || l.Kind != LiteralKind.Number) return false;
            if (!Literals.TryParseNumber(source.Slice(l.Span), out bool isInt, out long iv, out _) || !isInt) return false;
            value = negative ? unchecked(-iv) : iv;
            return true;
        }

        /// <summary>A Lua string literal for <paramref name="s"/> (double quotes, escapes for control bytes).</summary>
        public static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2).Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || c == 127) sb.Append('\\').Append(((int)c).ToString("D3", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
