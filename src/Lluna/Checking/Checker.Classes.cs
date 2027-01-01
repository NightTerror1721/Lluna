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
        internal sealed class ClassInfo
        {
            public ClassInfo(ClassDecl decl, SourceText source, string name, TypeId alias)
            {
                Source = source;
                Decl = decl;
                Name = name;
                Alias = alias;
            }

            public ClassDecl Decl { get; }
            public SourceText Source { get; }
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
            public TypeId SuperValue = TypeId.None; // the base class value seen from this class (base parameters replaced)

            public bool IsAbstract => Decl.IsAbstract;
        }

        internal sealed class ClassMember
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

            /// <summary>A method without written results: <see cref="Type"/> is pending until its body is checked.</summary>
            public bool Pending;
            public bool IsStatic => (Node.Modifiers & Modifiers.Static) != 0;
            public bool IsAbstract => (Node.Modifiers & Modifiers.Abstract) != 0;
            public bool IsMethod => Node.Kind == MemberKind.Method;
            public bool IsProperty => Node.Kind == MemberKind.Getter || Node.Kind == MemberKind.Setter;
            public Modifiers Visibility => Node.Modifiers & (Modifiers.Private | Modifiers.Protected);
        }

        private readonly List<ClassInfo> _classes = new List<ClassInfo>();
        /// <summary>Classes by instance type and by value type, shared by the modules of one compilation.</summary>
        internal sealed class ClassRegistry
        {
            public readonly Dictionary<int, ClassInfo> ByNode = new Dictionary<int, ClassInfo>();
            public readonly Dictionary<int, ClassInfo> ByValue = new Dictionary<int, ClassInfo>();
        }

        private Dictionary<int, ClassInfo> _classByNode => _registry.ByNode;
        private Dictionary<int, ClassInfo> _classByValue => _registry.ByValue;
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
            var ci = new ClassInfo(decl, _src, name, alias);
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
                TypeId outerSelf = _resolver.SelfMeaning;
                try
                {
                    if (_exprTypes != null && _src.DocCommentBefore(ci.Decl.Span.Start) is string classDoc) _docsHere["T:" + ci.Name] = classDoc;
                    foreach (MemberNode m in ci.Decl.Members)
                    {
                        if (m.Name != null) MarkHere("M:" + ci.Name + "#" + Text(m.Name), GlobalEnvironment.DeprecationOf(_src, m.Attributes));
                        if (m.Name != null && _exprTypes != null && _src.DocCommentBefore(m.Span.Start) is string doc) _docsHere["M:" + ci.Name + "#" + Text(m.Name)] = doc;
                        // 'self' in an instance member is the receiver's type, resolved at each access (plan §12.1)
                        _resolver.SelfMeaning = IsInstanceMember(m) ? _t.SelfType : TypeId.None;
                        DeclareMember(ci, m, self, fields, values);
                    }
                }
                finally { _resolver.SelfMeaning = outerSelf; }
                // 'new': written, inherited from the base (default constructor), or none
                TypeId ctor;
                if (ci.Constructor != null && IsRecord(ci))
                    Error(4027, TextSpan.FromBounds(ci.Constructor.Node.Span.Start, ci.Constructor.Node.OpenParen),
                        "A '@record' class gets its 'new' from its fields: it cannot write one.");
                if (IsRecord(ci)) ctor = RecordConstructor(ci); // also over a written 'new' (LN4027): calls see the fields
                else if (ci.Constructor != null) ctor = ci.Constructor.Type;
                else ctor = DefaultConstructor(ci);
                Put(values, new ShapeField("new", ctor, false, true));
                _t.SetClass(ci.Instance, _t.Shape(fields.ToArray(), TypeId.None, TypeId.None), ci.BaseInstance);
                ci.Value = _t.NewAlias("typeof " + ci.Name);
                _t.SetAliasTarget(ci.Value, _t.Shape(values.ToArray(), TypeId.None, TypeId.None));
                _origins?.Type(_t, ci.Alias, _src, ci.Decl.Name);
                _origins?.Members(ci.Instance, ci.Decl.Members, _src, ci.Name);
                _origins?.Members(ci.Value, ci.Decl.Members, _src, ci.Name);
                _origins?.Members(_t.Resolve(ci.Value), ci.Decl.Members, _src, ci.Name); // through another name or another file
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
                if (!decl.IsNone)
                    Error(4010, ci.Decl.Extends!.Span, "Class '" + ci.Name + "' cannot extend '" + Show(baseType) +
                        "': it is a declared class (a host class or a .d.lluna module's), and only Lluna classes can be extended.");
                else if (!_t.IsAnyLike(baseType))
                    Error(4010, ci.Decl.Extends!.Span, "Class '" + ci.Name + "' can only extend a class, not '" + Show(baseType) + "'.");
                return;
            }
            if (b.Resolving)
            {
                Error(4010, ci.Decl.Name.Span, "Class '" + ci.Name + "' cannot extend itself (circular inheritance).");
                return;
            }
            ResolveClass(b);
            if (ReferenceEquals(b.Source, ci.Source) && b.Decl.Span.Start > ci.Decl.Span.Start)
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

        private static bool IsInstanceMember(MemberNode m) => (m.Modifiers & Modifiers.Static) == 0 && m.Kind != MemberKind.Constructor;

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
            CheckModifiers(m);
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
            if (name == "__index" || name == "__newindex" || name == "__get" || name == "__set" || name == "__init")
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
                ci.Members[name] = new ClassMember(m, ci, name, fn) { Pending = _t[fn].Pending };
                Put(values, new ShapeField(name, fn, false, true));
                return;
            }
            TypeId method = Signature(m, self, null, Array.Empty<TypeId>());
            ci.Members[name] = new ClassMember(m, ci, name, method) { Pending = _t[method].Pending };
            Put(fields, new ShapeField(name, method, false, false)); // writable, as in Lua (and so it fits interfaces)
            // on the class value the method is generic in the class's parameters: 'Pool.add(p, x)' infers T from p
            Put(values, new ShapeField(name, ci.TypeParams.Length == 0 ? method : Generic(method, ci.TypeParams), false, true));
        }

        /// <summary>LN4024: modifiers that mean nothing on a member kind (<c>static get</c>, <c>abstract</c> field...).</summary>
        private void CheckModifiers(MemberNode m)
        {
            Modifiers refused, mods = m.Modifiers;
            string what;
            switch (m.Kind)
            {
                case MemberKind.Constructor: refused = Modifiers.Static | Modifiers.Abstract | Modifiers.Override | Modifiers.Readonly; what = "'new'"; break;
                case MemberKind.Getter: case MemberKind.Setter: refused = Modifiers.Static | Modifiers.Abstract | Modifiers.Readonly; what = "a property"; break;
                case MemberKind.Field: refused = Modifiers.Abstract | Modifiers.Override; what = "a field"; break;
                case MemberKind.Method: refused = Modifiers.Readonly; what = "a method"; break;
                default: return;
            }
            Modifiers bad = mods & refused;
            if (bad == Modifiers.None) return;
            string word = (bad & Modifiers.Static) != 0 ? "static" : (bad & Modifiers.Abstract) != 0 ? "abstract" : (bad & Modifiers.Override) != 0 ? "override" : "readonly";
            int end = m.Name != null ? m.Name.Span.End : m.OpenParen >= 0 ? m.OpenParen : m.Span.End;
            Error(4024, TextSpan.FromBounds(m.Span.Start, end), "Modifier '" + word + "' is not allowed on " + what + ".");
        }

        private TypeId Generic(TypeId fn, TypeId[] typeParams)
        {
            TypeInfo info = _t[fn];
            if (info.Kind != TypeKind.Func) return fn;
            var all = new TypeId[typeParams.Length + info.TypeParams.Length];
            typeParams.CopyTo(all, 0);
            info.TypeParams.CopyTo(all, typeParams.Length);
            return info.Pending ? _t.PendingCopy(fn, all) : _t.Func(info.Params, info.VarargParam, info.Results, all);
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
                var earlier = new List<(Symbol, TypeId)>(); // what an untyped default sees: 'self' and the parameters before it
                if (self is FuncParam s)
                {
                    ps.Add(s);
                    if (m.Function != null && _bind.SelfParameters.TryGetValue(m.Function, out Symbol? selfSymbol)) earlier.Add((selfSymbol, s.Type));
                }
                TypeId vararg = TypeId.None;
                foreach (Param p in m.Parameters)
                {
                    TypeId type = p.Type != null ? _resolver.Resolve(p.Type)
                        : p.Default != null ? DefaultType(p.Default, earlier) : _t.Any;
                    if (p.IsVararg) { vararg = type; continue; }
                    ps.Add(new FuncParam(p.Name != null ? Text(p.Name) : null, type, p.Optional || p.Default != null));
                    if (p.Name != null && _bind.Declarations.TryGetValue(p.Name, out Symbol? ps2)) earlier.Add((ps2, p.Optional ? _t.Optional(type) : type));
                }
                bool returnsValue = results == null && m.Returns == null && m.Body != null && ReturnsValue(m.Body);
                TypePack pack = results ?? (m.Returns != null ? _resolver.Pack(m.Returns) : returnsValue ? _t.AnyPack : TypePack.Empty);
                var tps = new TypeId[outerTypeParams.Length + own.Length];
                outerTypeParams.CopyTo(tps, 0);
                own.CopyTo(tps, outerTypeParams.Length);
                // strict files infer a method's results from its body when it checks (until then they are 'any...')
                if (returnsValue && _strict && (m.Modifiers & Modifiers.Abstract) == 0) return _t.PendingFunc(ps.ToArray(), vararg, pack, tps);
                return _t.Func(ps.ToArray(), vararg, pack, tps);
            }
            finally
            {
                _resolver.PopTypeParams();
            }
        }

        /// <summary>Whether a class has <c>@record</c> (v0.10, plan §12.6 D7).</summary>
        internal static bool IsRecord(ClassInfo ci)
        {
            foreach (AttributeNode a in ci.Decl.Attributes)
                if (ci.Source.ToString(a.Name.Span) == "record") return true;
            return false;
        }

        /// <summary>
        /// The <c>new</c> of a <c>@record</c> class without one: <c>new(fields: { a: A, b?: B })</c>, a field optional when it has a
        /// default, is optional or may be nil; a base (another record) adds its own fields. The table is optional when every field is.
        /// </summary>
        private TypeId RecordConstructor(ClassInfo ci)
        {
            var result = new TypePack(new[] { ci.Instance }, TypeId.None);
            var fields = new List<ShapeField>();
            if (ci.Base != null)
            {
                if (!IsRecord(ci.Base))
                    Error(4028, ci.Decl.Extends!.Span, "A '@record' class can only extend another '@record' class ('" + ci.Base.Name + "' is not one).");
                else
                {
                    TypeInfo baseNew = _t.Info(DefaultConstructor(ci));
                    if (baseNew.Params.Length == 1 && _t.Info(baseNew.Params[0].Type) is TypeInfo shape && shape.Kind == TypeKind.Shape)
                        fields.AddRange(shape.Fields);
                }
            }
            foreach (MemberNode m in ci.Decl.Members)
            {
                if (m.Kind != MemberKind.Field || (m.Modifiers & Modifiers.Static) != 0 || m.Name == null) continue;
                if (!ci.Members.TryGetValue(Text(m.Name), out ClassMember? f) || f.Node != m) continue;
                TypeId type = _t.SubstituteSelf(f.Type, ci.Instance);
                bool optional = m.DefaultValue != null || m.Optional || _t.ContainsNil(type) || _t.IsAnyLike(type);
                Put(fields, new ShapeField(Text(m.Name), type, optional, false));
            }
            bool allOptional = true;
            foreach (ShapeField f in fields) allOptional &= f.Optional;
            fields.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            TypeId table = _t.Shape(fields.ToArray(), TypeId.None, TypeId.None);
            return _t.Func(new[] { new FuncParam("fields", table, allOptional) }, TypeId.None, result, ci.TypeParams);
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
            if (ci.Base != null && !ReferenceEquals(ci.Base.Source, _src))
            {
                if (ForeignClass(ci.Base, decl.Extends!.Span) is string baseExpr) _baseExprs[decl] = baseExpr;
            }
            else if (ci.Base != null) _baseExprs[decl] = ci.Base.Name; // also through an alias ('type B2 = Base')
            ClassInfo? outer = _class;
            _class = ci;
            _resolver.PushTypeParams(decl.TypeParams, ci.TypeParams, resolve: false);
            TypeId outerSelf = _resolver.SelfMeaning;
            try
            {
                InferMethods(ci, decl);
                foreach (MemberNode m in decl.Members)
                {
                    _resolver.SelfMeaning = IsInstanceMember(m) ? ci.Instance : TypeId.None; // in its own bodies 'self' is the class
                    if (m.Kind == MemberKind.Field && m.DefaultValue != null)
                    {
                        ci.Members.TryGetValue(Text(m.Name!), out ClassMember? f);
                        TypeId fieldType = f != null ? _t.SubstituteSelf(f.Type, ci.Instance) : TypeId.None;
                        TypeId t = Expr(m.DefaultValue, fieldType);
                        if (f != null) CheckAssignable(t, fieldType, m.DefaultValue.Span);
                        if ((m.Modifiers & Modifiers.Static) == 0) CheckDefaultNotHidden(ci, m);
                    }
                    if (m.Function == null) continue;
                    bool isStatic = (m.Modifiers & Modifiers.Static) != 0;
                    TypeId self = isStatic ? TypeId.None : ci.Instance;
                    if (m.Kind == MemberKind.Constructor)
                    {
                        if (ci.Constructor?.Node == m) CheckConstructor(ci, m);
                        continue;
                    }
                    if (m.Name != null && ci.Members.TryGetValue(Text(m.Name), out ClassMember? method) && method.Pending && method.Node == m)
                    {
                        CheckMethod(ci, m, method);
                        continue;
                    }
                    bool outerStatic = _inStatic;
                    _inStatic = isStatic;
                    try { Function(m.Function, TypeId.None, self, m.Span); }
                    finally { _inStatic = outerStatic; }
                }
                foreach (ClassMember member in ci.Members.Values)
                    if (member.Pending && member.Owner == ci)
                    {
                        _t.Settle(member.Type);
                        member.Pending = false;
                    }
                _resolver.SelfMeaning = outerSelf;
                if (ci.Constructor == null && !IsRecord(ci)) CheckFieldsAssigned(ci, null);
                CheckInheritance(ci);
                CheckImplements(ci);
            }
            finally
            {
                _resolver.SelfMeaning = outerSelf;
                _resolver.PopTypeParams();
                _class = outer;
            }
        }

        private int _methodPrepass; // inside InferMethods' first passes

        /// <summary>
        /// Methods without written results (plan §12.1): first passes give each one results its siblings can use, until
        /// none changes (a chain <c>a → b → c</c> needs a pass per link). Results start unknown, so that a call to a
        /// sibling not inferred yet does not count (mutual recursion: the returns that do not use it decide); a method
        /// whose every return waits on a sibling that waits on it gets LN2020.
        /// </summary>
        private void InferMethods(ClassInfo ci, ClassDecl decl)
        {
            var methods = new List<(MemberNode Node, ClassMember Member)>();
            foreach (MemberNode m in decl.Members)
                if (m.Function != null && m.Name != null && ci.Members.TryGetValue(Text(m.Name), out ClassMember? cm) && cm.Pending && cm.Node == m)
                    methods.Add((m, cm));
            if (methods.Count < 2) return;
            foreach (var (_, cm) in methods) SetPendingResults(cm.Type, UnknownResults);
            _methodPrepass++;
            try
            {
                for (int pass = 0; pass <= methods.Count; pass++)
                {
                    bool changed = false;
                    foreach (var (m, cm) in methods)
                    {
                        TypePack before = _t[cm.Type].Results;
                        Speculate(() => CheckMethod(ci, m, cm));
                        if (!SamePack(before, _t[cm.Type].Results)) changed = true;
                    }
                    if (!changed) break;
                }
            }
            finally
            {
                _methodPrepass--;
            }
            _bind.Declarations.TryGetValue(decl.Name, out Symbol? classSymbol);
            foreach (var (m, cm) in methods)
            {
                if (!IsUnknownResults(_t[cm.Type].Results)) continue;
                SetPendingResults(cm.Type, _t.AnyPack);
                Symbol? selfSymbol = null;
                if ((m.Modifiers & Modifiers.Static) == 0) _bind.SelfParameters.TryGetValue(m.Function!, out selfSymbol);
                foreach (var (other, om) in methods)
                    if (!ReferenceEquals(other, m) && Mentions(m.Function!.Body, new Recursion(classSymbol, om.Name, selfSymbol, om.Type)))
                    {
                        Error(2020, m.Name!.Span, "Cannot infer the results of method '" + ci.Name + ":" + cm.Name + "': every return uses the result of '" +
                            om.Name + "', which uses it. Write them: '" + cm.Name + "(...): T'.");
                        break;
                    }
            }
        }

        /// <summary>A method without written results: its body gives the results of its (pending) function type.</summary>
        private void CheckMethod(ClassInfo ci, MemberNode m, ClassMember method)
        {
            bool isStatic = (m.Modifiers & Modifiers.Static) != 0;
            TypeId outerMeaning = _resolver.SelfMeaning;
            bool outerStatic = _inStatic;
            _resolver.SelfMeaning = isStatic ? TypeId.None : ci.Instance;
            _inStatic = isStatic;
            try
            {
                TypeId fn = Function(m.Function!, TypeId.None, isStatic ? TypeId.None : ci.Instance, m.Span, method: method);
                if (_t[fn].Kind == TypeKind.Func) SetPendingResults(method.Type, _t[fn].Results);
            }
            finally
            {
                _inStatic = outerStatic;
                _resolver.SelfMeaning = outerMeaning;
            }
        }

        private bool _inStatic; // checking a static method (no 'self' for 'super:m()')
        private CallExpr? _firstSuperNew; // the 'super.new(...)' that starts the constructor being checked

        private void CheckConstructor(ClassInfo ci, MemberNode m)
        {
            Block body = m.Function!.Body;
            CallExpr? outerFirst = _firstSuperNew;
            _firstSuperNew = null;
            if (ci.Base != null)
            {
                Stat? first = body.Statements.Count > 0 ? body.Statements[0] : null;
                if (first is CallStat cs && cs.Call is CallExpr call && IsSuperNew(call)) _firstSuperNew = call;
                else
                    Error(4015, TextSpan.FromBounds(m.Span.Start, m.CloseParen),
                        "The constructor of '" + ci.Name + "' must start with 'super.new(...)' (class '" + ci.Base.Name + "' initialises the instance).");
            }
            WalkStatements(body, s =>
            {
                if (s is ReturnStat r && r.Values.Count > 0)
                    Error(4014, r.Span, "'new' cannot return a value: it returns the instance.");
            });
            _ctorPending = ci;
            try { Function(m.Function, TypeId.None, ci.Instance, m.Span); }
            finally { _firstSuperNew = outerFirst; }
            if (!IsRecord(ci)) CheckFieldsAssigned(ci, body); // a record's written 'new' is LN4027 already
        }

        /// <summary>LN4021: a field default runs inside 'new', where its parameters hide the names the default means.</summary>
        private void CheckDefaultNotHidden(ClassInfo ci, MemberNode field)
        {
            if (ci.Constructor == null) return;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Param p in ci.Constructor.Node.Parameters)
                if (p.Name != null) names.Add(Text(p.Name));
            if (names.Count == 0) return;
            var used = new List<NameExpr>();
            CollectNames(field.DefaultValue!, used);
            foreach (NameExpr n in used)
                if (names.Contains(Text(n.Name)))
                {
                    Error(4021, n.Span, "The default of field '" + Text(field.Name!) + "' uses '" + Text(n.Name) +
                        "', which a parameter of 'new' hides (defaults are set inside 'new').");
                    return;
                }
        }

        private static void CollectNames(Expr? e, List<NameExpr> into)
        {
            switch (e)
            {
                case NameExpr n: into.Add(n); break;
                case FieldExpr f: CollectNames(f.Target, into); break;
                case IndexExpr x: CollectNames(x.Target, into); CollectNames(x.Key, into); break;
                case CallExpr c: CollectNames(c.Callee, into); foreach (Expr a in c.Arguments) CollectNames(a, into); break;
                case BinaryExpr b: CollectNames(b.Left, into); CollectNames(b.Right, into); break;
                case UnaryExpr u: CollectNames(u.Operand, into); break;
                case ParenExpr p: CollectNames(p.Inner, into); break;
                case CastExpr c: CollectNames(c.Operand, into); break;
                case IsExpr i: CollectNames(i.Operand, into); break;
                case NonNilExpr nn: CollectNames(nn.Operand, into); break;
                case TableExpr t:
                    foreach (TableField f in t.Fields) { CollectNames(f.Key, into); CollectNames(f.Value, into); }
                    break;
                case TemplateExpr te:
                    foreach (Expr v in te.Values) CollectNames(v, into);
                    break;
            }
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
            // the fields assigned on every way out of 'new' (its end and its returns; a path ending in error() does not count)
            HashSet<string>? assigned = null;
            void Exit(HashSet<string> set)
            {
                if (assigned == null) assigned = new HashSet<string>(set, StringComparer.Ordinal);
                else assigned.IntersectWith(set);
            }
            if (ctorBody != null)
            {
                HashSet<string>? end = Assigned(ctorBody, new HashSet<string>(StringComparer.Ordinal), Exit);
                if (end != null) Exit(end);
            }
            assigned ??= ctorBody != null ? null : new HashSet<string>(StringComparer.Ordinal);
            if (assigned == null) return; // every path raises an error
            foreach (MemberNode m in ci.Decl.Members)
            {
                if (m.Kind != MemberKind.Field || (m.Modifiers & Modifiers.Static) != 0 || m.DefaultValue != null || m.Optional) continue;
                string name = Text(m.Name!);
                if (assigned.Contains(name) || !ci.Members.TryGetValue(name, out ClassMember? f) || _t.ContainsNil(f.Type) || _t.IsAnyLike(f.Type)) continue;
                Error(4005, m.Name!.Span, "Field '" + name + "' is not assigned in 'new'.");
            }
        }

        /// <summary>The <c>self.x</c> assigned when the block completes (null when it never does); returns are passed to <paramref name="exit"/>.</summary>
        private HashSet<string>? Assigned(Block block, HashSet<string> current, Action<HashSet<string>> exit)
        {
            foreach (Stat s in block.Statements)
            {
                switch (s)
                {
                    case AssignStat a:
                        foreach (Expr target in a.Targets)
                            if (target is FieldExpr f && f.Target is NameExpr n && Text(n.Name) == "self") current.Add(Text(f.Name));
                        break;
                    // 'self.x += 1' reads x first: it assigns nothing that was not assigned before
                    case CallStat c when c.Call is CallExpr call && call.Method == null && call.Callee is NameExpr fn && Text(fn.Name) == "error":
                        return null;
                    case ReturnStat r:
                        exit(current);
                        return null;
                    case BreakStat _: case GotoStat _: case ContinueStat _:
                        return null;
                    case DoStat d:
                    {
                        HashSet<string>? r = Assigned(d.Body, current, exit);
                        if (r == null) return null;
                        current = r;
                        break;
                    }
                    case IfStat i:
                    {
                        HashSet<string>? all = null;
                        bool completes = false;
                        void Join(HashSet<string>? r)
                        {
                            if (r == null) return;
                            completes = true;
                            if (all == null) all = r;
                            else all.IntersectWith(r);
                        }
                        foreach (IfClause clause in i.Clauses) Join(Assigned(clause.Body, new HashSet<string>(current, StringComparer.Ordinal), exit));
                        Join(i.Else != null ? Assigned(i.Else, new HashSet<string>(current, StringComparer.Ordinal), exit) : new HashSet<string>(current, StringComparer.Ordinal));
                        if (!completes) return null;
                        current = all!;
                        break;
                    }
                    case MatchStat ms:
                    {
                        // like an 'if': every arm (and the else, or the fall-through without one) must assign
                        HashSet<string>? all = null;
                        bool completes = false;
                        void JoinArm(HashSet<string>? r)
                        {
                            if (r == null) return;
                            completes = true;
                            if (all == null) all = r;
                            else all.IntersectWith(r);
                        }
                        foreach (MatchArm arm in ms.Arms) JoinArm(Assigned(arm.Body, new HashSet<string>(current, StringComparer.Ordinal), exit));
                        if (ms.Else != null) JoinArm(Assigned(ms.Else, new HashSet<string>(current, StringComparer.Ordinal), exit));
                        else if (!_exhaustive.Contains(ms)) JoinArm(new HashSet<string>(current, StringComparer.Ordinal));
                        if (!completes) return null;
                        current = all!;
                        break;
                    }
                    case WhileStat w: Assigned(w.Body, new HashSet<string>(current, StringComparer.Ordinal), exit); break;
                    case NumericForStat nf: Assigned(nf.Body, new HashSet<string>(current, StringComparer.Ordinal), exit); break;
                    case GenericForStat gf: Assigned(gf.Body, new HashSet<string>(current, StringComparer.Ordinal), exit); break;
                    case RepeatStat rp: Assigned(rp.Body, new HashSet<string>(current, StringComparer.Ordinal), exit); break; // may break early
                }
            }
            if (block.Return != null)
            {
                exit(current);
                return null;
            }
            return current;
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
                    case MatchStat ms:
                        foreach (MatchArm arm in ms.Arms) WalkStatements(arm.Body, visit);
                        if (ms.Else != null) WalkStatements(ms.Else, visit);
                        break;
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
                if (m.IsAbstract && m.IsMethod && !ci.IsAbstract)
                    Error(4011, node.Name!.Span, "Abstract method '" + m.Name + "' in class '" + ci.Name + "': make the class abstract or give the method a body.");
                if (inherited == null)
                {
                    if (marked) Error(4004, node.Name!.Span, "'" + m.Name + "' is marked 'override' but the base class has no '" + m.Name + "'.");
                    continue;
                }
                if (m.IsProperty && inherited.IsProperty)
                {
                    TypeId theirsP = Inherited(ci, inherited);
                    bool both = m.HasSetter || inherited.HasSetter;
                    if (both ? !_rel.IsEquivalent(m.Type, theirsP) : !_rel.IsAssignable(m.Type, theirsP))
                        Error(4012, node.Name!.Span, "Property '" + m.Name + "' of '" + ci.Name + "' is not compatible with '" + inherited.Owner.Name + "." + m.Name +
                            "': '" + Show(m.Type) + "' is not " + (both ? "the same as" : "assignable to") + " '" + Show(theirsP) + "'.");
                    continue;
                }
                if (!m.IsMethod || !inherited.IsMethod || m.IsStatic != inherited.IsStatic)
                {
                    // static and instance members share the class table: one hides the other
                    Error(3003, node.Name!.Span, "'" + m.Name + "' is already declared in base class '" + inherited.Owner.Name + "'.");
                    continue;
                }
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
                    ClassMember? member = FindMember(ci, f.Name);
                    string? why = member != null && member.Visibility != Modifiers.None ? "'" + f.Name + "' is " + ((member.Visibility & Modifiers.Private) != 0 ? "private" : "protected")
                        : mine.Fields[at].Readonly && !f.Readonly ? "'" + f.Name + "' is read-only"
                        : mine.Fields[at].Optional && !f.Optional ? "'" + f.Name + "' is optional" : null;
                    if (why != null)
                    {
                        Error(4013, node.Span, "Class '" + ci.Name + "' incorrectly implements '" + Show(iface) + "': " + why + ".");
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
            if (t.IsNone || _classByNode.Count == 0) return null;
            if (_classByValue.TryGetValue(t.Index, out ClassInfo? v) || _classByValue.TryGetValue(_t.Resolve(t).Index, out v))
            {
                isValue = true;
                return v;
            }
            TypeId decl = _t.ClassDeclaration(t);
            return !decl.IsNone && _classByNode.TryGetValue(decl.Index, out ClassInfo? ci) ? ci : null;
        }

        /// <summary>Visibility (LN4006, LN4007) of <c>x.name</c> where x is a class instance or value.</summary>
        private void CheckAccess(TypeId container, string name, TextSpan span, bool read)
        {
            foreach (TypeId part in _t.MembersOf(container))
            {
                ClassInfo? ci = ClassOf(part, out _);
                if (ci == null) continue;
                ClassMember? m = name == "new" ? null : FindMember(ci, name);
                if (m == null) continue;
                if ((m.Visibility & Modifiers.Private) != 0 && _class != m.Owner)
                {
                    Error(4006, span, "'" + name + "' is private to class '" + m.Owner.Name + "'.");
                    return;
                }
                if ((m.Visibility & Modifiers.Protected) != 0 && (_class == null || !Derives(_class, m.Owner)))
                {
                    Error(4007, span, "'" + name + "' is protected: only '" + m.Owner.Name + "' and its subclasses can use it.");
                    return;
                }
                if (read && m.IsProperty && !m.HasGetter)
                {
                    Error(4025, span, "Property '" + name + "' has no getter: it can only be assigned.");
                    return;
                }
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
            ClassInfo? ci = _class;
            if (ci?.Base == null) return _t.Error;
            if (ci.SuperValue.IsNone) ci.SuperValue = SuperValueOf(ci);
            return ci.SuperValue;
        }

        /// <summary>The base class value with the base's parameters replaced by the arguments of 'extends' (<c>Pool&lt;integer&gt;</c>).</summary>
        private TypeId SuperValueOf(ClassInfo ci)
        {
            ClassInfo b = ci.Base!;
            if (b.TypeParams.Length == 0) return b.Value;
            TypeInfo bi = _t[ci.BaseInstance];
            var map = new Dictionary<int, TypeId>();
            for (int i = 0; i < b.TypeParams.Length; i++) map[b.TypeParams[i].Index] = i < bi.Members.Length ? bi.Members[i] : b.TypeParams[i];
            TypeInfo value = _t.Info(b.Value);
            if (value.Kind != TypeKind.Shape) return b.Value;
            var fields = new ShapeField[value.Fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                ShapeField f = value.Fields[i];
                TypeInfo fi = _t[f.Type];
                TypeId type;
                if (fi.Kind == TypeKind.Func && fi.TypeParams.Length >= b.TypeParams.Length && b.TypeParams.Length > 0 && fi.TypeParams[0] == b.TypeParams[0])
                {
                    // generic in the class's parameters: instantiate those, keep the method's own
                    TypeInfo inst = _t[_t.Resolve(_t.InstantiateFunc(f.Type, map))];
                    var own = new TypeId[fi.TypeParams.Length - b.TypeParams.Length];
                    System.Array.Copy(fi.TypeParams, b.TypeParams.Length, own, 0, own.Length);
                    type = _t.Func(inst.Params, inst.VarargParam, inst.Results, own);
                }
                else type = _t.Substitute(f.Type, map);
                fields[i] = new ShapeField(f.Name, type, f.Optional, f.Readonly);
            }
            return _t.Shape(fields, value.Key, value.Value);
        }

        /// <summary><c>x.name</c> read, <paramref name="container"/> being the type of x (narrowed fields first).</summary>
        private TypeId FieldValue(FieldExpr f, TypeId container)
        {
            Deprecation(f.Target, container, Text(f.Name), f.Name.Span);
            // a narrowed path ('if u?.a == nil', 'if t.a then'): only when its owner is not nil here, or the link is '?.'
            if (_flow.Count > 0 && (f.Optional || !_t.ContainsNil(container)) && Target(f.Target) is Symbol owner &&
                _paths.TryGetValue((owner, Text(f.Name)), out Symbol? path) && _flow.TryGet(path, out TypeId narrowed))
                return narrowed;
            TypeId? selfAs = f.Target is NameExpr sn && _class != null && IsSuperName(sn.Name) ? _class.Instance : (TypeId?)null;
            return Member(container, Text(f.Name), f.Name.Span, selfAs: selfAs);
        }

        // ------------------------------------------------------------------ @deprecated (plan §12.5)

        private readonly Dictionary<string, string> _deprecatedHere = new Dictionary<string, string>(StringComparer.Ordinal); // this file's, keys as GlobalEnvironment.Deprecated
        private readonly HashSet<string> _notDeprecatedHere = new HashSet<string>(StringComparer.Ordinal); // this file's names that hide the environment's
        private readonly Dictionary<string, string> _docsHere = new Dictionary<string, string>(StringComparer.Ordinal); // this file's classes (tooling only)
        private readonly Dictionary<Symbol, string> _deprecatedSymbols = new Dictionary<Symbol, string>(); // local and global functions
        private readonly Dictionary<(Symbol, string), string> _deprecatedFields = new Dictionary<(Symbol, string), string>(); // 'function M.f'

        private bool AnyDeprecated => _env.Deprecated.Count > 0 || _deprecatedHere.Count > 0 || _deprecatedSymbols.Count > 0 || _deprecatedFields.Count > 0;

        private string? DeprecationNote(string key) =>
            _deprecatedHere.TryGetValue(key, out string? here) ? here
            : !_notDeprecatedHere.Contains(key) && _env.Deprecated.TryGetValue(key, out string? note) ? note : null;

        /// <summary>LN3017: a use of something marked <c>@deprecated("use x")</c>.</summary>
        private void ReportDeprecated(string shown, string note, TextSpan span) =>
            Warning(3017, span, "'" + shown + "' is deprecated" + (note.Length > 0 ? ": " + note.TrimEnd('.') : "") + ".");

        /// <summary>A name: a deprecated global (declared or of this file) or local function.</summary>
        private void Deprecation(NameNode name, Symbol s)
        {
            if (!AnyDeprecated) return;
            if (_deprecatedSymbols.TryGetValue(s, out string? mine)) ReportDeprecated(s.Name, mine, name.Span);
            else if (s.Kind == SymbolKind.FreeGlobal && (DeprecationNote("G:" + s.Name) ?? DeprecationNote("T:" + s.Name)) is string note)
                ReportDeprecated(s.Name, note, name.Span); // a declared function or global, or a declared class's or enum's value
        }

        /// <summary><c>target.name</c> (a read, a write or a method call): a deprecated declared function, module field or class member.</summary>
        private void Deprecation(Expr target, TypeId container, string name, TextSpan span)
        {
            if (!AnyDeprecated) return;
            if (GlobalPath(target) is string path && DeprecationNote("G:" + path + "." + name) is string g)
            {
                ReportDeprecated(path + "." + name, g, span);
                return;
            }
            if (target is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r) && _deprecatedFields.TryGetValue((r.Symbol, name), out string? field))
            {
                ReportDeprecated(Text(n.Name) + "." + name, field, span);
                return;
            }
            // an interface (or another named type): its name is kept on the value's type ('c: Chain?')
            TypeInfo raw = _t[container];
            IReadOnlyList<TypeId> named = raw.Kind == TypeKind.Union ? raw.Members : new[] { container };
            foreach (TypeId m in named)
                if (_t[m].Kind == TypeKind.Alias && _t[m].Text is string alias && DeprecationNote("M:" + alias + "#" + name) is string member)
                {
                    ReportDeprecated(alias + "." + name, member, span);
                    return;
                }
            foreach (TypeId m in _t.MembersOf(_t.Resolve(container)))
            {
                TypeId at = _classByValue.TryGetValue(_t.Resolve(m).Index, out ClassInfo? ci) ? ci.Instance : m;
                for (int guard = 0; guard < 64; guard++)
                {
                    at = _t.ClassDeclaration(at);
                    if (at.IsNone) break;
                    string owner = _t[at].Text ?? "";
                    if (DeprecationNote("M:" + owner + "#" + name) is string note)
                    {
                        ReportDeprecated(owner + "." + name, note, span);
                        return;
                    }
                    at = _t.ClassBase(at);
                }
            }
        }

        /// <summary>The dotted path of <c>a.b.c</c> whose root is a free global; null otherwise.</summary>
        private string? GlobalPath(Expr e)
        {
            if (e is NameExpr n) return IsFreeGlobal(n.Name) ? Text(n.Name) : null;
            if (e is FieldExpr f && GlobalPath(f.Target) is string p) return p + "." + Text(f.Name);
            return null;
        }

        /// <summary>
        /// A type, interface, class or enum of this file marked <c>@deprecated</c> (its type names and, for classes and
        /// enums, its value warn), and its members marked so (interfaces here; classes in <see cref="ResolveClass"/>).
        /// </summary>
        private void DeprecateDeclaration(DeclStat d, string name)
        {
            string? note = GlobalEnvironment.DeprecationOf(_src, d.Attributes);
            MarkHere("T:" + name, note);
            if (note != null && (d is ClassDecl || d is EnumDecl) && _bind.Declarations.TryGetValue(d.Name, out Symbol? sym))
                _deprecatedSymbols[sym] = note;
            if (d is InterfaceDecl i)
                foreach (MemberNode m in i.Members)
                    if (m.Name != null) MarkHere("M:" + name + "#" + Text(m.Name), GlobalEnvironment.DeprecationOf(_src, m.Attributes));
        }

        /// <summary>Records a declaration of this file: deprecated, or not (then it hides a deprecated one of the environment).</summary>
        private void MarkHere(string key, string? note)
        {
            if (note != null) _deprecatedHere[key] = note;
            else if (_env.Deprecated.ContainsKey(key)) _notDeprecatedHere.Add(key);
        }

        /// <summary>A function statement marked <c>@deprecated</c>: its later uses warn.</summary>
        private void DeprecateFunction(IReadOnlyList<AttributeNode> attributes, Stat s)
        {
            if (attributes.Count == 0 || !(GlobalEnvironment.DeprecationOf(_src, attributes) is string note)) return;
            if (s is NamedFunctionStat nf && _bind.Declarations.TryGetValue(nf.Name, out Symbol? sym)) _deprecatedSymbols[sym] = note;
            else if (s is FunctionStat f && f.Method == null && f.Path.Count == 1) _deprecatedHere["G:" + Text(f.Path[0])] = note;
            else if (s is FunctionStat fm && _bind.References.TryGetValue(fm.Path[0], out Reference root))
            {
                if (fm.Path.Count == 2 || fm.Method != null && fm.Path.Count == 1)
                    _deprecatedFields[(root.Symbol, Text(fm.Method ?? fm.Path[1]))] = note;
            }
        }

        /// <summary><c>super:m(a)</c> calls the base's method with this instance; <c>X.new()</c> refuses abstract classes (LN4002).</summary>
        private bool ClassCall(CallExpr c, TypeId expected, out TypePack result)
        {
            result = default;
            if (_classByNode.Count == 0) return false;
            if (_class?.Base != null && SuperMember(c) is string superName)
            {
                if (superName == "new" && c.Method == null)
                {
                    if (!ReferenceEquals(c, _firstSuperNew))
                        Error(4015, c.Span, "'super.new(...)' can only be the first statement of 'new'.");
                }
                else if (FindMember(_class.Base, superName) is ClassMember sm && sm.IsAbstract)
                    Error(4022, c.Span, "Cannot call abstract method '" + superName + "' of '" + sm.Owner.Name + "' through 'super'.");
                if (c.Method != null && _inStatic)
                    Error(4023, c.Span, "'super:" + superName + "(...)' needs an instance: a static method has no 'self'.");
            }
            if (c.Method == null && c.Callee is FieldExpr mf && Text(mf.Name) != "new" && !(mf.Target is NameExpr st && IsSuperName(st.Name)) &&
                !OptionalChain.Has(mf))
            {
                TypeId container = Expr(mf.Target);
                TypeId fn = FieldValue(mf, container);
                if (_exprTypes != null) _exprTypes[mf] = fn;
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
                TypeId fn = Member(_class.BaseInstance, Text(c.Method), c.Method.Span, selfAs: _class.Instance);
                result = Invoke(fn, c, _class.Instance, expected);
                return true;
            }
            if (c.Method == null && c.Callee is FieldExpr f && Text(f.Name) == "new" && !(f.Target is NameExpr tn && IsSuperName(tn.Name)))
            {
                TypeId target = Expr(f.Target);
                if (ClassOf(target, out bool isValue) is ClassInfo ci && isValue && ci.IsAbstract)
                    Error(4002, f.Span, "Cannot create an instance of abstract class '" + ci.Name + "'.");
                TypeId create = Member(target, "new", f.Name.Span);
                if (_exprTypes != null) _exprTypes[f] = create;
                result = Invoke(create, c, TypeId.None, expected);
                return true;
            }
            return false;
        }

        /// <summary>The member a call reaches through <c>super</c> (<c>super.m(...)</c>, <c>super:m(...)</c>), or null.</summary>
        private string? SuperMember(CallExpr c)
        {
            if (c.Method != null) return c.Callee is NameExpr n && IsSuperName(n.Name) ? Text(c.Method) : null;
            return c.Callee is FieldExpr f && f.Target is NameExpr t && IsSuperName(t.Name) ? Text(f.Name) : null;
        }

        /// <summary>Operators on class instances through their metamethods (<c>__add</c>, <c>__lt</c>...); null when none applies.</summary>
        private TypeId? ClassOperator(BinaryExpr b, TypeId l, TypeId r)
        {
            if ((int)b.Op >= MetamethodOfBinary.Length || MetamethodOfBinary[(int)b.Op] == null) return null;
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
            return SelfIn(shape.Fields[at].Type, t);
        }
    }
}
