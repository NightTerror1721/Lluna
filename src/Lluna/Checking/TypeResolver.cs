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
        private readonly Dictionary<string, TypeId> _builtins;
        private readonly List<Dictionary<string, TypeId>> _typeParams = new List<Dictionary<string, TypeId>>();
        private readonly List<(TypeId Source, TypeId Target, TextSpan Span, int Code, string Message, bool Both)> _constraintChecks =
            new List<(TypeId, TypeId, TextSpan, int, string, bool)>();
        private readonly Relations _rel;
        private string? _declaring; // name of the alias being resolved (names its distinct types)
        private readonly Dictionary<int, PendingAlias> _pending = new Dictionary<int, PendingAlias>();
        private int _guard; // > 0 inside a table, array or function type: a recursive alias there is fine (lazy)

        private sealed class PendingAlias
        {
            public PendingAlias(DeclStat decl, SourceText source) { Decl = decl; Source = source; }
            public DeclStat Decl { get; }
            public SourceText Source { get; }
            public bool InProgress;
        }

        public TypeResolver(TypeTable table, DiagnosticBag diagnostics)
        {
            _t = table;
            _rel = new Relations(table);
            Diagnostics = diagnostics;
            _builtins = new Dictionary<string, TypeId>(StringComparer.Ordinal)
            {
                ["any"] = table.Any, ["unknown"] = table.Unknown, ["never"] = table.Never, ["boolean"] = table.Boolean,
                ["integer"] = table.Integer, ["float"] = table.Float, ["number"] = table.Number, ["string"] = table.String,
                ["table"] = table.Table, ["function"] = table.Function, ["thread"] = table.Thread, ["userdata"] = table.Userdata,
            };
        }

        /// <summary>Where problems go (the checker swaps it while it speculates).</summary>
        public DiagnosticBag Diagnostics { get; set; }

        /// <summary>Type names of the current file and environment (aliases and interfaces; classes and enums are <c>any</c> until L4).</summary>
        public Dictionary<string, TypeId> Names { get; } = new Dictionary<string, TypeId>(StringComparer.Ordinal);

        /// <summary>Locals bound to <c>require(...)</c> at the top level: <c>squads.Squad</c> is an exported type of that module.</summary>
        public Dictionary<string, Modules.ModuleInfo> Modules { get; } = new Dictionary<string, Modules.ModuleInfo>(StringComparer.Ordinal);

        /// <summary>Resolves <c>typeof x.y</c> (the checker knows value types).</summary>
        public Func<TypeofType, SourceText, TypeId>? Typeof { get; set; }

        public SourceText Source { get; set; } = SourceText.FromString("", "");

        /// <summary>When set, collects the first name of every named type resolved through <see cref="Names"/> (editor tooling).</summary>
        internal HashSet<NameNode>? NameUses { get; set; }

        /// <summary>When set, learns where types and their members are declared (editor tooling).</summary>
        internal Origins? Origins { get; set; }

        /// <summary>
        /// Opens a scope of type parameters (<c>&lt;T: C = D&gt;</c>) and returns them; constraints and defaults are
        /// resolved inside the scope, so they may mention the parameters.
        /// </summary>
        public TypeId[] PushTypeParams(IReadOnlyList<TypeParam> typeParams)
        {
            var ids = new TypeId[typeParams.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = _t.NewTypeParam(Source.ToString(typeParams[i].Name.Span));
            PushTypeParams(typeParams, ids, resolve: true);
            return ids;
        }

        /// <summary>
        /// Opens a scope with type parameters made earlier (<paramref name="ids"/>, one per node: a class's parameters
        /// are made before its members are read); with <paramref name="resolve"/> their constraints and defaults are set.
        /// </summary>
        public void PushTypeParams(IReadOnlyList<TypeParam> typeParams, TypeId[] ids, bool resolve)
        {
            var scope = new Dictionary<string, TypeId>(StringComparer.Ordinal);
            for (int i = 0; i < ids.Length; i++)
            {
                string name = Source.ToString(typeParams[i].Name.Span);
                if (resolve && scope.ContainsKey(name)) Diagnostics.Error(3003, typeParams[i].Name.Span, "'" + name + "' is already declared in this scope.");
                scope[name] = ids[i];
            }
            _typeParams.Add(scope);
            if (!resolve) return;
            for (int i = 0; i < ids.Length; i++)
            {
                TypeParam p = typeParams[i];
                TypeId constraint = p.Constraint == null ? TypeId.None : Guarded(p.Constraint);
                TypeId defaultType = p.Default == null ? TypeId.None : Guarded(p.Default);
                _t.SetTypeParam(ids[i], constraint, defaultType);
                if (!constraint.IsNone && !defaultType.IsNone) CheckConstraint(defaultType, constraint, p.Default!.Span);
            }
        }

        /// <summary>
        /// While true (declarations being read), constraint checks wait for <see cref="CheckConstraints"/>; afterwards
        /// they run at once.
        /// </summary>
        public bool DeferConstraints { get; set; } = true;

        private void CheckConstraint(TypeId arg, TypeId constraint, TextSpan span) =>
            Require(arg, constraint, span, 4201, "Type argument '" + _t.Display(arg) + "' does not satisfy the constraint '" + _t.Display(constraint) + "'.");

        /// <summary>Reports <paramref name="message"/> unless <paramref name="source"/> fits <paramref name="target"/> (checked once aliases resolve).</summary>
        private void Require(TypeId source, TypeId target, TextSpan span, int code, string message, bool both = false)
        {
            _constraintChecks.Add((source, target, span, code, message, both));
            if (!DeferConstraints) CheckConstraints();
        }

        /// <summary>Checks the constraints of type arguments seen so far (deferred until the aliases they use are resolved).</summary>
        public void CheckConstraints()
        {
            var checks = _constraintChecks.ToArray();
            _constraintChecks.Clear();
            foreach (var (source, target, span, code, message, both) in checks)
                if (!(both ? _rel.IsEquivalent(source, target) : _rel.IsAssignable(source, target))) Diagnostics.Error(code, span, message);
        }

        public void PopTypeParams() => _typeParams.RemoveAt(_typeParams.Count - 1);

        public bool IsBuiltin(string name) => _builtins.ContainsKey(name);

        /// <summary>
        /// Registers an alias whose target is resolved later by <see cref="ResolvePending"/>, or on demand when another
        /// type uses it first: aliases may refer to aliases declared after them.
        /// </summary>
        public void AddPending(TypeId alias, DeclStat decl, SourceText source) => _pending[alias.Index] = new PendingAlias(decl, source);

        /// <summary>Resolves the alias now if it is still pending (aliases using <c>typeof</c> wait for their statement).</summary>
        public void ResolveIfPending(TypeId alias) => ResolveAlias(alias);

        /// <summary>True when an interface's bases or members mention <c>typeof</c>.</summary>
        public static bool ContainsTypeof(InterfaceDecl i)
        {
            foreach (TypeNode b in i.Extends) if (ContainsTypeof(b)) return true;
            foreach (MemberNode m in i.Members)
            {
                if (ContainsTypeof(m.Type) || ContainsTypeof(m.Key)) return true;
                foreach (Param p in m.Parameters) if (ContainsTypeof(p.Type)) return true;
                if (ContainsTypeof(m.Returns)) return true;
            }
            return false;
        }

        private static bool ContainsTypeof(ReturnType? r)
        {
            if (r == null) return false;
            if (r.Alternatives != null)
            {
                foreach (ReturnType a in r.Alternatives) if (ContainsTypeof(a)) return true;
                return false;
            }
            foreach (TypeNode t in r.Types) if (ContainsTypeof(t)) return true;
            return ContainsTypeof(r.VarargType);
        }

        /// <summary>True when the type mentions <c>typeof</c> (it depends on value types known only in statement order).</summary>
        public static bool ContainsTypeof(TypeNode? node)
        {
            switch (node)
            {
                case null: return false;
                case TypeofType _: return true;
                case NamedType n: foreach (TypeNode a in n.TypeArgs) if (ContainsTypeof(a)) return true; return false;
                case ArrayType a: return ContainsTypeof(a.Element);
                case RangeType r: return ContainsTypeof(r.Element);
                case OptionalType o: return ContainsTypeof(o.Inner);
                case UnionType u: foreach (TypeNode m in u.Members) if (ContainsTypeof(m)) return true; return false;
                case IntersectionType x: foreach (TypeNode m in x.Members) if (ContainsTypeof(m)) return true; return false;
                case TupleType t: foreach (TypeNode m in t.Elements) if (ContainsTypeof(m)) return true; return false;
                case ParenType p: return ContainsTypeof(p.Inner);
                case ShapeType sh:
                    foreach (MemberNode m in sh.Members) if (ContainsTypeof(m.Type) || ContainsTypeof(m.Key)) return true;
                    return false;
                case FunctionType f:
                    foreach (Param p in f.Parameters) if (ContainsTypeof(p.Type)) return true;
                    return ContainsTypeof(f.Returns);
                case OperatorType o: return ContainsTypeof(o.Operand);
                case IndexedAccessType ia: return ContainsTypeof(ia.Target) || ContainsTypeof(ia.Key);
                default: return false;
            }
        }

        /// <summary>Resolves every pending alias (in registration order, dependencies first).</summary>
        public void ResolvePending(IReadOnlyList<TypeId> aliases)
        {
            foreach (TypeId alias in aliases) ResolveAlias(alias);
        }

        private TypeId ResolveAlias(TypeId alias)
        {
            if (!_pending.TryGetValue(alias.Index, out PendingAlias? p)) return alias;
            if (p.InProgress)
            {
                if (_guard > 0) return alias; // recursion through a table/array/function: resolved lazily
                _pending.Remove(alias.Index);
                Diagnostics.Error(3012, p.Decl.Name.Span, "Type alias '" + p.Source.ToString(p.Decl.Name.Span) + "' circularly references itself.");
                _t.SetAliasTarget(alias, _t.Error);
                return alias;
            }
            p.InProgress = true;
            SourceText saved = Source;
            int savedGuard = _guard;
            string? savedName = _declaring;
            TypeId savedSelf = SelfMeaning;
            SelfMeaning = TypeId.None; // an alias body has no receiver ('self' is LN2021 there; interfaces set their own)
            var savedParams = new List<Dictionary<string, TypeId>>(_typeParams);
            _typeParams.Clear();
            Source = p.Source;
            _guard = 0;
            _declaring = p.Source.ToString(p.Decl.Name.Span);
            IReadOnlyList<TypeParam> typeParams = p.Decl is TypeAliasDecl ad ? ad.TypeParams : ((InterfaceDecl)p.Decl).TypeParams;
            TypeId[] ids = PushTypeParams(typeParams);
            if (ids.Length > 0) _t.SetAliasTypeParams(alias, ids);
            TypeId target = p.Decl is TypeAliasDecl a ? Resolve(a.Type) : Interface((InterfaceDecl)p.Decl);
            _typeParams.Clear();
            _typeParams.AddRange(savedParams);
            Source = saved;
            _guard = savedGuard;
            _declaring = savedName;
            SelfMeaning = savedSelf;
            if (_pending.Remove(alias.Index)) _t.SetAliasTarget(alias, target);
            if (Origins != null)
            {
                string name = p.Source.ToString(p.Decl.Name.Span);
                IReadOnlyList<MemberNode>? members = p.Decl is InterfaceDecl face ? face.Members : p.Decl is TypeAliasDecl ta && ta.Type is ShapeType st ? st.Members : null;
                if (members != null) Origins.Members(alias, members, p.Source, name); // its own id: equal shapes share one
                if (p.Decl is InterfaceDecl) Origins.Members(target, members!, p.Source, name);
                Origins.Type(_t, alias, p.Source, p.Decl.Name);
            }
            return alias;
        }

        private TypeId Guarded(TypeNode? node)
        {
            _guard++;
            try { return Resolve(node); }
            finally { _guard--; }
        }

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
                    return _t.Array(Guarded(a.Element));
                case RangeType r:
                    return Range(r);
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
                    for (int i = 0; i < members.Length; i++) members[i] = Guarded(tu.Elements[i]);
                    return _t.Tuple(members);
                }
                case ParenType p:
                    return p.Inner == null ? _t.Nil : Resolve(p.Inner);
                case ShapeType s:
                    _guard++;
                    try { return Shape(s.Members, s.Span); }
                    finally { _guard--; }
                case FunctionType f:
                    _guard++;
                    try { return Function(f); }
                    finally { _guard--; }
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

        /// <summary><c>integer range 0 .. 255</c>: the base is integer, float or number, the bounds fit it, low ≤ high (LN2022).</summary>
        private TypeId Range(RangeType r)
        {
            TypeId element = Resolve(r.Element);
            TypeId low = Resolve(r.Low), high = Resolve(r.High);
            TypeKind k = _t.KindOf(_t.Resolve(element));
            if (k == TypeKind.Error || _t.KindOf(low) == TypeKind.Error || _t.KindOf(high) == TypeKind.Error) return _t.Error;
            string text = Source.ToString(r.Span);
            if (k != TypeKind.Integer && k != TypeKind.Float && k != TypeKind.Number)
            {
                Diagnostics.Error(2022, r.Element.Span, "Invalid range '" + text + "': its base must be 'integer', 'float' or 'number' (not '" + _t.Display(element) + "').");
                return _t.Error;
            }
            foreach (TypeId bound in new[] { low, high })
            {
                TypeKind bk = _t.KindOf(bound);
                bool fits = k == TypeKind.Number || (k == TypeKind.Integer ? bk == TypeKind.IntLiteral : bk == TypeKind.FloatLiteral);
                if (!fits)
                {
                    Diagnostics.Error(2022, (bound == low ? r.Low : r.High).Span, "Invalid range '" + text + "': the bound " + _t.Display(bound) +
                        " is not " + (k == TypeKind.Integer ? "an integer" : "a float") + ".");
                    return _t.Error;
                }
            }
            double lv = _t.BoundValue(low), hv = _t.BoundValue(high);
            bool reversed = _t.KindOf(low) == TypeKind.IntLiteral && _t.KindOf(high) == TypeKind.IntLiteral
                ? _t[low].Int > _t[high].Int
                : !(lv <= hv); // also NaN
            if (reversed)
            {
                Diagnostics.Error(2022, r.Span, "Invalid range '" + text + "': the low bound is greater than the high bound.");
                return _t.Error;
            }
            return _t.Range(element, low, high);
        }

        /// <summary>
        /// What the type <c>self</c> means here (plan §12.1): <see cref="TypeTable.SelfType"/> in the instance members of
        /// a class, interface or declared class, the class itself in its method bodies; None elsewhere (LN2021).
        /// </summary>
        public TypeId SelfMeaning { get; set; } = TypeId.None;

        /// <summary>The <c>@deprecated</c> note of a type name (LN3017 at each use); null when it is not deprecated.</summary>
        public Func<string, string?>? DeprecatedType { get; set; }

        private bool IsReserved(NamedType n, string word)
        {
            if (n.Path.Count != 1 || n.TypeArgs.Count > 0) return false;
            string name = Source.ToString(n.Path[0].Span);
            if (name != word || Names.ContainsKey(name)) return false;
            foreach (Dictionary<string, TypeId> scope in _typeParams)
                if (scope.ContainsKey(name)) return false;
            return true;
        }

        /// <summary><c>void</c> (plan §12.1): "no results", unless the file names a type <c>void</c>.</summary>
        private bool IsVoid(TypeNode t) => t is NamedType n && IsReserved(n, "void");

        private TypeId Named(NamedType n)
        {
            string name = Source.ToString(n.Path[0].Span);
            if (n.Path.Count > 1) return Qualified(n, name);
            if (IsVoid(n))
            {
                Diagnostics.Error(2018, n.Span, "'void' is only a result type (after ':' of a function); for a value that may be missing, write T?.");
                return _t.Error;
            }
            if (IsReserved(n, "self"))
            {
                if (SelfMeaning.IsNone)
                {
                    Diagnostics.Error(2021, n.Span, "The type 'self' is only valid in the instance members of a class, interface or declared class.");
                    return _t.Error;
                }
                if (SelfMeaning == _t.SelfType) _t.SelfUsed = true;
                return SelfMeaning;
            }
            for (int i = _typeParams.Count - 1; i >= 0; i--)
                if (_typeParams[i].TryGetValue(name, out TypeId param))
                {
                    if (n.TypeArgs.Count > 0) Arity(n, name, 0);
                    return param;
                }
            if (_builtins.TryGetValue(name, out TypeId builtin))
            {
                if (n.TypeArgs.Count > 0) Arity(n, name, 0);
                return builtin;
            }
            if (!Names.TryGetValue(name, out TypeId named))
            {
                if (Utility(n, name, out TypeId utility)) return utility;
                Diagnostics.Error(3002, n.Span, "Unknown type '" + name + "'.");
                return _t.Error;
            }
            NameUses?.Add(n.Path[0]);
            if (DeprecatedType?.Invoke(name) is string note)
                Diagnostics.Report(3017, Severity.Warning, n.Path[0].Span, "'" + name + "' is deprecated" + (note.Length > 0 ? ": " + note.TrimEnd('.') : "") + ".");
            if (_pending.Count > 0) ResolveAlias(named);
            return Apply(n, name, named);
        }

        /// <summary>A named type with its type arguments (<c>Pool&lt;integer&gt;</c>), checked against its parameters.</summary>
        private TypeId Apply(NamedType n, string name, TypeId named)
        {
            TypeId[] ps = _t[named].Kind == TypeKind.Alias ? _t[named].TypeParams : System.Array.Empty<TypeId>();
            if (ps.Length == 0)
            {
                if (n.TypeArgs.Count > 0) Arity(n, name, 0);
                return named;
            }
            int required = 0;
            for (int i = 0; i < ps.Length; i++)
                if (_t[ps[i]].Value.IsNone) required = i + 1;
            if (n.TypeArgs.Count < required || n.TypeArgs.Count > ps.Length)
            {
                Arity(n, name, ps.Length);
                return _t.Error;
            }
            var args = new TypeId[n.TypeArgs.Count];
            for (int i = 0; i < args.Length; i++) args[i] = Guarded(n.TypeArgs[i]);
            TypeId instance = _t.Instantiate(named, args);
            var map = new Dictionary<int, TypeId>();
            for (int i = 0; i < ps.Length; i++) map[ps[i].Index] = i < args.Length ? args[i] : _t.Substitute(_t[ps[i]].Value, map);
            for (int i = 0; i < args.Length; i++)
            {
                TypeId c = _t[ps[i]].Element;
                if (!c.IsNone) CheckConstraint(args[i], _t.Substitute(c, map), n.TypeArgs[i].Span);
            }
            return instance;
        }

        /// <summary><c>squads.Squad&lt;T&gt;</c>: an exported type of a required module.</summary>
        private TypeId Qualified(NamedType n, string first)
        {
            if (!Modules.TryGetValue(first, out Modules.ModuleInfo? module) || n.Path.Count != 2)
            {
                Diagnostics.Error(3002, n.Span, "Unknown type '" + Source.ToString(TextSpan.FromBounds(n.Path[0].Span.Start, n.Path[n.Path.Count - 1].Span.End)) +
                    "' ('a.B' names a type exported by a module required at the top level: local a = require(\"...\")).");
                return _t.Error;
            }
            string name = Source.ToString(n.Path[1].Span);
            if (!module.Types.TryGetValue(name, out TypeId named))
            {
                if (_t.Info(module.Value).Kind == TypeKind.Error) return _t.Error; // not found or circular: reported at the require
                Diagnostics.Error(3006, n.Path[1].Span, "'" + name + "' is not exported by module '" + first + "'.");
                return _t.Error;
            }
            return Apply(n, first + "." + name, named);
        }

        private void Arity(NamedType n, string name, int expected) =>
            Diagnostics.Error(4203, n.Span, "Generic type '" + name + "' expects " + expected + " type arguments, got " + n.TypeArgs.Count + ".");

        /// <summary>Built-in generic aliases (plan §4.16): Partial, Required, Readonly, Pick, Omit.</summary>
        private bool Utility(NamedType n, string name, out TypeId result)
        {
            result = _t.Error;
            int arity = TypeTable.UtilityArity(name);
            if (arity < 0) return false;
            if (n.TypeArgs.Count != arity)
            {
                Arity(n, name, arity);
                return true;
            }
            var args = new TypeId[arity];
            for (int i = 0; i < arity; i++) args[i] = Resolve(n.TypeArgs[i]);
            // plain constructions (also over type parameters): Record<K, V> = {[K]: V}, Set<T> = {[T]: true}
            if (name == "Record") result = _t.Map(args[0], args[1]);
            else if (name == "Set") result = _t.Map(args[0], _t.True);
            else result = Apply(name, args, n.TypeArgs[arity == 2 && name != "Readonly" ? 1 : 0].Span, n.TypeArgs[0].Span);
            return true;
        }

        /// <summary>A type operator, reported at <paramref name="keySpan"/> (bad keys) or <paramref name="operandSpan"/>.</summary>
        private TypeId Apply(string op, TypeId[] args, TextSpan keySpan, TextSpan operandSpan)
        {
            TypeId result = _t.ApplyOperator(op, args, out int code, out string? message);
            if (message != null) Diagnostics.Error(code, code == 4205 ? operandSpan : keySpan, message);
            return result;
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
                            Diagnostics.Error(3003, m.Name.Span, "'" + name + "' is already declared in this scope.");
                            continue;
                        }
                        fields.Add(new ShapeField(name, Resolve(m.Type), m.Optional, (m.Modifiers & Modifiers.Readonly) != 0));
                        break;
                    }
                    case MemberKind.Method:
                    {
                        string name = Source.ToString(m.Name!.Span);
                        if (!seen.Add(name)) continue;
                        fields.Add(new ShapeField(name, Method(m), m.Optional, false));
                        break;
                    }
                    case MemberKind.IndexSignature:
                        key = Resolve(m.Key);
                        value = Resolve(m.Type);
                        break;
                }
            }
            if (fields.Count == 0 && !key.IsNone) return _t.Map(key, value); // '{[K]: V}' is a map
            TypeId shape = _t.Shape(fields.ToArray(), key, value);
            Origins?.Members(shape, members, Source, _declaring ?? "");
            return shape;
        }

        /// <summary>A method member (<c>move(x: integer): boolean</c>): a function whose first parameter is <c>self</c>.</summary>
        private TypeId Method(MemberNode m)
        {
            TypeId fn = m.Type is FunctionType ft ? Function(ft) : _t.Function;
            TypeInfo info = _t[fn];
            if (info.Kind != TypeKind.Func) return fn;
            var ps = new FuncParam[info.Params.Length + 1];
            ps[0] = new FuncParam("self", _t.Any, false); // methods compare bivariantly in their receiver (TypeScript rule)
            System.Array.Copy(info.Params, 0, ps, 1, info.Params.Length);
            return _t.Func(ps, info.VarargParam, info.Results, info.TypeParams);
        }

        /// <summary>
        /// An interface as a structural type: the shape of its members (and of the members it extends), intersected with
        /// its call signatures.
        /// </summary>
        private TypeId Interface(InterfaceDecl i)
        {
            TypeId outerSelf = SelfMeaning;
            SelfMeaning = _t.SelfType;
            try { return InterfaceShape(i); }
            finally { SelfMeaning = outerSelf; }
        }

        private TypeId InterfaceShape(InterfaceDecl i)
        {
            var fields = new List<ShapeField>();
            var own = new HashSet<string>(StringComparer.Ordinal);
            var inherited = new Dictionary<string, string>(StringComparer.Ordinal); // field → base it came from
            var calls = new List<TypeId>();
            TypeId key = TypeId.None, value = TypeId.None;
            _guard++;
            try
            {
                foreach (MemberNode m in i.Members)
                {
                    switch (m.Kind)
                    {
                        case MemberKind.Field:
                        case MemberKind.Method:
                        {
                            string name = Source.ToString(m.Name!.Span);
                            if (!own.Add(name))
                            {
                                Diagnostics.Error(3003, m.Name.Span, "'" + name + "' is already declared in this scope.");
                                continue;
                            }
                            fields.Add(m.Kind == MemberKind.Method
                                ? new ShapeField(name, Method(m), m.Optional, false)
                                : new ShapeField(name, Resolve(m.Type), m.Optional, (m.Modifiers & Modifiers.Readonly) != 0));
                            break;
                        }
                        case MemberKind.CallSignature:
                            if (m.Type is FunctionType ft) calls.Add(Function(ft));
                            break;
                        case MemberKind.IndexSignature:
                            key = Resolve(m.Key);
                            value = Resolve(m.Type);
                            break;
                    }
                }
            }
            finally { _guard--; }
            foreach (TypeNode b in i.Extends)
            {
                TypeId baseType = Resolve(b); // unguarded: its members are needed now
                foreach (TypeId part in _t.MembersOf(baseType).Count == 1 && _t.KindOf(_t.Resolve(baseType)) == TypeKind.Intersection
                             ? (IReadOnlyList<TypeId>)_t[_t.Resolve(baseType)].Members : new[] { baseType })
                {
                    TypeInfo info = _t.Info(part);
                    if (info.Kind == TypeKind.Func) { calls.Add(part); continue; }
                    if (info.Kind != TypeKind.Shape)
                    {
                        if (!_t.IsAnyLike(part))
                            Diagnostics.Error(4204, b.Span, "An interface can only extend table types, not '" + _t.Display(baseType) + "'.");
                        continue;
                    }
                    foreach (ShapeField f in info.Fields)
                    {
                        if (own.Add(f.Name))
                        {
                            fields.Add(f);
                            inherited[f.Name] = _t.Display(baseType);
                            continue;
                        }
                        // redeclared (must fit the base's type) or met in two bases (must be the same type)
                        ShapeField mine = fields[IndexOf(fields, f.Name)];
                        string iname = Source.ToString(i.Name.Span);
                        if (inherited.TryGetValue(f.Name, out string? other))
                        {
                            string msg = "Interface '" + iname + "' cannot extend both '" + other + "' and '" + _t.Display(baseType) + "': property '" +
                                         f.Name + "' has types '" + _t.Display(mine.Type) + "' and '" + _t.Display(f.Type) + "'.";
                            Require(mine.Type, f.Type, b.Span, 4206, msg, both: true);
                        }
                        else
                        {
                            Require(mine.Type, f.Type, b.Span, 4206, "Interface '" + iname + "' incorrectly extends '" + _t.Display(baseType) +
                                "': property '" + f.Name + "' has type '" + _t.Display(mine.Type) + "', not '" + _t.Display(f.Type) + "'.");
                        }
                    }
                    if (key.IsNone && !info.Key.IsNone) { key = info.Key; value = info.Value; }
                }
            }
            if (calls.Count > 0 && fields.Count == 0 && key.IsNone)
                return calls.Count == 1 ? calls[0] : _t.Intersection(calls); // only call signatures: a function type
            TypeId shape = _t.Shape(fields.ToArray(), key, value);
            if (calls.Count == 0) return shape;
            calls.Insert(0, shape);
            return _t.Intersection(calls);
        }

        private static int IndexOf(List<ShapeField> fields, string name)
        {
            for (int i = 0; i < fields.Count; i++)
                if (fields[i].Name == name) return i;
            return -1;
        }

        public TypeId Function(FunctionType f)
        {
            TypeId[] typeParams = PushTypeParams(f.TypeParams);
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
            return _t.Func(parameters.ToArray(), vararg, results, typeParams);
        }

        /// <summary>A return annotation; a missing one in a function <em>type</em> means no results.</summary>
        public TypePack Pack(ReturnType? r)
        {
            if (r == null) return TypePack.Empty;
            if (r.Alternatives != null)
            {
                var alts = new TypePack[r.Alternatives.Count];
                for (int i = 0; i < alts.Length; i++) alts[i] = Pack(r.Alternatives[i]);
                return _t.Linked(alts);
            }
            var types = new List<TypeId>(r.Types.Count);
            foreach (TypeNode t in r.Types)
            {
                if (t is ParenType p && p.Inner == null && r.Types.Count == 1 && !r.HasVararg) return TypePack.Empty; // ': ()'
                if (r.Types.Count == 1 && !r.HasVararg && IsVoid(t)) return TypePack.Empty; // ': void', the same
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
                    return Apply("Readonly", new[] { operand }, o.Span, o.Span);
                case TypeOperator.Keyof:
                    return Apply("keyof", new[] { operand }, o.Span, o.Span);
                case TypeOperator.Distinct:
                case TypeOperator.DistinctOpaque:
                    return _t.NewDistinct(_declaring ?? "distinct " + _t.Display(operand), operand, o.Op == TypeOperator.DistinctOpaque);
                default:
                    return operand;
            }
        }

        private TypeId IndexedAccess(IndexedAccessType ia) =>
            Apply("index", new[] { Resolve(ia.Target), Resolve(ia.Key) }, ia.Key.Span, ia.Key.Span);
    }
}
