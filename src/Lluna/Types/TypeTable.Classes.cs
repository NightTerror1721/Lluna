#nullable enable

using System.Collections.Generic;
using System.Text;

namespace Lluna.Types
{
    /// <summary>
    /// Classes (plan §4.8): a class instance type is a nominal type (<see cref="TypeKind.Distinct"/> with
    /// <see cref="TypeInfo.Int"/> = 3) whose base is the shape of its instances (fields, methods, inherited members) and
    /// whose <see cref="TypeInfo.Key"/> is the base class's instance type. A generic class is one declaration node with
    /// <see cref="TypeInfo.TypeParams"/>; each instantiation is an interned node with the declaration in
    /// <see cref="TypeInfo.Value"/> and the arguments in <see cref="TypeInfo.Members"/>.
    /// </summary>
    public sealed partial class TypeTable
    {
        internal const int ClassMarker = 3;

        private readonly Dictionary<int, List<(TypeId Node, Dictionary<int, TypeId> Map)>> _classWaiting =
            new Dictionary<int, List<(TypeId, Dictionary<int, TypeId>)>>();

        /// <summary>A class declaration's instance type; its shape and base are set by <see cref="SetClass"/>.</summary>
        public TypeId NewClass(string name, TypeId[] typeParams) =>
            Add(new TypeInfo(TypeKind.Distinct) { Text = name, Int = ClassMarker, TypeParams = typeParams }, null);

        /// <summary>Sets the instance shape and base class of a class declaration (and of its instantiations made earlier).</summary>
        public void SetClass(TypeId declaration, TypeId shape, TypeId baseInstance)
        {
            TypeInfo info = Own(declaration);
            info.Element = shape;
            info.Key = baseInstance;
            if (!_classWaiting.TryGetValue(declaration.Index, out var waiting)) return;
            _classWaiting.Remove(declaration.Index);
            foreach (var (node, map) in waiting) FillInstance(node, info, map);
        }

        /// <summary>Whether <paramref name="t"/> is a class instance type.</summary>
        public bool IsClass(TypeId t)
        {
            if (t.IsNone) return false;
            TypeInfo info = Get(Resolve(t).Index);
            return info.Kind == TypeKind.Distinct && info.Int == ClassMarker;
        }

        /// <summary>The declaration node of a class instance type (itself, or the generic class it instantiates); None otherwise.</summary>
        public TypeId ClassDeclaration(TypeId t)
        {
            if (t.IsNone) return TypeId.None;
            TypeId r = Resolve(t);
            TypeInfo info = Get(r.Index);
            if (info.Kind != TypeKind.Distinct || info.Int != ClassMarker) return TypeId.None;
            return info.Value.IsNone ? r : info.Value;
        }

        /// <summary>The base class's instance type of a class (None without one).</summary>
        public TypeId ClassBase(TypeId t)
        {
            TypeInfo info = Get(Resolve(t).Index);
            return info.Kind == TypeKind.Distinct && info.Int == ClassMarker && !info.Key.IsNone ? Resolve(info.Key) : TypeId.None;
        }

        /// <summary>Whether class <paramref name="sub"/> is <paramref name="super"/> or derives from it.</summary>
        public bool DerivesFrom(TypeId sub, TypeId super)
        {
            super = Resolve(super);
            TypeId at = Resolve(sub);
            for (int guard = 0; guard < 256 && !at.IsNone; guard++)
            {
                if (at == super) return true;
                at = ClassBase(at);
            }
            return false;
        }

        /// <summary>The type arguments of a class instance type (the declaration's own parameters for the declaration itself).</summary>
        public TypeId[] ClassArguments(TypeId t)
        {
            TypeInfo info = Get(Resolve(t).Index);
            return info.Value.IsNone ? info.TypeParams : info.Members;
        }

        /// <summary>Whether <paramref name="sub"/> reaches <paramref name="super"/> with arguments that only differ by <c>any</c>.</summary>
        public bool DerivesFromThroughAny(TypeId sub, TypeId super)
        {
            TypeId declaration = ClassDeclaration(super);
            TypeId[] wanted = ClassArguments(super);
            if (wanted.Length == 0) return false;
            TypeId at = Resolve(sub);
            for (int guard = 0; guard < 256 && !at.IsNone; guard++)
            {
                if (ClassDeclaration(at) == declaration)
                {
                    TypeId[] given = ClassArguments(at);
                    for (int i = 0; i < wanted.Length; i++)
                        if (Resolve(given[i]) != Resolve(wanted[i]) && Get(Resolve(given[i]).Index).Kind != TypeKind.Any && Get(Resolve(wanted[i]).Index).Kind != TypeKind.Any) return false;
                    return true;
                }
                at = ClassBase(at);
            }
            return false;
        }

        /// <summary><c>Pool&lt;integer&gt;</c>: the interned instantiation of a generic class declaration.</summary>
        public TypeId ClassInstance(TypeId declaration, TypeId[] args)
        {
            TypeInfo decl = Get(declaration.Index);
            bool identity = true;
            for (int i = 0; i < args.Length; i++)
                if (i >= decl.TypeParams.Length || args[i] != decl.TypeParams[i]) identity = false;
            if (identity && args.Length == decl.TypeParams.Length) return declaration;
            string key = "K" + declaration.Index + "<" + Join(args) + ">";
            if (_interned.TryGetValue(key, out TypeId existing)) return existing;
            if (_parent != null && _parent._interned.TryGetValue(key, out existing)) return existing;
            var sb = new StringBuilder(decl.Text).Append('<');
            for (int i = 0; i < args.Length; i++) sb.Append(i > 0 ? ", " : "").Append(Display(args[i]));
            TypeId node = Add(new TypeInfo(TypeKind.Distinct) { Text = sb.Append('>').ToString(), Int = ClassMarker, Value = declaration, Members = args }, key);
            var map = new Dictionary<int, TypeId>();
            for (int i = 0; i < decl.TypeParams.Length && i < args.Length; i++) map[decl.TypeParams[i].Index] = args[i];
            if (decl.Element.IsNone)
            {
                if (!_classWaiting.TryGetValue(declaration.Index, out var waiting))
                    _classWaiting[declaration.Index] = waiting = new List<(TypeId, Dictionary<int, TypeId>)>();
                waiting.Add((node, map));
            }
            else
            {
                FillInstance(node, decl, map);
            }
            return node;
        }

        private void FillInstance(TypeId node, TypeInfo decl, Dictionary<int, TypeId> map)
        {
            TypeInfo info = Own(node);
            info.Element = Substitute(decl.Element, map); // meets 'node' itself through the declaration (interned): no loop
            info.Key = decl.Key.IsNone ? TypeId.None : Substitute(decl.Key, map);
        }

        private TypeId SubstituteClass(TypeId t, TypeInfo info, IReadOnlyDictionary<int, TypeId> map, Dictionary<int, TypeId> memo)
        {
            if (_erasing)
            {
                memo[t.Index] = t; // instances meet their own class in their methods
                return info.Element.IsNone ? t : Substitute(info.Element, map, memo);
            }
            if (!info.Value.IsNone)
            {
                TypeId[] args = SubstituteAll(info.Members, map, memo, out bool changed);
                return changed ? ClassInstance(info.Value, args) : t;
            }
            if (info.TypeParams.Length == 0) return t;
            var mapped = new TypeId[info.TypeParams.Length];
            bool any = false;
            for (int i = 0; i < mapped.Length; i++)
            {
                mapped[i] = map.TryGetValue(info.TypeParams[i].Index, out TypeId a) ? a : info.TypeParams[i];
                if (mapped[i] != info.TypeParams[i]) any = true;
            }
            return any ? ClassInstance(t, mapped) : t;
        }
    }
}
