#nullable enable

namespace Lluna
{
    /// <summary>What a source file is; decides which syntax the parser accepts.</summary>
    public enum SourceKind : byte
    {
        /// <summary><c>.lluna</c>: Lua 5.5 plus type syntax.</summary>
        Lluna = 0,
        /// <summary><c>.lua</c>: plain Lua 5.5, no Lluna syntax (contextual words stay names).</summary>
        Lua = 1,
        /// <summary><c>.d.lluna</c>: declarations only, no output.</summary>
        Declarations = 2,
    }
}
