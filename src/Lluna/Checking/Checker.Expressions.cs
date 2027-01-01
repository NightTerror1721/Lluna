#nullable enable

using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    public sealed partial class Checker
    {
        // ------------------------------------------------------------------ expression lists and packs

        /// <summary>A single value (the first of a multi-value expression).</summary>
        private TypeId Expr(Expr e) => Expr(e, TypeId.None);

        private TypeId Expr(Expr e, TypeId expected)
        {
            if (e is CallExpr || (e is LiteralExpr l && l.Kind == LiteralKind.Vararg))
            {
                TypePack p = Pack(e, expected);
                if (e is CallExpr call && IsVoid(p)) return VoidUsed(call);
                return At(p, 0);
            }
            TypeId t = Single(e, expected);
            if (_exprTypes != null) _exprTypes[e] = t;
            if (_seen != null) _seen[e] = t;
            return t;
        }

        private TypePack Pack(Expr e, TypeId expected)
        {
            switch (e)
            {
                case CallExpr c:
                {
                    TypePack p = Call(c, expected);
                    if (_exprTypes != null) _exprTypes[e] = At(p, 0);
                    return p;
                }
                case LiteralExpr l when l.Kind == LiteralKind.Vararg:
                    return new TypePack(System.Array.Empty<TypeId>(), _fn.Vararg);
                default:
                    return new TypePack(new[] { Single(e, expected) }, TypeId.None);
            }
        }

        /// <summary>
        /// Values of an expression list (all but the last truncated to one value), with expected types per slot. A call
        /// to a <c>void</c> function last in the list is an error (LN2019) unless <paramref name="forward"/> (a <c>return</c>).
        /// </summary>
        private TypePack List(IReadOnlyList<Expr> exprs, IReadOnlyList<TypeId>? expected, TypeId expectedTail, bool forward = false)
        {
            if (exprs.Count == 0) return TypePack.Empty;
            var types = new List<TypeId>(exprs.Count);
            for (int i = 0; i < exprs.Count - 1; i++)
                types.Add(Expr(exprs[i], ExpectedAt(expected, expectedTail, i)));
            TypePack last = Pack(exprs[exprs.Count - 1], ExpectedAt(expected, expectedTail, exprs.Count - 1));
            if (!forward && exprs[exprs.Count - 1] is CallExpr lastCall && IsVoid(last))
            {
                types.Add(VoidUsed(lastCall));
                return new TypePack(types.ToArray(), TypeId.None);
            }
            if (exprs.Count == 1) return last; // keeps linked results whole
            types.AddRange(last.Types);
            return new TypePack(types.ToArray(), last.Tail);
        }

        private static bool IsVoid(TypePack p) => p.Count == 0 && !p.HasTail;

        /// <summary>The values of a multi-value expression whose values are used (an argument, a constructor item): a <c>void</c> call is LN2019.</summary>
        private TypePack ValuesOf(Expr e, TypeId expected)
        {
            TypePack p = Pack(e, expected);
            return e is CallExpr call && IsVoid(p) ? new TypePack(new[] { VoidUsed(call) }, TypeId.None) : p;
        }

        /// <summary>LN2019: the value of a call to a function that returns nothing (plan §12.1).</summary>
        private TypeId VoidUsed(CallExpr call)
        {
            string callee = _src.ToString(call.Callee.Span) + (call.Method != null ? ":" + Text(call.Method) : "");
            if (callee.Length > 40) callee = callee.Substring(0, 37) + "...";
            Error(2019, call.Span, "'" + callee + "' returns nothing (void): its value cannot be used.");
            return _t.Error;
        }

        private static TypeId ExpectedAt(IReadOnlyList<TypeId>? expected, TypeId tail, int i) =>
            expected != null && i < expected.Count ? expected[i] : tail;

        /// <summary>Value i of a pack; values of a variadic tail are its type (like array elements without --!strictIndex).</summary>
        private TypeId At(TypePack pack, int i) =>
            i < pack.Count ? pack.Types[i] : pack.HasTail ? (_strictIndex ? _t.Optional(pack.Tail) : pack.Tail) : _t.Nil;

        // ------------------------------------------------------------------ single expressions

        private TypeId Single(Expr e, TypeId expected)
        {
            switch (e)
            {
                case LiteralExpr l:
                    return Literal(l);
                case NameExpr n:
                    return Name(n.Name);
                case FieldExpr f:
                {
                    TypeId target = LinkTarget(f.Target, f.Optional, out bool shorts);
                    return ChainResult(f, FieldValue(f, target), shorts);
                }
                case IndexExpr x:
                {
                    TypeId target = LinkTarget(x.Target, x.Optional, out bool shorts);
                    return ChainResult(x, Index(target, x.Key, x.Span, x.Target), shorts);
                }
                case TemplateExpr te:
                    return Template(te);
                case FunctionExpr f:
                    return Function(f.Body, expected, TypeId.None, f.Span);
                case TableExpr t:
                    return Table(t, expected);
                case BinaryExpr b:
                    return Binary(b, expected);
                case UnaryExpr u:
                    return Unary(u);
                case ParenExpr p:
                    return Expr(p.Inner, expected);
                case CastExpr c:
                {
                    TypeId from = Expr(c.Operand);
                    TypeId to = _resolver.Resolve(c.Type);
                    if (!_rel.IsCastable(from, to))
                        Warning(2302, c.Span, "Cast from '" + Show(from) + "' to '" + Show(to) + "' is never valid at run time.");
                    else if (_t.IsAnyLike(from) || !_rel.SurelyAssignable(from, to)) CastTests(c, from, to); // checked mode tests it (also integer as Skill)
                    return to;
                }
                case IsExpr i:
                    return Is(i);
                case NonNilExpr nn:
                {
                    TypeId v = Expr(nn.Operand);
                    if (_t.KindOf(_t.Resolve(v)) == TypeKind.TypeParam) return _t.ApplyOperator("NonNil", new[] { v }, out _, out _); // NonNil<T>
                    if (!_t.IsAnyLike(v) && _t.KindOf(_t.Resolve(v)) != TypeKind.Unknown && !_t.ContainsNil(v))
                        Warning(2203, nn.Span, "Non-nil assertion on a value that is never nil.");
                    return _t.RemoveNil(v);
                }
                default:
                    return _t.Error;
            }
        }

        private TypeId Literal(LiteralExpr l)
        {
            switch (l.Kind)
            {
                case LiteralKind.Nil: return _t.Nil;
                case LiteralKind.True: return _t.True;
                case LiteralKind.False: return _t.False;
                case LiteralKind.String: return _t.StringLiteral(Literals.DecodeString(_src.Slice(l.Span)));
                case LiteralKind.Number:
                    if (!Literals.TryParseNumber(_src.Slice(l.Span), out bool isInt, out long iv, out double fv)) return _t.Error;
                    return isInt ? _t.IntLiteral(iv) : _t.FloatLiteral(fv);
                default:
                    return _fn.Vararg;
            }
        }

        private TypeId Name(NameNode name)
        {
            if (SuperType(name) is TypeId super) return super;
            if (!_bind.References.TryGetValue(name, out Reference r)) return _t.Error; // the binder reported it
            Symbol s = r.Symbol;
            Deprecation(name, s);
            if (s.Kind == SymbolKind.FreeGlobal)
            {
                if (_flow.TryGet(s, out TypeId narrowed)) return narrowed;
                return GlobalType(name, report: true);
            }
            return Current(s, name.Span);
        }

        // ------------------------------------------------------------------ members and indexing

        private bool ReportNil(TypeId t, TextSpan span)
        {
            if (!_t.ContainsNil(t)) return false;
            if (_strict) Error(2201, span, "Value may be nil: '" + _src.ToString(span) + "' has type '" + Show(t) + "'.");
            return true;
        }

        /// <summary>
        /// Type of <c>value.name</c> (read); <paramref name="selfAs"/> is what <c>self</c> in the member means when it is
        /// not the value (<c>super:m()</c> and <c>super.m</c>: the current class).
        /// </summary>
        private TypeId Member(TypeId target, string name, TextSpan nameSpan, TextSpan targetSpan = default, TypeId? selfAs = null)
        {
            if (targetSpan.Length == 0) targetSpan = nameSpan;
            if (_classByNode.Count > 0) CheckAccess(target, name, nameSpan, read: true);
            var results = new List<TypeId>();
            bool missing = false;
            IReadOnlyList<TypeId> operands = _t.Operands(target);
            TypeId receiver = selfAs ?? Receiver(target, operands);
            foreach (TypeId m in operands)
            {
                TypeId r = MemberOf(m, name, nameSpan, out bool found, receiver);
                if (!found)
                {
                    if (_t.KindOf(m) == TypeKind.Nil)
                    {
                        if (operands.Count > 1)
                        {
                            if (_strict) Error(2201, nameSpan, "Value may be nil: cannot read '" + name + "' of type '" + Show(target) + "'.");
                            continue;
                        }
                    }
                    missing = true;
                    continue;
                }
                results.Add(r);
            }
            if (missing)
            {
                Error(2005, nameSpan, "Property '" + name + "' does not exist on type '" + Show(target) + "'.");
                return _t.Error;
            }
            return results.Count == 0 ? _t.Error : _t.Union(results);
        }

        /// <summary>
        /// A member's type read through <paramref name="receiver"/>: <c>self</c> in it is the receiver (plan §12.1), the
        /// class's instance type when read on the class value (<c>Pool.add</c>).
        /// </summary>
        private TypeId SelfIn(TypeId member, TypeId receiver)
        {
            if (!_t.SelfUsed || !_t.MentionsSelf(member)) return member;
            if (_classByValue.TryGetValue(_t.Resolve(receiver).Index, out ClassInfo? ci)) receiver = ci.Instance;
            return _t.SubstituteSelf(member, receiver);
        }

        /// <summary>The receiver of a member read whose operands are the behaviour of a class instance or type parameter (itself).</summary>
        private TypeId Receiver(TypeId target, IReadOnlyList<TypeId> operands)
        {
            if (!_t.SelfUsed || operands.Count != 1) return TypeId.None;
            TypeId r = _t.Resolve(target);
            TypeKind k = _t.KindOf(r);
            return k == TypeKind.Distinct || k == TypeKind.TypeParam ? r : TypeId.None;
        }

        private TypeId MemberOf(TypeId m, string name, TextSpan span, out bool found, TypeId? receiver = null)
        {
            found = true;
            TypeInfo info = _t.Info(m);
            switch (info.Kind)
            {
                case TypeKind.Any: case TypeKind.Error: case TypeKind.Table: case TypeKind.Never: case TypeKind.Userdata:
                    return info.Kind == TypeKind.Never ? _t.Never : info.Kind == TypeKind.Error ? _t.Error : _t.Any;
                case TypeKind.Unknown:
                    Error(2303, span, "'unknown' must be narrowed before use.");
                    return _t.Error;
                case TypeKind.Shape:
                {
                    int i = Relations.FindField(info.Fields, name);
                    if (i >= 0) return SelfIn(info.Fields[i].Optional ? _t.Optional(info.Fields[i].Type) : info.Fields[i].Type, receiver is TypeId rv && !rv.IsNone ? rv : m);
                    if (!info.Key.IsNone && _rel.IsAssignable(_t.StringLiteral(name), info.Key)) return _t.Optional(info.Value);
                    found = false;
                    return _t.Error;
                }
                case TypeKind.Map:
                    if (_rel.IsAssignable(_t.StringLiteral(name), info.Key)) return _t.Optional(info.Element);
                    found = false;
                    return _t.Error;
                case TypeKind.String: case TypeKind.StringLiteral:
                {
                    // strings index the string library (their metatable's __index)
                    if (_env.Globals.TryGetValue("string", out TypeId lib)) return MemberOf(lib, name, span, out found);
                    return _t.Any;
                }
                case TypeKind.Intersection:
                    foreach (TypeId part in info.Members)
                    {
                        TypeId r = MemberOf(part, name, span, out found);
                        if (found) return r;
                    }
                    found = false;
                    return _t.Error;
                case TypeKind.Union:
                    found = true;
                    return Member(m, name, span);
                default:
                    found = false;
                    return _t.Error;
            }
        }

        /// <summary>Inside a generic: <c>t[k]</c> with <c>k: K</c> and <c>K: keyof T</c> is <c>T[K]</c> (plan §12.2).</summary>
        private bool IsKeyOf(TypeId key, TypeId target)
        {
            TypeId k = _t.Resolve(key), t = _t.Resolve(target);
            if (_t.KindOf(t) != TypeKind.TypeParam) return false;
            if (_t.KindOf(k) == TypeKind.Deferred) return _t[k].Text == "keyof" && _t[k].Members.Length == 1 && _t.Resolve(_t[k].Members[0]) == t; // k: keyof T
            if (_t.KindOf(k) != TypeKind.TypeParam) return false;
            TypeId constraint = _t[k].Element;
            if (constraint.IsNone) return false;
            TypeInfo c = _t[_t.Resolve(constraint)];
            return c.Kind == TypeKind.Deferred && c.Text == "keyof" && c.Members.Length == 1 && _t.Resolve(c.Members[0]) == t;
        }

        /// <summary>Type of <c>value[key]</c> (read).</summary>
        private TypeId Index(TypeId target, Expr keyExpr, TextSpan span, Expr? targetExpr = null)
        {
            TypeId key = Expr(keyExpr);
            if (targetExpr != null && AnyDeprecated && _t[key].Kind == TypeKind.StringLiteral)
                Deprecation(targetExpr, target, _t[key].Text!, keyExpr.Span); // c["p"] as c.p
            if (IsKeyOf(key, target)) return _t.ApplyOperator("index", new[] { target, key }, out _, out _);
            var results = new List<TypeId>();
            IReadOnlyList<TypeId> members = _t.Operands(target);
            foreach (TypeId m in members)
            {
                TypeInfo info = _t.Info(m);
                TypeInfo k = _t.Info(key);
                switch (info.Kind)
                {
                    case TypeKind.Nil:
                        if (_strict) Error(2201, span, "Value may be nil: cannot index '" + Show(target) + "'.");
                        continue;
                    case TypeKind.Any: case TypeKind.Error: case TypeKind.Table: case TypeKind.String: case TypeKind.StringLiteral:
                        results.Add(info.Kind == TypeKind.Error ? _t.Error : _t.Any);
                        continue;
                    case TypeKind.Never:
                        results.Add(_t.Never);
                        continue;
                    case TypeKind.Unknown:
                        Error(2303, span, "'unknown' must be narrowed before use.");
                        results.Add(_t.Error);
                        continue;
                    case TypeKind.Array:
                        if (!_rel.IsAssignable(key, _t.Number)) break;
                        results.Add(_strictIndex ? _t.Optional(info.Element) : info.Element);
                        continue;
                    case TypeKind.Tuple:
                        if (!_rel.IsAssignable(key, _t.Number)) break;
                        if (k.Kind == TypeKind.IntLiteral)
                        {
                            if (k.Int >= 1 && k.Int <= info.Members.Length) results.Add(info.Members[k.Int - 1]);
                            else results.Add(_t.Nil);
                        }
                        else
                        {
                            results.Add(_t.Optional(_t.Union(info.Members)));
                        }
                        continue;
                    case TypeKind.Map:
                        if (!_rel.IsAssignable(key, info.Key)) break;
                        results.Add(_t.Optional(info.Element));
                        continue;
                    case TypeKind.Shape:
                        if (k.Kind == TypeKind.StringLiteral)
                        {
                            TypeId r = MemberOf(m, k.Text!, keyExpr.Span, out bool found, Receiver(target, members));
                            if (found)
                            {
                                results.Add(r);
                                continue;
                            }
                        }
                        if (!info.Key.IsNone && _rel.IsAssignable(key, info.Key))
                        {
                            results.Add(_t.IsAnyLike(info.Value) ? info.Value : _t.Optional(info.Value));
                            continue;
                        }
                        if (_t.IsAnyLike(key)) { results.Add(_t.Any); continue; }
                        break;
                    case TypeKind.Intersection:
                        results.Add(_t.Any);
                        continue;
                }
                if (_t.IsAnyLike(key)) { results.Add(_t.Any); continue; }
                Error(2014, keyExpr.Span, "Value of type '" + Show(target) + "' cannot be indexed with '" + Show(key) + "'" + IndexHint(m) + ".");
                return _t.Error;
            }
            return results.Count == 0 ? _t.Error : _t.Union(results);
        }

        private string IndexHint(TypeId m)
        {
            TypeInfo info = _t.Info(m);
            return info.Kind == TypeKind.Shape && info.Fields.Length == 0 && info.Key.IsNone
                ? " (annotate the table, e.g. 'local t: integer[] = {}' or '{[string]: T}')"
                : "";
        }

        /// <summary>The type a value assigned to <c>target</c> must have; reports read-only and missing members.</summary>
        private TypeId Slot(Expr target)
        {
            switch (target)
            {
                case NameExpr n:
                {
                    if (!_bind.References.TryGetValue(n.Name, out Reference r)) return _t.Error;
                    if (r.Symbol.Kind == SymbolKind.FreeGlobal) return GlobalType(n.Name, report: true);
                    return DeclaredType(r.Symbol);
                }
                case FieldExpr f:
                {
                    TypeId container = Expr(f.Target);
                    Deprecation(f.Target, container, Text(f.Name), f.Name.Span);
                    TypeId slot = MemberSlot(container, Text(f.Name), f.Name.Span, f.Target);
                    if (_exprTypes != null) _exprTypes[f] = slot;
                    return slot;
                }
                case IndexExpr x:
                {
                    TypeId container = Expr(x.Target);
                    TypeId key = Expr(x.Key);
                    if (IsKeyOf(key, container)) return _t.ApplyOperator("index", new[] { container, key }, out _, out _);
                    TypeInfo k = _t.Info(key);
                    var slots = new List<TypeId>();
                    foreach (TypeId m in _t.Operands(container))
                    {
                        TypeInfo info = _t.Info(m);
                        switch (info.Kind)
                        {
                            case TypeKind.Nil:
                                if (_strict) Error(2201, x.Span, "Value may be nil: cannot index '" + Show(container) + "'.");
                                continue;
                            case TypeKind.Array:
                                if (info.Readonly) Error(2006, x.Span, "Elements of '" + Show(m) + "' are read-only.");
                                if (!_rel.IsAssignable(key, _t.Number)) break;
                                slots.Add(info.Element);
                                continue;
                            case TypeKind.Tuple:
                                if (info.Readonly) Error(2006, x.Span, "Elements of '" + Show(m) + "' are read-only.");
                                if (k.Kind == TypeKind.IntLiteral && k.Int >= 1 && k.Int <= info.Members.Length) slots.Add(info.Members[k.Int - 1]);
                                else slots.Add(_t.Union(info.Members));
                                continue;
                            case TypeKind.Map:
                                if (info.Readonly) Error(2006, x.Span, "Entries of '" + Show(m) + "' are read-only.");
                                if (!_rel.IsAssignable(key, info.Key)) break;
                                slots.Add(_t.Optional(info.Element)); // assigning nil removes the key
                                continue;
                            case TypeKind.Shape:
                                if (k.Kind == TypeKind.StringLiteral)
                                {
                                    slots.Add(MemberSlot(m, k.Text!, x.Key.Span, x.Target));
                                    continue;
                                }
                                if (!info.Key.IsNone && _rel.IsAssignable(key, info.Key)) { slots.Add(_t.Optional(info.Value)); continue; } // entries may be removed
                                if (_t.IsAnyLike(key)) { slots.Add(_t.Any); continue; }
                                break;
                            default:
                                slots.Add(info.Kind == TypeKind.Error ? _t.Error : _t.Any);
                                continue;
                        }
                        Error(2014, x.Key.Span, "Value of type '" + Show(container) + "' cannot be indexed with '" + Show(key) + "'" + IndexHint(m) + ".");
                        return _t.Error;
                    }
                    return slots.Count == 0 ? _t.Error : _t.Intersection(slots);
                }
                default:
                    return Expr(target);
            }
        }

        private TypeId MemberSlot(TypeId container, string name, TextSpan span, Expr targetExpr)
        {
            var slots = new List<TypeId>();
            bool constructing = false;
            if (_classByNode.Count > 0)
            {
                CheckAccess(container, name, span, read: false);
                constructing = WritesReadonlyInConstructor(container, name, targetExpr);
            }
            IReadOnlyList<TypeId> containers = _t.Operands(container);
            TypeId receiver = Receiver(container, containers);
            foreach (TypeId m in containers)
            {
                TypeInfo info = _t.Info(m);
                switch (info.Kind)
                {
                    case TypeKind.Nil:
                        if (_strict) Error(2201, span, "Value may be nil: cannot set '" + name + "' on '" + Show(container) + "'.");
                        continue;
                    case TypeKind.Shape:
                    {
                        int i = Relations.FindField(info.Fields, name);
                        if (i >= 0)
                        {
                            if (info.Fields[i].Readonly && !constructing) Error(2006, span, "Property '" + name + "' is read-only.");
                            slots.Add(SelfIn(info.Fields[i].Optional ? _t.Optional(info.Fields[i].Type) : info.Fields[i].Type, receiver.IsNone ? m : receiver));
                            continue;
                        }
                        if (!info.Key.IsNone && _rel.IsAssignable(_t.StringLiteral(name), info.Key)) { slots.Add(_t.Optional(info.Value)); continue; }
                        if (TryExpand(targetExpr, name, out TypeId expanded)) { slots.Add(expanded); continue; }
                        Error(2005, span, "Property '" + name + "' does not exist on type '" + Show(container) + "'.");
                        return _t.Error;
                    }
                    case TypeKind.Map:
                        if (info.Readonly) Error(2006, span, "Entries of '" + Show(m) + "' are read-only.");
                        if (_rel.IsAssignable(_t.StringLiteral(name), info.Key)) { slots.Add(_t.Optional(info.Element)); continue; }
                        Error(2005, span, "Property '" + name + "' does not exist on type '" + Show(container) + "'.");
                        return _t.Error;
                    case TypeKind.Any: case TypeKind.Table: case TypeKind.Error: case TypeKind.Userdata: case TypeKind.Never:
                        slots.Add(info.Kind == TypeKind.Error ? _t.Error : _t.Any); // like reads: userdata members are 'any'
                        continue;
                    case TypeKind.Unknown:
                        Error(2303, span, "'unknown' must be narrowed before use.");
                        return _t.Error;
                    case TypeKind.Intersection:
                    {
                        TypeId r = MemberOf(m, name, span, out bool found);
                        if (found) { slots.Add(r); continue; }
                        Error(2005, span, "Property '" + name + "' does not exist on type '" + Show(container) + "'.");
                        return _t.Error;
                    }
                    default:
                        Error(2005, span, "Property '" + name + "' does not exist on type '" + Show(container) + "'.");
                        return _t.Error;
                }
            }
            return slots.Count == 0 ? _t.Error : _t.Intersection(slots);
        }

        /// <summary>
        /// Lua modules grow a local table after creating it (<c>local M = {}</c> then <c>function M.f() end</c>): a local
        /// whose type was inferred from a table constructor accepts new fields in the function that declares it.
        /// </summary>
        private bool TryExpand(Expr targetExpr, string name, out TypeId fieldType)
        {
            fieldType = _t.Any;
            if (!(targetExpr is NameExpr n) || !_bind.References.TryGetValue(n.Name, out Reference r) || !_expando.Contains(r.Symbol))
                return false;
            AddField(r.Symbol, name, _t.Any);
            return true;
        }

        private void AddField(Symbol s, string name, TypeId type)
        {
            TypeInfo info = _t.Info(DeclaredType(s));
            if (info.Kind != TypeKind.Shape) return;
            var fields = new List<ShapeField>(info.Fields);
            int i = Relations.FindField(info.Fields, name);
            if (i >= 0) fields[i] = new ShapeField(name, type, false, false);
            else fields.Add(new ShapeField(name, type, false, false));
            TypeId before = DeclaredType(s), after = _t.Shape(fields.ToArray(), info.Key, info.Value);
            if (_origins != null)
                foreach (ShapeField f in fields)
                {
                    if (_fieldNames.TryGetValue((s, f.Name), out NameNode? at)) _origins.Member(after, f.Name, _src, at, "");
                    else if (_origins.FindMember(_t, before, f.Name) is DeclaredAt known) _origins.Member(after, f.Name, known);
                }
            _types[s] = after;
            _flow.Reset(s);
        }

        /// <summary>
        /// The inferred type of a table field from its first value. A field set to <c>nil</c> is a slot for later
        /// values: <c>unknown</c> (anything fits; reads must be narrowed or annotated).
        /// </summary>
        private TypeId FieldType(TypeId value) => _t.KindOf(_t.Resolve(value)) == TypeKind.Nil ? _t.Unknown : Widen(value);

        /// <summary>Sets the type of an expando field once its definition is checked (it was 'any' while pending).</summary>
        private void RefineField(Expr targetExpr, string name, TypeId type)
        {
            if (targetExpr is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r) && _expando.Contains(r.Symbol))
            {
                TypeInfo info = _t.Info(DeclaredType(r.Symbol));
                int i = Relations.FindField(info.Fields, name);
                if (info.Kind == TypeKind.Shape && i >= 0 && _t.IsAnyLike(info.Fields[i].Type)) AddField(r.Symbol, name, FieldType(type));
            }
        }

        // ------------------------------------------------------------------ operators

        private TypeId Binary(BinaryExpr b, TypeId expected)
        {
            switch (b.Op)
            {
                case TokenKind.And:
                {
                    TypeId left = Expr(b.Left);
                    Flow saved = _flow;
                    _flow = Narrow(b.Left, true, saved);
                    TypeId right = Expr(b.Right, expected);
                    _flow = saved;
                    return _t.Union(_t.FalsyPart(left), right);
                }
                case TokenKind.Or:
                {
                    TypeId left = Expr(b.Left, expected);
                    Flow saved = _flow;
                    _flow = Narrow(b.Left, false, saved);
                    TypeId right = Expr(b.Right, expected);
                    _flow = saved;
                    return _t.Union(_t.RemoveNil(left, falsy: true), right);
                }
                case TokenKind.QuestionQuestion:
                    return Coalesce(b, expected);
            }
            return Operator(b, Expr(b.Left), Expr(b.Right));
        }

        /// <summary>The result of a binary operator other than <c>and</c>/<c>or</c> on operands of types <paramref name="l"/> and <paramref name="r"/>.</summary>
        private TypeId Operator(BinaryExpr b, TypeId l, TypeId r)
        {
            if (!_strict)
            {
                l = _t.RemoveNil(l);
                r = _t.RemoveNil(r);
            }
            // 'table' may carry metamethods (__add, __concat, __lt...): operators on it are unchecked
            bool anyLike = _t.IsAnyLike(l) || _t.IsAnyLike(r) || _t.KindOf(_t.Resolve(l)) == TypeKind.Table || _t.KindOf(_t.Resolve(r)) == TypeKind.Table;
            if (!anyLike && EnumOperator(b, l, r) is TypeId enumResult) return enumResult;
            if (!anyLike && ClassOperator(b, l, r) is TypeId classResult) return classResult;
            switch (b.Op)
            {
                case TokenKind.Plus: case TokenKind.Minus: case TokenKind.Star: case TokenKind.Percent: case TokenKind.SlashSlash:
                    if (anyLike) return _t.Any;
                    if (!IsNumeric(l) || !IsNumeric(r)) return OperatorError(b, l, r);
                    if (UnitResult(b.Op, l, r) is TypeId unit) return unit;
                    TypeKind lk = NumericKind(l), rk = NumericKind(r);
                    if (lk == TypeKind.Integer && rk == TypeKind.Integer) return _t.Integer;
                    if (lk == TypeKind.Float || rk == TypeKind.Float) return _t.Float;
                    return _t.Number;
                case TokenKind.Slash: case TokenKind.Caret:
                    if (anyLike) return _t.Any;
                    if (!IsNumeric(l) || !IsNumeric(r)) return OperatorError(b, l, r);
                    return _t.Float;
                case TokenKind.Ampersand: case TokenKind.Pipe: case TokenKind.Tilde: case TokenKind.LessLess: case TokenKind.GreaterGreater:
                    if (anyLike) return _t.Any;
                    if (!IsNumeric(l) || !IsNumeric(r)) return OperatorError(b, l, r);
                    return _t.Integer;
                case TokenKind.DotDot:
                    if (anyLike) return _t.Any;
                    if (!IsConcatenable(l) || !IsConcatenable(r)) return OperatorError(b, l, r);
                    return _t.String;
                case TokenKind.EqualEqual: case TokenKind.TildeEqual:
                    return _t.Boolean;
                case TokenKind.Less: case TokenKind.LessEqual: case TokenKind.Greater: case TokenKind.GreaterEqual:
                    if (anyLike) return _t.Boolean;
                    if (!(IsNumeric(l) && IsNumeric(r)) && !(_rel.IsAssignable(l, _t.String) && _rel.IsAssignable(r, _t.String)))
                        OperatorError(b, l, r);
                    return _t.Boolean;
                default:
                    return _t.Error;
            }
        }

        /// <summary>
        /// Distinct numbers are units of measure: <c>D + D</c>, <c>D - D</c>, <c>D % D</c>, <c>D * n</c>, <c>n * D</c>,
        /// <c>D // n</c> and <c>D % n</c> give <c>D</c>; <c>D // D</c> gives the base. Null: no unit survives.
        /// </summary>
        private TypeId? UnitResult(TokenKind op, TypeId l, TypeId r)
        {
            bool lu = IsMeasure(l), ru = IsMeasure(r);
            if (!lu && !ru) return null;
            if (lu && ru) return _t.Resolve(l) == _t.Resolve(r) && op != TokenKind.Star && op != TokenKind.SlashSlash ? l : (TypeId?)null;
            if (lu) return (op == TokenKind.Star || op == TokenKind.SlashSlash || op == TokenKind.Percent) && KeepsUnit(l, r) ? l : (TypeId?)null;
            return op == TokenKind.Star && KeepsUnit(r, l) ? r : (TypeId?)null;
        }

        /// <summary>Whether a plain number keeps <paramref name="unit"/>: an integer unit only with integers (a float makes a float).</summary>
        private bool KeepsUnit(TypeId unit, TypeId other) =>
            !_rel.IsAssignable(_t.Behaviour(unit), _t.Integer) || _rel.IsAssignable(other, _t.Integer);

        private bool IsMeasure(TypeId t)
        {
            TypeInfo info = _t[_t.Resolve(t)];
            return info.Kind == TypeKind.Distinct && info.Int != TypeTable.ClassMarker && !info.Bool && IsNumeric(t);
        }

        /// <summary>
        /// Enums in arithmetic and bitwise operators: plain enums refuse them (LN4103); a <c>@flags</c> enum combined
        /// with <c>|</c>, <c>&amp;</c> or <c>~</c> with itself (or an integer) gives the enum back. Null: not an enum case.
        /// </summary>
        private TypeId? EnumOperator(BinaryExpr b, TypeId l, TypeId r)
        {
            bool arithmetic = b.Op == TokenKind.Plus || b.Op == TokenKind.Minus || b.Op == TokenKind.Star || b.Op == TokenKind.Slash ||
                              b.Op == TokenKind.SlashSlash || b.Op == TokenKind.Percent || b.Op == TokenKind.Caret;
            bool bitwise = b.Op == TokenKind.Ampersand || b.Op == TokenKind.Pipe || b.Op == TokenKind.Tilde ||
                           b.Op == TokenKind.LessLess || b.Op == TokenKind.GreaterGreater;
            if (!arithmetic && !bitwise) return null;
            int lk = _t.EnumKind(l, out string? ln), rk = _t.EnumKind(r, out string? rn);
            if (lk == 1 || rk == 1)
            {
                Error(4103, b.Span, "Operator '" + TokenKinds.Text(b.Op) + "' on enum '" + (lk == 1 ? ln : rn) + "' requires '@flags'.");
                return _t.Error;
            }
            if ((lk == 2 || rk == 2) && (b.Op == TokenKind.Ampersand || b.Op == TokenKind.Pipe || b.Op == TokenKind.Tilde))
            {
                TypeId flags = lk == 2 ? l : r, other = lk == 2 ? r : l;
                if (_rel.IsAssignable(other, flags) || _rel.IsAssignable(other, _t.Integer)) return flags;
            }
            return null;
        }

        private TypeId OperatorError(BinaryExpr b, TypeId l, TypeId r)
        {
            Error(2009, b.Span, "Operator '" + TokenKinds.Text(b.Op) + "' cannot be applied to '" + Show(l) + "' and '" + Show(r) + "'.");
            return _t.Error;
        }

        /// <summary>Numbers; under --!nonstrict also strings (Lua converts numeric strings in arithmetic).</summary>
        private bool IsNumeric(TypeId t) => _rel.IsAssignable(t, _strict ? _t.Number : _t.Union(_t.Number, _t.String));

        private bool IsConcatenable(TypeId t) => _rel.IsAssignable(t, _t.Union(_t.String, _t.Number));

        private TypeKind NumericKind(TypeId t)
        {
            if (_rel.IsAssignable(t, _t.Integer)) return TypeKind.Integer;
            if (_rel.IsAssignable(t, _t.Float)) return TypeKind.Float;
            return TypeKind.Number;
        }

        private TypeId Unary(UnaryExpr u)
        {
            TypeId t = Expr(u.Operand);
            if (!_strict && u.Op != TokenKind.Not) t = _t.RemoveNil(t);
            if (u.Op != TokenKind.Not && _t.KindOf(_t.Resolve(t)) == TypeKind.Table) return u.Op == TokenKind.Hash ? _t.Integer : _t.Any;
            if (u.Op != TokenKind.Not && ClassUnary(u, t) is TypeId classResult) return classResult;
            switch (u.Op)
            {
                case TokenKind.Not:
                    return _t.Boolean;
                case TokenKind.Minus:
                {
                    if (_t.IsAnyLike(t)) return _t.Any;
                    if (_t.EnumKind(t, out string? en) == 1)
                    {
                        Error(4103, u.Span, "Operator '-' on enum '" + en + "' requires '@flags'.");
                        return _t.Error;
                    }
                    if (IsMeasure(t)) return _t.Resolve(t); // -Ticks is Ticks
                    TypeInfo info = _t.Info(t);
                    if (info.Kind == TypeKind.IntLiteral) return _t.IntLiteral(unchecked(-info.Int));
                    if (info.Kind == TypeKind.FloatLiteral) return _t.FloatLiteral(-info.Float);
                    if (!IsNumeric(t)) break;
                    TypeKind k = NumericKind(t);
                    return k == TypeKind.Integer ? _t.Integer : k == TypeKind.Float ? _t.Float : _t.Number;
                }
                case TokenKind.Tilde:
                    if (_t.EnumKind(t, out string? fn) is int ek && ek != 0)
                    {
                        if (ek == 2) return _t.Resolve(t);
                        Error(4103, u.Span, "Operator '~' on enum '" + fn + "' requires '@flags'.");
                        return _t.Error;
                    }
                    if (_t.IsAnyLike(t) || IsNumeric(t)) return _t.Integer;
                    break;
                case TokenKind.Hash:
                {
                    if (_t.IsAnyLike(t)) return _t.Integer;
                    bool ok = true;
                    foreach (TypeId m in _t.MembersOf(t))
                    {
                        TypeKind k = _t.Info(m).Kind;
                        if (!(k == TypeKind.String || k == TypeKind.StringLiteral || k == TypeKind.Table || k == TypeKind.Array ||
                              k == TypeKind.Tuple || k == TypeKind.Map || k == TypeKind.Shape || k == TypeKind.Any || k == TypeKind.Error))
                            ok = false;
                    }
                    if (ok) return _t.Integer;
                    break;
                }
            }
            Error(2009, u.Span, "Operator '" + TokenKinds.Text(u.Op) + "' cannot be applied to '" + Show(t) + "'.");
            return _t.Error;
        }

        // ------------------------------------------------------------------ table constructors

        private TypeId Table(TableExpr t, TypeId expected)
        {
            TypeId target = expected.IsNone ? TypeId.None : PickTableTarget(t, expected);
            return target.IsNone ? InferTable(t) : TableAs(t, target);
        }

        private TypeId TableAs(TableExpr t, TypeId target)
        {
            TypeInfo info = _t.Info(target);
            if (_exprTypes != null) _tableTargets[t] = target;
            switch (info.Kind)
            {
                case TypeKind.Array: return TableAsArray(t, target, info);
                case TypeKind.Tuple: return TableAsTuple(t, target, info);
                case TypeKind.Map: return TableAsMap(t, target, info);
                case TypeKind.Shape: return TableAsShape(t, target, info);
                default: return InferTable(t);
            }
        }

        /// <summary>
        /// The member of the expected type a table constructor is checked against: the right kind (list or record),
        /// then the first one whose literal fields (discriminants) agree, then the first that checks without errors.
        /// </summary>
        private TypeId PickTableTarget(TableExpr t, TypeId expected)
        {
            bool positional = t.Fields.Count > 0;
            foreach (TableField f in t.Fields)
                if (f.Kind != TableFieldKind.Positional) positional = false;
            TypeId fallback = TypeId.None;
            List<TypeId>? candidates = null;
            foreach (TypeId member in _t.MembersOf(expected))
            {
                TypeId m = _t.MergedShape(member); // a literal for 'A & B' is checked against their fields together
                TypeKind k = _t.Info(m).Kind;
                bool list = k == TypeKind.Array || k == TypeKind.Tuple;
                bool record = k == TypeKind.Shape || k == TypeKind.Map;
                if (!list && !record) continue;
                if (fallback.IsNone) fallback = m;
                if (t.Fields.Count != 0 && list != positional) continue;
                if (k == TypeKind.Shape && !DiscriminantsAgree(t, _t.Info(m))) continue;
                (candidates ??= new List<TypeId>()).Add(m);
            }
            if (candidates == null) return fallback;
            if (candidates.Count == 1) return candidates[0];
            foreach (TypeId m in candidates)
            {
                TypeId target = m;
                if (Speculate(() => TableAs(t, target)) == 0) return m;
            }
            return candidates[0];
        }

        /// <summary>False when a named field with a literal value contradicts the shape's literal-typed field.</summary>
        private bool DiscriminantsAgree(TableExpr t, TypeInfo shape)
        {
            foreach (TableField f in t.Fields)
            {
                if (f.Kind != TableFieldKind.Named || !(f.Value is LiteralExpr)) continue;
                int i = Relations.FindField(shape.Fields, Text(f.Name!));
                if (i < 0) continue;
                TypeId declared = shape.Fields[i].Type;
                if (!IsLiteralType(declared)) continue;
                if (!_rel.IsAssignable(Single(f.Value, TypeId.None), declared)) return false;
            }
            return true;
        }

        private bool IsLiteralType(TypeId t)
        {
            foreach (TypeId m in _t.MembersOf(t))
            {
                TypeKind k = _t.KindOf(m);
                if (k != TypeKind.StringLiteral && k != TypeKind.BoolLiteral && k != TypeKind.IntLiteral && k != TypeKind.FloatLiteral &&
                    k != TypeKind.Nil)
                    return false;
            }
            return true;
        }

        private TypeId TableAsArray(TableExpr t, TypeId target, TypeInfo info)
        {
            for (int i = 0; i < t.Fields.Count; i++)
            {
                TableField f = t.Fields[i];
                if (f.Kind != TableFieldKind.Positional)
                {
                    TypeId key = f.Key != null ? Expr(f.Key) : _t.StringLiteral(Text(f.Name!));
                    if (f.Kind == TableFieldKind.Keyed && _rel.IsAssignable(key, _t.Integer))
                    {
                        CheckAssignable(Expr(f.Value, info.Element), info.Element, f.Value.Span); // { [1] = v }
                        continue;
                    }
                    Expr(f.Value);
                    Error(2007, f.Span, "Object literal may only specify known properties: '" + (f.Name != null ? Text(f.Name) : Show(key)) +
                        "' is not in type '" + Show(target) + "'.");
                    continue;
                }
                if (i == t.Fields.Count - 1 && IsMulti(f.Value))
                {
                    TypePack p = ValuesOf(f.Value, info.Element);
                    foreach (TypeId v in p.Types) CheckAssignable(v, info.Element, f.Value.Span);
                    if (p.HasTail) CheckAssignable(p.Tail, info.Element, f.Value.Span);
                    continue;
                }
                CheckAssignable(Expr(f.Value, info.Element), info.Element, f.Value.Span);
            }
            return target;
        }

        private static bool IsMulti(Expr e) => e is CallExpr || (e is LiteralExpr l && l.Kind == LiteralKind.Vararg);

        private TypeId TableAsTuple(TableExpr t, TypeId target, TypeInfo info)
        {
            int n = 0;
            foreach (TableField f in t.Fields)
            {
                if (f.Kind != TableFieldKind.Positional)
                {
                    Expr(f.Value);
                    Error(2007, f.Span, "Object literal may only specify known properties: '" + _src.ToString(f.Span) +
                        "' is not in type '" + Show(target) + "'.");
                    continue;
                }
                TypeId slot = n < info.Members.Length ? info.Members[n] : TypeId.None;
                TypeId v = Expr(f.Value, slot);
                if (!slot.IsNone) CheckAssignable(v, slot, f.Value.Span);
                n++;
            }
            if (n != info.Members.Length)
                Error(2001, t.Span, "Tuple literal has " + n + " values but type '" + Show(target) + "' needs " + info.Members.Length + ".");
            return target;
        }

        private TypeId TableAsMap(TableExpr t, TypeId target, TypeInfo info)
        {
            int n = 0;
            foreach (TableField f in t.Fields)
            {
                TypeId key;
                TextSpan keySpan;
                if (f.Kind == TableFieldKind.Keyed) { key = Expr(f.Key!, info.Key); keySpan = f.Key!.Span; }
                else if (f.Kind == TableFieldKind.Named) { key = _t.StringLiteral(Text(f.Name!)); keySpan = f.Name!.Span; }
                else { key = _t.IntLiteral(++n); keySpan = f.Value.Span; }
                CheckAssignable(key, info.Key, keySpan);
                CheckAssignable(Expr(f.Value, info.Element), info.Element, f.Value.Span);
            }
            return target;
        }

        private TypeId TableAsShape(TableExpr t, TypeId target, TypeInfo info)
        {
            var given = new HashSet<string>(System.StringComparer.Ordinal);
            int n = 0;
            foreach (TableField f in t.Fields)
            {
                string? name = null;
                TextSpan span = f.Span;
                if (f.Kind == TableFieldKind.Named) { name = Text(f.Name!); span = f.Name!.Span; }
                else if (f.Kind == TableFieldKind.Keyed && f.Key is LiteralExpr l && l.Kind == LiteralKind.String)
                {
                    name = Literals.DecodeString(_src.Slice(l.Span));
                    span = l.Span;
                }
                if (name != null)
                {
                    given.Add(name);
                    int i = Relations.FindField(info.Fields, name);
                    if (i >= 0)
                    {
                        TypeId ft = info.Fields[i].Optional ? _t.Optional(info.Fields[i].Type) : info.Fields[i].Type;
                        CheckAssignable(Expr(f.Value, ft), ft, f.Value.Span);
                    }
                    else if (!info.Key.IsNone && _rel.IsAssignable(_t.StringLiteral(name), info.Key))
                    {
                        CheckAssignable(Expr(f.Value, info.Value), info.Value, f.Value.Span);
                    }
                    else
                    {
                        Expr(f.Value);
                        Error(2007, span, "Object literal may only specify known properties: '" + name + "' is not in type '" + Show(target) + "'.");
                    }
                    continue;
                }
                TypeId key = f.Kind == TableFieldKind.Keyed ? Expr(f.Key!) : _t.IntLiteral(++n);
                if (!info.Key.IsNone && _rel.IsAssignable(key, info.Key))
                {
                    CheckAssignable(Expr(f.Value, info.Value), info.Value, f.Value.Span);
                    continue;
                }
                Expr(f.Value);
                if (_t.IsAnyLike(key)) continue;
                Error(2007, f.Span, "Object literal may only specify known properties: '[" + Show(key) + "]' is not in type '" + Show(target) + "'.");
            }
            foreach (ShapeField field in info.Fields)
                if (!field.Optional && !given.Contains(field.Name) && !_t.ContainsNil(field.Type))
                    Error(2008, t.Span, "Missing required property '" + field.Name + "' of type '" + Show(target) + "'.");
            return target;
        }

        private TypeId InferTable(TableExpr t)
        {
            if (!_strict)
            {
                // --!nonstrict (porting Lua): an unannotated table is any table
                foreach (TableField f in t.Fields)
                {
                    if (f.Key != null) Expr(f.Key);
                    Expr(f.Value);
                }
                return _t.Table;
            }
            if (t.Fields.Count == 0) return _t.Shape(System.Array.Empty<ShapeField>(), TypeId.None, TypeId.None);
            var fields = new List<ShapeField>();
            var names = new HashSet<string>(System.StringComparer.Ordinal);
            var positional = new List<TypeId>();
            var keys = new List<TypeId>();
            var values = new List<TypeId>();
            for (int i = 0; i < t.Fields.Count; i++)
            {
                TableField f = t.Fields[i];
                string? name = f.Kind == TableFieldKind.Named ? Text(f.Name!) :
                    f.Kind == TableFieldKind.Keyed && f.Key is LiteralExpr l && l.Kind == LiteralKind.String ? Literals.DecodeString(_src.Slice(l.Span)) : null;
                if (name != null)
                {
                    TypeId v = FieldType(Expr(f.Value));
                    if (names.Add(name)) fields.Add(new ShapeField(name, v, false, false));
                    continue;
                }
                if (f.Kind == TableFieldKind.Positional)
                {
                    if (i == t.Fields.Count - 1 && IsMulti(f.Value))
                    {
                        TypePack p = ValuesOf(f.Value, TypeId.None);
                        foreach (TypeId v in p.Types) positional.Add(Widen(v));
                        if (p.HasTail) positional.Add(Widen(p.Tail));
                    }
                    else
                    {
                        positional.Add(Widen(Expr(f.Value)));
                    }
                    continue;
                }
                keys.Add(Widen(Expr(f.Key!)));
                values.Add(Widen(Expr(f.Value)));
            }
            if (fields.Count == 0 && keys.Count == 0) return _t.Array(_t.Union(positional));
            if (keys.Count > 0)
            {
                if (positional.Count > 0) { keys.Add(_t.Integer); values.AddRange(positional); }
                foreach (ShapeField f in fields) { keys.Add(_t.String); values.Add(f.Type); }
                if (fields.Count == 0) return _t.Map(_t.Union(keys), _t.Union(values));
                return Declared(t, _t.Shape(fields.ToArray(), _t.Union(keys), _t.Union(values)));
            }
            if (positional.Count > 0) return Declared(t, _t.Shape(fields.ToArray(), _t.Integer, _t.Union(positional)));
            return Declared(t, _t.Shape(fields.ToArray(), TypeId.None, TypeId.None));
        }

        /// <summary>
        /// Records where the fields of a new table are declared: its constructor, or for <c>{ Squad = Squad, new = create }</c>
        /// without a comment of their own, the class or function they hold.
        /// </summary>
        private TypeId Declared(TableExpr t, TypeId shape)
        {
            if (_origins == null) return shape;
            foreach (TableField f in t.Fields)
            {
                if (f.Name == null) continue;
                NameNode at = f.Name;
                if (f.Value is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r) && r.Symbol.Declaration != null &&
                    _types.TryGetValue(r.Symbol, out TypeId held) && (_t.KindOf(_t.Resolve(held)) == TypeKind.Func || _classByValue.ContainsKey(_t.Resolve(held).Index)) &&
                    _src.DocCommentBefore(at.Span.Start) == null)
                    at = r.Symbol.Declaration;
                _origins.Member(shape, Text(f.Name), _src, at, "");
            }
            return shape;
        }
    }
}
