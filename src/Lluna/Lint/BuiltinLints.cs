#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Types;

namespace Lluna.Lint
{
    /// <summary>
    /// Lluna's own rules over a compiled file: attributes (LN3015, LN3016, host handlers), host sandbox rules (LN5004
    /// removed globals, LN4008 forbidden metamethods) and the generic lints (LN5001–LN5003).
    /// </summary>
    internal sealed class BuiltinLints : SyntaxWalker
    {
        private readonly LintContext _c;
        private readonly LlunaOptions _o;
        private readonly bool _lluna;

        private BuiltinLints(LintContext context)
        {
            _c = context;
            _o = context.Options;
            _lluna = context.Kind == SourceKind.Lluna;
        }

        public static void Run(LintContext context)
        {
            new BuiltinLints(context).Walk(context.Tree.Root);
            foreach (ILintRule rule in context.Options.LintRules) rule.Check(context);
        }

        protected override bool Enter(Node node)
        {
            switch (node)
            {
                case Block b:
                    if (_o.GenericLints) Unreachable(b);
                    return true;
                case FunctionStat f:
                    Attributes(f.Attributes, f, PathText(f), _c.TypeOf(f.Body));
                    if (f.Method != null) Metamethod(_c.Text(f.Method), f.Method.Span); // function mt:__close()
                    else if (f.Path.Count > 1) Metamethod(_c.Text(f.Path[f.Path.Count - 1]), f.Path[f.Path.Count - 1].Span); // function mt.__gc()
                    return true;
                case NamedFunctionStat f:
                    Attributes(f.Attributes, f, _c.Text(f.Name), _c.TypeOf(f.Body));
                    return true;
                case DeclStat d:
                    if (_lluna) Attributes(d.Attributes, d, _c.Text(d.Name), TypeId.None);
                    if (d is ClassDecl cd) ClassMetamethods(cd);
                    return true;
                case AssignStat a:
                    Assignment(a);
                    return false;
                case NameExpr _:
                case FieldExpr _:
                case IndexExpr _:
                    return !Removed((Expr)node);
                case TableField f:
                    if (f.Kind == TableFieldKind.Named) Metamethod(_c.Text(f.Name!), f.Name!.Span);
                    else if (f.Kind == TableFieldKind.Keyed && _c.TryString(f.Key!, out string key)) Metamethod(key, f.Key!.Span);
                    return true;
                case CallExpr call:
                    Call(call);
                    return true;
                case BinaryExpr bin:
                    if (_o.GenericLints) SelfComparison(bin);
                    return true;
                default:
                    return true;
            }
        }

        private string PathText(FunctionStat f)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < f.Path.Count; i++)
            {
                if (i > 0) sb.Append('.');
                sb.Append(_c.Text(f.Path[i]));
            }
            if (f.Method != null) sb.Append(':').Append(_c.Text(f.Method));
            return sb.ToString();
        }

        // ------------------------------------------------------------------ attributes

        private void Attributes(IReadOnlyList<AttributeNode> attributes, Stat target, string name, TypeId type)
        {
            foreach (AttributeNode a in attributes)
            {
                string attr = _c.Text(a.Name);
                switch (attr)
                {
                    case "flags":
                        if (!(target is EnumDecl)) NotHere(a, attr, "an enum");
                        continue;
                    case "final":
                        if (!(target is ClassDecl)) NotHere(a, attr, "a class");
                        continue;
                    case "intrinsic":
                        NotHere(a, attr, "a library function of a declaration file");
                        continue;
                    case "deprecated":
                    case "inline":
                        continue; // reserved (plan §4.15): accepted, no effect yet
                }
                IAttributeHandler? handler = null;
                foreach (IAttributeHandler h in _o.Attributes)
                    if (h.Name == attr) { handler = h; break; }
                if (handler == null)
                {
                    _c.Report(3015, Severity.Warning, a.Name.Span, "Unknown attribute '@" + attr + "'.");
                    continue;
                }
                handler.Check(new AttributeContext(_c, a, target, name, type));
            }
        }

        private void NotHere(AttributeNode a, string name, string what) =>
            _c.Report(3016, Severity.Error, a.Name.Span, "Attribute '@" + name + "' only applies to " + what + ".");

        // ------------------------------------------------------------------ sandbox: removed globals

        /// <summary>LN5004 when <paramref name="e"/> reads a removed name; true to skip its parts.</summary>
        private bool Removed(Expr e)
        {
            if (_o.RemovedGlobals.Count == 0) return false;
            string? path = _c.GlobalPath(e);
            if (path == null || !_o.RemovedGlobals.Contains(path)) return false;
            _c.Report(5004, Severity.Error, e.Span, "'" + path + "' is not available here (the host removes it).");
            return true;
        }

        private void Assignment(AssignStat a)
        {
            foreach (Expr t in a.Targets)
            {
                switch (t)
                {
                    case NameExpr _:
                        break; // writing a removed name defines it
                    case FieldExpr f:
                        Metamethod(_c.Text(f.Name), f.Name.Span);
                        Walk(f.Target);
                        break;
                    case IndexExpr x:
                        if (_c.TryString(x.Key, out string key)) Metamethod(key, x.Key.Span);
                        Walk(x.Target);
                        Walk(x.Key);
                        break;
                    default:
                        Walk(t);
                        break;
                }
            }
            foreach (Expr v in a.Values) Walk(v);
        }

        // ------------------------------------------------------------------ sandbox: metamethods

        private void Metamethod(string name, Text.TextSpan span)
        {
            if (_o.ForbiddenMetamethods.Count > 0 && _o.ForbiddenMetamethods.Contains(name))
                _c.Report(4008, Severity.Error, span, "Metamethod '" + name + "' is not allowed (host rule).");
        }

        private void ClassMetamethods(ClassDecl c)
        {
            foreach (MemberNode m in c.Members) // methods, and static fields (they live in the class table, the instances' metatable)
                if (m.Name != null && (m.Kind == MemberKind.Method || (m.Kind == MemberKind.Field && (m.Modifiers & Modifiers.Static) != 0)))
                    Metamethod(_c.Text(m.Name), m.Name.Span);
        }

        private void Call(CallExpr call)
        {
            if (call.Method != null) return;
            string? callee = _c.GlobalPath(call.Callee);
            if (callee == "rawset" && call.Arguments.Count >= 2 && _c.TryString(call.Arguments[1], out string key))
                Metamethod(key, call.Arguments[1].Span);
            if (callee == "require" && call.Arguments.Count == 1 && _o.RemovedGlobals.Count > 0 && _c.TryString(call.Arguments[0], out string lib) &&
                _o.RemovedGlobals.Contains(lib))
                _c.Report(5004, Severity.Error, call.Span, "'" + lib + "' is not available here (the host removes it).");
            if (_o.GenericLints && callee == "pairs" && call.Arguments.Count == 1)
            {
                TypeKind k = _c.KindOf(_c.TypeOf(call.Arguments[0]));
                if (k == TypeKind.Array || k == TypeKind.Tuple)
                    _c.Report(5001, Severity.Warning, call.Span, "'pairs' over an array type: use 'ipairs'.");
            }
        }

        // ------------------------------------------------------------------ generic lints

        private void SelfComparison(BinaryExpr b)
        {
            switch (b.Op)
            {
                case TokenKind.EqualEqual:
                case TokenKind.TildeEqual:
                case TokenKind.Less:
                case TokenKind.LessEqual:
                case TokenKind.Greater:
                case TokenKind.GreaterEqual:
                    break;
                default:
                    return;
            }
            if (!Same(b.Left, b.Right)) return;
            TypeKind k = _c.KindOf(_c.TypeOf(b.Left));
            // 'x ~= x' is the NaN test: only a value whose type is known and is not a float can be reported
            if (k == TypeKind.Any || k == TypeKind.Unknown || k == TypeKind.Error || k == TypeKind.Float || k == TypeKind.Number ||
                k == TypeKind.FloatLiteral || k == TypeKind.Union || k == TypeKind.TypeParam)
                return;
            _c.Report(5002, Severity.Warning, b.Span, "Comparison of a value with itself.");
        }

        /// <summary>The same variable or field path on both sides (evaluating them has no effect).</summary>
        private bool Same(Expr a, Expr b)
        {
            while (a is ParenExpr pa) a = pa.Inner;
            while (b is ParenExpr pb) b = pb.Inner;
            switch (a)
            {
                case NameExpr na when b is NameExpr nb:
                    Symbol? sa = _c.SymbolOf(na.Name), sb = _c.SymbolOf(nb.Name);
                    return sa != null && sa == sb;
                case FieldExpr fa when b is FieldExpr fb:
                    return _c.Text(fa.Name) == _c.Text(fb.Name) && Same(fa.Target, fb.Target);
                default:
                    return false;
            }
        }

        private void Unreachable(Block b)
        {
            for (int i = 0; i < b.Statements.Count; i++)
            {
                if (!Terminates(b.Statements[i])) continue;
                for (int j = i + 1; j < b.Statements.Count; j++)
                {
                    Stat next = b.Statements[j];
                    if (next is LabelStat) return; // 'goto' may reach it
                    if (next is EmptyStat) continue;
                    _c.Report(5003, Severity.Warning, next.Span, "Unreachable code.");
                    return;
                }
                if (b.Return != null) _c.Report(5003, Severity.Warning, b.Return.Span, "Unreachable code.");
                return;
            }
        }

        private bool Terminates(Stat s)
        {
            switch (s)
            {
                case BreakStat _:
                case GotoStat _:
                    return true;
                case CallStat c:
                    return c.Call is CallExpr call && call.Method == null && _c.GlobalPath(call.Callee) == "error";
                case DoStat d:
                    return Terminates(d.Body);
                case IfStat i:
                    if (i.Else == null || !Terminates(i.Else)) return false;
                    foreach (IfClause c in i.Clauses)
                        if (!Terminates(c.Body)) return false;
                    return true;
                default:
                    return false;
            }
        }

        private bool Terminates(Block b)
        {
            if (b.Return != null) return true;
            for (int i = 0; i < b.Statements.Count; i++)
            {
                if (Terminates(b.Statements[i])) return !HasLabelAfter(b, i);
            }
            return false;
        }

        private static bool HasLabelAfter(Block b, int i)
        {
            for (int j = i + 1; j < b.Statements.Count; j++)
                if (b.Statements[j] is LabelStat) return true;
            return false;
        }
    }
}
