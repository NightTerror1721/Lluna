#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Lluna.Binding;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Emit
{
    /// <summary>
    /// Writes Lua 5.5 from a syntax tree: type syntax is erased (replaced by spaces, line breaks kept) and the
    /// constructs that emit code are lowered in place (<see cref="Lowering"/>). Line <i>n</i> of the output is line
    /// <i>n</i> of the source (P3), and a file without Lluna syntax comes out byte for byte the same.
    /// </summary>
    public static class Emitter
    {
        /// <summary>Lua text for <paramref name="tree"/>, or null for a declaration file (no output).</summary>
        public static byte[]? Emit(SyntaxTree tree, DiagnosticBag diagnostics) => Emit(tree, null, diagnostics);

        /// <summary>Lua text; <paramref name="binding"/> (null after syntax errors) drives the lowering.</summary>
        public static byte[]? Emit(SyntaxTree tree, BindResult? binding, DiagnosticBag diagnostics)
        {
            if (tree.Kind == SourceKind.Declarations)
                return null;
            var edits = new List<Edit>();
            if (binding != null)
            {
                foreach (Node node in tree.Lowerings)
                    if (node is ClassDecl || node is IsExpr)
                        diagnostics.Error(9004, node.Span, "'" + (node is ClassDecl ? "class" : "is") + "' is not supported yet by this compiler version.");
                edits.AddRange(Lowering.Lower(tree, binding, diagnostics));
            }
            return Write(tree, edits);
        }

        private static byte[] Write(SyntaxTree tree, List<Edit> lowered)
        {
            ReadOnlySpan<byte> src = tree.Source.Bytes;
            lowered.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
            // erasures inside a lowered range are covered by it
            var erasures = new List<TextSpan>();
            foreach (TextSpan e in tree.Erasures)
                if (!Covered(lowered, e)) erasures.Add(e);
            erasures.Sort((a, b) => a.Start.CompareTo(b.Start));
            var separators = new HashSet<int>(tree.Separators);
            var output = new MemoryStream(src.Length + 64);
            int pos = 0, li = 0, ei = 0;
            while (true)
            {
                bool takeLowered = li < lowered.Count && (ei >= erasures.Count || lowered[li].Start <= erasures[ei].Start);
                if (!takeLowered && ei >= erasures.Count) break;
                int start = takeLowered ? lowered[li].Start : erasures[ei].Start;
                int end = takeLowered ? lowered[li].End : erasures[ei].End;
                if (start < pos) // nested or overlapping erasure already written
                {
                    if (takeLowered) li++;
                    else ei++;
                    if (end > pos) { Blank(output, src, pos, end, separators); pos = end; }
                    continue;
                }
                output.Write(src.Slice(pos, start - pos));
                if (takeLowered)
                {
                    byte[] text = Encoding.UTF8.GetBytes(lowered[li].Text);
                    output.Write(text, 0, text.Length);
                    for (int i = start; i < end; i++)
                        if (src[i] == (byte)'\n' || src[i] == (byte)'\r') output.WriteByte(src[i]);
                    li++;
                }
                else
                {
                    Blank(output, src, start, end, separators);
                    ei++;
                }
                pos = end;
            }
            output.Write(src.Slice(pos));
            return output.ToArray();
        }

        private static bool Covered(List<Edit> lowered, TextSpan e)
        {
            foreach (Edit l in lowered)
                if (l.Start <= e.Start && e.End <= l.End && l.End > l.Start) return true;
            return false;
        }

        /// <summary>Spaces for the bytes of [start, end), line breaks kept; a separator position gets ';'.</summary>
        private static void Blank(MemoryStream output, ReadOnlySpan<byte> src, int start, int end, HashSet<int> separators)
        {
            for (int i = start; i < end; i++)
            {
                byte b = src[i];
                output.WriteByte(separators.Contains(i) ? (byte)';' : b == (byte)'\n' || b == (byte)'\r' ? b : (byte)' ');
            }
        }
    }
}
