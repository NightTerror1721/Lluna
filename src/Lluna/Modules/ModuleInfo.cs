#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Types;

namespace Lluna.Modules
{
    /// <summary>
    /// What <c>require</c> gives a checked file (plan §4.12): the type of the module's value (its final <c>return</c>)
    /// and the types it exports (<c>export type/interface/class/enum</c>, or the types of a <c>.d.lluna</c> module).
    /// Types belong to the compilation's <see cref="TypeTable"/>.
    /// </summary>
    public sealed class ModuleInfo
    {
        internal ModuleInfo(string path, TypeId value, Dictionary<string, TypeId> types)
        {
            Path = path;
            Value = value;
            Types = types;
        }

        /// <summary>The resolved path, or the name of a <c>declare module</c>.</summary>
        public string Path { get; }

        public TypeId Value { get; }

        /// <summary>The file, at its first line; null for a <c>declare module</c> or when types are not recorded (v0.11).</summary>
        public Checking.DeclaredAt? Start { get; internal set; }

        /// <summary>Where the fields of its value are declared; empty when types are not recorded (v0.11).</summary>
        internal readonly Dictionary<string, Checking.DeclaredAt> Members = new Dictionary<string, Checking.DeclaredAt>(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, TypeId> Types { get; }

        /// <summary>Names of the exported types, in declaration order (the declaration writer keeps it).</summary>
        public IReadOnlyList<string> Order => _order;

        internal readonly List<string> _order = new List<string>();

        /// <summary>What types alone do not say about an exported class: its value, whether it is abstract, its private and protected members.</summary>
        internal sealed class ClassFacts
        {
            public ClassFacts(TypeId value, bool isAbstract, HashSet<string> hidden)
            {
                Value = value;
                IsAbstract = isAbstract;
                Hidden = hidden;
            }

            public TypeId Value { get; }
            public bool IsAbstract { get; }
            public HashSet<string> Hidden { get; }
        }

        internal readonly Dictionary<string, ClassFacts> Classes = new Dictionary<string, ClassFacts>(StringComparer.Ordinal);

        /// <summary>The members of the exported enums (types alone do not keep them).</summary>
        internal readonly Dictionary<string, Checking.EnumLayout> Enums = new Dictionary<string, Checking.EnumLayout>(StringComparer.Ordinal);

        internal static ModuleInfo Untyped(string path, TypeTable t) =>
            new ModuleInfo(path, t.Any, new Dictionary<string, TypeId>(StringComparer.Ordinal));
    }

    /// <summary>
    /// One <c>require</c> a compilation resolved through its <see cref="ISourceResolver"/> (for cache keys, plan §5.7):
    /// what was asked, from which file, and the file it gave (<see cref="Path"/> "" when none was found).
    /// </summary>
    public readonly struct ModuleDependency
    {
        public ModuleDependency(string request, string from, string path, SourceKind kind, ulong hash)
        {
            Request = request;
            From = from;
            Path = path;
            Kind = kind;
            Hash = hash;
        }

        /// <summary>The <c>require</c> argument.</summary>
        public string Request { get; }

        /// <summary>The path of the file that required it.</summary>
        public string From { get; }

        /// <summary>The file found; "" when none was (a file added later changes the key).</summary>
        public string Path { get; }

        public SourceKind Kind { get; }

        /// <summary><see cref="LlunaCompiler.Hash"/> of the file's bytes when it was read (0 when none was found).</summary>
        public ulong Hash { get; }

        public bool Found => Path.Length > 0;

        public override string ToString() => Request + " -> " + (Found ? Path + " " + Hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture) : "(not found)");
    }
}
