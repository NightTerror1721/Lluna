#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>
    /// Global names and types that declaration files (<c>.d.lluna</c>) provide: the bundled Lua 5.5 library and host
    /// APIs: <c>declare global</c>, <c>declare function</c> (repeat it to overload; may be generic), <c>declare type</c> and
    /// interfaces, host classes (<c>declare class</c>, <c>declare extension</c>), enums and modules (<c>declare module</c>).
    /// </summary>
    public sealed class GlobalEnvironment
    {
        internal sealed class Node
        {
            public TypeId Declared = TypeId.None;
            public readonly List<TypeId> Overloads = new List<TypeId>();
            public readonly Dictionary<string, Node> Children = new Dictionary<string, Node>(StringComparer.Ordinal);
            public readonly List<string> Order = new List<string>();

            public Node Child(string name)
            {
                if (!Children.TryGetValue(name, out Node? n))
                {
                    n = new Node();
                    Children.Add(name, n);
                    Order.Add(name);
                }
                return n;
            }
        }

        private GlobalEnvironment(TypeTable table) => Table = table;

        private GlobalEnvironment(GlobalEnvironment shared)
        {
            Table = new TypeTable(shared.Table);
            Globals = shared.Globals;
            Types = shared.Types;
            Intrinsics = shared.Intrinsics;
            Deprecated = shared.Deprecated;
            Docs = shared.Docs;
            Origins = shared.Origins == null ? null : new Origins(shared.Origins);
            Modules = shared.Modules;
            Enums = shared.Enums;
            TypeTest = shared.TypeTest;
            ClassTags = shared.ClassTags;
        }

        /// <summary>
        /// An environment for one compilation: same names, and a type table layered on this one's (which gets frozen),
        /// so declarations are read once and shared read-only (plan §5.8). Freeze <see cref="Table"/> first.
        /// </summary>
        public GlobalEnvironment Fork() => new GlobalEnvironment(this);

        public TypeTable Table { get; }

        public Dictionary<string, TypeId> Globals { get; } = new Dictionary<string, TypeId>(StringComparer.Ordinal);

        public Dictionary<string, TypeId> Types { get; } = new Dictionary<string, TypeId>(StringComparer.Ordinal);

        /// <summary><c>declare module "name"</c> blocks: what <c>require("name")</c> gives, before any file is looked for.</summary>
        public Dictionary<string, ModuleInfo> Modules { get; } = new Dictionary<string, ModuleInfo>(StringComparer.Ordinal);

        /// <summary>Global host enums (<c>declare enum</c>): their members are written as literals, like a file's own enums.</summary>
        public Dictionary<string, EnumLayout> Enums { get; } = new Dictionary<string, EnumLayout>(StringComparer.Ordinal);

        /// <summary>
        /// Paths (<c>ipairs</c>, <c>table.insert</c>) of library functions the checker types specially, because their
        /// signatures depend on the argument's kind (array, map or record) in ways a generic signature cannot say.
        /// </summary>
        public HashSet<string> Intrinsics { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Declarations marked <c>@deprecated("use x")</c> (plan §12.5), by key: <c>G:path</c> (a global or a declared
        /// function, <c>G:Map.marker</c>), <c>T:Name</c> (a type), <c>M:Class#member</c> (a class member); the value is the note.
        /// </summary>
        public Dictionary<string, string> Deprecated { get; } = new Dictionary<string, string>(StringComparer.Ordinal); // read-only once shared

        /// <summary>The note of a <c>@deprecated</c> attribute among <paramref name="attributes"/> (empty without one); null when absent.</summary>
        internal static string? DeprecationOf(SourceText source, IReadOnlyList<AttributeNode> attributes)
        {
            foreach (AttributeNode a in attributes)
            {
                if (source.ToString(a.Name.Span) != "deprecated") continue;
                if (a.Arguments.Count > 0 && a.Arguments[0] is LiteralExpr l && l.Kind == LiteralKind.String)
                    return Literals.DecodeString(source.Slice(l.Span));
                return "";
            }
            return null;
        }

        /// <summary>
        /// The path of the host function marked <c>@typetest</c> (plan §12.4): it returns the class tag of a host object
        /// (its declared class name), so <c>x is Unit</c> tests the tag against <c>Unit</c> and its declared subclasses.
        /// </summary>
        public string? TypeTest { get; private set; }

        /// <summary>Per declared class (its instance type's index): the tags <c>is</c> accepts, the class and its declared subclasses.</summary>
        public Dictionary<int, string[]> ClassTags { get; } = new Dictionary<int, string[]>(); // read-only once shared

        /// <summary>The <c>---</c> documentation of the declarations, by the keys of <see cref="Deprecated"/> (editor hover).</summary>
        public Dictionary<string, string> Docs { get; } = new Dictionary<string, string>(StringComparer.Ordinal); // read-only once shared

        /// <summary>Where everything is declared; null in a compilation that does not record types.</summary>
        internal Origins? Origins { get; set; }

        private void Deprecate(string key, SourceText source, IReadOnlyList<AttributeNode> attributes, Syntax.Node at)
        {
            if (DeprecationOf(source, attributes) is string note) Deprecated[key] = note;
            if (source.DocCommentBefore(at.Span.Start) is string doc) Docs[key] = doc;
        }

        /// <summary>Builds the environment; <paramref name="library"/> trees are the bundled Lua library.</summary>
        public static GlobalEnvironment Build(TypeTable table, IReadOnlyList<SyntaxTree> library, IReadOnlyList<SyntaxTree> declarations,
            DiagnosticBag diagnostics, bool recordOrigins = false)
        {
            var env = new GlobalEnvironment(table) { Origins = recordOrigins ? new Origins() : null };
            var all = new List<SyntaxTree>(library);
            all.AddRange(declarations);
            var units = new List<Unit>();
            foreach (SyntaxTree tree in all)
            {
                bool intrinsic = false;
                foreach (SyntaxTree lib in library) if (ReferenceEquals(lib, tree)) intrinsic = true;
                units.Add(new Unit(tree.Source, tree.Root.Body.Statements, intrinsic));
            }
            var reader = new Reader(table, diagnostics, null, env) { Origins = env.Origins };
            reader.Read(units);
            foreach (string name in reader.Order) env.Globals[name] = Finish(table, reader.Roots[name]);
            foreach (var pair in reader.Resolver.Names) env.Types[pair.Key] = pair.Value;
            foreach (var pair in reader.Enums) env.Enums[pair.Key] = pair.Value;
            // 'declare module "name"' blocks: read after the global names, which they see
            foreach (Unit u in units)
                foreach (Stat s in u.Statements)
                    if (s is DeclareModuleDecl m)
                    {
                        string name = Literals.DecodeString(u.Source.Slice(m.Name.Span));
                        if (env.Modules.ContainsKey(name))
                        {
                            diagnostics.Error(3011, m.Name.Span, "Conflicting declarations of 'module \"" + name + "\"': two declaration files declare it.");
                            continue;
                        }
                        env.Modules[name] = ReadModule(env, name, new Unit(u.Source, m.Declarations, false), diagnostics);
                    }
            return env;
        }

        /// <summary>A module from declarations (a <c>.d.lluna</c> file or a <c>declare module</c> block): its functions and globals are the fields of its value.</summary>
        internal static ModuleInfo ReadModule(GlobalEnvironment env, string path, Unit unit, DiagnosticBag diagnostics)
        {
            var reader = new Reader(env.Table, diagnostics, env.Types, null) { Origins = env.Origins };
            reader.Read(new List<Unit> { unit });
            var fields = new List<ShapeField>();
            foreach (string name in reader.Order) fields.Add(new ShapeField(name, Finish(env.Table, reader.Roots[name]), false, false));
            var types = new Dictionary<string, TypeId>(StringComparer.Ordinal);
            var info = new ModuleInfo(path, env.Table.Shape(fields.ToArray(), TypeId.None, TypeId.None), types);
            if (env.Origins != null)
                foreach (string name in reader.Order)
                    if (reader.RootAt.TryGetValue(name, out NameNode? at)) 
                    {
                        info.Members[name] = new DeclaredAt(unit.Source, at.Span, "");
                        env.Origins.Member(info.Value, name, info.Members[name]);
                    }
            foreach (string name in reader.Declared)
            {
                types[name] = reader.Resolver.Names[name];
                info._order.Add(name);
                if (reader.Enums.TryGetValue(name, out EnumLayout? layout)) info.Enums[name] = layout;
            }
            return info;
        }

        /// <summary>Checks a declaration file on its own (its modules too), for its diagnostics.</summary>
        internal static void CheckFile(GlobalEnvironment env, SyntaxTree tree, DiagnosticBag diagnostics)
        {
            ReadModule(env, tree.Source.Path, new Unit(tree.Source, tree.Root.Body.Statements, false), diagnostics);
            foreach (Stat s in tree.Root.Body.Statements)
                if (s is DeclareModuleDecl m)
                    ReadModule(env, tree.Source.ToString(m.Name.Span), new Unit(tree.Source, m.Declarations, false), diagnostics);
        }

        internal sealed class Unit
        {
            public Unit(SourceText source, IReadOnlyList<Stat> statements, bool intrinsic)
            {
                Source = source;
                Statements = statements;
                Intrinsic = intrinsic;
            }

            public SourceText Source { get; }
            public IReadOnlyList<Stat> Statements { get; }
            public bool Intrinsic { get; }
        }

        /// <summary>Reads declarations: types first (aliases, interfaces, host classes, enums), then globals, functions and extensions.</summary>
        private sealed class Reader
        {
            private readonly TypeTable _t;
            private readonly DiagnosticBag _diagnostics;
            private readonly GlobalEnvironment? _env;
            private readonly Dictionary<string, (ClassDecl Decl, SourceText Source, TypeId Instance, TypeId[] Params)> _classes =
                new Dictionary<string, (ClassDecl, SourceText, TypeId, TypeId[])>(StringComparer.Ordinal);
            private readonly HashSet<string> _resolving = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> _resolved = new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<(MemberNode Member, SourceText Source)>> _extensions =
                new Dictionary<string, List<(MemberNode, SourceText)>>(StringComparer.Ordinal);

            public Reader(TypeTable table, DiagnosticBag diagnostics, IReadOnlyDictionary<string, TypeId>? outer, GlobalEnvironment? env)
            {
                _t = table;
                _diagnostics = diagnostics;
                _env = env;
                Resolver = new TypeResolver(table, diagnostics);
                if (outer != null) foreach (var pair in outer) Resolver.Names[pair.Key] = pair.Value;
            }

            public TypeResolver Resolver { get; }

            public Origins? Origins
            {
                get => Resolver.Origins;
                set => Resolver.Origins = value;
            }

            /// <summary>The name in the declaration of each global.</summary>
            public readonly Dictionary<string, NameNode> RootAt = new Dictionary<string, NameNode>(StringComparer.Ordinal);

            public readonly Dictionary<string, Node> Roots = new Dictionary<string, Node>(StringComparer.Ordinal);
            public readonly List<string> Order = new List<string>();
            public readonly Dictionary<string, EnumLayout> Enums = new Dictionary<string, EnumLayout>(StringComparer.Ordinal);

            /// <summary>The type names this read declared, in order.</summary>
            public readonly List<string> Declared = new List<string>();

            private readonly HashSet<string> _declaredSet = new HashSet<string>(StringComparer.Ordinal);

            private void Name(string name, TypeId type, NameNode at)
            {
                if (!_declaredSet.Add(name) || Resolver.IsBuiltin(name))
                {
                    _diagnostics.Error(3011, at.Span, "Conflicting declarations of '" + name + "': it is declared twice.");
                    return;
                }
                Resolver.Names[name] = type;
                Declared.Add(name);
            }

            public void Read(List<Unit> units)
            {
                var aliases = new List<TypeId>();
                foreach (Unit u in units)
                {
                    Resolver.Source = u.Source;
                    foreach (Stat s in u.Statements)
                    {
                        string Text(NameNode n) => u.Source.ToString(n.Span);
                        switch (s)
                        {
                            case TypeAliasDecl a:
                            {
                                _env?.Deprecate("T:" + Text(a.Name), u.Source, a.Attributes, a);
                                TypeId alias = _t.NewAlias(Text(a.Name));
                                Name(Text(a.Name), alias, a.Name);
                                Resolver.AddPending(alias, a, u.Source);
                                aliases.Add(alias);
                                break;
                            }
                            case InterfaceDecl i:
                            {
                                _env?.Deprecate("T:" + Text(i.Name), u.Source, i.Attributes, i);
                                foreach (MemberNode m in i.Members)
                                    if (m.Name != null) _env?.Deprecate("M:" + Text(i.Name) + "#" + Text(m.Name), u.Source, m.Attributes, m);
                                TypeId alias = _t.NewAlias(Text(i.Name));
                                Name(Text(i.Name), alias, i.Name);
                                Resolver.AddPending(alias, i, u.Source);
                                aliases.Add(alias);
                                break;
                            }
                            case ClassDecl c:
                            {
                                string name = Text(c.Name);
                                _env?.Deprecate("T:" + name, u.Source, c.Attributes, c);
                                foreach (MemberNode m in c.Members)
                                    if (m.Name != null) _env?.Deprecate("M:" + name + "#" + Text(m.Name), u.Source, m.Attributes, m);
                                var ps = new TypeId[c.TypeParams.Count];
                                for (int k = 0; k < ps.Length; k++) ps[k] = _t.NewTypeParam(Text(c.TypeParams[k].Name));
                                TypeId instance = _t.NewClass(name, ps);
                                TypeId alias = _t.NewAlias(name);
                                if (ps.Length > 0) _t.SetAliasTypeParams(alias, ps);
                                _t.SetAliasTarget(alias, instance);
                                Name(name, alias, c.Name);
                                Origins?.Type(_t, alias, u.Source, c.Name);
                                Origins?.Members(instance, c.Members, u.Source, name);
                                _classes[name] = (c, u.Source, instance, ps);
                                break;
                            }
                            case EnumDecl e:
                            {
                                _env?.Deprecate("T:" + Text(e.Name), u.Source, e.Attributes, e);
                                EnumLayout layout = EnumLayout.Read(e, u.Source, _diagnostics);
                                TypeId type = BuildEnum(_t, layout, out TypeId value);
                                Name(layout.Name, type, e.Name);
                                Origins?.Type(_t, type, u.Source, e.Name);
                                Origins?.EnumItems(value, e, u.Source, layout.Name);
                                Global(layout.Name, u.Source, e.Name, "");
                                Enums[layout.Name] = layout;
                                Root(layout.Name).Declared = value;
                                break;
                            }
                            case DeclareExtensionDecl x:
                            {
                                string target = Text(x.Target.Path[0]);
                                if (!_extensions.TryGetValue(target, out var list)) _extensions[target] = list = new List<(MemberNode, SourceText)>();
                                foreach (MemberNode m in x.Members)
                                {
                                    list.Add((m, u.Source));
                                    if (m.Name != null) _env?.Deprecate("M:" + target + "#" + Text(m.Name), u.Source, m.Attributes, m);
                                }
                                break;
                            }
                        }
                    }
                }
                foreach (var pair in _classes)
                {
                    Resolver.Source = pair.Value.Source;
                    Resolver.PushTypeParams(pair.Value.Decl.TypeParams, pair.Value.Params, resolve: true);
                    Resolver.PopTypeParams();
                }
                Resolver.ResolvePending(aliases);
                foreach (string name in _classes.Keys) ResolveClass(name);
                if (Origins != null)
                    foreach (var pair in _extensions)
                        if (_classes.TryGetValue(pair.Key, out var extended))
                            foreach (var (m, source) in pair.Value)
                                if (m.Name != null) Origins.Member(extended.Instance, source.ToString(m.Name.Span), source, m.Name, pair.Key);
                foreach (var pair in _extensions)
                    if (!_classes.ContainsKey(pair.Key))
                        foreach (var (m, _) in pair.Value)
                        {
                            _diagnostics.Error(3002, m.Span, "Unknown type '" + pair.Key + "': 'declare extension' needs a 'declare class' in the same declarations.");
                            break;
                        }
                foreach (Unit u in units)
                {
                    Resolver.Source = u.Source;
                    foreach (Stat s in u.Statements)
                    {
                        switch (s)
                        {
                            case DeclareGlobalDecl g:
                            {
                                _env?.Deprecate("G:" + u.Source.ToString(g.Name.Span), u.Source, g.Attributes, g);
                                string global = u.Source.ToString(g.Name.Span);
                                Node root = Root(global);
                                Global(global, u.Source, g.Name, "");
                                if (g.Type is ShapeType shape)
                                    foreach (MemberNode m in shape.Members)
                                        if (m.Name != null) Global(global + "." + u.Source.ToString(m.Name.Span), u.Source, m.Name, global);
                                TypeId type = Resolver.Resolve(g.Type);
                                if (!root.Declared.IsNone)
                                    _diagnostics.Error(3011, g.Name.Span, "Conflicting declarations of '" + u.Source.ToString(g.Name.Span) + "': it is declared twice.");
                                else
                                    root.Declared = type;
                                break;
                            }
                            case DeclareFunctionDecl f:
                            {
                                Node node = Root(u.Source.ToString(f.Path[0].Span));
                                string path = u.Source.ToString(f.Path[0].Span);
                                for (int i = 1; i < f.Path.Count; i++)
                                {
                                    string part = u.Source.ToString(f.Path[i].Span);
                                    node = node.Child(part);
                                    path += "." + part;
                                }
                                if (f.Method != null)
                                {
                                    string part = u.Source.ToString(f.Method.Span);
                                    node = node.Child(part);
                                    path += "." + part;
                                }
                                TypeId fn = Resolver.Function(f.Signature);
                                if (f.Method != null) fn = WithSelf(_t, fn);
                                node.Overloads.Add(fn);
                                if (u.Intrinsic && _env != null && HasAttribute(u.Source, f, "intrinsic")) _env.Intrinsics.Add(path);
                                if (_env != null && HasAttribute(u.Source, f, "typetest"))
                                {
                                    if (_env.TypeTest != null && _env.TypeTest != path)
                                        _diagnostics.Error(3018, f.Span, "Only one function may be marked '@typetest' ('" + _env.TypeTest + "' already is).");
                                    else
                                        _env.TypeTest = path;
                                }
                                _env?.Deprecate("G:" + path, u.Source, f.Attributes, f);
                                NameNode at = f.Method ?? f.Path[f.Path.Count - 1];
                                if (path.Length > at.Span.Length) _pathRoots.Add((u.Source.ToString(f.Path[0].Span), u.Source, f.Path[0]));
                                Global(path, u.Source, at, path.Length > at.Span.Length ? path.Substring(0, path.LastIndexOf('.')) : "");
                                break;
                            }
                        }
                    }
                }
                foreach (var (name, source, at) in _pathRoots)
                    if (_env != null) Origins?.Global(name, source, at, "");
                Resolver.CheckConstraints();
                if (_env != null) ClassTags();
            }

            /// <summary>Names only seen as the start of a path (<c>table.insert</c>): declared there unless something declares them.</summary>
            private readonly List<(string Name, SourceText Source, NameNode At)> _pathRoots = new List<(string, SourceText, NameNode)>();

            private void Global(string path, SourceText source, NameNode at, string owner)
            {
                if (path.IndexOf('.') < 0 && !RootAt.ContainsKey(path)) RootAt[path] = at;
                if (_env != null) Origins?.Global(path, source, at, owner);
            }

            /// <summary>Each declared class accepts its own tag and those of the classes that extend it (directly or not).</summary>
            private void ClassTags()
            {
                var tags = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var pair in _classes)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (string? n = pair.Key; n != null && seen.Add(n); n = BaseName(n))
                    {
                        if (!tags.TryGetValue(n, out List<string>? list)) tags[n] = list = new List<string>();
                        list.Add(pair.Key);
                    }
                }
                foreach (var pair in _classes)
                {
                    List<string> list = tags[pair.Key];
                    list.Sort(StringComparer.Ordinal);
                    _env!.ClassTags[pair.Value.Instance.Index] = list.ToArray();
                }
            }

            private string? BaseName(string name)
            {
                var (decl, source, _, _) = _classes[name];
                return decl.Extends is NamedType bn && bn.Path.Count == 1 && _classes.ContainsKey(source.ToString(bn.Path[0].Span))
                    ? source.ToString(bn.Path[0].Span)
                    : null;
            }

            /// <summary>A host class: a nominal type whose shape is its members, its base's and its extensions'.</summary>
            private void ResolveClass(string name)
            {
                if (_resolved.Contains(name)) return;
                var (decl, source, instance, ps) = _classes[name];
                if (!_resolving.Add(name))
                {
                    _diagnostics.Error(4010, decl.Name.Span, "Class '" + name + "' cannot extend itself (circular inheritance).");
                    return;
                }
                Resolver.Source = source;
                var fields = new List<ShapeField>();
                TypeId baseInstance = TypeId.None;
                if (decl.Extends is NamedType bn && _classes.ContainsKey(source.ToString(bn.Path[0].Span)) && bn.Path.Count == 1)
                    ResolveClass(source.ToString(bn.Path[0].Span));
                Resolver.Source = source;
                Resolver.PushTypeParams(decl.TypeParams, ps, resolve: false);
                TypeId outerSelf = Resolver.SelfMeaning;
                try
                {
                    if (decl.Extends != null)
                    {
                        TypeId b = Resolver.Resolve(decl.Extends);
                        if (_t.IsClass(b))
                        {
                            baseInstance = _t.Resolve(b);
                            TypeInfo shape = _t.Info(baseInstance);
                            if (shape.Kind == TypeKind.Shape) fields.AddRange(shape.Fields);
                        }
                        else if (!_t.IsAnyLike(b))
                            _diagnostics.Error(4010, decl.Extends.Span, "Class '" + name + "' can only extend a class, not '" + _t.Display(b) + "'.");
                    }
                    var own = new List<MemberNode>(decl.Members);
                    Resolver.SelfMeaning = _t.SelfType; // 'grow(n: integer): self' (plan §12.1)
                    Add(fields, Resolver.Shape(own, decl.Span), instance, replace: true, source, null);
                    if (_extensions.TryGetValue(name, out var ext))
                        foreach (var (m, src) in ext)
                        {
                            Resolver.Source = src;
                            Add(fields, Resolver.Shape(new[] { m }, m.Span), instance, replace: false, src, m);
                        }
                    _t.SetClass(instance, _t.Shape(fields.ToArray(), TypeId.None, TypeId.None), baseInstance);
                }
                finally
                {
                    Resolver.SelfMeaning = outerSelf;
                    Resolver.PopTypeParams();
                    _resolving.Remove(name);
                    _resolved.Add(name);
                }
            }

            /// <summary>Adds a member shape's fields (methods take <c>self</c> as the instance); an extension may not repeat a name (LN3011).</summary>
            private void Add(List<ShapeField> fields, TypeId shape, TypeId instance, bool replace, SourceText source, MemberNode? ext)
            {
                TypeInfo info = _t.Info(shape);
                if (info.Kind != TypeKind.Shape) return;
                foreach (ShapeField f in info.Fields)
                {
                    ShapeField field = new ShapeField(f.Name, WithInstance(f.Type, instance), f.Optional, f.Readonly);
                    int at = -1;
                    for (int i = 0; i < fields.Count; i++) if (fields[i].Name == f.Name) at = i;
                    if (at >= 0 && !replace)
                    {
                        _diagnostics.Error(3011, ext!.Name != null ? ext.Name.Span : ext.Span,
                            "Conflicting declarations of '" + f.Name + "': the class or another extension already declares it.");
                        continue;
                    }
                    if (at >= 0) fields[at] = field;
                    else fields.Add(field);
                }
            }

            private TypeId WithInstance(TypeId fn, TypeId instance)
            {
                TypeInfo info = _t[fn];
                if (info.Kind != TypeKind.Func || info.Params.Length == 0 || info.Params[0].Name != "self" || !_t.IsAnyLike(info.Params[0].Type)) return fn;
                var ps = (FuncParam[])info.Params.Clone();
                ps[0] = new FuncParam("self", instance, false);
                return _t.Func(ps, info.VarargParam, info.Results, info.TypeParams);
            }

            public Node Root(string name)
            {
                if (!Roots.TryGetValue(name, out Node? n))
                {
                    n = new Node();
                    Roots.Add(name, n);
                    Order.Add(name);
                }
                return n;
            }
        }

        /// <summary>
        /// An enum's types (plan §4.9): the type <c>E</c> is the union of its members (each a nominal type over its literal),
        /// or a nominal integer for <c>@flags</c>; <paramref name="value"/> is the type of the table <c>E</c>
        /// (read-only members, <c>values</c>, <c>name</c>).
        /// </summary>
        internal static TypeId BuildEnum(TypeTable t, EnumLayout layout, out TypeId value)
        {
            TypeId enumType;
            var memberTypes = new TypeId[layout.Members.Count];
            if (layout.IsFlags)
            {
                enumType = t.NewFlagsEnum(layout.Name);
                for (int i = 0; i < memberTypes.Length; i++) memberTypes[i] = enumType;
            }
            else
            {
                for (int i = 0; i < memberTypes.Length; i++)
                {
                    EnumMember m = layout.Members[i];
                    memberTypes[i] = t.NewEnumMember(layout.Name + "." + m.Name, m.IsString ? t.StringLiteral(m.Text!) : t.IntLiteral(m.Integer));
                }
                enumType = t.NewAlias(layout.Name);
                t.SetAliasTarget(enumType, memberTypes.Length == 0 ? t.Never : t.Union(memberTypes));
                foreach (TypeId m in memberTypes) t.SetEnumOf(m, enumType);
            }
            var fields = new List<ShapeField>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < memberTypes.Length; i++)
                if (seen.Add(layout.Members[i].Name) && !EnumLayout.IsReserved(layout.Members[i].Name))
                    fields.Add(new ShapeField(layout.Members[i].Name, memberTypes[i], false, true));
            var self = new FuncParam("self", t.Any, false);
            fields.Add(new ShapeField("values", t.Func(new[] { self }, TypeId.None, new TypePack(new[] { t.Array(enumType, false) }, TypeId.None)), false, true));
            fields.Add(new ShapeField("name", t.Func(new[] { self, new FuncParam("value", enumType, false) }, TypeId.None,
                new TypePack(new[] { t.String }, TypeId.None)), false, true));
            value = t.NewAlias("typeof " + layout.Name);
            t.SetAliasTarget(value, t.Shape(fields.ToArray(), TypeId.None, TypeId.None));
            return enumType;
        }

        private static bool HasAttribute(SourceText source, DeclStat d, string name)
        {
            foreach (AttributeNode a in d.Attributes)
                if (source.ToString(a.Name.Span) == name) return true;
            return false;
        }

        private static TypeId WithSelf(TypeTable t, TypeId fn)
        {
            TypeInfo info = t[fn];
            var ps = new FuncParam[info.Params.Length + 1];
            ps[0] = new FuncParam("self", t.Any, false);
            Array.Copy(info.Params, 0, ps, 1, info.Params.Length);
            return t.Func(ps, info.VarargParam, info.Results, info.TypeParams);
        }

        private static TypeId Finish(TypeTable t, Node node)
        {
            TypeId callable = node.Overloads.Count == 0 ? TypeId.None : t.Intersection(node.Overloads);
            if (node.Children.Count == 0)
                return !callable.IsNone ? callable : node.Declared.IsNone ? t.Any : node.Declared;
            var fields = new List<ShapeField>();
            TypeId key = TypeId.None, value = TypeId.None;
            if (!node.Declared.IsNone)
            {
                TypeInfo d = t.Info(node.Declared);
                if (d.Kind == TypeKind.Shape)
                {
                    foreach (ShapeField f in d.Fields)
                        if (!node.Children.ContainsKey(f.Name)) fields.Add(f);
                    key = d.Key;
                    value = d.Value;
                }
            }
            foreach (string name in node.Order)
                fields.Add(new ShapeField(name, Finish(t, node.Children[name]), false, false));
            TypeId shape = t.Shape(fields.ToArray(), key, value);
            return callable.IsNone ? shape : t.Intersection(new[] { shape, callable });
        }
    }
}
