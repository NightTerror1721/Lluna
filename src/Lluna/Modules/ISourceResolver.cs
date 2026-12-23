#nullable enable

using Lluna.Text;

namespace Lluna.Modules
{
    /// <summary>
    /// Finds the file behind <c>require("name")</c> (plan §4.12, §5.3): content folders, mods, declaration roots.
    /// Must be safe to call from several compilations at once.
    /// </summary>
    public interface ISourceResolver
    {
        /// <param name="requirePath">The string given to <c>require</c>, as written.</param>
        /// <param name="fromPath">Path of the file that requires it.</param>
        /// <param name="source">The module's text; its <see cref="SourceText.Path"/> identifies the module (one file, one module).</param>
        /// <param name="kind"><c>.lluna</c> (checked), <c>.lua</c> (typed <c>any</c>) or <c>.d.lluna</c> (its declarations are the module).</param>
        bool TryResolve(string requirePath, string fromPath, out SourceText source, out SourceKind kind);
    }
}
