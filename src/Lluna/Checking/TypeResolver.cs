#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>Turns type syntax into interned types. Names: built-ins, then the scope's aliases, then the environment.</summary>
    public sealed class TypeResolver
    {
        private readonly TypeTable _t;
        private readonly DiagnosticBag _diagnostics;
        private readonly Dictionary<string, TypeId> _builtins;
        private readonly List<HashSet<string>> _typeParams = new List<HashSet<string>>();

        public TypeResolver(TypeTable table, DiagnosticBag diagnostics)
        {
            _t = table;
            _diagnostics = diagnostics;
            _builtins = new Dictionary<string, TypeId>(StringComparer.Ordinal)
            {
                ["any"] = table.Any, ["unknown"] = table.Unknown, ["never"] = table.Never, ["boolean"] = table.Boolean,
                ["integer"] = table.Integer, ["float"] = table.Float, ["number"] = table.Number, ["string"] = table.String,
                ["table"] = table.Table, ["function"] = table.Function, ["thread"] = table.Thread, ["userdata"] = table.Userdata,
            };
        }

        /// <summary>Type names of the current file and environment (aliases, and L3/L4 names that resolve to <c>any</c>).</summary>
        public Dictionary<string, TypeId> Names { get; } = new Dictionary<string, TypeId>(StringComparer.Ordinal);

        /// <summary>Resolves <c>typeof x.y</c> (the checker knows value types).</summary>
        public Func<TypeofType, SourceText, TypeId>? Typeof { get; set; }

        public SourceText Source { get; set; } = SourceText.FromString("", "");

        public void PushTypeParams(IReadOnlyList<TypeParam> typeParams)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (TypeParam p in typeParams) set.Add(Source.ToString(p.Name.Span));
            _typeParams.Add(set);
        }

        public void PopTypeParams() => _typeParams.RemoveAt(_typeParams.Count - 1);

        public bool IsBuiltin(string name) => _builtins.ContainsKey(name);

        public TypeId Resolve(TypeNode? node)
        {
            switch (node)
            {
                case null:
                    return _t.Any;
                case NamedType n:
                    return Named(n);
                case LiteralType l:
                    return Literal(l.Kind, l.Span);
                case ArrayType a:
                    return _t.Array(Resolve(a.Element));
                case OptionalType o:
                    return _t.Optional(Resolve(o.Inner));
                case UnionType u:
                {
                    var members = new TypeId[u.Members.Count];
                    for (int i = 0; i < members.Length; i++) members[i] = Resolve(u.Members[i]);
                    return _t.Union(members);
                }
                case IntersectionType x:
                {
                    var members = new TypeId[x.Members.Count];
                    for (int i = 0; i < members.Length; i++) members[i] = Resolve(x.Members[i]);
                    return _t.Intersection(members);
                }
                case TupleType tu:
                {
                    var members = new TypeId[tu.Elements.Count];
                    for (int i = 0; i < members.Length; i++) members[i] = Resolve(tu.Elements[i]);
                    return _t.Tuple(members);
                }
                case ParenType p:
                    return p.Inner == null ? _t.Nil : Resolve(p.Inner);
                case ShapeType s:
                    return Shape(s.Members, s.Span);
                case FunctionType f:
                    return Function(f);
                case OperatorType o:
                    return Operator(o);
                case TypeofType t:
                    return Typeof != null ? Typeof(t, Source) : _t.Any;
                case IndexedAccessType ia:
                    return IndexedAccess(ia);
                default:
                    return _t.Error;
            }
        }

        private TypeId Named(NamedType n)
        {
            string name = Source.ToString(n.Path[0].Span);
            if (n.Path.Count > 1) return _t.Any; // module-qualified types arrive with modules (L5)
            foreach (HashSet<string> scope in _typeParams)
                if (scope.Contains(name)) return _t.Any; // generics arrive in L3: a type parameter is 'any' for now
            if (_builtins.TryGetValue(name, out TypeId builtin) || Names.TryGetValue(name, out builtin))
                return builtin;
            _diagnostics.Error(3002, n.Span, "Unknown type '" + name + "'.");
            return _t.Error;
        }

        private TypeId Literal(LiteralKind kind, TextSpan span)
        {
            switch (kind)
            {
                case LiteralKind.Nil: return _t.Nil;
                case LiteralKind.True: return _t.True;
                case LiteralKind.False: return _t.False;
                case LiteralKind.String: return _t.StringLiteral(Literals.DecodeString(Source.Slice(span)));
                case LiteralKind.Number:
                {
                    ReadOnlySpan<byte> text = Source.Slice(span);
                    bool negative = text.Length > 0 && text[0] == '-';
                    if (negative)
                    {
                        int i = 1;
                        while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\n' || text[i] == '\r')) i++;
                        text = text.Slice(i);
                    }
                    if (!Literals.TryParseNumber(text, out bool isInt, out long iv, out double fv)) return _t.Error;
                    return isInt ? _t.IntLiteral(negative ? unchecked(-iv) : iv) : _t.FloatLiteral(negative ? -fv : fv);
                }
                default:
                    return _t.Error;
            }
        }

        public TypeId Shape(IReadOnlyList<MemberNode> members, TextSpan span)
        {
            var fields = new List<ShapeField>(members.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            TypeId key = TypeId.None, value = TypeId.None;
            foreach (MemberNode m in members)
            {
                switch (m.Kind)
                {
                    case MemberKind.Field:
                    {
                        string name = Source.ToString(m.Name!.Span);
                        if (!seen.Add(name))
                        {
                            _diagnostics.Error(3003, m.Name.Span, "'" + name + "' is already declared in this scope.");
                            continue;
                        }
                        fields.Add(new ShapeField(name, Resolve(m.Type), m.Optional, (m.Modifiers & Modifiers.Readonly) != 0));
                        break;
                    }
                    case MemberKind.Method:
                    {
                        string name = Source.ToString(m.Name!.Span);
                        if (!seen.Add(name)) continue;
                        fields.Add(new ShapeField(name, m.Type is FunctionType ft ? Function(ft) : _t.Function, false, false));
                        break;
                    }
                    case MemberKind.IndexSignature:
                        key = Resolve(m.Key);
                        value = Resolve(m.Type);
                        break;
                }
            }
            if (fields.Count == 0 && !key.IsNone) return _t.Map(key, value); // '{[K]: V}' is a map
            return _t.Shape(fields.ToArray(), key, value);
        }

        public TypeId Function(FunctionType f)
        {
            PushTypeParams(f.TypeParams);
            var parameters = new List<FuncParam>(f.Parameters.Count);
            TypeId vararg = TypeId.None;
            foreach (Param p in f.Parameters)
            {
                if (p.IsVararg)
                {
                    vararg = p.Type == null ? _t.Any : Resolve(p.Type);
                    continue;
                }
                string? name = p.Name == null ? null : Source.ToString(p.Name.Span);
                parameters.Add(new FuncParam(name, Resolve(p.Type), p.Optional));
            }
            TypePack results = Pack(f.Returns);
            PopTypeParams();
            return _t.Func(parameters.ToArray(), vararg, results);
        }

        /// <summary>A return annotation; a missing one in a function <em>type</em> means no results.</summary>
        public TypePack Pack(ReturnType? r)
        {
            if (r == null) return TypePack.Empty;
            var types = new List<TypeId>(r.Types.Count);
            foreach (TypeNode t in r.Types)
            {
                if (t is ParenType p && p.Inner == null && r.Types.Count == 1 && !r.HasVararg) return TypePack.Empty; // ': ()'
                types.Add(Resolve(t));
            }
            TypeId tail = r.HasVararg ? (r.VarargType == null ? _t.Any : Resolve(r.VarargType)) : TypeId.None;
            return new TypePack(types.ToArray(), tail);
        }

        private TypeId Operator(OperatorType o)
        {
            TypeId operand = Resolve(o.Operand);
            switch (o.Op)
            {
                case TypeOperator.Readonly:
                    return Readonly(operand);
                case TypeOperator.Keyof:
                {
                    TypeInfo info = _t.Info(operand);
                    if (info.Kind != TypeKind.Shape) return _t.IsAnyLike(operand) ? _t.Any : _t.String;
                    var keys = new List<TypeId>();
                    foreach (ShapeField f in info.Fields) keys.Add(_t.StringLiteral(f.Name));
                    if (!info.Key.IsNone) keys.Add(info.Key);
                    return _t.Union(keys);
                }
                default:
                    return operand; // 'distinct' (nominal) arrives in L3: structural until then
            }
        }

        public TypeId Readonly(TypeId t)
        {
            TypeId r = _t.Resolve(t);
            TypeInfo info = _t[r];
            switch (info.Kind)
            {
                case TypeKind.Array: return _t.Array(info.Element, true);
                case TypeKind.Map: return _t.Map(info.Key, info.Element, true);
                case TypeKind.Tuple: return _t.Tuple(info.Members, true);
                case TypeKind.Shape:
                {
                    var fields = new ShapeField[info.Fields.Length];
                    for (int i = 0; i < fields.Length; i++)
                        fields[i] = new ShapeField(info.Fields[i].Name, info.Fields[i].Type, info.Fields[i].Optional, true);
                    return _t.Shape(fields, info.Key, info.Value);
                }
                default:
                    return r;
            }
        }

        private TypeId IndexedAccess(IndexedAccessType ia)
        {
            TypeId target = Resolve(ia.Target);
            TypeId key = Resolve(ia.Key);
            TypeInfo info = _t.Info(target);
            TypeInfo k = _t.Info(key);
            if (_t.IsAnyLike(target)) return _t.Any;
            if (info.Kind == TypeKind.Shape && k.Kind == TypeKind.StringLiteral)
            {
                int i = Relations.FindField(info.Fields, k.Text!);
                if (i >= 0) return info.Fields[i].Optional ? _t.Optional(info.Fields[i].Type) : info.Fields[i].Type;
            }
            if (info.Kind == TypeKind.Array) return info.Element;
            if (info.Kind == TypeKind.Map) return info.Element;
            if (info.Kind == TypeKind.Tuple && k.Kind == TypeKind.IntLiteral && k.Int >= 1 && k.Int <= info.Members.Length)
                return info.Members[k.Int - 1];
            _diagnostics.Error(2005, ia.Key.Span, "Property '" + _t.Display(key) + "' does not exist on type '" + _t.Display(target) + "'.");
            return _t.Error;
        }
    }
}
