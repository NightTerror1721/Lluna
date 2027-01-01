#nullable enable

using Lluna.Checking;
using Lluna.Text;

namespace Lluna.Tooling
{
    /// <summary>What an editor shows about a name (v0.11).</summary>
    public sealed class SymbolInfo
    {
        internal SymbolInfo(SemanticToken token, string name, string signature, string? documentation, string? deprecated, DeclaredAt? declared)
        {
            Token = token;
            Name = name;
            Signature = signature;
            Documentation = documentation;
            Deprecated = deprecated;
            Declared = declared;
        }

        public SemanticToken Token { get; }
        public string Name { get; }

        /// <summary>
        /// One line, without what <see cref="SemanticToken.Kind"/> already says: <c>price: integer</c>,
        /// <c>spawn(what: SpawnUnits): Unit[]</c> (no <c>self</c>), <c>Goods = { … }</c>; the name alone when there is no type.
        /// </summary>
        public string Signature { get; }

        /// <summary>Its <c>---</c> lines, from whichever file declares it; null when it has none.</summary>
        public string? Documentation { get; }

        /// <summary>The note of <c>@deprecated</c> ("" without one); null when it is not deprecated.</summary>
        public string? Deprecated { get; }

        /// <summary>Where it is declared; null when nothing declares it (<c>self</c>, built-in types).</summary>
        public DeclaredAt? Declared { get; }

        public TextSpan Span => Token.Span;
    }
}
