#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Lint;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Tooling
{
    /// <summary>
    /// What every name of a compiled file is (v0.11): its kind for highlighting and what a hover says. Built once per
    /// result (<see cref="LlunaOptions.RecordTypes"/> on); without types (plain Lua, <c>--!nocheck</c>) only what the
    /// scopes tell. Keywords, operators, strings and comments are the editor's: they need no meaning.
    /// </summary>
    public sealed class SemanticModel
    {
        private readonly CompileResult _result;
        private readonly SourceText _src;
        private readonly CheckResult? _check;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly SemanticToken[] _tokens;

        /// <summary>A name with what its hover needs; the texts are made when asked for.</summary>
        private sealed class Entry
        {
            public TextSpan Span;
            public SemanticKind Kind;
            public SemanticModifiers Modifiers;
            public Symbol? Symbol;
            public TypeId Type = TypeId.None;
            public bool Optional;
            public DeclaredAt? Declared;
            public string? Deprecated;
            public string Name = "";
            public string Owner = "";
            public string TypeName = "";

            /// <summary>The type as it is written, for a declaration that the checker gives no type.</summary>
            public TextSpan Written;

            /// <summary>The file of a module, whose first lines explain it.</summary>
            public DeclaredAt? Module;
        }

        private SemanticModel(CompileResult result)
        {
            _result = result;
            _src = result.Tree.Source;
            _check = result.Check;
            if (result.Binding != null)
            {
                var facts = new Facts(this);
                facts.Walk(result.Tree.Root);
                new Classifier(this, facts).Walk(result.Tree.Root);
            }
            _entries.Sort((a, b) => a.Span.Start.CompareTo(b.Span.Start));
            _tokens = new SemanticToken[_entries.Count];
            for (int i = 0; i < _tokens.Length; i++)
            {
                Entry e = _entries[i];
                _tokens[i] = new SemanticToken(e.Span, e.Kind, e.Modifiers, e.Owner, e.TypeName);
            }
        }

        public static SemanticModel Of(CompileResult result) => new SemanticModel(result);

        /// <summary>Every name, in source order, without overlaps.</summary>
        public IReadOnlyList<SemanticToken> Tokens => _tokens;

        /// <summary>The name at <paramref name="offset"/> (or that ends there), or null.</summary>
        public SymbolInfo? InfoAt(int offset)
        {
            int at = IndexAt(offset);
            return at < 0 ? null : Describe(at);
        }

        /// <summary>Where the token at <paramref name="index"/> of <see cref="Tokens"/> is declared: two names with the same place are the same thing.</summary>
        public DeclaredAt? DeclarationOf(int index) => _entries[index].Declared;

        private int IndexAt(int offset)
        {
            int low = 0, high = _tokens.Length - 1, found = -1;
            while (low <= high)
            {
                int mid = (low + high) / 2;
                if (_tokens[mid].Span.Start <= offset) { found = mid; low = mid + 1; }
                else high = mid - 1;
            }
            if (found < 0) return -1;
            if (offset <= _tokens[found].Span.End) return found;
            return -1;
        }

        private SymbolInfo Describe(int index)
        {
            Entry e = _entries[index];
            string signature = e.Type.IsNone && e.Written.Length > 0
                ? e.Name + (e.Optional ? "?: " : ": ") + OneLine(_src.ToString(e.Written))
                : SignatureOf(_check, e.Name, e.Type, e.Optional, e.Kind, e.Modifiers);
            string? about = e.Kind == SemanticKind.Parameter || e.Kind == SemanticKind.LoopVariable ? null : e.Module?.Documentation ?? e.Declared?.Documentation;
            return new SymbolInfo(_tokens[index], e.Name, signature, about, e.Deprecated, e.Declared);
        }

        private static string OneLine(string s) =>
            string.Join(" ", s.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));

        internal static string SignatureOf(CheckResult? check, string name, TypeId type, bool optional, SemanticKind kind, SemanticModifiers modifiers) =>
            check == null ? name : SignatureOf(check.Table, check.Origins, name, type, optional, kind, modifiers);

        internal static string SignatureOf(TypeTable table, Origins? origins, string name, TypeId type, bool optional, SemanticKind kind, SemanticModifiers modifiers)
        {
            if (type.IsNone || kind == SemanticKind.Module || kind == SemanticKind.ModulePath) return name;
            if (kind == SemanticKind.Type || kind == SemanticKind.TypeParameter || kind == SemanticKind.BuiltinType)
            {
                TypeId body = table.Resolve(type);
                TypeKind bk = table.KindOf(body);
                if (bk == TypeKind.Shape || bk == TypeKind.Union || bk == TypeKind.Func || bk == TypeKind.Map || bk == TypeKind.Array || bk == TypeKind.Tuple)
                {
                    string shown = origins == null ? table.Display(body) : table.Display(body, origins);
                    if (!shown.StartsWith("typeof ", StringComparison.Ordinal)) return name + " = " + shown;
                }
                return name;
            }
            TypeId value = table.Resolve(table.RemoveNil(type));
            TypeInfo info = table[value];
            int more = 0;
            if (info.Kind == TypeKind.Intersection && info.Members.Length > 0 && table.KindOf(info.Members[0]) == TypeKind.Func)
            {
                more = info.Members.Length - 1;
                info = table[info.Members[0]];
            }
            if (info.Kind == TypeKind.Func && !IsValueOfName(kind))
            {
                string call = Call(table, origins, info);
                return name + (optional || table.ContainsNil(type) && kind != SemanticKind.Hook ? "?" : "") + call + (more > 0 ? "  (+" + more.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" : "");
            }
            if (kind == SemanticKind.Global && info.Kind == TypeKind.Shape) return name; // a library: its members are its story
            return name + (optional ? "?" : "") + ": " + (origins == null ? table.Display(type) : table.Display(type, origins));
        }

        /// <summary>A variable that happens to hold a function keeps <c>f: fun(…)</c>.</summary>
        private static bool IsValueOfName(SemanticKind kind) =>
            kind == SemanticKind.Parameter || kind == SemanticKind.LoopVariable || kind == SemanticKind.Local || kind == SemanticKind.TableKey;

        /// <summary><c>(what: SpawnUnits): Unit[]</c>, without <c>self</c>.</summary>
        internal static string Call(TypeTable table, Origins? origins, TypeInfo fn)
        {
            string Show(TypeId t) => origins == null ? table.Display(t) : table.Display(t, origins);
            var sb = new System.Text.StringBuilder();
            if (fn.TypeParams.Length > 0)
            {
                sb.Append('<');
                for (int i = 0; i < fn.TypeParams.Length; i++) sb.Append(i > 0 ? ", " : "").Append(Show(fn.TypeParams[i]));
                sb.Append('>');
            }
            sb.Append('(');
            int from = fn.Params.Length > 0 && fn.Params[0].Name == "self" ? 1 : 0;
            for (int i = from; i < fn.Params.Length; i++)
            {
                FuncParam p = fn.Params[i];
                sb.Append(i > from ? ", " : "");
                if (p.Name != null) sb.Append(p.Name).Append(p.Optional ? "?: " : ": ");
                TypeId shown = p.Optional ? table.RemoveNil(p.Type) : p.Type;
                sb.Append(Show(p.Type == shown ? p.Type : shown));
            }
            if (!fn.VarargParam.IsNone) sb.Append(fn.Params.Length > from ? ", " : "").Append("...: ").Append(Show(fn.VarargParam));
            return sb.Append("): ").Append(origins == null ? table.DisplayPack(fn.Results) : table.DisplayPack(fn.Results, origins)).ToString();
        }

        // ------------------------------------------------------------------ what the names are

        private string Text(NameNode n) => _src.ToString(n.Span);

        private static bool IsFunction(TypeTable table, TypeId t)
        {
            if (t.IsNone) return false;
            TypeInfo info = table[table.Resolve(table.RemoveNil(t))];
            if (info.Kind == TypeKind.Intersection && info.Members.Length > 0) return IsFunction(table, info.Members[0]);
            return info.Kind == TypeKind.Func || info.Kind == TypeKind.Function;
        }

        /// <summary>First pass: what each variable holds, which are assigned again and which are read.</summary>
        private sealed class Facts : SyntaxWalker
        {
            private readonly SemanticModel _m;
            private readonly BindResult _bind;
            public readonly Dictionary<Symbol, SemanticKind> Kinds = new Dictionary<Symbol, SemanticKind>();
            public readonly HashSet<Symbol> Reassigned = new HashSet<Symbol>();
            public readonly HashSet<Symbol> Read = new HashSet<Symbol>();
            public readonly Dictionary<Symbol, ModuleInfo?> Modules = new Dictionary<Symbol, ModuleInfo?>();
            private readonly HashSet<NameNode> _written = new HashSet<NameNode>();

            public Facts(SemanticModel m)
            {
                _m = m;
                _bind = m._result.Binding!;
            }

            protected override void Leave(Node node)
            {
                if (!(node is Chunk)) return;
                foreach (var pair in _bind.References)
                    if (!_written.Contains(pair.Key)) Read.Add(pair.Value.Symbol);
            }

            private void Is(NameNode name, SemanticKind kind)
            {
                if (_bind.Declarations.TryGetValue(name, out Symbol? s)) Kinds[s] = kind;
            }

            private void Written(Expr target)
            {
                if (!(target is NameExpr n) || !_bind.References.TryGetValue(n.Name, out Reference r)) return;
                Reassigned.Add(r.Symbol);
                _written.Add(n.Name);
            }

            protected override bool Enter(Node node)
            {
                switch (node)
                {
                    case AssignStat s:
                        foreach (Expr t in s.Targets) Written(t);
                        break;
                    case CompoundAssignStat s:
                        Written(s.Target);
                        break;
                    case FunctionStat s when s.Path.Count == 1 && s.Method == null:
                        Written(new NameExpr(s.Path[0]));
                        break;
                    case NamedFunctionStat s:
                        Is(s.Name, SemanticKind.LocalFunction);
                        break;
                    case ClassDecl s:
                        Is(s.Name, SemanticKind.Type);
                        break;
                    case EnumDecl s:
                        Is(s.Name, SemanticKind.Type);
                        break;
                    case VarDeclStat s when !s.IsPattern:
                        for (int i = 0; i < s.Names.Count && i < s.Values.Count; i++)
                        {
                            Expr v = s.Values[i];
                            if (v is FunctionExpr) Is(s.Names[i].Name, SemanticKind.LocalFunction);
                            else if (v is CallExpr c && _m.RequiredName(c) != null && _bind.Declarations.TryGetValue(s.Names[i].Name, out Symbol? sym))
                            {
                                Kinds[sym] = SemanticKind.Module;
                                ModuleInfo? info = null;
                                _m._check?.Required.TryGetValue(c, out info);
                                Modules[sym] = info;
                            }
                        }
                        break;
                }
                return true;
            }
        }

        /// <summary>The string of a <c>require("x")</c> of the library, or null.</summary>
        private LiteralExpr? RequiredName(CallExpr c) =>
            c.Method == null && c.Callee is NameExpr n && c.Arguments.Count == 1 && c.Arguments[0] is LiteralExpr l && l.Kind == LiteralKind.String &&
            Text(n.Name) == "require" && _result.Binding!.References.TryGetValue(n.Name, out Reference r) && r.Symbol.Kind == SymbolKind.FreeGlobal ? l : null;

        private static readonly HashSet<string> Builtins = new HashSet<string>(StringComparer.Ordinal)
        {
            "any", "unknown", "never", "void", "nil", "boolean", "integer", "float", "number", "string", "table", "function", "thread", "userdata", "self",
        };

        private sealed class Classifier : SyntaxWalker
        {
            private readonly SemanticModel _m;
            private readonly CheckResult? _check;
            private readonly BindResult _bind;
            private readonly Facts _facts;
            private readonly Origins? _origins;
            private readonly List<IReadOnlyList<TypeParam>> _typeParams = new List<IReadOnlyList<TypeParam>>();

            public Classifier(SemanticModel m, Facts facts)
            {
                _m = m;
                _facts = facts;
                _check = m._check;
                _origins = _check?.Origins;
                _bind = m._result.Binding!;
            }

            private Entry Add(NameNode name, SemanticKind kind, SemanticModifiers modifiers = 0)
            {
                var e = new Entry { Span = name.Span, Kind = kind, Modifiers = modifiers, Name = _m.Text(name) };
                if (name.Span.Length > 0) _m._entries.Add(e);
                return e;
            }

            // -------------------------------------------------------------- variables

            private void Variable(NameNode name, Symbol s, bool declaration, TypeId type)
            {
                DeclaredAt? module = null;
                SemanticKind kind = s.Kind switch
                {
                    SymbolKind.Parameter => s.Declaration == null && s.Name == "self" ? SemanticKind.Self : SemanticKind.Parameter,
                    SymbolKind.VarargParameter => SemanticKind.Parameter,
                    SymbolKind.ForVariable => SemanticKind.LoopVariable,
                    SymbolKind.DeclaredGlobal => SemanticKind.DeclaredGlobal,
                    SymbolKind.FreeGlobal => SemanticKind.Unknown,
                    _ => s.Attrib == VarAttrib.Const || s.Attrib == VarAttrib.CompileTimeConstant ? SemanticKind.Constant : SemanticKind.Local,
                };
                SemanticModifiers modifiers = declaration ? SemanticModifiers.Declaration : 0;
                DeclaredAt? declared = s.Declaration != null ? new DeclaredAt(_m._src, s.Declaration.Span, "") : null;
                string? deprecated = null;
                if (s.Kind == SymbolKind.FreeGlobal)
                {
                    declared = _origins?.FindGlobal(s.Name);
                    if (declared != null)
                    {
                        kind = _check != null && IsFunction(_check.Table, type) ? SemanticKind.GlobalFunction
                            : _check != null && _check.NamedTypes.TryGetValue(s.Name, out TypeId named) && _check.Table.EnumKind(named, out _) != 0 ? SemanticKind.Type : SemanticKind.Global;
                        if (declared.Source.Path == LuaLibrary.Path) modifiers |= SemanticModifiers.Library;
                    }
                    deprecated = _check?.DeprecationOf("G:" + s.Name);
                }
                else if (_facts.Kinds.TryGetValue(s, out SemanticKind held) && (held != SemanticKind.LocalFunction || !_facts.Reassigned.Contains(s)))
                {
                    kind = held;
                    if (held == SemanticKind.Module && _facts.Modules.TryGetValue(s, out ModuleInfo? info)) module = info?.Start;
                }
                if (s.IsReadOnly) modifiers |= SemanticModifiers.Readonly;
                if (_facts.Reassigned.Contains(s)) modifiers |= SemanticModifiers.Reassigned;
                if (declaration && (s.Kind == SymbolKind.Local) && kind != SemanticKind.Type && !_facts.Read.Contains(s) && !s.Name.StartsWith("_", StringComparison.Ordinal))
                    modifiers |= SemanticModifiers.Unused;
                if (deprecated != null) modifiers |= SemanticModifiers.Deprecated;
                Entry e = Add(name, kind, modifiers);
                e.Symbol = s;
                e.Module = module;
                e.Type = kind == SemanticKind.Type ? TypeId.None : type; // the class or the enum itself: its members are no signature
                e.Declared = declared;
                e.Deprecated = deprecated;
                e.TypeName = ClassOf(type);
            }

            private void Declared(NameNode name)
            {
                if (_bind.Declarations.TryGetValue(name, out Symbol? s)) Variable(name, s, true, TypeOf(s));
            }

            private TypeId TypeOf(Symbol s) => _check != null && _check.Symbols.TryGetValue(s, out TypeId t) ? t : TypeId.None;

            private void Used(NameNode name, NameExpr? use)
            {
                if (!_bind.References.TryGetValue(name, out Reference r)) return;
                TypeId t = use != null && _check != null && _check.ExpressionTypes.TryGetValue(use, out TypeId here) ? here : TypeOf(r.Symbol);
                Variable(name, r.Symbol, false, t);
            }

            private string ClassOf(TypeId t)
            {
                if (_check == null || t.IsNone) return "";
                TypeTable table = _check.Table;
                TypeId c = table.ClassDeclaration(table.RemoveNil(t));
                return c.IsNone ? "" : table[c].Text ?? "";
            }

            // -------------------------------------------------------------- members

            private void Member(NameNode name, Expr? target, TypeId container, TypeId type, bool called, bool definition = false, Symbol? root = null)
            {
                string text = _m.Text(name);
                DeclaredAt? declared = null;
                string? deprecated = null;
                var modifiers = definition ? SemanticModifiers.Declaration : SemanticModifiers.None;
                string? path = target != null ? GlobalPath(target) : null;
                if (_check != null)
                {
                    if (target is NameExpr holder && _bind.References.TryGetValue(holder.Name, out Reference its)) root = its.Symbol;
                    declared = OfTable(root, text);
                    if (declared == null && !container.IsNone) declared = _origins?.FindMember(_check.Table, container, text);
                    if (declared == null && path != null) declared = _origins?.FindGlobal(path + "." + text);
                    if (path != null) deprecated = _check.DeprecationOf("G:" + path + "." + text);
                    if (declared != null && declared.Owner.Length > 0) deprecated ??= _check.DeprecationOf("M:" + declared.Owner + "#" + text);
                    if (declared == null && called && text == "new") declared = ConstructedBy(target, type);
                    if (ReadonlyField(container, text, out bool readOnly) && readOnly) modifiers |= SemanticModifiers.Readonly;
                }
                bool function = called || _check != null && IsFunction(_check.Table, type);
                SemanticKind kind = function ? SemanticKind.Method : SemanticKind.Property;
                if (!function && path != null && text.Length > 0 && char.IsUpper(text[0]) && declared != null) kind = SemanticKind.Member;
                else if (!function && target is NameExpr en && _bind.References.TryGetValue(en.Name, out Reference er) && _facts.Kinds.TryGetValue(er.Symbol, out SemanticKind held) &&
                         held == SemanticKind.Type && declared != null && char.IsUpper(text[0])) kind = SemanticKind.Member;
                if (definition && declared != null && (declared.Owner.Length > 0 || declared.Source != _m._src)) kind = SemanticKind.Hook;
                else if (definition) declared = new DeclaredAt(_m._src, name.Span, "");
                if (declared != null && declared.Source.Path == LuaLibrary.Path) modifiers |= SemanticModifiers.Library;
                if (deprecated != null) modifiers |= SemanticModifiers.Deprecated;
                Entry e = Add(name, kind, modifiers);
                e.Type = type;
                e.Declared = declared;
                e.Deprecated = deprecated;
                e.Owner = declared != null && declared.Owner.Length > 0 ? declared.Owner : path ?? "";
                e.TypeName = ClassOf(type);
            }

            /// <summary>The field of a table that a variable of this file holds, or of a module.</summary>
            private DeclaredAt? OfTable(Symbol? holder, string field)
            {
                if (holder == null) return null;
                if (_check!.FieldNames.TryGetValue((holder, field), out NameNode? at)) return new DeclaredAt(_m._src, at.Span, "");
                return _facts.Modules.TryGetValue(holder, out ModuleInfo? module) && module != null && module.Members.TryGetValue(field, out DeclaredAt? known) ? known : null;
            }

            /// <summary>A class without a constructor of its own, or one of another file: <c>new</c> is its class.</summary>
            private DeclaredAt? ConstructedBy(Expr? target, TypeId type)
            {
                if (target is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r) && r.Symbol.Declaration != null &&
                    _facts.Kinds.TryGetValue(r.Symbol, out SemanticKind held) && held == SemanticKind.Type)
                    return new DeclaredAt(_m._src, r.Symbol.Declaration.Span, "");
                if (type.IsNone) return null;
                TypeTable table = _check!.Table;
                TypeInfo info = table[table.Resolve(type)];
                if (info.Kind != TypeKind.Func) return null;
                return info.Results.Types.Length == 0 ? null : _origins?.FindType(table.ClassDeclaration(info.Results.Types[0]));
            }

            private bool ReadonlyField(TypeId container, string name, out bool readOnly)
            {
                readOnly = false;
                if (container.IsNone) return false;
                foreach (ShapeField f in LanguageService.Fields(_check!.Table, container))
                    if (f.Name == name)
                    {
                        readOnly = f.Readonly;
                        return true;
                    }
                return false;
            }

            private TypeId FieldType(TypeId container, string name) =>
                _check == null || container.IsNone ? TypeId.None : LanguageService.FieldType(_check.Table, container, name);

            private string? GlobalPath(Expr e) => LanguageService.GlobalPath(_m._result, e);

            private TypeId TypeOf(Expr e) => _check != null && _check.ExpressionTypes.TryGetValue(e, out TypeId t) ? t : TypeId.None;

            private readonly HashSet<Expr> _called = new HashSet<Expr>();

            protected override bool Enter(Node node)
            {
                switch (node)
                {
                    case NameExpr n:
                        Used(n.Name, n);
                        break;
                    case FieldExpr f:
                    {
                        TypeId container = TypeOf(f.Target), own = TypeOf(f);
                        Member(f.Name, f.Target, container, own.IsNone ? FieldType(container, _m.Text(f.Name)) : own, _called.Contains(f));
                        break;
                    }
                    case CallExpr c:
                    {
                        if (c.Callee is FieldExpr) _called.Add(c.Callee);
                        foreach (TypeNode t in c.TypeArgs) Type(t);
                        if (c.Method != null)
                        {
                            TypeId container = TypeOf(c.Callee);
                            Member(c.Method, c.Callee, container, FieldType(container, _m.Text(c.Method)), true);
                        }
                        if (_m.RequiredName(c) is LiteralExpr path) Path(c, path);
                        break;
                    }
                    case TableExpr t:
                        TableKeys(t);
                        break;
                    case FunctionStat s:
                        FunctionName(s);
                        break;
                    case NamedFunctionStat s:
                        Declared(s.Name);
                        break;
                    case VarDeclStat s:
                        foreach (AttName a in s.Names)
                        {
                            Declared(a.Name);
                            Type(a.Type);
                        }
                        break;
                    case NumericForStat s:
                        Declared(s.Variable.Name);
                        Type(s.Variable.Type);
                        break;
                    case GenericForStat s:
                        foreach (TypedName v in s.Variables)
                        {
                            Declared(v.Name);
                            Type(v.Type);
                        }
                        break;
                    case MatchArm a:
                        foreach (MatchCase c in a.Cases)
                            if (c.Test != null) Type(c.Test.Type);
                        break;
                    case FunctionBody b:
                        Open(b.TypeParams);
                        Parameters(b.Parameters, declare: true);
                        Returns(b.Returns);
                        break;
                    case CastExpr c:
                        Type(c.Type);
                        break;
                    case IsExpr i:
                        Type(i.Type);
                        break;
                    case AttributeNode a:
                        Add(a.Name, SemanticKind.Attribute);
                        break;
                    case GotoStat g:
                        Add(g.Label, SemanticKind.Label);
                        break;
                    case LabelStat l:
                        Add(l.Name, SemanticKind.Label, SemanticModifiers.Declaration);
                        break;
                    case DeclStat d:
                        Declaration(d);
                        break;
                    case MemberNode m:
                        ClassMember(m);
                        break;
                }
                return true;
            }

            protected override void Leave(Node node)
            {
                if (node is FunctionBody || node is ClassDecl) _typeParams.RemoveAt(_typeParams.Count - 1);
            }

            private void Path(CallExpr c, LiteralExpr path)
            {
                var e = new Entry { Span = path.Span, Kind = SemanticKind.ModulePath, Name = Literals.DecodeString(_m._src.Slice(path.Span)) };
                _m._entries.Add(e);
                if (_check != null && _check.Required.TryGetValue(c, out ModuleInfo? info) && info != null) e.Declared = e.Module = info.Start;
            }

            private void FunctionName(FunctionStat s)
            {
                Used(s.Path[0], null);
                TypeId container = _bind.References.TryGetValue(s.Path[0], out Reference root) ? TypeOf(root.Symbol) : TypeId.None;
                if (container.IsNone && _check != null && _bind.References.ContainsKey(s.Path[0]) && root.Symbol.Kind == SymbolKind.FreeGlobal)
                    _check.FreeGlobals.TryGetValue(root.Symbol.Name, out container);
                for (int i = 1; i < s.Path.Count; i++)
                {
                    bool last = i == s.Path.Count - 1 && s.Method == null;
                    TypeId t = FieldType(container, _m.Text(s.Path[i]));
                    Member(s.Path[i], null, container, t, last, last, i == 1 ? root.Symbol : null);
                    container = t;
                }
                if (s.Method != null) Member(s.Method, null, container, FieldType(container, _m.Text(s.Method)), true, true, s.Path.Count == 1 ? root.Symbol : null);
            }

            private void TableKeys(TableExpr t)
            {
                TypeId target = _check != null && _check.TableTargets.TryGetValue(t, out TypeId found) ? found : TypeId.None;
                TypeId container = target.IsNone ? TypeOf(t) : target;
                foreach (TableField f in t.Fields)
                {
                    if (f.Name == null) continue;
                    string name = _m.Text(f.Name);
                    TypeId type = FieldType(container, name);
                    DeclaredAt? declared = target.IsNone ? Held(f) : _origins?.FindMember(_check!.Table, target, name);
                    Entry e = Add(f.Name, SemanticKind.TableKey, target.IsNone ? SemanticModifiers.Declaration : 0);
                    e.Type = type.IsNone ? TypeOf(f.Value) : type;
                    e.Optional = !target.IsNone && IsOptional(target, name);
                    e.Declared = declared ?? new DeclaredAt(_m._src, f.Name.Span, "");
                    e.Owner = declared?.Owner ?? "";
                    e.TypeName = ClassOf(e.Type);
                }
            }

            /// <summary><c>{ new = create }</c> without a comment of its own is the function or the class that it holds.</summary>
            private DeclaredAt? Held(TableField f) =>
                f.Value is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r) && r.Symbol.Declaration != null &&
                _facts.Kinds.TryGetValue(r.Symbol, out SemanticKind kind) && (kind == SemanticKind.LocalFunction || kind == SemanticKind.Type) &&
                _m._src.DocCommentBefore(f.Name!.Span.Start) == null
                    ? new DeclaredAt(_m._src, r.Symbol.Declaration.Span, "")
                    : null;

            private bool IsOptional(TypeId t, string name)
            {
                foreach (ShapeField f in LanguageService.Fields(_check!.Table, t))
                    if (f.Name == name) return f.Optional;
                return false;
            }

            // -------------------------------------------------------------- declarations and types

            private void Open(IReadOnlyList<TypeParam> ps)
            {
                _typeParams.Add(ps);
                foreach (TypeParam p in ps)
                {
                    Add(p.Name, SemanticKind.TypeParameter, SemanticModifiers.Declaration);
                    Type(p.Constraint);
                    Type(p.Default);
                }
            }

            private void Close() => _typeParams.RemoveAt(_typeParams.Count - 1);

            private void Parameters(IReadOnlyList<Param> ps, bool declare)
            {
                foreach (Param p in ps)
                {
                    if (p.Name != null)
                    {
                        if (declare && _bind.Declarations.ContainsKey(p.Name)) Declared(p.Name);
                        else
                        {
                            Entry e = Add(p.Name, SemanticKind.Parameter, SemanticModifiers.Declaration);
                            if (p.Type != null) e.Written = p.Type.Span;
                        }
                    }
                    Type(p.Type);
                    if (declare) Walk(p.Default);
                }
            }

            private void Returns(ReturnType? r)
            {
                if (r == null) return;
                foreach (TypeNode t in r.Types) Type(t);
                Type(r.VarargType);
                if (r.Alternatives != null)
                    foreach (ReturnType a in r.Alternatives) Returns(a);
            }

            private void TypeName(NameNode name, string text, SemanticModifiers modifiers = 0)
            {
                Entry e = Add(name, SemanticKind.Type, modifiers);
                if (_check == null || !_check.NamedTypes.TryGetValue(text, out TypeId t)) return;
                e.Type = t;
                e.Declared = _origins?.FindType(t);
                e.Deprecated = _check.DeprecationOf("T:" + text);
                if (e.Deprecated != null) e.Modifiers |= SemanticModifiers.Deprecated;
            }

            private void Declaration(DeclStat d)
            {
                if (!(d is DeclareFunctionDecl) && !(d is DeclareGlobalDecl) && !(d is DeclareModuleDecl))
                    TypeName(d.Name, _m.Text(d.Name), SemanticModifiers.Declaration);
                switch (d)
                {
                    case DeclareGlobalDecl g:
                        Host(g.Name, SemanticKind.Global);
                        Type(g.Type);
                        break;
                    case DeclareFunctionDecl f:
                        for (int i = 0; i < f.Path.Count; i++)
                            Host(f.Path[i], i > 0 ? SemanticKind.Method : f.Path.Count > 1 || f.Method != null ? SemanticKind.Global : SemanticKind.GlobalFunction);
                        if (f.Method != null) Host(f.Method, SemanticKind.Method);
                        Type(f.Signature);
                        break;
                    case TypeAliasDecl a:
                        Open(a.TypeParams);
                        _alias = a.Type is ShapeType ? _m.Text(a.Name) : "";
                        Type(a.Type);
                        _alias = "";
                        Close();
                        break;
                    case InterfaceDecl i:
                        Open(i.TypeParams);
                        foreach (TypeNode t in i.Extends) Type(t);
                        foreach (MemberNode m in i.Members) TypeMember(m, _m.Text(i.Name));
                        Close();
                        break;
                    case ClassDecl c: // closed by Leave: its members are walked
                        _class = _m.Text(c.Name);
                        Open(c.TypeParams);
                        Type(c.Extends);
                        foreach (TypeNode t in c.Implements) Type(t);
                        break;
                    case EnumDecl e:
                    {
                        if (e.BaseType != null) Add(e.BaseType, SemanticKind.BuiltinType);
                        foreach (EnumItem item in e.Items)
                        {
                            Entry m = Add(item.Name, SemanticKind.Member, SemanticModifiers.Declaration | SemanticModifiers.Readonly);
                            m.Owner = _m.Text(e.Name);
                            m.Declared = new DeclaredAt(_m._src, item.Name.Span, m.Owner);
                        }
                        break;
                    }
                }
            }

            private void Host(NameNode name, SemanticKind kind) =>
                Add(name, kind, SemanticModifiers.Declaration).Declared = new DeclaredAt(_m._src, name.Span, "");

            private string _class = "", _alias = "";

            /// <summary>A member of a class of this file; its body and default value are walked after it.</summary>
            private void ClassMember(MemberNode m)
            {
                TypeMember(m, _class, body: m.Function == null);
            }

            private void TypeMember(MemberNode m, string owner, bool body = true)
            {
                if (m.Name != null)
                {
                    bool function = m.Kind == MemberKind.Method || m.Kind == MemberKind.Constructor;
                    Entry e = Add(m.Name, function ? SemanticKind.Method : SemanticKind.Property,
                        SemanticModifiers.Declaration | ((m.Modifiers & Modifiers.Readonly) != 0 ? SemanticModifiers.Readonly : 0));
                    e.Owner = owner;
                    e.Optional = m.Optional;
                    e.Declared = new DeclaredAt(_m._src, m.Name.Span, owner);
                    if (_check != null && _check.NamedTypes.TryGetValue(owner, out TypeId t)) e.Type = FieldType(t, e.Name);
                    if (m.Type != null) e.Written = m.Type.Span;
                }
                if (!body) return; // the function's own walk has its parameters
                if (m.Kind == MemberKind.Method || m.Kind == MemberKind.Constructor || m.Kind == MemberKind.CallSignature)
                {
                    if (m.Type is FunctionType f) { Type(f); return; }
                    Open(m.TypeParams);
                    Parameters(m.Parameters, declare: false);
                    Returns(m.Returns);
                    Close();
                }
                else
                {
                    Type(m.Key);
                    Type(m.Type);
                }
            }

            private void Type(TypeNode? node)
            {
                switch (node)
                {
                    case NamedType n:
                        Named(n);
                        foreach (TypeNode a in n.TypeArgs) Type(a);
                        break;
                    case ArrayType a: Type(a.Element); break;
                    case OptionalType o: Type(o.Inner); break;
                    case RangeType r: Type(r.Element); break;
                    case IndexedAccessType x: Type(x.Target); Type(x.Key); break;
                    case UnionType u: foreach (TypeNode m in u.Members) Type(m); break;
                    case IntersectionType i: foreach (TypeNode m in i.Members) Type(m); break;
                    case OperatorType o: Type(o.Operand); break;
                    case ParenType p: Type(p.Inner); break;
                    case TupleType t: foreach (TypeNode e in t.Elements) Type(e); break;
                    case ShapeType s: foreach (MemberNode m in s.Members) TypeMember(m, _alias); break;
                    case FunctionType f:
                        Open(f.TypeParams);
                        Parameters(f.Parameters, declare: false);
                        Returns(f.Returns);
                        Close();
                        break;
                    case TypeofType t:
                        Used(t.Path[0], null);
                        for (int i = 1; i < t.Path.Count; i++) Add(t.Path[i], SemanticKind.Property);
                        break;
                }
            }

            private void Named(NamedType n)
            {
                string first = _m.Text(n.Path[0]);
                if (n.Path.Count == 1)
                {
                    for (int i = _typeParams.Count - 1; i >= 0; i--)
                        foreach (TypeParam p in _typeParams[i])
                            if (_m.Text(p.Name) == first)
                            {
                                Add(n.Path[0], SemanticKind.TypeParameter).Declared = new DeclaredAt(_m._src, p.Name.Span, "");
                                return;
                            }
                    if (Builtins.Contains(first)) Add(n.Path[0], SemanticKind.BuiltinType);
                    else TypeName(n.Path[0], first);
                    return;
                }
                Entry module = Add(n.Path[0], SemanticKind.Module);
                foreach (var pair in _bind.Declarations)
                    if (pair.Value.Name == first && _facts.Modules.ContainsKey(pair.Value)) module.Declared = new DeclaredAt(_m._src, pair.Key.Span, "");
                Entry e = Add(n.Path[1], SemanticKind.Type);
                if (_check == null || !_check.LocalModules.TryGetValue(first, out ModuleInfo? info) || !info.Types.TryGetValue(e.Name, out TypeId t)) return;
                e.Type = t;
                e.Owner = first;
                e.Declared = _origins?.FindType(t);
            }
        }
    }
}
