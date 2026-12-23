#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Diagnostics;
using Lluna.Emit;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna
{
    /// <summary>Output of compiling one file.</summary>
    public sealed class CompileResult
    {
        public CompileResult(SyntaxTree tree, Directives directives, BindResult? binding, CheckResult? check, byte[]? output,
            DiagnosticBag diagnostics)
        {
            Check = check;
            Binding = binding;
            Tree = tree;
            Directives = directives;
            Output = output;
            Diagnostics = diagnostics;
        }

        public SyntaxTree Tree { get; }

        public Directives Directives { get; }

        /// <summary>Name resolution; null for declaration files and when the file has syntax errors.</summary>
        public BindResult? Binding { get; }

        /// <summary>Types; null when the file was not type-checked (plain Lua, <c>--!nocheck</c>, syntax errors).</summary>
        public CheckResult? Check { get; }

        /// <summary>Lua 5.5 text; null for declaration files or when there are errors.</summary>
        public byte[]? Output { get; }

        public DiagnosticBag Diagnostics { get; }
    }

    /// <summary>
    /// Compiler entry point: parse, bind, type check (L2) and erase. Declarations are read once per compiler and shared;
    /// <see cref="Compile"/> may run on several threads at once.
    /// </summary>
    public sealed class LlunaCompiler
    {
        private readonly List<SyntaxTree> _declarations = new List<SyntaxTree>();

        private readonly ISourceResolver? _resolver;

        public LlunaCompiler()
            : this(Array.Empty<SourceText>())
        {
        }

        /// <param name="declarations">Host declaration files (<c>.d.lluna</c>), e.g. the game API.</param>
        /// <param name="resolver">Finds required modules; without one, <c>require</c> of anything not in a <c>declare module</c> is untyped.</param>
        public LlunaCompiler(IEnumerable<SourceText> declarations, ISourceResolver? resolver = null)
        {
            _resolver = resolver;
            foreach (SourceText d in declarations)
            {
                SyntaxTree tree = Parser.Parse(d, SourceKind.Declarations, DeclarationDiagnostics);
                _declarations.Add(tree);
            }
            _environment = GlobalEnvironment.Build(new Types.TypeTable(), new[] { LuaLibrary.Tree }, _declarations, DeclarationDiagnostics);
            _environment.Table.Freeze(); // shared read-only by every compilation
        }

        private readonly GlobalEnvironment _environment;

        /// <summary>Problems found in the declaration files given to the constructor.</summary>
        public DiagnosticBag DeclarationDiagnostics { get; } = new DiagnosticBag();

        public CompileResult Compile(SourceText source, SourceKind kind)
        {
            var diagnostics = new DiagnosticBag();
            SyntaxTree tree = Parser.Parse(source, kind, diagnostics);
            Directives directives = Directives.Read(tree, diagnostics);
            if (kind == SourceKind.Declarations && !diagnostics.HasErrors)
                GlobalEnvironment.CheckFile(_environment.Fork(), tree, diagnostics); // unknown types, conflicts...
            BindResult? binding = diagnostics.HasErrors || kind == SourceKind.Declarations ? null : Binder.Bind(tree, diagnostics);
            CheckResult? check = null;
            Strictness strictness = kind == SourceKind.Lluna ? directives.Strictness ?? Strictness.Strict : Strictness.NoCheck;
            if (binding != null && !diagnostics.HasErrors && strictness != Strictness.NoCheck)
            {
                GlobalEnvironment env = _environment.Fork();
                check = Checker.Check(tree, binding, env, strictness, directives.StrictIndex, diagnostics, new ModuleGraph(_resolver, env, source.Path, diagnostics));
            }
            byte[]? output = Emitter.Emit(tree, binding, check, diagnostics, _environment.Enums);
            directives.ApplySuppressions(source, diagnostics);
            diagnostics.SortByPosition();
            return new CompileResult(tree, directives, binding, check, diagnostics.HasErrors ? null : output, diagnostics);
        }

        /// <summary>
        /// The declaration file (<c>.d.lluna</c>) of a compiled module: its exported types and the fields of its value
        /// (plan §4.14). Null when the file was not checked or its value is not a table (reported in its diagnostics).
        /// </summary>
        public static string? WriteDeclarations(CompileResult result)
        {
            if (result.Check == null) return null;
            return DeclarationWriter.Write(result.Check, result.Diagnostics);
        }

        public static SourceKind KindOf(string path)
        {
            if (path.EndsWith(".d.lluna", StringComparison.OrdinalIgnoreCase)) return SourceKind.Declarations;
            if (path.EndsWith(".lluna", StringComparison.OrdinalIgnoreCase)) return SourceKind.Lluna;
            return SourceKind.Lua;
        }
    }
}
