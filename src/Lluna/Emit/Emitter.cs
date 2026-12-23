#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Lluna.Binding;
using Lluna.Checking;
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
        public static byte[]? Emit(SyntaxTree tree, DiagnosticBag diagnostics) => Emit(tree, null, null, diagnostics);

        /// <summary>
        /// Lua text; <paramref name="binding"/> (null after syntax errors) drives the lowering, and <paramref name="check"/>
        /// (null in unchecked files) says what <c>is</c> tests.
        /// </summary>
        public static byte[]? Emit(SyntaxTree tree, BindResult? binding, CheckResult? check, DiagnosticBag diagnostics) =>
            Emit(tree, binding, check, diagnostics, check?.HostEnums);

        /// <summary>As above; <paramref name="hostEnums"/> (<c>declare enum</c>) are written as literals in <c>.lluna</c> files, checked or not.</summary>
        public static byte[]? Emit(SyntaxTree tree, BindResult? binding, CheckResult? check, DiagnosticBag diagnostics,
            IReadOnlyDictionary<string, EnumLayout>? hostEnums) => Emit(tree, binding, check, diagnostics, hostEnums, false);

        /// <summary>
        /// As above; with <paramref name="checkedMode"/> (plan §6.4) a checked file also gets run-time checks of its
        /// annotated parameters, of <c>e!</c> and of <c>assertNever</c>.
        /// </summary>
        public static byte[]? Emit(SyntaxTree tree, BindResult? binding, CheckResult? check, DiagnosticBag diagnostics,
            IReadOnlyDictionary<string, EnumLayout>? hostEnums, bool checkedMode)
        {
            if (tree.Kind == SourceKind.Declarations)
                return null;
            var edits = new List<Edit>();
            if (binding != null)
                edits.AddRange(Lowering.Lower(tree, binding, diagnostics, check?.IsTests, tree.Kind == SourceKind.Lluna ? hostEnums : null,
                    check?.BaseExpressions, checkedMode && tree.Kind == SourceKind.Lluna ? check : null, check));
            return Write(tree, edits, 0, tree.Source.Bytes.Length);
        }

        /// <summary>
        /// The output for source bytes [<paramref name="from"/>, <paramref name="to"/>): edits applied (insertions at one
        /// position in the order they were made), erasures blanked.
        /// </summary>
        internal static byte[] Write(SyntaxTree tree, List<Edit> lowered, int from, int to)
        {
            ReadOnlySpan<byte> src = tree.Source.Bytes.Slice(0, to);
            lowered.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End != b.End ? a.End.CompareTo(b.End) : a.Order.CompareTo(b.Order));
            // erasures inside a lowered range are covered by it
            var erasures = new List<TextSpan>();
            foreach (TextSpan e in tree.Erasures)
                if (e.Start >= from && e.End <= to && !Covered(lowered, e)) erasures.Add(e);
            erasures.Sort((a, b) => a.Start.CompareTo(b.Start));
            var separators = new HashSet<int>(tree.Separators);
            var output = new MemoryStream(to - from + 64);
            int pos = from, li = 0, ei = 0;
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
