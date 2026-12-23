#nullable enable

using System.Collections.Generic;
using Lluna.Diagnostics;
using Lluna.Text;

namespace Lluna.Syntax
{
    public enum Strictness : byte
    {
        NoCheck = 0,
        NonStrict = 1,
        Strict = 2,
    }

    /// <summary>
    /// File directives (<c>--!strict</c>, <c>--!nonstrict</c>, <c>--!nocheck</c>, <c>--!strictIndex</c>, <c>--!target 5.5</c>):
    /// line comments before the first token. Also collects <c>--@lluna-ignore LNxxxx</c> comments anywhere.
    /// </summary>
    public sealed class Directives
    {
        private Directives(Strictness? strictness, bool strictIndex, IReadOnlyList<Suppression> suppressions)
        {
            Strictness = strictness;
            StrictIndex = strictIndex;
            Suppressions = suppressions;
        }

        /// <summary>Null when the file does not say (the default depends on the file kind).</summary>
        public Strictness? Strictness { get; }

        public bool StrictIndex { get; }

        public IReadOnlyList<Suppression> Suppressions { get; }

        /// <summary>An ignore comment: silences diagnostic <see cref="Code"/> on line <see cref="Line"/>.</summary>
        public readonly struct Suppression
        {
            public Suppression(int code, int line, TextSpan span)
                : this(Diagnostic.LlunaPrefix, code, line, span)
            {
            }

            public Suppression(string prefix, int code, int line, TextSpan span)
            {
                Prefix = prefix;
                Code = code;
                Line = line;
                Span = span;
            }

            /// <summary><c>LN</c>, or a host rule's prefix.</summary>
            public string Prefix { get; }
            public int Code { get; }
            public int Line { get; }
            public TextSpan Span { get; }
        }

        public static Directives Read(SyntaxTree tree, DiagnosticBag diagnostics)
        {
            SourceText src = tree.Source;
            int firstToken = tree.FirstTokenStart;
            Strictness? strictness = null;
            bool strictIndex = false;
            var suppressions = new List<Suppression>();
            if (tree.Kind == SourceKind.Lua) // P1: a plain Lua file is never rejected for its comments
                return new Directives(null, false, suppressions);
            foreach (Comment c in tree.Comments)
            {
                if (c.Kind != CommentKind.Line) continue;
                string text = src.ToString(c.Span);
                if (text.StartsWith("--@lluna-ignore", System.StringComparison.Ordinal))
                {
                    string rest = text.Substring("--@lluna-ignore".Length).Trim();
                    int line = src.GetLinePosition(c.Span.Start).Line + 1;
                    int digits = rest.Length - 4;
                    if (digits > 0 && Diagnostic.IsPrefix(rest.Substring(0, digits)) &&
                        int.TryParse(rest.Substring(digits), System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out int code))
                        suppressions.Add(new Suppression(rest.Substring(0, digits), code, line, c.Span));
                    else
                        diagnostics.Report(2, Severity.Warning, c.Span, "'--@lluna-ignore' needs a diagnostic code.");
                    continue;
                }
                if (c.Span.Start > firstToken || !text.StartsWith("--!", System.StringComparison.Ordinal))
                    continue;
                string word = text.Substring(3).Trim();
                switch (word)
                {
                    case "strict": strictness = Syntax.Strictness.Strict; break;
                    case "nonstrict": strictness = Syntax.Strictness.NonStrict; break;
                    case "nocheck": strictness = Syntax.Strictness.NoCheck; break;
                    case "strictIndex": strictIndex = true; break;
                    default:
                        if (word.StartsWith("target", System.StringComparison.Ordinal) &&
                            (word.Length == 6 || word[6] == ' '))
                        {
                            string target = word.Substring(6).Trim();
                            if (target != "5.5")
                                diagnostics.Error(4, c.Span, "Unsupported target '" + target + "' (supported: 5.5).");
                        }
                        else
                        {
                            diagnostics.Error(1, c.Span, "Unknown directive '--!" + word + "'.");
                        }
                        break;
                }
            }
            return new Directives(strictness, strictIndex, suppressions);
        }

        /// <summary>
        /// Only checker and lint diagnostics (LN2000–LN8999) can be suppressed: syntax and compiler errors never, nor the
        /// host's sandbox rules (LN4008 forbidden metamethods, LN5004 removed globals), nor the v0.10 constructs that cannot be
        /// lowered (LN4108 '??', LN4109 optional chains).
        /// </summary>
        public static bool IsSuppressible(int code) => code >= 2000 && code < 9000 && code != 4008 && code != 5004 && code != 4108 && code != 4109;

        /// <summary>Removes suppressed diagnostics; warns (LN0003) about ignores that matched nothing.</summary>
        public void ApplySuppressions(SourceText source, DiagnosticBag diagnostics)
        {
            if (Suppressions.Count == 0) return;
            var used = new bool[Suppressions.Count];
            var kept = new List<Diagnostic>();
            foreach (Diagnostic d in diagnostics.Items)
            {
                int line = source.GetLinePosition(d.Span.Start).Line;
                int hit = -1;
                for (int i = 0; i < Suppressions.Count; i++)
                    if (Suppressions[i].Code == d.Code && Suppressions[i].Prefix == d.Prefix && Suppressions[i].Line == line &&
                        (!d.IsLluna || IsSuppressible(d.Code)))
                    {
                        hit = i;
                        break;
                    }
                if (hit >= 0) used[hit] = true;
                else kept.Add(d);
            }
            diagnostics.Clear();
            foreach (Diagnostic d in kept)
                diagnostics.Add(d);
            for (int i = 0; i < Suppressions.Count; i++)
                if (!used[i])
                    diagnostics.Report(3, Severity.Warning, Suppressions[i].Span,
                        "'--@lluna-ignore " + Suppressions[i].Prefix + Suppressions[i].Code.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) +
                        "' suppresses nothing.");
        }
    }
}
