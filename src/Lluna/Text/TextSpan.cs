#nullable enable

using System;

namespace Lluna.Text
{
    /// <summary>A range of bytes in a <see cref="SourceText"/> (UTF-8 offsets, not characters).</summary>
    public readonly struct TextSpan : IEquatable<TextSpan>
    {
        public readonly int Start;
        public readonly int Length;

        public TextSpan(int start, int length)
        {
            if (start < 0) throw new ArgumentOutOfRangeException(nameof(start));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            Start = start;
            Length = length;
        }

        public int End => Start + Length;

        public static TextSpan FromBounds(int start, int end) => new TextSpan(start, end - start);

        public bool Contains(int position) => position >= Start && position < End;

        public bool Equals(TextSpan other) => Start == other.Start && Length == other.Length;
        public override bool Equals(object? obj) => obj is TextSpan other && Equals(other);
        public override int GetHashCode() => (Start * 397) ^ Length;
        public override string ToString() => "[" + Start + ".." + End + ")";
    }

    /// <summary>1-based line and column (column counted in bytes, as Lua does).</summary>
    public readonly struct LinePosition
    {
        public readonly int Line;
        public readonly int Column;

        public LinePosition(int line, int column)
        {
            Line = line;
            Column = column;
        }

        public override string ToString() => Line + ":" + Column;
    }
}
