#nullable enable

using System;
using Lluna.Text;

namespace Lluna.Tooling
{
    /// <summary>What a name of a file is, for highlighting and hovers (v0.11). New values are added at the end.</summary>
    public enum SemanticKind : byte
    {
        /// <summary>A name nothing is known about (an unknown global, a field of an untyped value).</summary>
        Unknown,
        Local,

        /// <summary>A local marked <c>&lt;const&gt;</c>.</summary>
        Constant,
        Parameter,
        Self,
        LoopVariable,

        /// <summary>A function of this file held by a local or global name.</summary>
        LocalFunction,

        /// <summary>A local that holds <c>require("x")</c>.</summary>
        Module,

        /// <summary>A global declared by this file (<c>global x</c>).</summary>
        DeclaredGlobal,

        /// <summary>A global of the host or the library that is not a function (<c>Map</c>, <c>string</c>).</summary>
        Global,
        GlobalFunction,

        /// <summary>A constant of the host or of an enum (<c>Tribe.Blue</c>).</summary>
        Member,
        Method,
        Property,

        /// <summary>A name in a table constructor (<c>{ name = 1 }</c>).</summary>
        TableKey,

        /// <summary>A function this file gives to a member that a declared class or type has (<c>function level:OnStart()</c>).</summary>
        Hook,

        /// <summary>A class, enum, interface or alias, in types and as a value.</summary>
        Type,
        BuiltinType,
        TypeParameter,

        /// <summary>The string of <c>require("x")</c>, with its quotes.</summary>
        ModulePath,
        Attribute,
        Label,
    }

    [Flags]
    public enum SemanticModifiers : byte
    {
        None = 0,
        Declaration = 1,
        Readonly = 2,
        Deprecated = 4,

        /// <summary>A local that is never read.</summary>
        Unused = 8,

        /// <summary>A variable assigned after its declaration.</summary>
        Reassigned = 16,

        /// <summary>From Lua's own library.</summary>
        Library = 32,
    }

    /// <summary>A name of a file and what it is.</summary>
    public readonly struct SemanticToken
    {
        public SemanticToken(TextSpan span, SemanticKind kind, SemanticModifiers modifiers, string owner, string typeName)
        {
            Span = span;
            Kind = kind;
            Modifiers = modifiers;
            Owner = owner;
            TypeName = typeName;
        }

        public TextSpan Span { get; }
        public SemanticKind Kind { get; }
        public SemanticModifiers Modifiers { get; }

        /// <summary>For a member: the type or global that declares it (<c>Script</c>, <c>ButtonSpec</c>), or "".</summary>
        public string Owner { get; }

        /// <summary>The declared class of its value (<c>LevelScript</c>), or "".</summary>
        public string TypeName { get; }

        public bool Has(SemanticModifiers modifier) => (Modifiers & modifier) != 0;

        public override string ToString() => Kind + (Modifiers == 0 ? "" : " (" + Modifiers + ")") + " " + Span;
    }
}
