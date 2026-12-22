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

    /// <summary>One message of the compiler. <see cref="Code"/> is the number of an <c>LNxxxx</c> code (docs/Diagnostics.md).</summary>
    public readonly struct Diagnostic
    {
        public readonly int Code;
        public readonly Severity Severity;
        public readonly TextSpan Span;
        public readonly string Message;

        public Diagnostic(int code, Severity severity, TextSpan span, string message)
        {
            Code = code;
            Severity = severity;
            Span = span;
            Message = message;
        }

        public string Id => "LN" + Code.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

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

        public bool HasErrors { get; private set; }

        public IReadOnlyList<Diagnostic> Items => _items;

        public void Report(int code, Severity severity, TextSpan span, string message)
        {
            _items.Add(new Diagnostic(code, severity, span, message));
            if (severity == Severity.Error)
                HasErrors = true;
        }

        public void Error(int code, TextSpan span, string message) => Report(code, Severity.Error, span, message);

        /// <summary>Stable sort by source position (diagnostics of later passes join the right place).</summary>
        public void SortByPosition()
        {
            var ordered = new List<(int Index, Diagnostic Item)>(_items.Count);
            for (int i = 0; i < _items.Count; i++) ordered.Add((i, _items[i]));
            ordered.Sort((a, b) =>
            {
                int c = a.Item.Span.Start.CompareTo(b.Item.Span.Start);
                return c != 0 ? c : a.Index.CompareTo(b.Index);
            });
            for (int i = 0; i < ordered.Count; i++) _items[i] = ordered[i].Item;
        }

        public void Clear()
        {
            _items.Clear();
            HasErrors = false;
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
