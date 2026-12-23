#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Lluna.Diagnostics;
using Lluna.Modules;
using Lluna.Text;

namespace Lluna.Cli
{
    /// <summary>
    /// <c>lluna check [--kind lua|lluna|d] files…</c>: report diagnostics.
    /// <c>lluna build [--kind …] file [-o out.lua] [--declarations]</c>: write Lua 5.5 (default: same name with .lua), and
    /// with <c>--declarations</c> the module's <c>.d.lluna</c> next to it.
    /// Both take <c>--path dir</c> (where <c>require</c> looks, repeatable), <c>--decl file.d.lluna</c> (host declarations, repeatable),
    /// <c>--checked</c> (checked mode), <c>--lint</c> (generic lints), <c>--remove a,b.c</c> (removed globals) and
    /// <c>--forbid __gc,…</c> (forbidden metamethods), <c>--expect Type</c> (a host type every file must return) and
    /// <c>--emit-with-type-errors</c> (build writes the Lua when every error is one that types erase).
    /// <c>lluna lsp</c>: the language server for editors (stdin/stdout).
    /// Exit codes: 0 ok, 1 errors in the sources, 2 bad usage or I/O error.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length == 1 && (args[0] == "--version" || args[0] == "-v"))
            {
                Console.WriteLine("lluna " + LlunaInfo.Version + " (target Lua " + LlunaInfo.TargetLuaVersionNum / 100 + "." +
                                  LlunaInfo.TargetLuaVersionNum % 100 + ")");
                return 0;
            }
            if (args.Length == 0)
                return Usage();
            if (IsLsp(args))
                return new Lsp.LspServer(Console.OpenStandardInput(), Console.OpenStandardOutput()).Run();
            string command = args[0];
            SourceKind? kind = null;
            string? output = null;
            var files = new List<string>();
            var roots = new List<string>();
            var declarationFiles = new List<string>();
            bool declarations = false;
            var options = new LlunaOptions();
            string? moduleType = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--kind" && i + 1 < args.Length)
                {
                    string k = args[++i];
                    kind = k == "lua" ? SourceKind.Lua : k == "lluna" ? SourceKind.Lluna : k == "d" ? SourceKind.Declarations : (SourceKind?)null;
                    if (kind == null) return Usage();
                }
                else if (args[i] == "-o" && i + 1 < args.Length)
                {
                    output = args[++i];
                }
                else if (args[i] == "--path" && i + 1 < args.Length)
                {
                    roots.Add(args[++i]);
                }
                else if (args[i] == "--decl" && i + 1 < args.Length)
                {
                    declarationFiles.Add(args[++i]);
                }
                else if (args[i] == "--declarations")
                {
                    declarations = true;
                }
                else if (args[i] == "--expect" && i + 1 < args.Length)
                {
                    moduleType = args[++i];
                }
                else if (args[i] == "--checked")
                {
                    options.CheckedMode = true;
                }
                else if (args[i] == "--emit-with-type-errors")
                {
                    options.EmitWithTypeErrors = true;
                }
                else if (args[i] == "--lint")
                {
                    options.GenericLints = true;
                }
                else if (args[i] == "--written-results")
                {
                    options.WrittenResults = true;
                }
                else if (args[i] == "--remove" && i + 1 < args.Length)
                {
                    foreach (string name in args[++i].Split(',')) if (name.Length > 0) options.RemovedGlobals.Add(name);
                }
                else if (args[i] == "--forbid" && i + 1 < args.Length)
                {
                    foreach (string name in args[++i].Split(',')) if (name.Length > 0) options.ForbiddenMetamethods.Add(name);
                }
                else
                {
                    files.Add(args[i]);
                }
            }
            if (files.Count == 0 || (command != "check" && command != "build") || (command == "build" && files.Count != 1) ||
                (command == "check" && (output != null || declarations)))
                return Usage();

            var hostDeclarations = new List<SourceText>();
            foreach (string d in declarationFiles)
            {
                try
                {
                    hostDeclarations.Add(new SourceText(d, File.ReadAllBytes(d)));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Console.Error.WriteLine(d + ": " + e.Message);
                    return 2;
                }
            }
            var compiler = new LlunaCompiler(hostDeclarations, roots.Count > 0 ? new DirectorySourceResolver(roots.ToArray()) : null, options);
            if (compiler.DeclarationDiagnostics.HasErrors)
            {
                // say which file: read each one alone
                foreach (SourceText d in hostDeclarations)
                    foreach (Diagnostic diag in new LlunaCompiler(new[] { d }).DeclarationDiagnostics.Items)
                        Console.Error.WriteLine(diag.Format(d));
                return 1;
            }
            bool errors = false;
            foreach (string file in files)
            {
                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Console.Error.WriteLine(file + ": " + e.Message);
                    return 2;
                }
                var source = new SourceText(file, bytes);
                CompileResult result;
                try
                {
                    result = compiler.Compile(source, kind ?? LlunaCompiler.KindOf(file), moduleType);
                }
                catch (ArgumentException e) when (moduleType != null)
                {
                    Console.Error.WriteLine("--expect: " + e.Message);
                    return 2;
                }
                foreach (Diagnostic d in result.Diagnostics.Items)
                    Console.Error.WriteLine(d.Format(source));
                errors |= result.Diagnostics.HasErrors;
                if (command == "build" && result.Output != null)
                {
                    string target = output ?? Path.ChangeExtension(file, ".lua");
                    StringComparison paths = Path.DirectorySeparatorChar == '\\' || OperatingSystem.IsMacOS()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal;
                    if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(file), paths))
                    {
                        Console.Error.WriteLine(file + ": refusing to overwrite the source; use -o.");
                        return 2;
                    }
                    try
                    {
                        File.WriteAllBytes(target, result.Output);
                        if (declarations)
                        {
                            if (result.Check == null)
                            {
                                Console.Error.WriteLine(file + ": --declarations needs a type-checked .lluna file (not --!nocheck or plain Lua).");
                                return 1;
                            }
                            string? text = LlunaCompiler.WriteDeclarations(result);
                            if (text == null)
                            {
                                foreach (Diagnostic d in result.Diagnostics.Items) if (d.Code == 3013) Console.Error.WriteLine(d.Format(source));
                                return 1;
                            }
                            string name = Path.GetFileName(file);
                            foreach (string ext in new[] { ".d.lluna", ".lluna", ".lua" })
                                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                                {
                                    name = name.Substring(0, name.Length - ext.Length); // 'n.v2.lluna' → 'n.v2.d.lluna'
                                    break;
                                }
                            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".", name + ".d.lluna"), text);
                        }
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Console.Error.WriteLine(target + ": " + e.Message);
                        return 2;
                    }
                }
            }
            return errors ? 1 : 0;
        }

        /// <summary><c>lluna lsp</c>, also with the <c>--stdio</c> a language client may add.</summary>
        public static bool IsLsp(string[] args) =>
            args.Length >= 1 && args[0] == "lsp" && (args.Length == 1 || args.Length == 2 && args[1] == "--stdio");

        private static int Usage()
        {
            Console.Error.WriteLine("usage: lluna --version | lluna lsp | lluna check [options] files... | lluna build [options] file [-o out.lua] [--declarations]\n" +
                                    "options: --kind lua|lluna|d, --path dir (require roots), --decl file.d.lluna (host declarations),\n" +
                                    "         --checked (run-time checks), --lint (LN5001-LN5003), --written-results (LN5005), --remove io,os.exit (removed globals),\n" +
                                    "         --forbid __gc,__mode (forbidden metamethods), --expect Type (what each file must return),\n" +
                                    "         --emit-with-type-errors (build: write the Lua when every error is one that types erase)");
            return 2;
        }
    }
}
