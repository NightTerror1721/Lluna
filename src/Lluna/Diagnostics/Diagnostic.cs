#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Text;

namespace Lluna.Diagnostics
{
    public enum Severity : byte
    {
        Info = 0,
        Warning = 1,
        Error = 2,
    }

    /// <summary>
    /// One message of the compiler. <see cref="Code"/> is the number of an <c>LNxxxx</c> code (docs/Diagnostics.md);
    /// a host lint rule uses its own <see cref="Prefix"/> (<c>POP0001</c>).
    /// </summary>
    public readonly struct Diagnostic
    {
        public const string LlunaPrefix = "LN";

        public readonly int Code;
        public readonly Severity Severity;
        public readonly TextSpan Span;
        public readonly string Message;
        private readonly string? _prefix;

        public Diagnostic(int code, Severity severity, TextSpan span, string message)
            : this(LlunaPrefix, code, severity, span, message)
        {
        }

        /// <summary>A diagnostic with a prefix: upper-case ASCII letters, <c>LN</c> for Lluna, a host's own for its rules.</summary>
        public Diagnostic(string prefix, int code, Severity severity, TextSpan span, string message)
        {
            if (!IsPrefix(prefix)) throw new ArgumentException("A diagnostic prefix is 1 to 8 upper-case ASCII letters.", nameof(prefix));
            if (code < 0 || code > 9999) throw new ArgumentOutOfRangeException(nameof(code), "A diagnostic code has 4 digits.");
            _prefix = prefix == LlunaPrefix ? null : prefix;
            Code = code;
            Severity = severity;
            Span = span;
            Message = message;
        }

        /// <summary><c>LN</c> for the compiler's own diagnostics.</summary>
        public string Prefix => _prefix ?? LlunaPrefix;

        /// <summary>A diagnostic of Lluna itself (prefix <c>LN</c>), not of a host rule.</summary>
        public bool IsLluna => _prefix == null;

        public string Id => Prefix + Code.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

        public static bool IsPrefix(string? prefix)
        {
            if (prefix == null || prefix.Length == 0 || prefix.Length > 8) return false;
            foreach (char c in prefix) if (c < 'A' || c > 'Z') return false;
            return true;
        }

        /// <summary><c>path:line:column: severity LNxxxx: message</c>, the format of every Lluna tool.</summary>
        public string Format(SourceText source)
        {
            LinePosition at = source.GetLinePosition(Span.Start);
            string severity = Severity == Severity.Error ? "error" : Severity == Severity.Warning ? "warning" : "info";
            return source.Path + ":" + at.Line + ":" + at.Column + ": " + severity + " " + Id + ": " + Message;
        }

        public override string ToString() => Id + " " + Span + " " + Message;
    }

    /// <summary>Collects diagnostics of one compilation, in the order they are reported.</summary>
    public sealed class DiagnosticBag
    {
        private readonly List<Diagnostic> _items = new List<Diagnostic>();

        public int Count => _items.Count;

        public bool HasErrors => ErrorCount > 0;

        /// <summary>How many of the diagnostics are errors.</summary>
        public int ErrorCount { get; private set; }

        public IReadOnlyList<Diagnostic> Items => _items;

        public void Report(int code, Severity severity, TextSpan span, string message) => Add(new Diagnostic(code, severity, span, message));

        /// <summary>A diagnostic of a host rule (its own prefix) or one kept from another bag.</summary>
        public void Add(Diagnostic diagnostic)
        {
            _items.Add(diagnostic);
            if (diagnostic.Severity == Severity.Error)
                ErrorCount++;
        }

        public void Error(int code, TextSpan span, string message) => Report(code, Severity.Error, span, message);

        /// <summary>
        /// Stable sort by source position (diagnostics of later passes join the right place), without repeats (a type
        /// annotation resolved twice, for the signature and for the body, reports once).
        /// </summary>
        public void SortByPosition()
        {
            var ordered = new List<(int Index, Diagnostic Item)>(_items.Count);
            var seen = new HashSet<(string, int, int, string)>();
            for (int i = 0; i < _items.Count; i++)
            {
                Diagnostic d = _items[i];
                if (seen.Add((d.Id, d.Span.Start, d.Span.Length, d.Message))) ordered.Add((i, d));
            }
            ordered.Sort((a, b) =>
            {
                int c = a.Item.Span.Start.CompareTo(b.Item.Span.Start);
                return c != 0 ? c : a.Index.CompareTo(b.Index);
            });
            _items.Clear();
            ErrorCount = 0;
            for (int i = 0; i < ordered.Count; i++) Add(ordered[i].Item);
        }

        public void Clear()
        {
            _items.Clear();
            ErrorCount = 0;
        }

        /// <summary>Drops the diagnostics after the first <paramref name="count"/> (a speculative parse that is undone).</summary>
        internal void Truncate(int count)
        {
            _items.RemoveRange(count, _items.Count - count);
            ErrorCount = 0;
            foreach (Diagnostic d in _items)
                if (d.Severity == Severity.Error) ErrorCount++;
        }

        public Diagnostic this[int index] => _items[index];

        public IEnumerator<Diagnostic> GetEnumerator() => _items.GetEnumerator();

        internal static string Quote(string text) => text.Length > 40 ? text.Substring(0, 40) + "…" : text;

        internal static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
