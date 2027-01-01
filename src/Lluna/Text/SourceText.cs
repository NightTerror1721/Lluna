#nullable enable

using System;
using System.Collections.Generic;
using System.Text;

namespace Lluna.Text
{
    /// <summary>
    /// An immutable source file as UTF-8 bytes. Lua works on bytes, so do spans and columns. Line starts are found once,
    /// lazily, and recognise <c>\n</c>, <c>\r</c>, <c>\r\n</c> and <c>\n\r</c> as one line break each (as Lua's lexer does).
    /// </summary>
    public sealed class SourceText
    {
        private readonly byte[] _bytes;
        private int[]? _lineStarts;

        public SourceText(string path, byte[] utf8)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
            _bytes = utf8 ?? throw new ArgumentNullException(nameof(utf8));
        }

        public static SourceText FromString(string path, string text) => new SourceText(path, Encoding.UTF8.GetBytes(text));

        /// <summary>Path used in diagnostics and as the Lua chunk name.</summary>
        public string Path { get; }

        public int Length => _bytes.Length;

        public ReadOnlySpan<byte> Bytes => _bytes;

        public byte this[int index] => _bytes[index];

        public ReadOnlySpan<byte> Slice(TextSpan span) => new ReadOnlySpan<byte>(_bytes, span.Start, span.Length);

        public string ToString(TextSpan span) => Encoding.UTF8.GetString(_bytes, span.Start, span.Length);

        public override string ToString() => Encoding.UTF8.GetString(_bytes);

        public int LineCount => LineStarts.Length;

        /// <summary>1-based line and byte column of <paramref name="position"/>.</summary>
        public LinePosition GetLinePosition(int position)
        {
            if (position < 0 || position > _bytes.Length) throw new ArgumentOutOfRangeException(nameof(position));
            int[] starts = LineStarts;
            int index = Array.BinarySearch(starts, position);
            if (index < 0) index = ~index - 1;
            return new LinePosition(index + 1, position - starts[index] + 1);
        }

        /// <summary>Byte offset where 1-based <paramref name="line"/> starts.</summary>
        public int GetLineStart(int line) => LineStarts[line - 1];

        /// <summary>
        /// The <c>---</c> comment lines just above the line of <paramref name="position"/> (attribute lines between them
        /// are skipped), without the dashes; null when there are none. Editors show it as the documentation (plan §12.5).
        /// </summary>
        public string? DocCommentBefore(int position)
        {
            if (position < 0 || position > _bytes.Length) return null;
            int line = GetLinePosition(position).Line;
            var lines = new List<string>();
            for (int l = line - 1; l >= 1; l--)
            {
                int start = GetLineStart(l), end = l < LineCount ? GetLineStart(l + 1) : _bytes.Length;
                string text = Encoding.UTF8.GetString(_bytes, start, end - start).Trim();
                if (text.StartsWith("---", StringComparison.Ordinal) && !text.StartsWith("----", StringComparison.Ordinal))
                {
                    text = text.Substring(3);
                    lines.Add(text.StartsWith(" ", StringComparison.Ordinal) ? text.Substring(1) : text);
                    continue;
                }
                if (text.StartsWith("@", StringComparison.Ordinal) && lines.Count == 0) continue;
                break;
            }
            if (lines.Count == 0) return null;
            lines.Reverse();
            return string.Join("\n", lines);
        }

        /// <summary>What a file says about itself: its first <c>---</c> lines, unless they belong to a function or a type right below; else null (v0.11).</summary>
        public string? DocCommentAtStart()
        {
            bool any = false;
            for (int l = 1; l <= LineCount; l++)
            {
                int start = GetLineStart(l), end = l < LineCount ? GetLineStart(l + 1) : _bytes.Length;
                string text = Encoding.UTF8.GetString(_bytes, start, end - start).Trim();
                if (text.StartsWith("---", StringComparison.Ordinal) && !text.StartsWith("----", StringComparison.Ordinal)) any = true;
                else if (any) return Documented(text) ? null : DocCommentBefore(start);
                else if (text.Length > 0 && !text.StartsWith("--", StringComparison.Ordinal) && !text.StartsWith("#", StringComparison.Ordinal)) return null;
            }
            return null;
        }

        private static readonly string[] s_documented = { "function ", "local function ", "class ", "export ", "declare ", "enum ", "type ", "interface ", "@" };

        private static bool Documented(string line)
        {
            foreach (string word in s_documented)
                if (line.StartsWith(word, StringComparison.Ordinal)) return true;
            return false;
        }

        private int[] LineStarts => _lineStarts ??= ComputeLineStarts(_bytes);

        private static int[] ComputeLineStarts(byte[] bytes)
        {
            var starts = new List<int> { 0 };
            int i = 0;
            while (i < bytes.Length)
            {
                byte b = bytes[i];
                if (b == (byte)'\n' || b == (byte)'\r')
                {
                    i++;
                    if (i < bytes.Length && (bytes[i] == (byte)'\n' || bytes[i] == (byte)'\r') && bytes[i] != b)
                        i++;
                    starts.Add(i);
                }
                else
                {
                    i++;
                }
            }
            return starts.ToArray();
        }
    }
}
