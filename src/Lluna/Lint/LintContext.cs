#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Lint
{
    /// <summary>What a lint rule sees of one file: its tree, names, types (checked files) and where to report.</summary>
    public sealed class LintContext
    {
        private readonly DiagnosticBag _diagnostics;

        internal LintContext(SyntaxTree tree, BindResult binding, CheckResult? check, LlunaOptions options, DiagnosticBag diagnostics)
        {
            Tree = tree;
            Binding = binding;
            Check = check;
            Options = options;
            _diagnostics = diagnostics;
        }

        public SyntaxTree Tree { get; }

        public SourceText Source => Tree.Source;

        /// <summary>Always <see cref="SourceKind.Lluna"/> today: plain Lua files pass through unlinted (P1).</summary>
        public SourceKind Kind => Tree.Kind;

        public BindResult Binding { get; }

        /// <summary>Types; null when the file is not type-checked (plain Lua, <c>--!nocheck</c>).</summary>
        public CheckResult? Check { get; }

        public LlunaOptions Options { get; }

        public string Text(Node node) => Source.ToString(node.Span);

        /// <summary>The type the checker gave <paramref name="e"/> (narrowed where it is); <see cref="TypeId.None"/> when unknown.</summary>
        public TypeId TypeOf(Expr e) =>
            Check != null && Check.ExpressionTypes.TryGetValue(e, out TypeId t) ? t : TypeId.None;

        /// <summary>The type of a function (a statement's or a literal's); <see cref="TypeId.None"/> when unknown.</summary>
        public TypeId TypeOf(FunctionBody f) =>
            Check != null && Check.FunctionTypes.TryGetValue(f, out TypeId t) ? t : TypeId.None;

        /// <summary>What a value of the type is (aliases and plain distinct types looked through); <see cref="TypeKind.Any"/> when unknown.</summary>
        public TypeKind KindOf(TypeId t) => Check == null || t.IsNone ? TypeKind.Any : Check.Table.KindOf(Check.Table.Behaviour(t));

        public string Show(TypeId t) => Check == null || t.IsNone ? "?" : Check.Table.Display(t);

        /// <summary>The variable a name refers to (null for a name the binder did not resolve).</summary>
        public Symbol? SymbolOf(NameNode name) =>
            Binding.References.TryGetValue(name, out Reference r) ? r.Symbol : Binding.Declarations.TryGetValue(name, out Symbol? d) ? d : null;

        /// <summary>
        /// The dotted path of a global an expression reads (<c>io</c>, <c>math.random</c>; also through <c>_G</c>, <c>_ENV</c>
        /// and string keys: <c>_G["io"]</c>), or null when it is not one (a local, an index with a computed key). A value
        /// copied to a local (<c>local m = math</c>) is not followed: lints help, the host's sandbox enforces.
        /// </summary>
        public string? GlobalPath(Expr e)
        {
            string? path = Path(e);
            return path == null || path.Length == 0 ? null : path;
        }

        /// <summary>As <see cref="GlobalPath"/>; "" for <c>_G</c> and <c>_ENV</c> themselves (so <c>_G.io</c> is <c>io</c>).</summary>
        private string? Path(Expr e)
        {
            switch (e)
            {
                case NameExpr n:
                    if (!Binding.References.TryGetValue(n.Name, out Reference r) || !r.Symbol.IsGlobal) return null;
                    return r.Symbol.Name == "_G" || r.Symbol.Name == "_ENV" ? "" : r.Symbol.Name;
                case FieldExpr f:
                    return Join(Path(f.Target), Text(f.Name));
                case IndexExpr x:
                    return TryString(x.Key, out string key) ? Join(Path(x.Target), key) : null;
                case ParenExpr p:
                    return Path(p.Inner);
                default:
                    return null;
            }
        }

        private static string? Join(string? target, string name) => target == null ? null : target.Length == 0 ? name : target + "." + name;

        /// <summary>The text of a string literal, or false.</summary>
        public bool TryString(Expr e, out string value)
        {
            if (e is LiteralExpr l && l.Kind == LiteralKind.String)
            {
                value = Literals.DecodeString(Source.Slice(l.Span));
                return true;
            }
            value = "";
            return false;
        }

        /// <summary>The value of an integer literal (<c>-</c> allowed), or false.</summary>
        public bool TryInteger(Expr e, out long value)
        {
            bool negative = false;
            if (e is UnaryExpr u && u.Op == TokenKind.Minus)
            {
                negative = true;
                e = u.Operand;
            }
            if (e is LiteralExpr l && l.Kind == LiteralKind.Number &&
                Literals.TryParseNumber(Source.Slice(l.Span), out bool isInteger, out long integer, out _) && isInteger)
            {
                value = negative ? -integer : integer;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reports a host rule's diagnostic (its own prefix, e.g. <c>POP</c>).</summary>
        public void Report(string prefix, int code, Severity severity, TextSpan span, string message)
        {
            if (prefix == Diagnostic.LlunaPrefix) throw new ArgumentException("'LN' codes are Lluna's own: use the host's prefix.", nameof(prefix));
            _diagnostics.Add(new Diagnostic(prefix, code, severity, span, message));
        }

        internal void Report(int code, Severity severity, TextSpan span, string message) => _diagnostics.Report(code, severity, span, message);
    }

    /// <summary>One use of a host attribute: where it is written and what it marks.</summary>
    public sealed class AttributeContext
    {
        internal AttributeContext(LintContext lint, AttributeNode attribute, Stat target, string targetName, TypeId targetType)
        {
            Lint = lint;
            Attribute = attribute;
            Target = target;
            TargetName = targetName;
            TargetType = targetType;
        }

        /// <summary>The file (types, names, reporting).</summary>
        public LintContext Lint { get; }

        public AttributeNode Attribute { get; }

        public IReadOnlyList<Expr> Arguments => Attribute.Arguments;

        /// <summary>
        /// What the attribute marks: a <see cref="FunctionStat"/> or <see cref="NamedFunctionStat"/>, or a declaration
        /// (<see cref="ClassDecl"/>, <see cref="EnumDecl"/>, a type alias or interface).
        /// </summary>
        public Stat Target { get; }

        /// <summary>The marked function or declaration as written (<c>M.onTick</c>, <c>Squad</c>).</summary>
        public string TargetName { get; }

        /// <summary>The type of a marked function; <see cref="TypeId.None"/> when unknown or not a function.</summary>
        public TypeId TargetType { get; }
    }
}
