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

    /// <summary>A file a compilation read through its <see cref="ISourceResolver"/> (for cache keys, plan §5.7).</summary>
    public readonly struct ModuleDependency
    {
        public ModuleDependency(string path, SourceKind kind, ulong hash)
        {
            Path = path;
            Kind = kind;
            Hash = hash;
        }

        public string Path { get; }

        public SourceKind Kind { get; }

        /// <summary><see cref="LlunaCompiler.Hash"/> of the file's bytes when it was read.</summary>
        public ulong Hash { get; }

        public override string ToString() => Path + " " + Hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }
}
