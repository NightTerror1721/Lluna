#nullable enable

using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>
    /// What the checker knows at one program point: narrowed types of symbols (overrides of their declared type)
    /// and whether the point is reachable. Copied at branches, merged at joins.
    /// </summary>
    internal sealed class Flow
    {
        private readonly Dictionary<Symbol, TypeId> _narrowed;

        public Flow() => _narrowed = new Dictionary<Symbol, TypeId>();

        private Flow(Dictionary<Symbol, TypeId> narrowed, bool unreachable)
        {
            _narrowed = narrowed;
            Unreachable = unreachable;
        }

        public bool Unreachable { get; set; }

        public IEnumerable<KeyValuePair<Symbol, TypeId>> Narrowings => _narrowed;

        public Flow Clone() => new Flow(new Dictionary<Symbol, TypeId>(_narrowed), Unreachable);

        public bool TryGet(Symbol symbol, out TypeId type) => _narrowed.TryGetValue(symbol, out type);

        public void Set(Symbol symbol, TypeId type) => _narrowed[symbol] = type;

        public void Reset(Symbol symbol) => _narrowed.Remove(symbol);

        public void ResetAll() => _narrowed.Clear();

        public int Count => _narrowed.Count;
    }
}
