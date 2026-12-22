#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>
    /// Classes (plan §4.8): the instance type is nominal (<see cref="TypeTable.NewClass"/>) over the shape of the
    /// instances; the class value (<c>typeof C</c>) is a shape with <c>new</c>, the statics and the methods. Visibility,
    /// read-only fields, abstract members, overrides, <c>implements</c> and definite assignment in <c>new</c> are checked here.
    /// </summary>
    public sealed partial class Checker
    {
        private sealed class ClassInfo
        {
            public ClassInfo(ClassDecl decl, string name, TypeId alias)
            {
                Decl = decl;
                Name = name;
                Alias = alias;
            }

            public ClassDecl Decl { get; }
            public string Name { get; }

            /// <summary>What the class's name means as a type (generic template, or an alias of the instance type).</summary>
            public TypeId Alias { get; }

            public TypeId Instance = TypeId.None;
            public TypeId[] TypeParams = Array.Empty<TypeId>();
            public TypeId Value = TypeId.None;
            public ClassInfo? Base;
            public TypeId BaseInstance = TypeId.None;
            public bool Resolving, Resolved;
            public readonly Dictionary<string, ClassMember> Members = new Dictionary<string, ClassMember>(StringComparer.Ordinal);
            public ClassMember? Constructor;

            public bool IsAbstract => Decl.IsAbstract;
        }

        private sealed class ClassMember
        {
            public ClassMember(MemberNode node, ClassInfo owner, string name, TypeId type)
            {
                Node = node;
                Owner = owner;
                Name = name;
                Type = type;
            }

            public MemberNode Node { get; }
            public ClassInfo Owner { get; }
            public string Name { get; }

            /// <summary>Field or property type; for a method, its function type with <c>self</c>.</summary>
            public TypeId Type;

            public bool HasGetter, HasSetter;
            public bool IsStatic => (Node.Modifiers & Modifiers.Static) != 0;
            public bool IsAbstract => (Node.Modifiers & Modifiers.Abstract) != 0;
            public bool IsMethod => Node.Kind == MemberKind.Method;
            public bool IsProperty => Node.Kind == MemberKind.Getter || Node.Kind == MemberKind.Setter;
            public Modifiers Visibility => Node.Modifiers & (Modifiers.Private | Modifiers.Protected);
        }

        private readonly List<ClassInfo> _classes = new List<ClassInfo>();
        private readonly Dictionary<int, ClassInfo> _classByNode = new Dictionary<int, ClassInfo>();
        private readonly Dictionary<int, ClassInfo> _classByValue = new Dictionary<int, ClassInfo>();
        private readonly Dictionary<ClassDecl, ClassInfo> _classByDecl = new Dictionary<ClassDecl, ClassInfo>();
        private HashSet<NameNode>? _superNames;
        private ClassInfo? _class; // the class whose members are being checked

        private static readonly string[] MetamethodOfBinary = BuildMetamethods();

        private static string[] BuildMetamethods()
        {
            var names = new string[256];
            names[(int)TokenKind.Plus] = "__add";
            names[(int)TokenKind.Minus] = "__sub";
            names[(int)TokenKind.Star] = "__mul";
            names[(int)TokenKind.Slash] = "__div";
            names[(int)TokenKind.Percent] = "__mod";
            names[(int)TokenKind.Caret] = "__pow";
            names[(int)TokenKind.SlashSlash] = "__idiv";
            names[(int)TokenKind.Ampersand] = "__band";
            names[(int)TokenKind.Pipe] = "__bor";
            names[(int)TokenKind.Tilde] = "__bxor";
            names[(int)TokenKind.LessLess] = "__shl";
            names[(int)TokenKind.GreaterGreater] = "__shr";
            names[(int)TokenKind.DotDot] = "__concat";
            names[(int)TokenKind.Less] = "__lt";
            names[(int)TokenKind.Greater] = "__lt";
            names[(int)TokenKind.LessEqual] = "__le";
            names[(int)TokenKind.GreaterEqual] = "__le";
            return names;
        }

        // ------------------------------------------------------------------ declaration (before the statements)

        /// <summary>First pass: the class's name as a type (members are read by <see cref="ResolveClasses"/>).</summary>
        private void DeclareClass(ClassDecl decl, string name)
        {
            TypeId alias = _t.NewAlias(name);
            var ci = new ClassInfo(decl, name, alias);
            _resolver.Names[name] = alias;
            _classes.Add(ci);
            _classByDecl[decl] = ci;
            ci.TypeParams = new TypeId[decl.TypeParams.Count];
            for (int i = 0; i < ci.TypeParams.Length; i++) ci.TypeParams[i] = _t.NewTypeParam(Text(decl.TypeParams[i].Name));
            ci.Instance = _t.NewClass(name, ci.TypeParams);
            _classByNode[ci.Instance.Index] = ci;
            if (ci.TypeParams.Length > 0) _t.SetAliasTypeParams(alias, ci.TypeParams);
            _t.SetAliasTarget(alias, ci.Instance);
        }

        private void ResolveClasses()
        {
            foreach (ClassInfo ci in _classes)
            {
                _resolver.PushTypeParams(ci.Decl.TypeParams, ci.TypeParams, resolve: true);
                _resolver.PopTypeParams();
            }
            foreach (ClassInfo ci in _classes) ResolveClass(ci);
        }

        private void ResolveClass(ClassInfo ci)
        {
            if (ci.Resolved) return;
            if (ci.Resolving)
            {
                Error(4010, ci.Decl.Name.Span, "Class '" + ci.Name + "' cannot extend itself (circular inheritance).");
                return;
            }
            ci.Resolving = true;
            _resolver.PushTypeParams(ci.Decl.TypeParams, ci.TypeParams, resolve: false);
            try
            {
                var fields = new List<ShapeField>();
                var values = new List<ShapeField>();
                if (ci.Decl.Extends != null) ResolveBase(ci, fields, values);
                var self = new FuncParam("self", ci.Instance, false);
                foreach (MemberNode m in ci.Decl.Members) DeclareMember(ci, m, self, fields, values);
                // 'new': written, inherited from the base (default constructor), or none
                TypeId ctor;
                if (ci.Constructor != null) ctor = ci.Constructor.Type;
                else ctor = DefaultConstructor(ci);
                Put(values, new ShapeField("new", ctor, false, true));
                _t.SetClass(ci.Instance, _t.Shape(fields.ToArray(), TypeId.None, TypeId.None), ci.BaseInstance);
                ci.Value = _t.NewAlias("typeof " + ci.Name);
                _t.SetAliasTarget(ci.Value, _t.Shape(values.ToArray(), TypeId.None, TypeId.None));
                _classByValue[ci.Value.Index] = ci;
                _classByValue[_t.Resolve(ci.Value).Index] = ci;
                if (_bind.Declarations.TryGetValue(ci.Decl.Name, out Symbol? symbol)) _types[symbol] = ci.Value;
            }
            finally
            {
                _resolver.PopTypeParams();
                ci.Resolving = false;
                ci.Resolved = true;
            }
        }

        private void ResolveBase(ClassInfo ci, List<ShapeField> fields, List<ShapeField> values)
        {
            TypeId baseType = _resolver.Resolve(ci.Decl.Extends);
            TypeId decl = _t.ClassDeclaration(baseType);
            if (decl.IsNone || !_classByNode.TryGetValue(decl.Index, out ClassInfo? b))
            {
                if (!_t.IsAnyLike(baseType))
                    Error(4010, ci.Decl.Extends!.Span, "Class '" + ci.Name + "' can only extend a class, not '" + Show(baseType) + "'.");
                return;
            }
            if (b.Resolving)
            {
                Error(4010, ci.Decl.Name.Span, "Class '" + ci.Name + "' cannot extend itself (circular inheritance).");
                return;
            }
            ResolveClass(b);
            if (b.Decl.Span.Start > ci.Decl.Span.Start)
                Error(4019, ci.Decl.Extends!.Span, "Class '" + b.Name + "' must be declared before '" + ci.Name + "', which extends it (the base table is used when '" + ci.Name + "' is built).");
            ci.Base = b;
            ci.BaseInstance = _t.Resolve(baseType);
            TypeInfo shape = _t.Info(ci.BaseInstance);
            if (shape.Kind == TypeKind.Shape) fields.AddRange(shape.Fields);
            TypeInfo value = _t.Info(b.Value);
            if (value.Kind == TypeKind.Shape)
                foreach (ShapeField f in value.Fields)
                    if (f.Name != "new") values.Add(f);
        }

        private static void Put(List<ShapeField> fields, ShapeField f)
        {
            for (int i = 0; i < fields.Count; i++)
                if (fields[i].Name == f.Name)
                {
                    fields[i] = f;
                    return;
                }
            fields.Add(f);
        }

        private void DeclareMember(ClassInfo ci, MemberNode m, FuncParam self, List<ShapeField> fields, List<ShapeField> values)
        {
            bool isStatic = (m.Modifiers & Modifiers.Static) != 0;
            if (m.Kind == MemberKind.Constructor)
            {
                if (ci.Constructor != null)
                {
                    Error(3003, TextSpan.FromBounds(m.Span.Start, m.OpenParen), "'new' is already declared in this scope.");
                    return;
                }
                TypeId fn = Signature(m, null, new TypePack(new[] { ci.Instance }, TypeId.None), ci.TypeParams);
                ci.Constructor = new ClassMember(m, ci, "new", fn);
                return;
            }
            string name = Text(m.Name!);
            if (name == "__index" || name == "__newindex" || name == "__get" || name == "__set")
            {
                Error(4020, m.Name!.Span, "'" + name + "' is managed by the class (methods and properties): use 'get'/'set' properties instead.");
                return;
            }
            ci.Members.TryGetValue(name, out ClassMember? existing);
            if (m.Kind == MemberKind.Getter || m.Kind == MemberKind.Setter)
            {
                TypeId type = m.Kind == MemberKind.Getter ? _resolver.Resolve(m.Type) : m.Parameters[0].Type != null ? _resolver.Resolve(m.Parameters[0].Type) : _t.Any;
                if (existing != null && (!existing.IsProperty || (m.Kind == MemberKind.Getter ? existing.HasGetter : existing.HasSetter)))
                {
                    Error(3003, m.Name!.Span, "'" + name + "' is already declared in this scope.");
                    return;
                }
                ClassMember p = existing ?? new ClassMember(m, ci, name, type);
                if (m.Kind == MemberKind.Getter) { p.HasGetter = true; p.Type = type; }
                else p.HasSetter = true;
                ci.Members[name] = p;
                Put(fields, new ShapeField(name, p.Type, false, !p.HasSetter));
                return;
            }
            if (existing != null)
            {
                Error(3003, m.Name!.Span, "'" + name + "' is already declared in this scope.");
                return;
            }
            if (m.Kind == MemberKind.Field)
            {
                TypeId type = _resolver.Resolve(m.Type);
                ci.Members[name] = new ClassMember(m, ci, name, type);
                var f = new ShapeField(name, type, m.Optional, (m.Modifiers & Modifiers.Readonly) != 0);
                Put(isStatic ? values : fields, f);
                return;
            }
            if (m.Kind != MemberKind.Method) return;
            if (isStatic)
            {
                TypeId fn = Signature(m, null, null, ci.TypeParams);
                ci.Members[name] = new ClassMember(m, ci, name, fn);
                Put(values, new ShapeField(name, fn, false, true));
                return;
            }
            TypeId method = Signature(m, self, null, Array.Empty<TypeId>());
            ci.Members[name] = new ClassMember(m, ci, name, method);
            Put(fields, new ShapeField(name, method, false, false)); // writable, as in Lua (and so it fits interfaces)
            // on the class value the method is generic in the class's parameters: 'Pool.add(p, x)' infers T from p
            Put(values, new ShapeField(name, ci.TypeParams.Length == 0 ? method : Generic(method, ci.TypeParams), false, true));
        }

        private TypeId Generic(TypeId fn, TypeId[] typeParams)
        {
            TypeInfo info = _t[fn];
            if (info.Kind != TypeKind.Func) return fn;
            var all = new TypeId[typeParams.Length + info.TypeParams.Length];
            typeParams.CopyTo(all, 0);
            info.TypeParams.CopyTo(all, typeParams.Length);
            return _t.Func(info.Params, info.VarargParam, info.Results, all);
        }

        /// <summary>
        /// The function type of a method, constructor or static method from its annotations. Without a return annotation
        /// a method returns nothing, or <c>any...</c> when its body returns values (annotate it to get them checked).
        /// </summary>
        private TypeId Signature(MemberNode m, FuncParam? self, TypePack? results, TypeId[] outerTypeParams)
        {
            TypeId[] own = _resolver.PushTypeParams(m.TypeParams);
            try
            {
                var ps = new List<FuncParam>();
                if (self is FuncParam s) ps.Add(s);
                TypeId vararg = TypeId.None;
                foreach (Param p in m.Parameters)
                {
                    TypeId type = p.Type != null ? _resolver.Resolve(p.Type) : _t.Any;
                    if (p.IsVararg) { vararg = type; continue; }
                    ps.Add(new FuncParam(p.Name != null ? Text(p.Name) : null, type, p.Optional));
                }
                TypePack pack = results ?? (m.Returns != null ? _resolver.Pack(m.Returns)
                    : m.Body != null && ReturnsValue(m.Body) ? _t.AnyPack : TypePack.Empty);
                var tps = new TypeId[outerTypeParams.Length + own.Length];
                outerTypeParams.CopyTo(tps, 0);
                own.CopyTo(tps, outerTypeParams.Length);
                return _t.Func(ps.ToArray(), vararg, pack, tps);
            }
            finally
            {
                _resolver.PopTypeParams();
            }
        }

        /// <summary>A class without <c>new</c>: the base's constructor (returning this class), or <c>new()</c>.</summary>
        private TypeId DefaultConstructor(ClassInfo ci)
        {
            var result = new TypePack(new[] { ci.Instance }, TypeId.None);
            if (ci.Base == null) return _t.Func(Array.Empty<FuncParam>(), TypeId.None, result, ci.TypeParams);
            TypeInfo baseValue = _t.Info(ci.Base.Value);
            int at = baseValue.Kind == TypeKind.Shape ? Relations.FindField(baseValue.Fields, "new") : -1;
            if (at < 0) return _t.Func(Array.Empty<FuncParam>(), TypeId.None, result, ci.TypeParams);
            TypeId baseNew = baseValue.Fields[at].Type;
            // 'extends Pool<integer>': the base's parameters are the arguments written there
            var map = new Dictionary<int, TypeId>();
            TypeInfo bi = _t[ci.BaseInstance];
            for (int i = 0; i < ci.Base.TypeParams.Length; i++)
                map[ci.Base.TypeParams[i].Index] = i < bi.Members.Length ? bi.Members[i] : ci.Base.TypeParams[i];
            TypeInfo fn = _t[_t.Resolve(_t.InstantiateFunc(baseNew, map))];
            return _t.Func(fn.Params, fn.VarargParam, result, ci.TypeParams);
        }

        // ------------------------------------------------------------------ the class statement: member bodies

        private void CheckClass(ClassDecl decl)
        {
            if (!_classByDecl.TryGetValue(decl, out ClassInfo? ci)) return;
            ClassInfo? outer = _class;
            _class = ci;
            _resolver.PushTypeParams(decl.TypeParams, ci.TypeParams, resolve: false);
            try
            {
                foreach (MemberNode m in decl.Members)
                {
                    if (m.Kind == MemberKind.Field && m.DefaultValue != null)
                    {
                        ci.Members.TryGetValue(Text(m.Name!), out ClassMember? f);
                        TypeId t = Expr(m.DefaultValue, f?.Type ?? TypeId.None);
                        if (f != null) CheckAssignable(t, f.Type, m.DefaultValue.Span);
                    }
                    if (m.Function == null) continue;
                    bool isStatic = (m.Modifiers & Modifiers.Static) != 0;
                    TypeId self = isStatic ? TypeId.None : ci.Instance;
                    if (m.Kind == MemberKind.Constructor)
                    {
                        CheckConstructor(ci, m);
                        continue;
                    }
                    Function(m.Function, TypeId.None, self, m.Span);
                }
                if (ci.Constructor == null) CheckFieldsAssigned(ci, null);
                CheckInheritance(ci);
                CheckImplements(ci);
            }
            finally
            {
                _resolver.PopTypeParams();
                _class = outer;
            }
        }

        private void CheckConstructor(ClassInfo ci, MemberNode m)
        {
            Block body = m.Function!.Body;
            if (ci.Base != null)
            {
                Stat? first = body.Statements.Count > 0 ? body.Statements[0] : null;
                if (!(first is CallStat cs && cs.Call is CallExpr call && IsSuperNew(call)))
                    Error(4015, TextSpan.FromBounds(m.Span.Start, m.CloseParen),
                        "The constructor of '" + ci.Name + "' must start with 'super.new(...)' (class '" + ci.Base.Name + "' builds the instance).");
            }
            WalkStatements(body, s =>
            {
                if (s is ReturnStat r && r.Values.Count > 0)
                    Error(4014, r.Span, "'new' cannot return a value: it returns the instance.");
            });
            _ctorPending = ci;
            Function(m.Function, TypeId.None, ci.Instance, m.Span);
            CheckFieldsAssigned(ci, body);
        }

        private ClassInfo? _ctorPending; // the next function body is this class's constructor

        private bool IsSuperNew(CallExpr call) =>
            call.Method == null && call.Callee is FieldExpr f && Text(f.Name) == "new" && f.Target is NameExpr n && IsSuperName(n.Name);

        private bool IsSuperName(NameNode n)
        {
            _superNames ??= new HashSet<NameNode>(_bind.Supers);
            return _superNames.Contains(n);
        }

        /// <summary>LN4005: a field with no default whose type has no <c>nil</c> must be assigned in <c>new</c> (outside nested functions).</summary>
        private void CheckFieldsAssigned(ClassInfo ci, Block? ctorBody)
        {
            var assigned = new HashSet<string>(StringComparer.Ordinal);
            if (ctorBody != null)
                WalkStatements(ctorBody, s =>
                {
                    if (!(s is AssignStat a)) return;
                    foreach (Expr target in a.Targets)
                        if (target is FieldExpr f && f.Target is NameExpr n && Text(n.Name) == "self") assigned.Add(Text(f.Name));
                });
            foreach (MemberNode m in ci.Decl.Members)
            {
                if (m.Kind != MemberKind.Field || (m.Modifiers & Modifiers.Static) != 0 || m.DefaultValue != null || m.Optional) continue;
                string name = Text(m.Name!);
                if (assigned.Contains(name) || !ci.Members.TryGetValue(name, out ClassMember? f) || _t.ContainsNil(f.Type) || _t.IsAnyLike(f.Type)) continue;
                Error(4005, m.Name!.Span, "Field '" + name + "' is not assigned in 'new'.");
            }
        }

        /// <summary>Statements of a block and of the blocks nested in it, not of nested functions.</summary>
        private static void WalkStatements(Block block, Action<Stat> visit)
        {
            foreach (Stat s in block.Statements)
            {
                visit(s);
                switch (s)
                {
                    case DoStat d: WalkStatements(d.Body, visit); break;
                    case WhileStat w: WalkStatements(w.Body, visit); break;
                    case RepeatStat r: WalkStatements(r.Body, visit); break;
                    case NumericForStat n: WalkStatements(n.Body, visit); break;
                    case GenericForStat g: WalkStatements(g.Body, visit); break;
                    case IfStat i:
                        foreach (IfClause c in i.Clauses) WalkStatements(c.Body, visit);
                        if (i.Else != null) WalkStatements(i.Else, visit);
                        break;
                }
            }
            if (block.Return != null) visit(block.Return);
        }

        private static bool ReturnsValue(Block body)
        {
            bool found = false;
            WalkStatements(body, s => { if (s is ReturnStat r && r.Values.Count > 0) found = true; });
            return found;
        }

        /// <summary>Overrides (LN4003, LN4004, LN4012), abstract members (LN4001, LN4011).</summary>
        private void CheckInheritance(ClassInfo ci)
        {
            foreach (ClassMember m in ci.Members.Values)
            {
                MemberNode node = m.Node;
                bool marked = (node.Modifiers & Modifiers.Override) != 0;
                ClassMember? inherited = ci.Base != null ? FindMember(ci.Base, m.Name) : null;
                if (m.IsAbstract && !ci.IsAbstract)
                    Error(4011, node.Name!.Span, "Abstract method '" + m.Name + "' in class '" + ci.Name + "': make the class abstract or give the method a body.");
                if (inherited == null)
                {
                    if (marked) Error(4004, node.Name!.Span, "'" + m.Name + "' is marked 'override' but the base class has no '" + m.Name + "'.");
                    continue;
                }
                if (!m.IsMethod || !inherited.IsMethod)
                {
                    if (!(m.IsProperty && inherited.IsProperty))
                        Error(3003, node.Name!.Span, "'" + m.Name + "' is already declared in base class '" + inherited.Owner.Name + "'.");
                    continue;
                }
                if (m.IsStatic != inherited.IsStatic) continue; // static and instance names live in different tables
                if (!marked && !inherited.IsAbstract)
                    Error(4003, node.Name!.Span, "Method '" + m.Name + "' overrides a base method: add 'override'.");
                TypeId mine = WithoutSelf(m.Type), theirs = WithoutSelf(Inherited(ci, inherited));
                if (!_rel.IsAssignable(mine, theirs))
                    Error(4012, node.Name!.Span, "Method '" + m.Name + "' of '" + ci.Name + "' is not compatible with '" + inherited.Owner.Name + "." + m.Name +
                        "': '" + Show(mine) + "' is not assignable to '" + Show(theirs) + "'.");
            }
            if (ci.IsAbstract) return;
            // inherited abstract methods must be implemented somewhere down to this class
            for (ClassInfo? b = ci.Base; b != null; b = b.Base)
                foreach (ClassMember m in b.Members.Values)
                    if (m.IsAbstract && FindMember(ci, m.Name) is ClassMember impl && impl.IsAbstract)
                        Error(4001, ci.Decl.Name.Span, "Class '" + ci.Name + "' does not implement '" + b.Name + "': missing '" + m.Name + "'.");
        }

        /// <summary>The type of an inherited member as seen from <paramref name="ci"/> (base parameters replaced by the arguments of 'extends').</summary>
        private TypeId Inherited(ClassInfo ci, ClassMember m)
        {
            if (ci.BaseInstance.IsNone) return m.Type;
            TypeInfo shape = _t.Info(ci.BaseInstance);
            if (shape.Kind != TypeKind.Shape) return m.Type;
            int at = Relations.FindField(shape.Fields, m.Name);
            return at >= 0 && !m.IsStatic ? shape.Fields[at].Type : m.Type;
        }

        private TypeId WithoutSelf(TypeId fn)
        {
            TypeInfo info = _t.Info(fn);
            if (info.Kind != TypeKind.Func || info.Params.Length == 0 || info.Params[0].Name != "self") return fn;
            var ps = new FuncParam[info.Params.Length - 1];
            Array.Copy(info.Params, 1, ps, 0, ps.Length);
            return _t.Func(ps, info.VarargParam, info.Results, info.TypeParams);
        }

        /// <summary><c>implements I</c>: the instances must have I's members (LN4001) with compatible types (LN4013).</summary>
        private void CheckImplements(ClassInfo ci)
        {
            TypeInfo mine = _t.Info(ci.Instance);
            foreach (TypeNode node in ci.Decl.Implements)
            {
                TypeId iface = _resolver.Resolve(node);
                if (_t.IsAnyLike(iface)) continue;
                TypeInfo info = _t.Info(iface);
                if (info.Kind != TypeKind.Shape)
                {
                    if (!_rel.IsAssignable(ci.Instance, iface))
                        Error(4013, node.Span, "Class '" + ci.Name + "' incorrectly implements '" + Show(iface) + "'.");
                    continue;
                }
                foreach (ShapeField f in info.Fields)
                {
                    int at = mine.Kind == TypeKind.Shape ? Relations.FindField(mine.Fields, f.Name) : -1;
                    if (at < 0)
                    {
                        if (!f.Optional)
                            Error(4001, ci.Decl.Name.Span, "Class '" + ci.Name + "' does not implement '" + Show(iface) + "': missing '" + f.Name + "'.");
                        continue;
                    }
                    if (!_rel.IsAssignable(mine.Fields[at].Type, f.Type))
                        Error(4013, node.Span, "Class '" + ci.Name + "' incorrectly implements '" + Show(iface) + "': '" + f.Name + "' has type '" +
                            Show(mine.Fields[at].Type) + "', not '" + Show(f.Type) + "'.");
                }
            }
        }

        // ------------------------------------------------------------------ uses

        private ClassMember? FindMember(ClassInfo ci, string name)
        {
            for (ClassInfo? at = ci; at != null; at = at.Base)
                if (at.Members.TryGetValue(name, out ClassMember? m)) return m;
            return null;
        }

        /// <summary>The class of an instance type or class value (null otherwise); <paramref name="isValue"/> for the class value.</summary>
        private ClassInfo? ClassOf(TypeId t, out bool isValue)
        {
            isValue = false;
            if (t.IsNone || _classes.Count == 0) return null;
            if (_classByValue.TryGetValue(t.Index, out ClassInfo? v) || _classByValue.TryGetValue(_t.Resolve(t).Index, out v))
            {
                isValue = true;
                return v;
            }
            TypeId decl = _t.ClassDeclaration(t);
            return !decl.IsNone && _classByNode.TryGetValue(decl.Index, out ClassInfo? ci) ? ci : null;
        }

        /// <summary>Visibility (LN4006, LN4007) of <c>x.name</c> where x is a class instance or value.</summary>
        private void CheckAccess(TypeId container, string name, TextSpan span)
        {
            foreach (TypeId part in _t.MembersOf(container))
            {
                ClassInfo? ci = ClassOf(part, out _);
                if (ci == null) continue;
                ClassMember? m = name == "new" ? null : FindMember(ci, name);
                if (m == null) continue;
                if ((m.Visibility & Modifiers.Private) != 0 && _class != m.Owner)
                    Error(4006, span, "'" + name + "' is private to class '" + m.Owner.Name + "'.");
                else if ((m.Visibility & Modifiers.Protected) != 0 && (_class == null || !Derives(_class, m.Owner)))
                    Error(4007, span, "'" + name + "' is protected: only '" + m.Owner.Name + "' and its subclasses can use it.");
                return;
            }
        }

        private static bool Derives(ClassInfo sub, ClassInfo super)
        {
            for (ClassInfo? at = sub; at != null; at = at.Base)
                if (at == super) return true;
            return false;
        }

        /// <summary>Whether <c>self.name = v</c> may write a read-only field: in the constructor of the class that declares it.</summary>
        private bool WritesReadonlyInConstructor(TypeId container, string name, Expr targetExpr)
        {
            if (_fn.Constructor == null || !(targetExpr is NameExpr n) || Text(n.Name) != "self") return false;
            ClassInfo? ci = ClassOf(container, out bool isValue);
            return ci == _fn.Constructor && !isValue && ci.Members.TryGetValue(name, out ClassMember? m) && m.Node.Kind == MemberKind.Field;
        }

        /// <summary>The type of <c>super</c>: the base class value (null when the name is not a <c>super</c>).</summary>
        private TypeId? SuperType(NameNode name)
        {
            if (_bind.Supers.Count == 0 || !IsSuperName(name)) return null;
            return _class?.Base?.Value ?? _t.Error;
        }

        /// <summary><c>super:m(a)</c> calls the base's method with this instance; <c>X.new()</c> refuses abstract classes (LN4002).</summary>
        /// <summary><c>x.name</c> read, <paramref name="container"/> being the type of x (narrowed fields first).</summary>
        private TypeId FieldValue(FieldExpr f, TypeId container)
        {
            if (_flow.Count > 0 && Target(f.Target) is Symbol owner &&
                _paths.TryGetValue((owner, Text(f.Name)), out Symbol? path) && _flow.TryGet(path, out TypeId narrowed))
                return narrowed;
            return Member(container, Text(f.Name), f.Name.Span);
        }

        private bool ClassCall(CallExpr c, TypeId expected, out TypePack result)
        {
            result = default;
            if (_classes.Count == 0) return false;
            if (c.Method == null && c.Callee is FieldExpr mf && Text(mf.Name) != "new" && !(mf.Target is NameExpr st && IsSuperName(st.Name)))
            {
                TypeId container = Expr(mf.Target);
                TypeId fn = FieldValue(mf, container);
                if (c.Arguments.Count == 0 && ClassOf(container, out bool isValue) is ClassInfo ci && !isValue &&
                    FindMember(ci, Text(mf.Name)) is ClassMember m && m.IsMethod && !m.IsStatic)
                {
                    Error(4009, c.Span, "Method called with '.': write '" + _src.ToString(mf.Target.Span) + ":" + m.Name + "(...)' or pass self.");
                    result = new TypePack(new[] { _t.Error }, TypeId.None);
                    return true;
                }
                result = Invoke(fn, c, TypeId.None, expected);
                return true;
            }
            if (c.Method != null && c.Callee is NameExpr sn && IsSuperName(sn.Name) && _class?.Base != null)
            {
                TypeId fn = Member(_class.BaseInstance, Text(c.Method), c.Method.Span);
                result = Invoke(fn, c, _class.Instance, expected);
                return true;
            }
            if (c.Method == null && c.Callee is FieldExpr f && Text(f.Name) == "new" && !(f.Target is NameExpr tn && IsSuperName(tn.Name)))
            {
                TypeId target = Expr(f.Target);
                if (ClassOf(target, out bool isValue) is ClassInfo ci && isValue && ci.IsAbstract)
                    Error(4002, f.Span, "Cannot create an instance of abstract class '" + ci.Name + "'.");
                result = Invoke(Member(target, "new", f.Name.Span), c, TypeId.None, expected);
                return true;
            }
            return false;
        }

        /// <summary>Operators on class instances through their metamethods (<c>__add</c>, <c>__lt</c>...); null when none applies.</summary>
        private TypeId? ClassOperator(BinaryExpr b, TypeId l, TypeId r)
        {
            if (_classes.Count == 0 || (int)b.Op >= MetamethodOfBinary.Length || MetamethodOfBinary[(int)b.Op] == null) return null;
            string name = MetamethodOfBinary[(int)b.Op];
            bool swap = b.Op == TokenKind.Greater || b.Op == TokenKind.GreaterEqual; // a > b is b < a
            TypeId first = swap ? r : l, second = swap ? l : r;
            TypeId fn = Metamethod(first, name);
            if (fn.IsNone) fn = Metamethod(second, name);
            if (fn.IsNone) return null;
            TypeInfo info = _t.Info(fn);
            if (info.Params.Length >= 1 && !_rel.IsAssignable(first, info.Params[0].Type) ||
                info.Params.Length >= 2 && !_rel.IsAssignable(second, info.Params[1].Type))
                return OperatorError(b, l, r);
            bool comparison = name == "__lt" || name == "__le";
            if (comparison) return _t.Boolean;
            return info.Results.Count > 0 ? info.Results.Types[0] : info.Results.HasTail ? info.Results.Tail : _t.Nil;
        }

        private TypeId? ClassUnary(UnaryExpr u, TypeId t)
        {
            if (_classes.Count == 0) return null;
            string? name = u.Op == TokenKind.Minus ? "__unm" : u.Op == TokenKind.Hash ? "__len" : u.Op == TokenKind.Tilde ? "__bnot" : null;
            if (name == null) return null;
            if (!_t.IsClass(t)) return null;
            TypeId fn = Metamethod(t, name);
            if (fn.IsNone) return u.Op == TokenKind.Hash ? _t.Integer : (TypeId?)null; // '#' on a table without __len is its border
            TypeInfo info = _t.Info(fn);
            return info.Results.Count > 0 ? info.Results.Types[0] : info.Results.HasTail ? info.Results.Tail : _t.Nil;
        }

        private TypeId Metamethod(TypeId t, string name)
        {
            if (!_t.IsClass(t)) return TypeId.None;
            TypeInfo shape = _t.Info(t);
            if (shape.Kind != TypeKind.Shape) return TypeId.None;
            int at = Relations.FindField(shape.Fields, name);
            if (at < 0 || _t.Info(shape.Fields[at].Type).Kind != TypeKind.Func) return TypeId.None;
            return shape.Fields[at].Type;
        }
    }
}
