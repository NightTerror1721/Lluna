#nullable enable

using Lluna.Text;

namespace Lluna.Syntax
{
    /// <summary>One token: kind and byte span. Text is read back from the <see cref="SourceText"/>.</summary>
    public readonly struct Token
    {
        public readonly TokenKind Kind;
        public readonly TextSpan Span;
        /// <summary>True when a line break or comment-with-line-break comes between the previous token and this one.</summary>
        public readonly bool StartsLine;

        public Token(TokenKind kind, TextSpan span, bool startsLine)
        {
            Kind = kind;
            Span = span;
            StartsLine = startsLine;
        }

        public override string ToString() => Kind + Span.ToString();
    }

    public enum CommentKind : byte
    {
        /// <summary><c>--</c> to end of line.</summary>
        Line,
        /// <summary><c>--[[ ]]</c> with any level.</summary>
        Long,
        /// <summary><c>#</c> first line of a chunk (skipped by luaL_loadfile).</summary>
        Shebang,
    }

    public readonly struct Comment
    {
        public readonly CommentKind Kind;
        public readonly TextSpan Span;

        public Comment(CommentKind kind, TextSpan span)
        {
            Kind = kind;
            Span = span;
        }
    }
}
