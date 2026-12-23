#nullable enable

using Lluna.Syntax;

namespace Lluna.Binding
{
    /// <summary>What a name refers to.</summary>
    public enum SymbolKind : byte
    {
        /// <summary><c>local x</c>, <c>local function f</c>.</summary>
        Local,
        /// <summary>A function parameter (also the implicit <c>self</c> of a method).</summary>
        Parameter,
        /// <summary>Named vararg parameter <c>...t</c> (read-only in Lua 5.5).</summary>
        VarargParameter,
        /// <summary>A loop variable of a numeric or generic <c>for</c>.</summary>
        ForVariable,
        /// <summary>A name declared by <c>global x</c> or <c>global function f</c>.</summary>
        DeclaredGlobal,
        /// <summary>A free name: a field of <c>_ENV</c> under the default (or a collective) global declaration.</summary>
        FreeGlobal,
        /// <summary>Internal variables Lua creates (for-loop state, vararg table). Never named in source.</summary>
        Hidden,
    }

    /// <summary>Lua 5.5 variable attribute.</summary>
    public enum VarAttrib : byte
    {
        Regular,
        Const,
        Close,
        /// <summary>A <c>&lt;const&gt;</c> local whose value is a compile-time constant (Lua keeps it out of registers).</summary>
        CompileTimeConstant,
    }

    /// <summary>A declared variable (one per declaration, shared by every reference to it).</summary>
    public sealed class Symbol
    {
        public Symbol(string name, SymbolKind kind, VarAttrib attrib, NameNode? declaration, int function)
        {
            Name = name;
            Kind = kind;
            Attrib = attrib;
            Declaration = declaration;
            Function = function;
        }

        public string Name { get; }
        public SymbolKind Kind { get; }
        public VarAttrib Attrib { get; internal set; }

        /// <summary>The name node of the declaration; null for implicit symbols (free globals, <c>self</c>, hidden).</summary>
        public NameNode? Declaration { get; }

        /// <summary>Index of the function that declares it (0 = main chunk); -1 for free globals.</summary>
        public int Function { get; }

        /// <summary>Byte offset where the name goes out of scope (the end of its block); <c>int.MaxValue</c> for free globals and the main chunk's names.</summary>
        public int ScopeEnd { get; internal set; } = int.MaxValue;

        /// <summary>True when an assignment to the name is a Lua 5.5 compile error.</summary>
        public bool IsReadOnly => Attrib != VarAttrib.Regular || Kind == SymbolKind.VarargParameter;

        public bool IsGlobal => Kind == SymbolKind.DeclaredGlobal || Kind == SymbolKind.FreeGlobal;

        public override string ToString() => Kind + " " + Name + (Attrib != VarAttrib.Regular ? " <" + Attrib + ">" : "");
    }

    /// <summary>A resolved name use.</summary>
    public readonly struct Reference
    {
        public Reference(Symbol symbol, bool readOnly)
        {
            Symbol = symbol;
            ReadOnly = readOnly;
        }

        public Symbol Symbol { get; }

        /// <summary>Read-only by the symbol's attribute or, for a free global, by a <c>global&lt;const&gt; *</c> in scope.</summary>
        public bool ReadOnly { get; }
    }
}
