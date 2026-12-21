#nullable enable

using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Emit
{
    /// <summary>
    /// Writes Lua 5.5 from a syntax tree by erasure: the output is the source with every type-syntax span replaced by
    /// spaces, line breaks kept. So line <i>n</i> of the output is line <i>n</i> of the source (P3), and a file without
    /// type syntax comes out byte for byte the same.
    /// </summary>
    public static class Emitter
    {
        /// <summary>Lua text for <paramref name="tree"/>, or null for a declaration file (no output).</summary>
        public static byte[]? Emit(SyntaxTree tree, DiagnosticBag diagnostics)
        {
            if (tree.Kind == SourceKind.Declarations)
                return null;
            foreach (Node node in tree.Lowerings)
            {
                string what = node is ClassDecl ? "class" : node is EnumDecl ? "enum" : "is";
                diagnostics.Error(9004, node.Span, "'" + what + "' is not supported yet by this compiler version.");
            }
            byte[] output = tree.Source.Bytes.ToArray();
            IReadOnlyList<TextSpan> erasures = tree.Erasures;
            for (int e = 0; e < erasures.Count; e++)
            {
                TextSpan span = erasures[e];
                for (int i = span.Start; i < span.End; i++)
                {
                    byte b = output[i];
                    if (b != (byte)'\n' && b != (byte)'\r')
                        output[i] = (byte)' ';
                }
            }
            foreach (int at in tree.Separators)
                output[at] = (byte)';';
            return output;
        }
    }
}
