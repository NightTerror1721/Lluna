#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Lluna.Types
{
    public enum TypeKind : byte
    {
        Any,
        Unknown,
        Never,
        /// <summary>Result of an expression that already has an error: fits everything, reports nothing more.</summary>
        Error,
        Nil,
        Boolean,
        Integer,
        Float,
        Number,
        String,
        /// <summary>Any table (escape hatch: fields are <c>any</c>).</summary>
        Table,
        /// <summary>Any function (escape hatch: calls take anything and return <c>any...</c>).</summary>
        Function,
        Thread,
        Userdata,
        BoolLiteral,
        IntLiteral,
        FloatLiteral,
        StringLiteral,
        Union,
        Intersection,
        Array,
        Map,
        Tuple,
        Shape,
        Func,
        /// <summary>
        /// A named alias (needed for recursive aliases); always looked through. A generic alias carries its
        /// <see cref="TypeInfo.TypeParams"/>; an instantiation (<c>Pair&lt;integer, string&gt;</c>) its template in
        /// <see cref="TypeInfo.Key"/> and arguments in <see cref="TypeInfo.Members"/>.
        /// </summary>
        Alias,
        /// <summary>A type parameter (<c>T</c>): <see cref="TypeInfo.Element"/> is its constraint, <see cref="TypeInfo.Value"/> its default.</summary>
        TypeParam,
        /// <summary>A nominal type (<c>distinct integer</c>): <see cref="TypeInfo.Element"/> is the base; opaque when <see cref="TypeInfo.Bool"/>.</summary>
        Distinct,
        /// <summary>
        /// A type operator waiting for a type parameter (<c>Partial&lt;T&gt;</c>, <c>keyof T</c>, <c>T["a"]</c> inside a
        /// generic): <see cref="TypeInfo.Text"/> names it, <see cref="TypeInfo.Members"/> are its operands. Substitution evaluates it.
        /// </summary>
        Deferred,
        /// <summary>
        /// A range of numbers (<c>integer range 0 .. 255</c>, plan §12.6): <see cref="TypeInfo.Element"/> is the base
        /// (integer, float or number), <see cref="TypeInfo.Members"/> the two bounds (literal types). Behaves as its base;
        /// only literals are checked against the bounds (checked mode tests the rest at run time).
        /// </summary>
        Range,
    }

    /// <summary>Handle of an interned type in a <see cref="TypeTable"/>.</summary>
    public readonly struct TypeId : IEquatable<TypeId>
    {
        public TypeId(int index) => Index = index;

        public readonly int Index;

        public static readonly TypeId None = new TypeId(-1);

        public bool IsNone => Index < 0;

        public bool Equals(TypeId other) => Index == other.Index;

        public override bool Equals(object? obj) => obj is TypeId t && t.Index == Index;

        public override int GetHashCode() => Index;

        public static bool operator ==(TypeId a, TypeId b) => a.Index == b.Index;

        public static bool operator !=(TypeId a, TypeId b) => a.Index != b.Index;

        public override string ToString() => "#" + Index.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A field of a shape type.</summary>
    public readonly struct ShapeField
    {
        public ShapeField(string name, TypeId type, bool optional, bool isReadonly)
        {
            Name = name;
            Type = type;
            Optional = optional;
            Readonly = isReadonly;
        }

        public readonly string Name;
        public readonly TypeId Type;
        public readonly bool Optional;
        public readonly bool Readonly;
    }

    /// <summary>A parameter of a function type.</summary>
    public readonly struct FuncParam
    {
        public FuncParam(string? name, TypeId type, bool optional)
        {
            Name = name;
            Type = type;
            Optional = optional;
        }

        public readonly string? Name;
        public readonly TypeId Type;
        public readonly bool Optional;
    }

    /// <summary>A list of values (function results, call results): fixed types plus an optional variadic tail.</summary>
    public readonly struct TypePack
    {
        public TypePack(TypeId[] types, TypeId tail)
        {
            Types = types;
            Tail = tail;
            Alternatives = null;
        }

        /// <summary>Linked results (see <see cref="TypeTable.Linked"/>): <paramref name="types"/> and <paramref name="tail"/> are their merge.</summary>
        internal TypePack(TypeId[] types, TypeId tail, TypePack[] alternatives)
        {
            Types = types;
            Tail = tail;
            Alternatives = alternatives;
        }

        public readonly TypeId[] Types;

        /// <summary>
        /// Linked results <c>(true) | (false, Refusal)</c> (plan §12.3): one of these packs, as a whole. <see cref="Types"/>
        /// and <see cref="Tail"/> merge them slot by slot (what code that does not follow the link sees); null otherwise.
        /// </summary>
        public readonly TypePack[]? Alternatives;

        /// <summary>Type of any further values (<c>...: T</c>); None when the pack has a fixed length.</summary>
        public readonly TypeId Tail;

        public static readonly TypePack Empty = new TypePack(System.Array.Empty<TypeId>(), TypeId.None);

        public int Count => Types.Length;

        public bool HasTail => !Tail.IsNone;
    }

    /// <summary>One interned type. Immutable except the target of an alias, set once while declarations resolve.</summary>
    public sealed class TypeInfo
    {
        internal TypeInfo(TypeKind kind) => Kind = kind;

        public TypeKind Kind { get; }
        public long Int { get; internal set; }
        public double Float { get; internal set; }
        public string? Text { get; internal set; }
        public bool Bool { get; internal set; }
        public bool Readonly { get; internal set; }

        /// <summary>A function type whose results are still being inferred (a class method without written results).</summary>
        public bool Pending { get; internal set; }

        /// <summary>Union/intersection members (sorted), tuple elements.</summary>
        public TypeId[] Members { get; internal set; } = Array.Empty<TypeId>();

        /// <summary>Array element, map value, alias target.</summary>
        public TypeId Element { get; internal set; } = TypeId.None;

        /// <summary>Map key; shape index-signature key.</summary>
        public TypeId Key { get; internal set; } = TypeId.None;

        /// <summary>Shape index-signature value.</summary>
        public TypeId Value { get; internal set; } = TypeId.None;

        /// <summary>Shape fields, sorted by name (ordinal).</summary>
        public ShapeField[] Fields { get; internal set; } = Array.Empty<ShapeField>();

        public FuncParam[] Params { get; internal set; } = Array.Empty<FuncParam>();

        /// <summary>Type of extra arguments (<c>...: T</c>); None when the function takes no varargs.</summary>
        public TypeId VarargParam { get; internal set; } = TypeId.None;

        public TypePack Results { get; internal set; } = TypePack.Empty;

        /// <summary>Type parameters of a generic function or generic alias (empty otherwise).</summary>
        public TypeId[] TypeParams { get; internal set; } = Array.Empty<TypeId>();
    }

    /// <summary>Names of types that are written out by structure otherwise (<see cref="TypeTable.Display(TypeId)"/>).</summary>
    internal interface ITypeNames
    {
        string? NameOf(TypeId t);

        string? NameOfUnion(IReadOnlyList<TypeId> members);
    }

    /// <summary>
    /// Interns structural types so that equal types share one <see cref="TypeId"/>. Unions are normalised
    /// (flattened, deduplicated, sorted, literals absorbed by their base, <c>true|false</c> = boolean,
    /// <c>integer|float</c> = number). One table per compilation, layered on the frozen declaration table; not thread-safe.
    /// </summary>
    public sealed partial class TypeTable
    {
        private readonly List<TypeInfo> _types = new List<TypeInfo>();
        private readonly Dictionary<string, TypeId> _interned = new Dictionary<string, TypeId>(StringComparer.Ordinal);
        private readonly TypeTable? _parent;
        private readonly int _offset;
        private bool _frozen;

        /// <summary>
        /// A table layered on a frozen <paramref name="parent"/> (the shared declaration environment): it sees all the
        /// parent's types with the same ids and interns new ones locally, so compilations never copy or mutate it.
        /// </summary>
        public TypeTable(TypeTable parent)
        {
            if (!parent._frozen) throw new InvalidOperationException("The parent type table must be frozen.");
            _parent = parent;
            _offset = parent.Count;
            Any = parent.Any; Unknown = parent.Unknown; Never = parent.Never; Error = parent.Error; Nil = parent.Nil;
            Boolean = parent.Boolean; Integer = parent.Integer; Float = parent.Float; Number = parent.Number;
            String = parent.String; Table = parent.Table; Function = parent.Function; Thread = parent.Thread;
            Userdata = parent.Userdata; True = parent.True; False = parent.False; AnyPack = parent.AnyPack;
            SelfType = parent.SelfType; SelfUsed = parent.SelfUsed;
        }

        /// <summary>Forbids further changes, so that layered tables can share this one (also across threads).</summary>
        public void Freeze()
        {
            CompleteAll();
            _frozen = true;
        }

        public TypeTable()
        {
            Any = Primitive(TypeKind.Any);
            Unknown = Primitive(TypeKind.Unknown);
            Never = Primitive(TypeKind.Never);
            Error = Primitive(TypeKind.Error);
            Nil = Primitive(TypeKind.Nil);
            Boolean = Primitive(TypeKind.Boolean);
            Integer = Primitive(TypeKind.Integer);
            Float = Primitive(TypeKind.Float);
            Number = Primitive(TypeKind.Number);
            String = Primitive(TypeKind.String);
            Table = Primitive(TypeKind.Table);
            Function = Primitive(TypeKind.Function);
            Thread = Primitive(TypeKind.Thread);
            Userdata = Primitive(TypeKind.Userdata);
            True = BoolLiteral(true);
            False = BoolLiteral(false);
            AnyPack = new TypePack(System.Array.Empty<TypeId>(), Any);
            SelfType = Add(new TypeInfo(TypeKind.TypeParam) { Text = "self" }, null);
        }

        public TypeId Any { get; }
        public TypeId Unknown { get; }
        public TypeId Never { get; }
        public TypeId Error { get; }
        public TypeId Nil { get; }
        public TypeId Boolean { get; }
        public TypeId Integer { get; }
        public TypeId Float { get; }
        public TypeId Number { get; }
        public TypeId String { get; }
        public TypeId Table { get; }
        public TypeId Function { get; }
        public TypeId Thread { get; }
        public TypeId Userdata { get; }
        public TypeId True { get; }
        public TypeId False { get; }

        /// <summary><c>...: any</c>.</summary>
        public TypePack AnyPack { get; }

        public int Count => _offset + _types.Count;

        public TypeInfo this[TypeId id] => Get(id.Index);

        private TypeInfo Get(int index) => index < _offset ? _parent!.Get(index) : _types[index - _offset];

        public TypeKind KindOf(TypeId id) => Get(id.Index).Kind;

        /// <summary>Looks through aliases.</summary>
        public TypeId Resolve(TypeId id)
        {
            for (int guard = 0; guard < 64 && !id.IsNone && Get(id.Index).Kind == TypeKind.Alias; guard++)
            {
                TypeInfo info = Get(id.Index);
                TypeId target = info.Element;
                if (target.IsNone && !info.Key.IsNone && id.Index >= _offset && !_frozen && Complete(id)) target = info.Element;
                if (target.IsNone) return id; // not resolved yet (aliases referring to themselves while being declared)
                id = target;
            }
            return id;
        }

        /// <summary>
        /// What a value of the type can do: aliases resolved, a type parameter as its constraint (<c>unknown</c>
        /// without one), a non-opaque distinct type as its base. Relations use the exact type instead (<see cref="this[TypeId]"/>).
        /// </summary>
        public TypeInfo Info(TypeId id) => Get(Behaviour(id).Index);

        /// <summary>The type whose operations a value of <paramref name="id"/> has (see <see cref="Info"/>).</summary>
        public TypeId Behaviour(TypeId id)
        {
            id = Resolve(id);
            for (int guard = 0; guard < 32; guard++)
            {
                TypeInfo info = Get(id.Index);
                if (info.Kind == TypeKind.TypeParam) id = Resolve(info.Element.IsNone ? Unknown : info.Element);
                else if (info.Kind == TypeKind.Distinct && !info.Bool) id = info.Element.IsNone ? Unknown : Resolve(info.Element); // a class still resolving
                else if (info.Kind == TypeKind.Deferred && info.Text == "NonNil" && info.Members.Length == 1) id = RemoveNil(Behaviour(info.Members[0])); // T's constraint without nil
                else if (info.Kind == TypeKind.Deferred) id = info.Text == "keyof" ? String : Unknown;
                else if (info.Kind == TypeKind.Range) id = Resolve(info.Element);
                else break;
            }
            return id;
        }

        // ------------------------------------------------------------------ constructors

        private TypeId Primitive(TypeKind kind) => Add(new TypeInfo(kind), "p" + (int)kind);

        private TypeId Add(TypeInfo info, string? key)
        {
            if (key != null && _interned.TryGetValue(key, out TypeId existing)) return existing;
            if (key != null && _parent != null && _parent._interned.TryGetValue(key, out existing)) return existing;
            if (_frozen) throw new InvalidOperationException("The type table is frozen.");
            var id = new TypeId(Count);
            _types.Add(info);
            if (key != null) _interned.Add(key, id);
            return id;
        }

        public TypeId BoolLiteral(bool value) => Add(new TypeInfo(TypeKind.BoolLiteral) { Bool = value }, value ? "bt" : "bf");

        public TypeId IntLiteral(long value) =>
            Add(new TypeInfo(TypeKind.IntLiteral) { Int = value }, "i" + value.ToString(CultureInfo.InvariantCulture));

        public TypeId FloatLiteral(double value) =>
            Add(new TypeInfo(TypeKind.FloatLiteral) { Float = value }, "f" + BitConverter.DoubleToInt64Bits(value).ToString(CultureInfo.InvariantCulture));

        /// <summary><c>base range low .. high</c>: <paramref name="low"/> and <paramref name="high"/> are literal types.</summary>
        public TypeId Range(TypeId element, TypeId low, TypeId high) =>
            Add(new TypeInfo(TypeKind.Range) { Element = element, Members = new[] { low, high } },
                "rg" + element.Index.ToString(CultureInfo.InvariantCulture) + ":" + low.Index.ToString(CultureInfo.InvariantCulture) + ":" + high.Index.ToString(CultureInfo.InvariantCulture));

        /// <summary>The value of a bound of a range (an integer or float literal type).</summary>
        public double BoundValue(TypeId bound)
        {
            TypeInfo info = this[bound];
            return info.Kind == TypeKind.IntLiteral ? info.Int : info.Float;
        }

        public TypeId StringLiteral(string value) => Add(new TypeInfo(TypeKind.StringLiteral) { Text = value }, "s" + value);

        public TypeId Array(TypeId element, bool isReadonly = false) =>
            Add(new TypeInfo(TypeKind.Array) { Element = element, Readonly = isReadonly }, (isReadonly ? "ra" : "a") + element.Index);

        public TypeId Map(TypeId key, TypeId value, bool isReadonly = false) =>
            Add(new TypeInfo(TypeKind.Map) { Key = key, Element = value, Readonly = isReadonly },
                (isReadonly ? "rm" : "m") + key.Index + "," + value.Index);

        public TypeId Tuple(TypeId[] elements, bool isReadonly = false) =>
            Add(new TypeInfo(TypeKind.Tuple) { Members = elements, Readonly = isReadonly }, (isReadonly ? "rt" : "t") + Join(elements));

        public TypeId Shape(ShapeField[] fields, TypeId indexKey, TypeId indexValue)
        {
            var sorted = (ShapeField[])fields.Clone();
            System.Array.Sort(sorted, (a, b) => string.CompareOrdinal(a.Name, b.Name));
            var key = new StringBuilder("h");
            foreach (ShapeField f in sorted)
                key.Append(f.Name.Length).Append('#').Append(f.Name).Append(f.Optional ? '?' : ':').Append(f.Readonly ? "r" : "").Append(f.Type.Index).Append(';');
            key.Append('[').Append(indexKey.Index).Append(',').Append(indexValue.Index);
            return Add(new TypeInfo(TypeKind.Shape) { Fields = sorted, Key = indexKey, Value = indexValue }, key.ToString());
        }

        public TypeId Func(FuncParam[] parameters, TypeId varargParam, TypePack results) =>
            Func(parameters, varargParam, results, System.Array.Empty<TypeId>());

        /// <summary>A function type; generic when <paramref name="typeParams"/> is not empty.</summary>
        public TypeId Func(FuncParam[] parameters, TypeId varargParam, TypePack results, TypeId[] typeParams)
        {
            var key = new StringBuilder("F");
            if (typeParams.Length > 0) key.Append('<').Append(Join(typeParams)).Append('>');
            foreach (FuncParam p in parameters) key.Append(p.Name?.Length ?? -1).Append('#').Append(p.Name).Append(p.Optional ? '?' : ':').Append(p.Type.Index).Append(',');
            key.Append("..").Append(varargParam.Index).Append("->").Append(Join(results.Types)).Append("..").Append(results.Tail.Index);
            if (results.Alternatives != null)
                foreach (TypePack alt in results.Alternatives) key.Append('|').Append(Join(alt.Types)).Append("..").Append(alt.Tail.Index);
            // parameter names only document (relations ignore them) but they are part of the key so messages show the right ones
            return Add(new TypeInfo(TypeKind.Func) { Params = parameters, VarargParam = varargParam, Results = results, TypeParams = typeParams },
                key.ToString());
        }

        /// <summary>A fresh alias (never interned): <see cref="SetAliasTarget"/> completes it.</summary>
        public TypeId NewAlias(string name) => Add(new TypeInfo(TypeKind.Alias) { Text = name }, null);

        public void SetAliasTarget(TypeId alias, TypeId target)
        {
            if (_frozen || alias.Index < _offset) throw new InvalidOperationException("The alias belongs to a frozen type table.");
            _types[alias.Index - _offset].Element = target;
        }

        public TypeId Optional(TypeId t) => Union(t, Nil);

        public TypeId Union(TypeId a, TypeId b) => Union(new[] { a, b });

        public TypeId Union(IReadOnlyList<TypeId> members)
        {
            var flat = new List<TypeId>(members.Count);
            foreach (TypeId m in members) Flatten(m, flat);
            bool any = false, unknown = false, error = false;
            bool hasString = false, hasInteger = false, hasFloat = false, hasNumber = false, hasBoolean = false, hasTrue = false, hasFalse = false;
            foreach (TypeId m in flat)
            {
                switch (KindOf(m))
                {
                    case TypeKind.Any: any = true; break;
                    case TypeKind.Unknown: unknown = true; break;
                    case TypeKind.Error: error = true; break;
                    case TypeKind.String: hasString = true; break;
                    case TypeKind.Integer: hasInteger = true; break;
                    case TypeKind.Float: hasFloat = true; break;
                    case TypeKind.Number: hasNumber = true; break;
                    case TypeKind.Boolean: hasBoolean = true; break;
                    case TypeKind.BoolLiteral: if (this[m].Bool) hasTrue = true; else hasFalse = true; break;
                }
            }
            if (error) return Error;
            if (any) return Any;
            if (unknown) return Unknown;
            if (hasInteger && hasFloat) hasNumber = true;
            if (hasTrue && hasFalse) hasBoolean = true;
            var set = new SortedSet<int>();
            foreach (TypeId m in flat)
            {
                TypeKind k = KindOf(m);
                bool absorbed =
                    k == TypeKind.Never ||
                    (k == TypeKind.StringLiteral && hasString) ||
                    ((k == TypeKind.IntLiteral || k == TypeKind.Integer) && (hasNumber || (k == TypeKind.IntLiteral && hasInteger))) ||
                    ((k == TypeKind.FloatLiteral || k == TypeKind.Float) && (hasNumber || (k == TypeKind.FloatLiteral && hasFloat))) ||
                    (k == TypeKind.BoolLiteral && hasBoolean) ||
                    (k == TypeKind.Range && RangeAbsorbed(KindOf(Resolve(this[m].Element)), hasInteger, hasFloat, hasNumber));
                if (!absorbed) set.Add(m.Index);
            }
            if (hasNumber) set.Add(Number.Index);
            if (hasBoolean) set.Add(Boolean.Index);
            if (set.Count == 0) return Never;
            var sorted = new TypeId[set.Count];
            int i = 0;
            foreach (int index in set) sorted[i++] = new TypeId(index);
            if (sorted.Length == 1) return sorted[0];
            return Add(new TypeInfo(TypeKind.Union) { Members = sorted }, "U" + Join(sorted));
        }

        private void Flatten(TypeId t, List<TypeId> into)
        {
            TypeId r = Resolve(t);
            TypeInfo info = Get(r.Index);
            if (info.Kind == TypeKind.Union)
                foreach (TypeId m in info.Members) Flatten(m, into);
            else
                into.Add(r);
        }

        /// <summary>
        /// An intersection keeps its members in order (deduplicated): overloads of a declared function are tried in
        /// declaration order.
        /// </summary>
        public TypeId Intersection(IReadOnlyList<TypeId> members)
        {
            var list = new List<TypeId>();
            var seen = new HashSet<int>();
            foreach (TypeId m in members)
            {
                TypeId r = Resolve(m);
                TypeKind k = KindOf(r);
                if (k == TypeKind.Never || k == TypeKind.Error) return r;
                if (k == TypeKind.Any) return Any;
                if (k == TypeKind.Unknown) continue;
                if (k == TypeKind.Intersection)
                {
                    foreach (TypeId x in this[r].Members) if (seen.Add(x.Index)) list.Add(x);
                }
                else if (seen.Add(r.Index))
                {
                    list.Add(r);
                }
            }
            if (list.Count == 0) return Unknown;
            if (list.Count == 1) return list[0];
            TypeId[] ordered = list.ToArray();
            return Add(new TypeInfo(TypeKind.Intersection) { Members = ordered }, "I" + Join(ordered));
        }

        /// <summary>
        /// An intersection of record shapes as one shape (fields of all members; a field in several members gets the
        /// intersection of their types). Other types are returned unchanged.
        /// </summary>
        public TypeId MergedShape(TypeId t)
        {
            TypeId r = Resolve(t);
            TypeInfo info = Get(r.Index);
            if (info.Kind != TypeKind.Intersection) return r;
            var byName = new Dictionary<string, (List<TypeId> Types, bool Optional, bool Readonly)>(StringComparer.Ordinal);
            var order = new List<string>();
            TypeId key = TypeId.None, value = TypeId.None;
            foreach (TypeId m in info.Members)
            {
                TypeInfo mi = Get(Resolve(m).Index);
                if (mi.Kind != TypeKind.Shape) return r;
                foreach (ShapeField f in mi.Fields)
                {
                    if (byName.TryGetValue(f.Name, out var entry))
                    {
                        entry.Types.Add(f.Type);
                        byName[f.Name] = (entry.Types, entry.Optional && f.Optional, entry.Readonly || f.Readonly);
                    }
                    else
                    {
                        byName.Add(f.Name, (new List<TypeId> { f.Type }, f.Optional, f.Readonly));
                        order.Add(f.Name);
                    }
                }
                if (!mi.Key.IsNone && key.IsNone) { key = mi.Key; value = mi.Value; }
            }
            var fields = new ShapeField[order.Count];
            for (int i = 0; i < fields.Length; i++)
            {
                var e = byName[order[i]];
                fields[i] = new ShapeField(order[i], e.Types.Count == 1 ? e.Types[0] : Intersection(e.Types), e.Optional, e.Readonly);
            }
            return Shape(fields, key, value);
        }

        private static string Join(TypeId[] ids)
        {
            var sb = new StringBuilder();
            foreach (TypeId id in ids) sb.Append(id.Index).Append(',');
            return sb.ToString();
        }

        // ------------------------------------------------------------------ queries used by the checker

        /// <summary>Members of a union (the type itself otherwise), aliases resolved.</summary>
        public IReadOnlyList<TypeId> MembersOf(TypeId t)
        {
            TypeId r = Resolve(t);
            return KindOf(r) == TypeKind.Union ? this[r].Members : new[] { r };
        }

        /// <summary>
        /// The union members of what a value of <paramref name="t"/> can be read as: a type parameter or a
        /// non-opaque distinct type is opened to its constraint or base first (<c>T: X?</c> reads as <c>X | nil</c>).
        /// </summary>
        public IReadOnlyList<TypeId> Operands(TypeId t)
        {
            TypeId r = Resolve(t);
            TypeKind k = KindOf(r);
            return MembersOf(k == TypeKind.TypeParam || k == TypeKind.Distinct || k == TypeKind.Deferred ? Behaviour(r) : r);
        }

        public bool IsAnyLike(TypeId t)
        {
            TypeKind k = KindOf(Resolve(t));
            return k == TypeKind.Any || k == TypeKind.Error;
        }

        public bool ContainsNil(TypeId t)
        {
            foreach (TypeId m in MembersOf(t))
                if (KindOf(m) == TypeKind.Nil) return true;
            return false;
        }

        /// <summary>The type without <c>nil</c>; with <paramref name="falsy"/> also without <c>false</c> (truthiness).</summary>
        public TypeId RemoveNil(TypeId t, bool falsy = false)
        {
            TypeId r = Resolve(t);
            TypeKind kind = KindOf(r);
            if (kind == TypeKind.Nil) return Never;
            if (falsy && kind == TypeKind.Boolean) return True;
            if (falsy && kind == TypeKind.BoolLiteral && !this[r].Bool) return Never;
            if (kind != TypeKind.Union) return r;
            var kept = new List<TypeId>();
            foreach (TypeId m in this[r].Members)
            {
                TypeKind k = KindOf(m);
                if (k == TypeKind.Nil) continue;
                if (falsy && k == TypeKind.Boolean) { kept.Add(True); continue; }
                if (falsy && k == TypeKind.BoolLiteral && !this[m].Bool) continue;
                kept.Add(m);
            }
            return Union(kept);
        }

        /// <summary>The falsy part of a type (<c>nil</c> and <c>false</c>), for the else branch of a truthiness test.</summary>
        public TypeId FalsyPart(TypeId t)
        {
            var kept = new List<TypeId>();
            foreach (TypeId m in MembersOf(t))
            {
                switch (KindOf(m))
                {
                    case TypeKind.Nil: kept.Add(Nil); break;
                    case TypeKind.Boolean: kept.Add(False); break;
                    case TypeKind.BoolLiteral when !this[m].Bool: kept.Add(m); break;
                    case TypeKind.Any: case TypeKind.Unknown: case TypeKind.Error: return m;
                }
            }
            return Union(kept);
        }

        /// <summary>Lua's <c>type(v)</c> name of the values of a (non-union) type; null when it can be several.</summary>
        public string? LuaTypeName(TypeId t)
        {
            switch (Info(t).Kind)
            {
                case TypeKind.Nil: return "nil";
                case TypeKind.Boolean: case TypeKind.BoolLiteral: return "boolean";
                case TypeKind.Integer: case TypeKind.Float: case TypeKind.Number: case TypeKind.IntLiteral: case TypeKind.FloatLiteral: return "number";
                case TypeKind.String: case TypeKind.StringLiteral: return "string";
                case TypeKind.Table: case TypeKind.Array: case TypeKind.Map: case TypeKind.Tuple: case TypeKind.Shape: return "table";
                case TypeKind.Function: case TypeKind.Func: return "function";
                case TypeKind.Thread: return "thread";
                case TypeKind.Userdata: return "userdata";
                default: return null;
            }
        }

        /// <summary>The primitive type that <c>type(v) == name</c> proves, for a value of unknown type.</summary>
        public TypeId PrimitiveOf(string luaTypeName)
        {
            switch (luaTypeName)
            {
                case "nil": return Nil;
                case "boolean": return Boolean;
                case "number": return Number;
                case "string": return String;
                case "table": return Table;
                case "function": return Function;
                case "thread": return Thread;
                case "userdata": return Userdata;
                default: return Never;
            }
        }

        // ------------------------------------------------------------------ display

        public string Display(TypeId t) => Display(t, 0, null);

        /// <summary>
        /// As <see cref="Display(TypeId)"/> for readers (editor tooling, v0.11): types that have a name are written with it,
        /// and what is inside an unnamed table is shortened.
        /// </summary>
        internal string Display(TypeId t, ITypeNames names) => Display(t, 0, names);

        private string Display(TypeId t, int depth, ITypeNames? names)
        {
            if (t.IsNone) return "?";
            TypeInfo info = Get(t.Index);
            if (depth > 6) return "…";
            if (names != null && depth > 0 && names.NameOf(t) is string named) return named;
            switch (info.Kind)
            {
                case TypeKind.Any: return "any";
                case TypeKind.Unknown: return "unknown";
                case TypeKind.Never: return "never";
                case TypeKind.Error: return "error";
                case TypeKind.Nil: return "nil";
                case TypeKind.Boolean: return "boolean";
                case TypeKind.Integer: return "integer";
                case TypeKind.Float: return "float";
                case TypeKind.Number: return "number";
                case TypeKind.String: return "string";
                case TypeKind.Table: return "table";
                case TypeKind.Function: return "function";
                case TypeKind.Thread: return "thread";
                case TypeKind.Userdata: return "userdata";
                case TypeKind.BoolLiteral: return info.Bool ? "true" : "false";
                case TypeKind.IntLiteral: return info.Int.ToString(CultureInfo.InvariantCulture);
                case TypeKind.FloatLiteral: return FormatFloat(info.Float);
                case TypeKind.StringLiteral: return "\"" + info.Text + "\"";
                case TypeKind.Alias:
                {
                    if (info.Key.IsNone || info.Members.Length == 0) return info.Text ?? "?";
                    var sb = new StringBuilder(info.Text).Append('<');
                    for (int i = 0; i < info.Members.Length; i++) sb.Append(i > 0 ? ", " : "").Append(Display(info.Members[i], depth + 1, names));
                    return sb.Append('>').ToString();
                }
                case TypeKind.TypeParam: case TypeKind.Distinct: return info.Text ?? "?";
                case TypeKind.Range:
                    return Display(info.Element, depth + 1, names) + " range " + Display(info.Members[0], depth + 1, names) + " .. " + Display(info.Members[1], depth + 1, names);
                case TypeKind.Deferred:
                    if (info.Text == "keyof") return "keyof " + Wrap(info.Members[0], depth, names);
                    if (info.Text == "index") return Wrap(info.Members[0], depth, names) + "[" + Display(info.Members[1], depth + 1, names) + "]";
                    return info.Text + "<" + DisplayList(info.Members) + ">";
                case TypeKind.Array:
                    return (info.Readonly ? "readonly " : "") + Wrap(info.Element, depth, names) + "[]";
                case TypeKind.Map:
                    return (info.Readonly ? "readonly " : "") + "{[" + Display(info.Key, depth + 1, names) + "]: " + Display(info.Element, depth + 1, names) + "}";
                case TypeKind.Tuple:
                {
                    var sb = new StringBuilder(info.Readonly ? "readonly [" : "[");
                    for (int i = 0; i < info.Members.Length; i++)
                        sb.Append(i > 0 ? ", " : "").Append(Display(info.Members[i], depth + 1, names));
                    return sb.Append(']').ToString();
                }
                case TypeKind.Shape:
                {
                    if (names != null && depth > 0 && info.Fields.Length > 3) return "{ … }";
                    var sb = new StringBuilder("{ ");
                    for (int i = 0; i < info.Fields.Length; i++)
                    {
                        if (i == 5 && info.Fields.Length > 6)
                        {
                            sb.Append(", … ").Append(info.Fields.Length - 5).Append(" more");
                            break;
                        }
                        ShapeField f = info.Fields[i];
                        sb.Append(i > 0 ? ", " : "").Append(f.Readonly ? "readonly " : "").Append(f.Name).Append(f.Optional ? "?: " : ": ")
                            .Append(Display(f.Type, depth + 1, names));
                    }
                    if (!info.Key.IsNone)
                        sb.Append(info.Fields.Length > 0 ? ", " : "").Append('[').Append(Display(info.Key, depth + 1, names)).Append("]: ")
                            .Append(Display(info.Value, depth + 1, names));
                    return sb.Append(info.Fields.Length == 0 && info.Key.IsNone ? "}" : " }").ToString();
                }
                case TypeKind.Func:
                {
                    var sb = new StringBuilder("fun");
                    if (info.TypeParams.Length > 0)
                    {
                        sb.Append('<');
                        for (int i = 0; i < info.TypeParams.Length; i++) sb.Append(i > 0 ? ", " : "").Append(Display(info.TypeParams[i], depth + 1, names));
                        sb.Append('>');
                    }
                    sb.Append('(');
                    for (int i = 0; i < info.Params.Length; i++)
                    {
                        FuncParam p = info.Params[i];
                        sb.Append(i > 0 ? ", " : "");
                        if (p.Name != null) sb.Append(p.Name).Append(p.Optional ? "?: " : ": ");
                        sb.Append(Display(p.Type, depth + 1, names));
                    }
                    if (!info.VarargParam.IsNone)
                        sb.Append(info.Params.Length > 0 ? ", " : "").Append("...: ").Append(Display(info.VarargParam, depth + 1, names));
                    return sb.Append("): ").Append(DisplayPack(info.Results, depth + 1, names)).ToString();
                }
                case TypeKind.Union:
                case TypeKind.Intersection:
                {
                    var parts = new List<string>();
                    bool optional = false;
                    if (names != null && info.Kind == TypeKind.Union && NamedUnion(info, depth, names) is string union) return union;
                    foreach (TypeId m in info.Members)
                    {
                        if (info.Kind == TypeKind.Union && Get(m.Index).Kind == TypeKind.Nil) { optional = true; continue; }
                        parts.Add(Wrap(m, depth, names));
                    }
                    string body = string.Join(info.Kind == TypeKind.Union ? " | " : " & ", parts);
                    if (!optional) return body;
                    return parts.Count == 1 ? body + "?" : "(" + body + ")?";
                }
                default:
                    return info.Kind.ToString();
            }
        }

        /// <summary>A union that is a named one, or a named one and nil; null otherwise.</summary>
        private string? NamedUnion(TypeInfo info, int depth, ITypeNames names)
        {
            if (depth > 0 && names.NameOfUnion(info.Members) is string whole) return whole;
            var rest = new List<TypeId>(info.Members.Length);
            foreach (TypeId m in info.Members)
                if (Get(m.Index).Kind != TypeKind.Nil) rest.Add(m);
            return rest.Count < info.Members.Length && rest.Count > 1 && names.NameOfUnion(rest) is string name ? name + "?" : null;
        }

        private static bool IsWord(string s)
        {
            foreach (char c in s)
                if (!char.IsLetterOrDigit(c) && c != '_') return false;
            return true;
        }

        private string Wrap(TypeId t, int depth, ITypeNames? names)
        {
            TypeKind k = Get(t.Index).Kind;
            string s = Display(t, depth + 1, names);
            if (names != null && IsWord(s)) return s;
            return k == TypeKind.Union || k == TypeKind.Intersection || k == TypeKind.Func || k == TypeKind.Range ? "(" + s + ")" : s;
        }

        public string DisplayPack(TypePack pack) => DisplayPack(pack, 0, null);

        internal string DisplayPack(TypePack pack, ITypeNames names) => DisplayPack(pack, 1, names);

        private string DisplayPack(TypePack pack, int depth, ITypeNames? names)
        {
            if (pack.Alternatives != null)
            {
                var alts = new StringBuilder();
                foreach (TypePack alt in pack.Alternatives)
                {
                    if (alts.Length > 0) alts.Append(" | ");
                    string one = DisplayPack(alt, depth, names);
                    alts.Append(one.StartsWith("(", StringComparison.Ordinal) && one.EndsWith(")", StringComparison.Ordinal) && alt.Count + (alt.HasTail ? 1 : 0) != 1 ? one
                        : alt.Count == 0 && !alt.HasTail ? "()" : "(" + one + ")");
                }
                return alts.ToString();
            }
            if (pack.Count == 0 && !pack.HasTail) return "void";
            if (pack.Count == 1 && !pack.HasTail) return Display(pack.Types[0], depth, names);
            var sb = new StringBuilder("(");
            for (int i = 0; i < pack.Count; i++) sb.Append(i > 0 ? ", " : "").Append(Display(pack.Types[i], depth, names));
            if (pack.HasTail) sb.Append(pack.Count > 0 ? ", " : "").Append("...: ").Append(Display(pack.Tail, depth, names));
            return sb.Append(')').ToString();
        }

        /// <summary>Whether a range over a base of kind <paramref name="k"/> is absorbed by a union's base members.</summary>
        private static bool RangeAbsorbed(TypeKind k, bool hasInteger, bool hasFloat, bool hasNumber) =>
            hasNumber || (k == TypeKind.Integer && hasInteger) || (k == TypeKind.Float && hasFloat);

        public static string FormatFloat(double d)
        {
            if (double.IsPositiveInfinity(d)) return "math.huge";
            if (double.IsNegativeInfinity(d)) return "-math.huge";
            string s = d.ToString("R", CultureInfo.InvariantCulture);
            return s.IndexOf('.') < 0 && s.IndexOf('E') < 0 && s.IndexOf("NaN", StringComparison.Ordinal) < 0 ? s + ".0" : s;
        }
    }
}
