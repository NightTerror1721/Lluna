#nullable enable

using System;
using Lluna.Binding;
using Lluna.Diagnostics;
using Lluna.Emit;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna
{
    /// <summary>Output of compiling one file.</summary>
    public sealed class CompileResult
    {
        public CompileResult(SyntaxTree tree, Directives directives, BindResult? binding, byte[]? output, DiagnosticBag diagnostics)
        {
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

        /// <summary>Lua 5.5 text; null for declaration files or when there are errors.</summary>
        public byte[]? Output { get; }

        public DiagnosticBag Diagnostics { get; }
    }

    /// <summary>
    /// Compiler entry point. L1: parse and erase (no type checking yet); the binder and checker plug in here in L2+.
    /// </summary>
    public sealed class LlunaCompiler
    {
        public CompileResult Compile(SourceText source, SourceKind kind)
        {
            var diagnostics = new DiagnosticBag();
            SyntaxTree tree = Parser.Parse(source, kind, diagnostics);
            Directives directives = Directives.Read(tree, diagnostics);
            BindResult? binding = diagnostics.HasErrors || kind == SourceKind.Declarations ? null : Binder.Bind(tree, diagnostics);
            byte[]? output = Emitter.Emit(tree, diagnostics);
            directives.ApplySuppressions(source, diagnostics);
            diagnostics.SortByPosition();
            return new CompileResult(tree, directives, binding, diagnostics.HasErrors ? null : output, diagnostics);
        }

        /// <summary>Kind from the file name: <c>.d.lluna</c>, <c>.lluna</c>, anything else is Lua.</summary>
        public static SourceKind KindOf(string path)
        {
            if (path.EndsWith(".d.lluna", StringComparison.OrdinalIgnoreCase)) return SourceKind.Declarations;
            if (path.EndsWith(".lluna", StringComparison.OrdinalIgnoreCase)) return SourceKind.Lluna;
            return SourceKind.Lua;
        }
    }
}
