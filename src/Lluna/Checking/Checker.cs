#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Diagnostics;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>Types the checker found (for tests and tools).</summary>
    /// <summary>What checked mode tests for a narrowing <c>x as T</c>, and T as shown in its error.</summary>
    public sealed class CastTest
    {
        internal CastTest(IsTest[] tests, string display)
        {
            Tests = tests;
            Display = display;
        }

        public IsTest[] Tests { get; }

        public string Display { get; }
    }

    public sealed class CheckResult
    {
        private static readonly Dictionary<Expr, TypeId> NoExpressions = new Dictionary<Expr, TypeId>();

        internal CheckResult(TypeTable table, Dictionary<Symbol, TypeId> symbols, Dictionary<IsExpr, IsTest[]> isTests, ModuleInfo module,
            IReadOnlyDictionary<string, EnumLayout> hostEnums, IReadOnlyDictionary<ClassDecl, string> baseExpressions,
            IReadOnlyDictionary<FunctionBody, TypeId> functionTypes, IReadOnlyDictionary<Expr, TypeId>? expressionTypes)
        {
            FunctionTypes = functionTypes;
            ExpressionTypes = expressionTypes ?? NoExpressions;
            BaseExpressions = baseExpressions;
            Module = module;
            HostEnums = hostEnums;
            Table = table;
            Symbols = symbols;
            IsTests = isTests;
        }

        /// <summary>
        /// The first name of each type name of the file that names a declared type (<c>x: Unit</c>, <c>extends Unit</c>,
        /// <c>is Unit</c>); kept with the expression types, empty otherwise.
        /// </summary>
        public IReadOnlyCollection<NameNode> TypeNames { get; internal set; } = System.Array.Empty<NameNode>();

        /// <summary>What each <c>x is T</c> tests at run time (missing for the ones with errors).</summary>
        public IReadOnlyDictionary<IsExpr, IsTest[]> IsTests { get; }

        /// <summary>What each <c>x as T</c> that narrows (its operand does not already fit) would test in checked mode, when T is testable.</summary>
        public IReadOnlyDictionary<CastExpr, CastTest> CastTests { get; internal set; } = new Dictionary<CastExpr, CastTest>();

        /// <summary>How each <c>x ?? y</c> without errors is written in Lua (v0.10).</summary>
        public IReadOnlyDictionary<BinaryExpr, CoalesceForm> Coalescing { get; internal set; } = new Dictionary<BinaryExpr, CoalesceForm>();

        /// <summary>
        /// Expressions in <c>`…{e}…`</c> that are strings or numbers (true: strings), concatenated without <c>tostring</c> (v0.10).
        /// </summary>
        public IReadOnlyDictionary<Expr, bool> RawValues { get; internal set; } = new Dictionary<Expr, bool>();

        /// <summary>Where the fields of each local table of the file are declared (v0.11): equal tables share a type, not their declarations.</summary>
        internal IReadOnlyDictionary<(Symbol, string), NameNode> FieldNames { get; set; } = new Dictionary<(Symbol, string), NameNode>();

        public TypeTable Table { get; }

        /// <summary>This file as a module: the type of its final <c>return</c> and its exported types.</summary>
        public ModuleInfo Module { get; }

        /// <summary>The Lua expression of a base class of another module (<c>squads.Squad</c>), by subclass.</summary>
        public IReadOnlyDictionary<ClassDecl, string> BaseExpressions { get; }

        /// <summary>Host enums (<c>declare enum</c> in declaration files), whose members are written as literals.</summary>
        public IReadOnlyDictionary<string, EnumLayout> HostEnums { get; }

        /// <summary>Declared or inferred type of every local, parameter and declared global.</summary>
        public IReadOnlyDictionary<Symbol, TypeId> Symbols { get; }

        internal IReadOnlyDictionary<string, string>? EnvironmentDocs, FileDocs, EnvironmentDeprecated, FileDeprecated;
        internal HashSet<string>? FileHidden;

        /// <summary>
        /// The <c>---</c> documentation of a declaration of the environment or of this file's classes, by key: <c>G:a.b</c>
        /// (global path), <c>T:Name</c> (type), <c>M:Class#member</c>; null when it has none (plan §12.5).
        /// </summary>
        public string? DocOf(string key) => Lookup(FileDocs, key) ?? Lookup(EnvironmentDocs, key);

        /// <summary>The note of a declaration marked <c>@deprecated</c> (keys as <see cref="DocOf"/>); null when it is not.</summary>
        public string? DeprecationOf(string key) =>
            Lookup(FileDeprecated, key) ?? (FileHidden != null && FileHidden.Contains(key) ? null : Lookup(EnvironmentDeprecated, key));

        private static string? Lookup(IReadOnlyDictionary<string, string>? map, string key) =>
            map != null && map.TryGetValue(key, out string? value) ? value : null;

        /// <summary>Where types, members and globals are declared; null unless types were recorded.</summary>
        internal Origins? Origins { get; set; }

        /// <summary>What the type names of the file mean (its own, the environment's), and the modules its top-level locals hold.</summary>
        internal IReadOnlyDictionary<string, TypeId> NamedTypes { get; set; } = new Dictionary<string, TypeId>();

        internal IReadOnlyDictionary<string, ModuleInfo> LocalModules { get; set; } = new Dictionary<string, ModuleInfo>();

        internal IReadOnlyDictionary<string, TypeId> FreeGlobals { get; set; } = new Dictionary<string, TypeId>();

        /// <summary>The module each <c>require("x")</c> gives.</summary>
        internal IReadOnlyDictionary<CallExpr, ModuleInfo?> Required { get; set; } = new Dictionary<CallExpr, ModuleInfo?>();

        /// <summary>The type each table constructor was checked against (an options table), when one was expected.</summary>
        internal IReadOnlyDictionary<TableExpr, TypeId> TableTargets { get; set; } = new Dictionary<TableExpr, TypeId>();

        /// <summary>How the file was checked (in nonstrict files nil fits every type).</summary>
        public Strictness Strictness { get; internal set; }

        /// <summary>The type of every checked function (statements, literals, class members).</summary>
        public IReadOnlyDictionary<FunctionBody, TypeId> FunctionTypes { get; }

        /// <summary>The type of each expression where it is (narrowed); empty unless lint rules asked for it.</summary>
        public IReadOnlyDictionary<Expr, TypeId> ExpressionTypes { get; }
    }

    /// <summary>
    /// Bidirectional type checker for one <c>.lluna</c> file (plan §4.1–§4.5, §4.11, §4.13, §5.4): built-in and
    /// literal types, unions, functions, tables, aliases, nil safety and flow narrowing (L2); interfaces, generics and
    /// distinct types (L3, §4.6, §4.7, §4.10); classes, enums and <c>is</c> (L4); modules (L5, §4.12).
    /// </summary>
    public sealed partial class Checker
    {
        private readonly SyntaxTree _tree;
        private readonly SourceText _src;
        private readonly BindResult _bind;
        private readonly GlobalEnvironment _env;
        private readonly Dictionary<DeclStat, TypeId> _aliasOf = new Dictionary<DeclStat, TypeId>();
        private List<Flow>? _breaks; // states at the 'break's of the innermost loop
        private List<Flow>? _continues; // states at its 'continue's (they reach the condition of a 'repeat')
        private readonly HashSet<MatchStat> _exhaustive = new HashSet<MatchStat>(); // matches without 'else' that cover their subject
        private bool _inferResults; // the next function literal infers its results (generic call inference)
        private readonly TypeTable _t;
        private readonly Relations _rel;
        private readonly TypeResolver _resolver;
        private readonly bool _strict;
        private readonly bool _strictIndex;
        private readonly Dictionary<Symbol, TypeId> _types = new Dictionary<Symbol, TypeId>();
        private readonly HashSet<Symbol> _reassigned = new HashSet<Symbol>();
        private readonly HashSet<Symbol> _expando = new HashSet<Symbol>();
        private readonly Dictionary<(Symbol, string), Symbol> _paths = new Dictionary<(Symbol, string), Symbol>();
        private readonly Dictionary<Symbol, Symbol> _pathRoots = new Dictionary<Symbol, Symbol>();
        private readonly HashSet<string> _reportedUnknown = new HashSet<string>(StringComparer.Ordinal);
        private readonly TypeId _unassigned;
        private DiagnosticBag _bag;
        private readonly ModuleGraph? _modules;
        private readonly ClassRegistry _registry;
        private readonly Dictionary<CallExpr, ModuleInfo?> _required = new Dictionary<CallExpr, ModuleInfo?>();
        private readonly Dictionary<string, Symbol> _namespaceSymbols = new Dictionary<string, Symbol>(StringComparer.Ordinal);
        private readonly Dictionary<ClassDecl, string> _baseExprs = new Dictionary<ClassDecl, string>();
        private readonly Dictionary<FunctionBody, TypeId> _functionTypes = new Dictionary<FunctionBody, TypeId>();
        private Dictionary<Expr, TypeId>? _exprTypes; // only for lint rules
        private readonly Origins? _origins; // where things are declared, when types are recorded (this file's or the one requiring it)
        private readonly Dictionary<TableExpr, TypeId> _tableTargets = new Dictionary<TableExpr, TypeId>();
        private readonly Dictionary<(Symbol, string), NameNode> _fieldNames = new Dictionary<(Symbol, string), NameNode>(); // '{ x = }', 'function M.f', 'M.x ='
        private TypeId _moduleType = TypeId.None; // what the host expects the chunk to return

        private DiagnosticBag _diagnostics
        {
            get => _bag;
            set
            {
                _bag = value;
                if (_resolver != null) _resolver.Diagnostics = value; // speculation captures type errors too
            }
        }
        private Flow _flow = new Flow();
        private FuncCtx _fn;
        private (Block Block, int Index) _position;

        private sealed class FuncCtx
        {
            public FuncCtx(FuncCtx? outer, TypePack? declared, TypeId vararg)
            {
                Outer = outer;
                Declared = declared;
                Vararg = vararg;
            }

            public readonly FuncCtx? Outer;

            /// <summary>Annotated (or contextual) results; null = infer from the returns.</summary>
            public readonly TypePack? Declared;

            public readonly TypeId Vararg;
            public readonly List<TypePack> Returns = new List<TypePack>();

            /// <summary>The recursive function whose results are being inferred (plan §12.1), and its returns that use them.</summary>
            public Recursion? Recursion;

            public readonly HashSet<int> Tainted = new HashSet<int>();

            /// <summary>The class whose constructor this is (its read-only fields are assignable here).</summary>
            public ClassInfo? Constructor;
        }

        private Checker(SyntaxTree tree, BindResult bind, GlobalEnvironment env, Strictness strictness, bool strictIndex,
            DiagnosticBag diagnostics, ModuleGraph? modules)
        {
            _modules = modules;
            _registry = modules?.Classes ?? new ClassRegistry();
            _tree = tree;
            _src = tree.Source;
            _bind = bind;
            _env = env;
            _t = env.Table;
            _origins = env.Origins;
            _rel = new Relations(_t) { BivariantParameters = strictness != Strictness.Strict, NilAssignable = strictness != Strictness.Strict,
                OptionalTails = strictIndex };
            _resolver = new TypeResolver(_t, diagnostics) { Source = _src, Typeof = ResolveTypeof, Origins = env.Origins };
            _resolver.DeprecatedType = name => AnyDeprecated ? DeprecationNote("T:" + name) : null;
            foreach (var pair in env.Types) _resolver.Names[pair.Key] = pair.Value;
            _strict = strictness == Strictness.Strict;
            _strictIndex = strictIndex;
            _bag = diagnostics;
            _unassigned = _t.NewAlias("<unassigned>");
            _fn = new FuncCtx(null, null, _t.Any);
        }

        public static CheckResult Check(SyntaxTree tree, BindResult bind, GlobalEnvironment env, Strictness strictness,
            bool strictIndex, DiagnosticBag diagnostics)
        {
            return Check(tree, bind, env, strictness, strictIndex, diagnostics, null);
        }

        internal static CheckResult Check(SyntaxTree tree, BindResult bind, GlobalEnvironment env, Strictness strictness,
            bool strictIndex, DiagnosticBag diagnostics, ModuleGraph? modules, bool recordExpressions = false, TypeId? moduleType = null)
        {
            var c = new Checker(tree, bind, env, strictness, strictIndex, diagnostics, modules);
            if (recordExpressions)
            {
                c._exprTypes = new Dictionary<Expr, TypeId>();
                c._resolver.NameUses = new HashSet<NameNode>();
            }
            c._moduleType = moduleType ?? TypeId.None;
            c.Run();
            return new CheckResult(c._t, c._types, c._isTests, c.ModuleOf(), env.Enums, c._baseExprs, c._functionTypes, c._exprTypes)
                {
                    Strictness = strictness, TypeNames = (IReadOnlyCollection<NameNode>?)c._resolver.NameUses ?? System.Array.Empty<NameNode>(),
                    EnvironmentDocs = env.Docs, FileDocs = c._docsHere, EnvironmentDeprecated = env.Deprecated, FileDeprecated = c._deprecatedHere, FileHidden = c._notDeprecatedHere,
                    Origins = recordExpressions ? env.Origins : null, NamedTypes = c._resolver.Names, LocalModules = c._resolver.Modules,
                    FieldNames = c._fieldNames, FreeGlobals = env.Globals, Required = c._required, TableTargets = c._tableTargets,
                    CastTests = c._castTests, Coalescing = c._coalesce, RawValues = c._rawValues,
                };
        }

        private void Run()
        {
            RequireNamespaces(_tree.Root.Body);
            DeclareTypes(_tree.Root.Body);
            CollectAssigned(_tree.Root.Body, _reassigned);
            Block(_tree.Root.Body);
            // for whoever reads such a table without its name; once, with all its fields: types of the same structure share an id
            foreach (var pair in _fieldNames) _origins!.Member(DeclaredType(pair.Key.Item1), pair.Key.Item2, _src, pair.Value, "");
            if (!_moduleType.IsNone && !_flow.Unreachable)
                ModuleTypeMissing(new TextSpan(_src.Bytes.Length, 0));
        }

        private void ModuleTypeMissing(TextSpan span) =>
            Error(2017, span, "The file must return a value of type '" + Show(_moduleType) + "' (its host expects one).");

        // ------------------------------------------------------------------ reporting

        private void Error(int code, TextSpan span, string message) => _diagnostics.Error(code, span, message);

        private void Warning(int code, TextSpan span, string message) => _diagnostics.Report(code, Severity.Warning, span, message);

        private string Show(TypeId t) => _t.Display(t);

        private string Text(NameNode n) => _src.ToString(n.Span);

        /// <summary>Inside <see cref="Speculate"/>: what the lowering reads (run-time tests, exhaustive matches) is not recorded.</summary>
        private int _speculating;

        /// <summary>Runs <paramref name="action"/> with diagnostics captured; returns how many errors it would report.</summary>
        private int Speculate(Action action)
        {
            DiagnosticBag saved = _diagnostics;
            Flow flow = _flow.Clone();
            var scratch = new DiagnosticBag();
            _diagnostics = scratch;
            _speculating++;
            try
            {
                action();
            }
            finally
            {
                _speculating--;
                _diagnostics = saved;
                _flow = flow;
            }
            int errors = 0;
            foreach (Diagnostic d in scratch.Items)
                if (d.Severity == Severity.Error) errors++;
            return errors;
        }

        private static bool IsDecimalDigits(string text)
        {
            if (text.Length == 0) return false;
            foreach (char c in text) if (c < '0' || c > '9') return false;
            return true;
        }

        /// <summary>Reports that <paramref name="source"/> does not fit <paramref name="target"/> (LN2001 or a more precise code).</summary>
        private void NotAssignable(TypeId source, TypeId target, TextSpan span, string? prefix = null)
        {
            TypeKind sk = _t.Info(source).Kind, tk = _t.Info(target).Kind;
            TypeId range = _t.Resolve(_t.RemoveNil(target));
            if ((sk == TypeKind.IntLiteral || sk == TypeKind.FloatLiteral) && _t.KindOf(range) == TypeKind.Range && _rel.IsAssignable(source, _t[range].Element))
            {
                string shown = Show(target), full = _t.Display(range);
                Error(2105, span, (prefix ?? "") + Show(source) + " is outside '" + shown + "'" + (shown == full ? "" : " (" + full + ")") + ".");
                return;
            }
            if ((sk == TypeKind.Integer || sk == TypeKind.IntLiteral) && tk == TypeKind.Float)
            {
                string text = _src.ToString(span);
                string fix = sk == TypeKind.IntLiteral && IsDecimalDigits(text) ? text + ".0" : "(" + text + ") + 0.0";
                Error(2104, span, "'integer' is not assignable to 'float' (write " + fix + ").");
                return;
            }
            if ((sk == TypeKind.Float || sk == TypeKind.FloatLiteral || sk == TypeKind.Number) && tk == TypeKind.Integer)
            {
                Error(2103, span, "'" + Show(source) + "' value used where 'integer' is required (use math.tointeger or //).");
                return;
            }
            if (prefix != null)
                Error(2002, span, prefix + "type '" + Show(source) + "' is not assignable to parameter of type '" + Show(target) + "'.");
            else
                Error(2001, span, "Type '" + Show(source) + "' is not assignable to type '" + Show(target) + "'.");
        }

        private void CheckAssignable(TypeId source, TypeId target, TextSpan span)
        {
            if (!_rel.IsAssignable(source, target)) NotAssignable(source, target, span);
        }

        // ------------------------------------------------------------------ type declarations of the file

        private void DeclareTypes(Block root)
        {
            var aliases = new List<TypeId>();
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (Stat s in root.Statements)
            {
                if (!(s is DeclStat d)) continue;
                string name = Text(d.Name);
                if (!(d is ClassDecl dc && dc.IsDeclared) && !(d is EnumDecl de && de.IsDeclared)) DeprecateDeclaration(d, name);
                if (s is TypeAliasDecl a)
                {
                    if (_resolver.IsBuiltin(name))
                    {
                        Error(3003, a.Name.Span, "'" + name + "' is already declared in this scope.");
                        continue;
                    }
                    if (declared.Contains(name))
                    {
                        Error(3003, a.Name.Span, "'" + name + "' is already declared in this scope.");
                        continue;
                    }
                    declared.Add(name);
                    TypeId alias = _t.NewAlias(name);
                    _resolver.Names[name] = alias;
                    _resolver.AddPending(alias, a, _src);
                    _aliasOf[a] = alias;
                    if (!TypeResolver.ContainsTypeof(a.Type)) aliases.Add(alias); // 'typeof' aliases resolve at their statement
                }
                else if (s is InterfaceDecl iface)
                {
                    if (!declared.Add(name) || _resolver.IsBuiltin(name))
                    {
                        Error(3003, iface.Name.Span, "'" + name + "' is already declared in this scope.");
                        continue;
                    }
                    TypeId alias = _t.NewAlias(name);
                    _resolver.Names[name] = alias;
                    _resolver.AddPending(alias, iface, _src);
                    _aliasOf[iface] = alias;
                    if (!TypeResolver.ContainsTypeof(iface)) aliases.Add(alias); // 'typeof' interfaces resolve at their statement
                }
                else if (s is EnumDecl en)
                {
                    if (!declared.Add(name) || _resolver.IsBuiltin(name))
                    {
                        Error(3003, en.Name.Span, "'" + name + "' is already declared in this scope.");
                        continue;
                    }
                    DeclareEnum(en);
                }
                else if (s is ClassDecl cd)
                {
                    if (!declared.Add(name) || _resolver.IsBuiltin(name))
                    {
                        Error(3003, cd.Name.Span, "'" + name + "' is already declared in this scope.");
                        continue;
                    }
                    if (cd.IsDeclared) continue; // 'declare class' arrives with declaration files
                    DeclareClass(cd, name);
                }
            }
            ResolveClasses();
            _resolver.ResolvePending(aliases);
            _resolver.CheckConstraints();
            _resolver.DeferConstraints = false;
        }

        /// <summary>
        /// An enum (plan §4.9): the type <c>E</c> is the union of its members (each a nominal type over its literal), or a
        /// nominal integer for <c>@flags</c>; the value <c>E</c> is a read-only table of the members with <c>values</c>/<c>name</c>.
        /// </summary>
        private void DeclareEnum(EnumDecl decl)
        {
            EnumLayout layout = EnumLayout.Read(decl, _src, _diagnostics);
            TypeId enumType = GlobalEnvironment.BuildEnum(_t, layout, out TypeId value);
            _resolver.Names[layout.Name] = enumType;
            if (_bind.Declarations.TryGetValue(decl.Name, out Symbol? symbol)) _types[symbol] = value;
            _origins?.Type(_t, enumType, _src, decl.Name);
            _origins?.EnumItems(value, decl, _src, layout.Name);
        }

        private TypeId ResolveTypeof(TypeofType t, SourceText source)
        {
            TypeId type;
            if (!_bind.References.TryGetValue(t.Path[0], out Reference r)) return _t.Error;
            if (r.Symbol.Kind == SymbolKind.FreeGlobal)
                type = GlobalType(t.Path[0], report: true);
            else if (_types.ContainsKey(r.Symbol))
                type = DeclaredType(r.Symbol);
            else
            {
                Error(2202, t.Path[0].Span, "Variable '" + r.Symbol.Name + "' is used before being assigned.");
                return _t.Error;
            }
            for (int i = 1; i < t.Path.Count; i++)
                type = Member(type, Text(t.Path[i]), t.Path[i].Span);
            return type;
        }

        // ------------------------------------------------------------------ symbols

        private TypeId DeclaredType(Symbol s)
        {
            if (_types.TryGetValue(s, out TypeId t)) return t;
            if (s.Kind == SymbolKind.FreeGlobal)
                return _env.Globals.TryGetValue(s.Name, out TypeId g) ? g : _t.Any;
            return _t.Any;
        }

        private TypeId Current(Symbol s, TextSpan use)
        {
            if (_flow.TryGet(s, out TypeId narrowed))
            {
                if (narrowed != _unassigned) return narrowed;
                Error(2202, use, "Variable '" + s.Name + "' is used before being assigned.");
                _flow.Reset(s);
            }
            return DeclaredType(s);
        }

        private TypeId GlobalType(NameNode name, bool report)
        {
            string text = Text(name);
            if (_env.Globals.TryGetValue(text, out TypeId t)) return t;
            if (text == "_ENV") return _t.Table;
            if (!_strict) return _t.Any;
            if (report) Error(3001, name.Span, "Unknown name '" + text + "'.");
            return _t.Error;
        }

        private TypeId Widen(TypeId t)
        {
            TypeId r = _t.Resolve(t);
            TypeInfo info = _t[r];
            switch (info.Kind)
            {
                case TypeKind.BoolLiteral: return _t.Boolean;
                case TypeKind.IntLiteral: return _t.Integer;
                case TypeKind.FloatLiteral: return _t.Float;
                case TypeKind.StringLiteral: return _t.String;
                case TypeKind.Distinct when !_t.EnumOfMember(r).IsNone: return _t.EnumOfMember(r); // Phase.Grow → Phase
                case TypeKind.Union:
                {
                    var members = new TypeId[info.Members.Length];
                    for (int i = 0; i < members.Length; i++) members[i] = Widen(info.Members[i]);
                    return _t.Union(members);
                }
                default:
                    return r;
            }
        }

        /// <summary>The declared type narrowed by an assigned value: the union members the value can be.</summary>
        private TypeId NarrowByAssignment(TypeId declared, TypeId value)
        {
            TypeId d = _t.Resolve(declared);
            if (_t.KindOf(d) != TypeKind.Union || _t.IsAnyLike(value)) return declared;
            var kept = new List<TypeId>();
            foreach (TypeId m in _t[d].Members)
                foreach (TypeId v in _t.MembersOf(value))
                    if (_rel.IsAssignable(v, m))
                    {
                        kept.Add(m);
                        break;
                    }
            return kept.Count == 0 ? declared : _t.Union(kept);
        }

        // ------------------------------------------------------------------ pre-scans

        /// <summary>Symbols assigned anywhere in a block (assignments and <c>function name()</c>), nested functions included.</summary>
        private void CollectAssigned(Block block, HashSet<Symbol> into)
        {
            foreach (Stat s in block.Statements) CollectAssigned(s, into);
            if (block.Return != null) CollectAssignedExprs(block.Return.Values, into);
        }

        private void CollectAssigned(Stat stat, HashSet<Symbol> into)
        {
            switch (stat)
            {
                case AssignStat s:
                    foreach (Expr target in s.Targets)
                    {
                        if (target is NameExpr n && _bind.References.TryGetValue(n.Name, out Reference r)) into.Add(r.Symbol);
                        else CollectAssignedExpr(target, into);
                    }
                    CollectAssignedExprs(s.Values, into);
                    break;
                case CompoundAssignStat s:
                    if (s.Target is NameExpr cn && _bind.References.TryGetValue(cn.Name, out Reference cr)) into.Add(cr.Symbol);
                    else CollectAssignedExpr(s.Target, into);
                    CollectAssignedExpr(s.Value, into);
                    break;
                case CallStat s: CollectAssignedExpr(s.Call, into); break;
                case DoStat s: CollectAssigned(s.Body, into); break;
                case MatchStat s:
                    CollectAssignedExpr(s.Subject, into);
                    foreach (MatchArm arm in s.Arms)
                    {
                        foreach (MatchCase c in arm.Cases)
                            if (c.Value != null) CollectAssignedExpr(c.Value, into);
                        CollectAssigned(arm.Body, into);
                    }
                    if (s.Else != null) CollectAssigned(s.Else, into);
                    break;
                case WhileStat s: CollectAssignedExpr(s.Condition, into); CollectAssigned(s.Body, into); break;
                case RepeatStat s: CollectAssigned(s.Body, into); CollectAssignedExpr(s.Condition, into); break;
                case IfStat s:
                    foreach (IfClause c in s.Clauses)
                    {
                        CollectAssignedExpr(c.Condition, into);
                        CollectAssigned(c.Body, into);
                    }
                    if (s.Else != null) CollectAssigned(s.Else, into);
                    break;
                case NumericForStat s:
                    CollectAssignedExpr(s.Start, into);
                    CollectAssignedExpr(s.Limit, into);
                    if (s.Step != null) CollectAssignedExpr(s.Step, into);
                    CollectAssigned(s.Body, into);
                    break;
                case GenericForStat s: CollectAssignedExprs(s.Values, into); CollectAssigned(s.Body, into); break;
                case FunctionStat s:
                    if (s.Path.Count == 1 && s.Method == null && _bind.References.TryGetValue(s.Path[0], out Reference fr))
                        into.Add(fr.Symbol);
                    CollectAssigned(s.Body.Body, into);
                    break;
                case NamedFunctionStat s: CollectAssigned(s.Body.Body, into); break;
                case VarDeclStat s: CollectAssignedExprs(s.Values, into); break;
                case ReturnStat s: CollectAssignedExprs(s.Values, into); break;
            }
        }

        private void CollectAssignedExprs(IReadOnlyList<Expr> exprs, HashSet<Symbol> into)
        {
            foreach (Expr e in exprs) CollectAssignedExpr(e, into);
        }

        private void CollectAssignedExpr(Expr e, HashSet<Symbol> into)
        {
            switch (e)
            {
                case FunctionExpr f: CollectAssigned(f.Body.Body, into); break;
                case CallExpr c: CollectAssignedExpr(c.Callee, into); CollectAssignedExprs(c.Arguments, into); break;
                case IndexExpr x: CollectAssignedExpr(x.Target, into); CollectAssignedExpr(x.Key, into); break;
                case FieldExpr f: CollectAssignedExpr(f.Target, into); break;
                case BinaryExpr b: CollectAssignedExpr(b.Left, into); CollectAssignedExpr(b.Right, into); break;
                case UnaryExpr u: CollectAssignedExpr(u.Operand, into); break;
                case ParenExpr p: CollectAssignedExpr(p.Inner, into); break;
                case CastExpr c: CollectAssignedExpr(c.Operand, into); break;
                case IsExpr i: CollectAssignedExpr(i.Operand, into); break;
                case NonNilExpr n: CollectAssignedExpr(n.Operand, into); break;
                case TemplateExpr t: CollectAssignedExprs(t.Values, into); break;
                case TableExpr t:
                    foreach (TableField f in t.Fields)
                    {
                        if (f.Key != null) CollectAssignedExpr(f.Key, into);
                        CollectAssignedExpr(f.Value, into);
                    }
                    break;
            }
        }
    }
}
