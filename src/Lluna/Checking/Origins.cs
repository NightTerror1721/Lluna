#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>Where something is declared: in this file, a required module or a declaration file (editor tooling, v0.11).</summary>
    public sealed class DeclaredAt
    {
        internal DeclaredAt(SourceText source, TextSpan name, string owner)
        {
            Source = source;
            Name = name;
            Owner = owner;
        }

        public SourceText Source { get; }

        /// <summary>The name in its declaration.</summary>
        public TextSpan Name { get; }

        /// <summary>The type (or global) whose member it is; "" for a type, a global or a field of an unnamed table.</summary>
        public string Owner { get; }

        /// <summary>
        /// The <c>---</c> lines above the declaration, or null. Read from the source each time. A member written on the line
        /// of its type (<c>type E = { a: integer }</c>) has none: the lines above are the type's. A whole file has its first lines.
        /// </summary>
        public string? Documentation
        {
            get
            {
                if (Name.Length == 0) return Source.DocCommentAtStart();
                if (Owner.Length > 0)
                    for (int i = Name.Start - 1; i >= 0 && Source.Bytes[i] != (byte)'\n'; i--)
                        if (Source.Bytes[i] == (byte)'{') return null;
                return Source.DocCommentBefore(Name.Start);
            }
        }

        public override string ToString() => (Owner.Length > 0 ? Owner + "." : "") + Source.ToString(Name);
    }

    /// <summary>
    /// The declarations behind types, their members and globals, by type id (v0.11). One layer per compilation over the
    /// shared one of the host declarations, like the type table whose ids it uses.
    /// </summary>
    internal sealed class Origins : ITypeNames
    {
        private readonly Origins? _shared;
        private readonly Dictionary<(int Type, string Member), DeclaredAt> _members = new Dictionary<(int, string), DeclaredAt>();
        private readonly Dictionary<int, DeclaredAt> _types = new Dictionary<int, DeclaredAt>();
        private readonly Dictionary<string, DeclaredAt> _globals = new Dictionary<string, DeclaredAt>(StringComparer.Ordinal);
        private readonly Dictionary<int, string> _names = new Dictionary<int, string>();
        private readonly Dictionary<string, string> _unions = new Dictionary<string, string>(StringComparer.Ordinal);

        public Origins(Origins? shared = null) => _shared = shared;

        // ------------------------------------------------------------------ recording

        /// <summary>The first declaration stays: types of the same structure share an id.</summary>
        public void Member(TypeId type, string member, SourceText source, NameNode at, string owner) =>
            Member(type, member, new DeclaredAt(source, at.Span, owner));

        public void Member(TypeId type, string member, DeclaredAt at)
        {
            if (!type.IsNone && FindMember(type.Index, member) == null) _members[(type.Index, member)] = at;
        }

        public void Members(TypeId type, IReadOnlyList<MemberNode> members, SourceText source, string owner)
        {
            foreach (MemberNode m in members)
                if (m.Name != null) Member(type, source.ToString(m.Name.Span), source, m.Name, owner);
        }

        public void EnumItems(TypeId value, EnumDecl decl, SourceText source, string owner)
        {
            foreach (EnumItem i in decl.Items) Member(value, source.ToString(i.Name.Span), source, i.Name, owner);
        }

        /// <summary>A named type: <paramref name="alias"/> is what its name means.</summary>
        public void Type(TypeTable t, TypeId alias, SourceText source, NameNode at)
        {
            _types[alias.Index] = new DeclaredAt(source, at.Span, "");
            TypeInfo a = t[alias];
            if (a.Kind == TypeKind.Alias && a.TypeParams.Length > 0) return;
            TypeId target = t.Resolve(alias);
            TypeInfo info = t[target];
            if (t.IsClass(target)) _types[target.Index] = _types[alias.Index]; // from a value of it
            string name = source.ToString(at.Span);
            if (info.Kind == TypeKind.Union)
            {
                string key = Key(info.Members);
                if (NameOfUnion(info.Members) == null) _unions[key] = name;
            }
            else if ((info.Kind == TypeKind.Shape && info.Fields.Length > 0) || info.Kind == TypeKind.Intersection || info.Kind == TypeKind.Func)
            {
                if (NameOf(target) == null) _names[target.Index] = name;
            }
        }

        public void Global(string path, SourceText source, NameNode at, string owner)
        {
            if (FindGlobal(path) == null) _globals[path] = new DeclaredAt(source, at.Span, owner);
        }

        // ------------------------------------------------------------------ reading

        public DeclaredAt? FindGlobal(string path) =>
            _globals.TryGetValue(path, out DeclaredAt? at) ? at : _shared?.FindGlobal(path);

        public DeclaredAt? FindType(TypeId t) => _types.TryGetValue(t.Index, out DeclaredAt? at) ? at : _shared?.FindType(t);

        private DeclaredAt? FindMember(int type, string member) =>
            _members.TryGetValue((type, member), out DeclaredAt? at) ? at : _shared?.FindMember(type, member);

        /// <summary>The declaration of <paramref name="member"/> in a value of type <paramref name="t"/>, its class's bases included.</summary>
        public DeclaredAt? FindMember(TypeTable table, TypeId t, string member) => FindMember(table, t, member, 0);

        private DeclaredAt? FindMember(TypeTable table, TypeId t, string member, int depth)
        {
            for (int guard = 0; guard < 64 && !t.IsNone; guard++)
            {
                if (FindMember(t.Index, member) is DeclaredAt at) return at;
                TypeInfo info = table[t];
                switch (info.Kind)
                {
                    case TypeKind.Alias:
                        if (!info.Key.IsNone && FindMember(info.Key.Index, member) is DeclaredAt generic) return generic; // Pool<integer>
                        t = table.Resolve(t);
                        continue;
                    case TypeKind.Union:
                    case TypeKind.Intersection:
                        if (depth > 8) return null;
                        foreach (TypeId m in info.Members)
                            if (FindMember(table, m, member, depth + 1) is DeclaredAt one) return one;
                        return null;
                    case TypeKind.Distinct when table.IsClass(t):
                    {
                        TypeId declaration = table.ClassDeclaration(t);
                        if (declaration != t && FindMember(declaration.Index, member) is DeclaredAt own) return own;
                        t = table.ClassBase(t);
                        continue;
                    }
                    case TypeKind.TypeParam:
                    {
                        TypeId behaviour = table.Behaviour(t);
                        if (behaviour == t) return null;
                        t = behaviour;
                        continue;
                    }
                    default:
                        return null;
                }
            }
            return null;
        }

        // ------------------------------------------------------------------ names for display

        public string? NameOf(TypeId t) => _names.TryGetValue(t.Index, out string? name) ? name : _shared?.NameOf(t);

        public string? NameOfUnion(IReadOnlyList<TypeId> members) => NameOfUnion(Key(members));

        private string? NameOfUnion(string key) => _unions.TryGetValue(key, out string? name) ? name : _shared?.NameOfUnion(key);

        private static string Key(IReadOnlyList<TypeId> members)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < members.Count; i++) sb.Append(members[i].Index).Append(',');
            return sb.ToString();
        }
    }
}
