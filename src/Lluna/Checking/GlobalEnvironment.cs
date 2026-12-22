#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>
    /// Global names and types that declaration files (<c>.d.lluna</c>) provide: the bundled Lua 5.5 library and host
    /// APIs: <c>declare global</c>, <c>declare function</c> (repeat it to overload; may be generic), <c>declare type</c> and
    /// interfaces. Classes, enums and modules are read from L4–L5 on (their names are <c>any</c> until then).
    /// </summary>
    public sealed class GlobalEnvironment
    {
        private sealed class Node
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
        }

        /// <summary>
        /// An environment for one compilation: same names, and a type table layered on this one's (which gets frozen),
        /// so declarations are read once and shared read-only (plan §5.8). Freeze <see cref="Table"/> first.
        /// </summary>
        public GlobalEnvironment Fork() => new GlobalEnvironment(this);

        public TypeTable Table { get; }

        public Dictionary<string, TypeId> Globals { get; } = new Dictionary<string, TypeId>(StringComparer.Ordinal);

        public Dictionary<string, TypeId> Types { get; } = new Dictionary<string, TypeId>(StringComparer.Ordinal);

        /// <summary>
        /// Paths (<c>ipairs</c>, <c>table.insert</c>) of library functions the checker types specially, because their
        /// signatures depend on the argument's kind (array, map or record) in ways a generic signature cannot say.
        /// </summary>
        public HashSet<string> Intrinsics { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Builds the environment; <paramref name="library"/> trees are the bundled Lua library.</summary>
        public static GlobalEnvironment Build(TypeTable table, IReadOnlyList<SyntaxTree> library, IReadOnlyList<SyntaxTree> declarations,
            DiagnosticBag diagnostics)
        {
            var env = new GlobalEnvironment(table);
            var resolver = new TypeResolver(table, diagnostics);
            var roots = new Dictionary<string, Node>(StringComparer.Ordinal);
            var order = new List<string>();
            var all = new List<SyntaxTree>(library);
            all.AddRange(declarations);
            var aliases = new List<TypeId>();
            foreach (SyntaxTree tree in all)
            {
                foreach (Stat s in tree.Root.Body.Statements)
                {
                    switch (s)
                    {
                        case TypeAliasDecl a:
                        {
                            string name = tree.Source.ToString(a.Name.Span);
                            TypeId alias = table.NewAlias(name);
                            resolver.Names[name] = alias;
                            resolver.AddPending(alias, a, tree.Source);
                            aliases.Add(alias);
                            break;
                        }
                        case InterfaceDecl i:
                        {
                            string name = tree.Source.ToString(i.Name.Span);
                            TypeId alias = table.NewAlias(name);
                            resolver.Names[name] = alias;
                            resolver.AddPending(alias, i, tree.Source);
                            aliases.Add(alias);
                            break;
                        }
                        case ClassDecl _: case EnumDecl _:
                            resolver.Names[tree.Source.ToString(((DeclStat)s).Name.Span)] = table.Any;
                            break;
                    }
                }
            }
            resolver.ResolvePending(aliases);
            foreach (SyntaxTree tree in all)
            {
                resolver.Source = tree.Source;
                bool intrinsic = false;
                foreach (SyntaxTree lib in library) if (ReferenceEquals(lib, tree)) intrinsic = true;
                foreach (Stat s in tree.Root.Body.Statements)
                {
                    switch (s)
                    {
                        case DeclareGlobalDecl g:
                            Root(roots, order, tree.Source.ToString(g.Name.Span)).Declared = resolver.Resolve(g.Type);
                            break;
                        case DeclareFunctionDecl f:
                        {
                            Node node = Root(roots, order, tree.Source.ToString(f.Path[0].Span));
                            string path = tree.Source.ToString(f.Path[0].Span);
                            for (int i = 1; i < f.Path.Count; i++)
                            {
                                string part = tree.Source.ToString(f.Path[i].Span);
                                node = node.Child(part);
                                path += "." + part;
                            }
                            if (f.Method != null)
                            {
                                string part = tree.Source.ToString(f.Method.Span);
                                node = node.Child(part);
                                path += "." + part;
                            }
                            TypeId fn = resolver.Function(f.Signature);
                            if (f.Method != null) fn = WithSelf(table, fn);
                            node.Overloads.Add(fn);
                            if (intrinsic && HasAttribute(tree, f, "intrinsic")) env.Intrinsics.Add(path);
                            break;
                        }
                    }
                }
            }
            resolver.CheckConstraints();
            foreach (string name in order) env.Globals[name] = Finish(table, roots[name]);
            foreach (var pair in resolver.Names) env.Types[pair.Key] = pair.Value;
            return env;
        }

        private static bool HasAttribute(SyntaxTree tree, DeclStat d, string name)
        {
            foreach (AttributeNode a in d.Attributes)
                if (tree.Source.ToString(a.Name.Span) == name) return true;
            return false;
        }

        private static Node Root(Dictionary<string, Node> roots, List<string> order, string name)
        {
            if (!roots.TryGetValue(name, out Node? n))
            {
                n = new Node();
                roots.Add(name, n);
                order.Add(name);
            }
            return n;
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
