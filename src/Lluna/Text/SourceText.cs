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
