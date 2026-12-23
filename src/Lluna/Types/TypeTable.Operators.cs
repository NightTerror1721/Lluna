#nullable enable

using System;
using System.Collections.Generic;

namespace Lluna.Types
{
    /// <summary>
    /// Type operators (plan §4.16): <c>Partial</c>, <c>Required</c>, <c>Readonly</c>/<c>readonly</c>, <c>Pick</c>,
    /// <c>Omit</c>, <c>keyof</c> and indexed access <c>T["k"]</c>. On a type parameter they wait (a
    /// <see cref="TypeKind.Deferred"/> node) until substitution gives it a type.
    /// </summary>
    public sealed partial class TypeTable
    {
        /// <summary>Whether <paramref name="name"/> is a built-in generic utility type (its arity, else -1).</summary>
        public static int UtilityArity(string name)
        {
            switch (name)
            {
                case "Pick": case "Omit": case "Record": case "Exclude": case "Extract":
                    return 2;
                case "Partial": case "Required": case "Readonly": case "Set": case "NonNil": case "ReturnType": case "Parameters": case "Values":
                    return 1;
                default:
                    return -1;
            }
        }

        private Relations? _strictRelations; // Exclude/Extract: assignability with nil as a type of its own

        /// <summary>
        /// Applies operator <paramref name="op"/> (a utility name, <c>keyof</c> or <c>index</c>) to its operands.
        /// On failure returns <c>error</c> with a diagnostic code and message (the caller reports them).
        /// </summary>
        public TypeId ApplyOperator(string op, TypeId[] args, out int code, out string? message)
        {
            code = 0;
            message = null;
            foreach (TypeId a in args)
            {
                TypeKind k = KindOf(Resolve(a));
                if (k == TypeKind.TypeParam || k == TypeKind.Deferred)
                    return Add(new TypeInfo(TypeKind.Deferred) { Text = op, Members = args }, "D" + op + "<" + Join(args) + ">");
            }
            switch (op)
            {
                case "Readonly":
                    return Readonly(args[0]);
                case "NonNil":
                    return RemoveNil(args[0]);
                case "Exclude":
                case "Extract":
                {
                    _strictRelations ??= new Relations(this);
                    var kept = new List<TypeId>();
                    foreach (TypeId m in MembersOf(Resolve(args[0])))
                        if (_strictRelations.IsAssignable(m, args[1]) == (op == "Extract")) kept.Add(m);
                    return kept.Count == 0 ? Never : Union(kept);
                }
                case "ReturnType":
                case "Parameters":
                {
                    TypeInfo f = Info(args[0]);
                    if (f.Kind != TypeKind.Func)
                    {
                        if (IsAnyLike(args[0]) || f.Kind == TypeKind.Function) return op == "ReturnType" ? Any : Array(Any);
                        code = 4205;
                        message = "'" + op + "' needs a function type, got '" + Display(args[0]) + "'.";
                        return Error;
                    }
                    if (op == "ReturnType") return f.Results.Count > 0 ? f.Results.Types[0] : f.Results.HasTail ? Optional(f.Results.Tail) : Nil;
                    // 'fun(...: T)' gives T[]; fixed parameters and a vararg give the fixed ones (a tuple has no rest element)
                    if (f.Params.Length == 0 && !f.VarargParam.IsNone) return Array(f.VarargParam);
                    var ps = new TypeId[f.Params.Length];
                    for (int i = 0; i < ps.Length; i++) ps[i] = f.Params[i].Optional ? Optional(f.Params[i].Type) : f.Params[i].Type;
                    return Tuple(ps, false);
                }
                case "Values":
                {
                    TypeInfo info = Info(MergedShape(args[0]));
                    switch (info.Kind)
                    {
                        case TypeKind.Shape:
                        {
                            var values = new List<TypeId>();
                            foreach (ShapeField f in info.Fields) values.Add(f.Optional ? Optional(f.Type) : f.Type);
                            if (!info.Value.IsNone) values.Add(info.Value);
                            return values.Count == 0 ? Never : Union(values);
                        }
                        case TypeKind.Array: case TypeKind.Map: return info.Element;
                        case TypeKind.Tuple: return info.Members.Length == 0 ? Never : Union(info.Members);
                    }
                    if (IsAnyLike(args[0])) return Any;
                    code = 4205;
                    message = "'Values' needs a table type, got '" + Display(args[0]) + "'.";
                    return Error;
                }
                case "keyof":
                {
                    TypeInfo info = Info(args[0]);
                    if (info.Kind == TypeKind.Map) return info.Key;
                    if (info.Kind != TypeKind.Shape) return IsAnyLike(args[0]) ? Any : String;
                    var keys = new List<TypeId>();
                    foreach (ShapeField f in info.Fields) keys.Add(StringLiteral(f.Name));
                    if (!info.Key.IsNone) keys.Add(info.Key);
                    return Union(keys);
                }
                case "index":
                    return IndexedAccess(args[0], args[1], out code, out message);
                default:
                    return Utility(op, args, out code, out message);
            }
        }

        /// <summary><c>readonly T</c>: arrays, maps and tuples become read-only, shape fields too; other types are unchanged.</summary>
        public TypeId Readonly(TypeId t)
        {
            TypeId r = Resolve(t);
            TypeInfo info = Get(r.Index);
            switch (info.Kind)
            {
                case TypeKind.Array: return Array(info.Element, true);
                case TypeKind.Map: return Map(info.Key, info.Element, true);
                case TypeKind.Tuple: return Tuple(info.Members, true);
                case TypeKind.Shape:
                {
                    var fields = new ShapeField[info.Fields.Length];
                    for (int i = 0; i < fields.Length; i++)
                        fields[i] = new ShapeField(info.Fields[i].Name, info.Fields[i].Type, info.Fields[i].Optional, true);
                    return Shape(fields, info.Key, info.Value);
                }
                default:
                    return r;
            }
        }

        private TypeId Utility(string name, TypeId[] args, out int code, out string? message)
        {
            code = 0;
            message = null;
            TypeId operand = args[0];
            TypeInfo info = Info(MergedShape(operand));
            if (info.Kind != TypeKind.Shape)
            {
                if (IsAnyLike(operand)) return operand;
                code = 4205;
                message = "'" + name + "' needs a table type, got '" + Display(operand) + "'.";
                return Error;
            }
            HashSet<string>? keys = null;
            if (args.Length > 1)
            {
                keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (TypeId k in MembersOf(args[1]))
                {
                    TypeInfo ki = Info(k);
                    bool known = ki.Kind == TypeKind.StringLiteral &&
                                 (Relations.FindField(info.Fields, ki.Text!) >= 0 || (!info.Key.IsNone && KindOf(Resolve(info.Key)) == TypeKind.String));
                    if (!known && !IsAnyLike(k))
                    {
                        code = 4201;
                        message = "Type argument '" + Display(args[1]) + "' does not satisfy the constraint '" + Display(ApplyOperator("keyof", new[] { operand }, out _, out _)) + "'.";
                        return Error;
                    }
                    if (ki.Kind == TypeKind.StringLiteral) keys.Add(ki.Text!);
                }
            }
            var fields = new List<ShapeField>();
            foreach (ShapeField f in info.Fields)
            {
                if (name == "Pick" && !keys!.Contains(f.Name)) continue;
                if (name == "Omit" && keys!.Contains(f.Name)) continue;
                bool optional = name == "Partial" || (name != "Required" && f.Optional);
                fields.Add(new ShapeField(f.Name, f.Type, optional, f.Readonly));
            }
            bool pick = name == "Pick";
            return Shape(fields.ToArray(), pick ? TypeId.None : info.Key, pick ? TypeId.None : info.Value);
        }

        private TypeId IndexedAccess(TypeId target, TypeId key, out int code, out string? message)
        {
            code = 0;
            message = null;
            if (IsAnyLike(target)) return Any;
            TypeInfo info = Info(target);
            TypeInfo k = Info(key);
            if (info.Kind == TypeKind.Shape && k.Kind == TypeKind.StringLiteral)
            {
                int i = Relations.FindField(info.Fields, k.Text!);
                if (i >= 0) return info.Fields[i].Optional ? Optional(info.Fields[i].Type) : info.Fields[i].Type;
            }
            if (info.Kind == TypeKind.Array) return info.Element;
            if (info.Kind == TypeKind.Map) return info.Element;
            if (info.Kind == TypeKind.Tuple && k.Kind == TypeKind.IntLiteral && k.Int >= 1 && k.Int <= info.Members.Length)
                return info.Members[k.Int - 1];
            code = 2005;
            message = "Property '" + Display(key) + "' does not exist on type '" + Display(target) + "'.";
            return Error;
        }
    }
}
