#nullable enable

using System.Collections.Generic;
using Lluna.Text;

namespace Lluna.Syntax
{
    /// <summary>Result of parsing one file: the tree, the comments (for directives) and the spans erasure blanks out.</summary>
    public sealed class SyntaxTree
    {
        public SyntaxTree(SourceText source, SourceKind kind, Chunk root, IReadOnlyList<Comment> comments,
            IReadOnlyList<TextSpan> erasures, IReadOnlyList<Node> lowerings)
        {
            Source = source;
            Kind = kind;
            Root = root;
            Comments = comments;
            Erasures = erasures;
            Lowerings = lowerings;
        }

        public SourceText Source { get; }
        public SourceKind Kind { get; }
        public Chunk Root { get; }
        public IReadOnlyList<Comment> Comments { get; }

        /// <summary>Type syntax to remove from the output, in source order; spans may nest (a declaration holds its types).</summary>
        public IReadOnlyList<TextSpan> Erasures { get; }

        /// <summary>Constructs that emit code (<see cref="ClassDecl"/>, <see cref="EnumDecl"/>, <see cref="IsExpr"/>), in source order.</summary>
        public IReadOnlyList<Node> Lowerings { get; }
    }
}
