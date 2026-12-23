using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Lluna.Diagnostics;
using Lluna.Lint;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Lint
{
    /// <summary>L6: options, host rules (sandbox, lint rules, attributes), generic lints, checked mode, cache keys.</summary>
    public sealed class LintTests
    {
        private static CompileResult Compile(string source, LlunaOptions options, params string[] declarations) =>
            new LlunaCompiler(declarations.Select(d => SourceText.FromString("host.d.lluna", d)), null, options)
                .Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);

        private static string[] Codes(CompileResult r) => r.Diagnostics.Items.Select(d => d.Id).ToArray();

        [Test]
        public void GenericLintsAreOffByDefault()
        {
            const string src = "local t: integer[] = { 1 }\nfor k in pairs(t) do end\nlocal x = 1\nif x == x then end\n";
            Assert.That(Codes(Compile(src, new LlunaOptions())), Is.Empty);
            Assert.That(Codes(Compile(src, new LlunaOptions { GenericLints = true })), Is.EqualTo(new[] { "LN5001", "LN5002" }));
        }

        [Test]
        public void PairsOverMapsAndSelfComparisonOfFloatsAreFine()
        {
            const string src = "local m: { [string]: integer } = {}\nfor k in pairs(m) do end\nlocal f = 1.5\nif f ~= f then end\n" +
                               "local a, b = 1, 2\nif a == b then end\n";
            Assert.That(Codes(Compile(src, new LlunaOptions { GenericLints = true })), Is.Empty);
        }

        [Test]
        public void UnreachableCode()
        {
            const string src = @"local function f(n: integer): integer
  if n > 0 then return 1 else error('no') end
  print(n)
  return 2
end
for i = 1, 3 do
  break
  print(i)
end
for i = 1, 3 do
  if i == 2 then goto continue end
  print(i)
  ::continue::
end
do
  goto done
  ::done::
  print(1)
end
";
            CompileResult r = Compile(src, new LlunaOptions { GenericLints = true });
            Assert.That(r.Diagnostics.Items.Select(d => d.Id + "@" + r.Tree.Source.GetLinePosition(d.Span.Start).Line),
                Is.EqualTo(new[] { "LN5003@3", "LN5003@8" }));
        }

        [Test]
        public void RemovedGlobalsAndForbiddenMetamethods()
        {
            var o = new LlunaOptions();
            o.RemovedGlobals.Add("io");
            o.RemovedGlobals.Add("math.random");
            o.ForbiddenMetamethods.Add("__gc");
            const string src = @"local r = math.random(1, 2) + math.floor(1.5)
io.write('x')
local mt = { __gc = function() end }
mt.__gc = function() end
rawset(mt, '__gc', 1)
class C
  __gc()
  end
end
local io = { write = print }
io.write('ok')
";
            CompileResult r = Compile(src, o);
            Assert.That(r.Diagnostics.Items.Select(d => d.Id + "@" + r.Tree.Source.GetLinePosition(d.Span.Start).Line),
                Is.EqualTo(new[] { "LN5004@1", "LN5004@2", "LN4008@3", "LN4008@4", "LN4008@5", "LN4008@7" }));
            Assert.That(r.Output, Is.Null);
        }

        [Test]
        public void RemovedGlobalsAreCheckedInUncheckedFilesToo()
        {
            var o = new LlunaOptions();
            o.RemovedGlobals.Add("os");
            Assert.That(Codes(Compile("--!nocheck\nos.exit(1)\n", o)), Is.EqualTo(new[] { "LN5004" }));
            // plain Lua files pass through as they are (P1)
            CompileResult lua = new LlunaCompiler(Array.Empty<SourceText>(), null, o).Compile(SourceText.FromString("t.lua", "os.exit(1)\n"), SourceKind.Lua);
            Assert.That(Codes(lua), Is.Empty);
        }

        private sealed class NoPrintRule : ILintRule
        {
            public void Check(LintContext context) => new Walker(context).Walk(context.Tree.Root);

            private sealed class Walker : SyntaxWalker
            {
                private readonly LintContext _c;

                public Walker(LintContext c) => _c = c;

                protected override bool Enter(Node node)
                {
                    if (node is CallExpr call && _c.GlobalPath(call.Callee) == "print")
                        _c.Report("POP", 1, Severity.Warning, call.Span,
                            "print of '" + _c.Show(_c.TypeOf(call.Arguments[0])) + "': use log.");
                    return true;
                }
            }
        }

        [Test]
        public void HostRulesReportWithTheirPrefixAndCanBeSuppressed()
        {
            var o = new LlunaOptions();
            o.LintRules.Add(new NoPrintRule());
            CompileResult r = Compile("local n = 1\nprint(n)\n--@lluna-ignore POP0001\nprint('a')\n", o);
            Assert.That(r.Diagnostics.Items.Select(d => d.Id + " " + d.Message), Is.EqualTo(new[] { "POP0001 print of 'integer': use log." }));
            Assert.That(r.Diagnostics[0].Format(r.Tree.Source), Does.Contain("warning POP0001"));
            Assert.That(r.Output, Is.Not.Null);
        }

        [Test]
        public void LintContextRejectsTheLlunaPrefix()
        {
            Assert.Throws<ArgumentException>(() => new Diagnostic("ln", 1, Severity.Error, default, "x"));
            var o = new LlunaOptions();
            o.LintRules.Add(new BadRule());
            Assert.Throws<ArgumentException>(() => Compile("print(1)\n", o));
        }

        private sealed class BadRule : ILintRule
        {
            public void Check(LintContext context) => context.Report("LN", 5001, Severity.Warning, default, "no");
        }

        private sealed class HookHandler : IAttributeHandler
        {
            public string Name => "hook";

            public void Check(AttributeContext c)
            {
                if (c.Arguments.Count != 1 || !c.Lint.TryString(c.Arguments[0], out string hook))
                {
                    c.Lint.Report("POP", 2, Severity.Error, c.Attribute.Span, "@hook needs the hook name.");
                    return;
                }
                if (hook != "OnTick")
                    c.Lint.Report("POP", 3, Severity.Error, c.Arguments[0].Span, "Unknown hook '" + hook + "'.");
                else
                    Seen.Add(c.TargetName + " " + c.Lint.Show(c.TargetType));
            }

            public readonly List<string> Seen = new List<string>();
        }

        [Test]
        public void AttributesOnFunctions()
        {
            var hook = new HookHandler();
            var o = new LlunaOptions();
            o.Attributes.Add(hook);
            const string src = @"local M = {}
@hook('OnTick')
function M.tick(dt: integer) end
@hook('OnTik') @deprecated
local function g() end
@hook
global function h() end
@budget(100)
local function k() end
@flags
local function e() end
return M
";
            CompileResult r = Compile(src, o);
            Assert.That(r.Diagnostics.Items.Select(d => d.Id + "@" + r.Tree.Source.GetLinePosition(d.Span.Start).Line),
                Is.EqualTo(new[] { "POP0003@4", "POP0002@6", "LN3015@8", "LN3016@10" }));
            Assert.That(hook.Seen, Is.EqualTo(new[] { "M.tick fun(dt: integer): void" }));
            r = Compile("@hook('OnTick')\nlocal function f() end\nreturn f\n", o);
            Assert.That(Codes(r), Is.Empty);
            string lua = Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.StartWith("               \nlocal function f() end"));
        }

        [Test]
        public void AttributeBeforeSomethingElseIsASyntaxError()
        {
            Assert.That(Codes(Compile("@hook('x')\nlocal x = 1\n", new LlunaOptions())), Is.EqualTo(new[] { "LN1010" }));
        }

        [Test]
        public void CheckedModeKeepsLinesAndSkipsWhatCannotBeTested()
        {
            const string src = "class C\nend\nlocal function f<T>(a: T, b: C, c: any, d: integer)\nend\nlocal function g(x: any, ...: integer)\nend\nreturn f, g\n";
            CompileResult r = Compile(src, new LlunaOptions { CheckedMode = true });
            Assert.That(Codes(r), Is.Empty);
            string lua = Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua.Split('\n').Length, Is.EqualTo(src.Split('\n').Length));
            Assert.That(lua, Does.Contain("__lluna_arg(d, \"i\", 4, \"f\", \"integer\")"));
            Assert.That(lua, Does.Not.Contain("__lluna_arg(a").And.Not.Contain("__lluna_arg(b").And.Not.Contain("__lluna_arg(c")
                .And.Not.Contain("__lluna_arg(x"));
            // without checked mode nothing is added
            Assert.That(Encoding.UTF8.GetString(Compile(src, new LlunaOptions()).Output!), Does.Not.Contain("__lluna_arg"));
        }

        private sealed class MemoryResolver : ISourceResolver
        {
            public readonly Dictionary<string, string> Files = new Dictionary<string, string>();

            public bool TryResolve(string requirePath, string fromPath, out SourceText source, out SourceKind kind)
            {
                string path = requirePath + ".lluna";
                if (Files.TryGetValue(path, out string? text))
                {
                    source = SourceText.FromString(path, text);
                    kind = SourceKind.Lluna;
                    return true;
                }
                source = null!;
                kind = SourceKind.Lua;
                return false;
            }
        }

        [Test]
        public void CacheKeysFollowTheSourceTheOptionsAndTheModules()
        {
            var files = new MemoryResolver();
            files.Files["b.lluna"] = "local c = require('c')\nreturn { n = c.n }\n";
            files.Files["c.lluna"] = "return { n = 1 }\n";
            const string src = "local b = require('b')\nreturn b.n\n";
            var compiler = new LlunaCompiler(Array.Empty<SourceText>(), files);
            CompileResult r = compiler.Compile(SourceText.FromString("a.lluna", src), SourceKind.Lluna);
            Assert.That(Codes(r), Is.Empty);
            Assert.That(r.Dependencies.Select(d => d.Path), Is.EqualTo(new[] { "b.lluna", "c.lluna" }));
            Assert.That(compiler.Fingerprint, Does.StartWith(LlunaInfo.Version + "-"));
            string key = r.CacheKey;
            Assert.That(compiler.Compile(SourceText.FromString("a.lluna", src), SourceKind.Lluna).CacheKey, Is.EqualTo(key));
            Assert.That(LlunaCompiler.CacheKey(compiler.Fingerprint, SourceText.FromString("a.lluna", src), SourceKind.Lluna, r.Dependencies),
                Is.EqualTo(key));
            // a module two steps away changes the key
            files.Files["c.lluna"] = "return { n = 2 }\n";
            Assert.That(compiler.Compile(SourceText.FromString("a.lluna", src), SourceKind.Lluna).CacheKey, Is.Not.EqualTo(key));
            files.Files["c.lluna"] = "return { n = 1 }\n";
            // so do the source, the options and the host declarations
            Assert.That(compiler.Compile(SourceText.FromString("a.lluna", src + "\n"), SourceKind.Lluna).CacheKey, Is.Not.EqualTo(key));
            var checkedCompiler = new LlunaCompiler(Array.Empty<SourceText>(), files, new LlunaOptions { CheckedMode = true });
            Assert.That(checkedCompiler.Fingerprint, Is.Not.EqualTo(compiler.Fingerprint));
            var withHost = new LlunaCompiler(new[] { SourceText.FromString("h.d.lluna", "declare global g: integer\n") }, files);
            Assert.That(withHost.Fingerprint, Is.Not.EqualTo(compiler.Fingerprint));
            Assert.That(new LlunaCompiler(Array.Empty<SourceText>(), files, new LlunaOptions { HostKey = "pop 0.2" }).Fingerprint,
                Is.Not.EqualTo(compiler.Fingerprint));
        }

        [Test]
        public void OptionsAreReadOnceByTheCompiler()
        {
            var o = new LlunaOptions();
            var compiler = new LlunaCompiler(Array.Empty<SourceText>(), null, o);
            o.RemovedGlobals.Add("print");
            CompileResult r = compiler.Compile(SourceText.FromString("t.lluna", "print(1)\n"), SourceKind.Lluna);
            Assert.That(Codes(r), Is.Empty);
        }

        private const string Hooks = "declare type LevelScript = { OnTick?: fun(tick: integer), OnStart?: fun() }\n";

        [Test]
        public void ScriptsAreCheckedAgainstTheTypeTheHostExpects()
        {
            var compiler = new LlunaCompiler(new[] { SourceText.FromString("pop.d.lluna", Hooks) });
            Assert.That(compiler.DeclarationDiagnostics.Items, Is.Empty);
            CompileResult Script(string src) => compiler.Compile(SourceText.FromString("level.lluna", src), SourceKind.Lluna, "LevelScript");
            Assert.That(Codes(Script("return { OnTick = function(t) print(t + 1) end }\n")), Is.Empty);
            Assert.That(Codes(Script("return { OnTik = function() end }\n")), Is.EqualTo(new[] { "LN2007" }));
            Assert.That(Codes(Script("local s = { OnStart = function() end }\nreturn s\n")), Is.Empty);
            Assert.That(Codes(Script("return { OnTick = function(t: string) end }\n")), Is.Not.Empty);
            Assert.That(Codes(Script("print(1)\n")), Is.EqualTo(new[] { "LN2017" }));
            Assert.That(Codes(Script("local f = function() return 1 end\nreturn {}\n")), Is.Empty); // nested returns are not the file's
            Assert.That(Script("return {}\n").CacheKey, Is.Not.EqualTo(compiler.Compile(SourceText.FromString("level.lluna", "return {}\n"), SourceKind.Lluna).CacheKey));
            Assert.Throws<ArgumentException>(() => compiler.Compile(SourceText.FromString("x.lluna", "return 1\n"), SourceKind.Lluna, "Nope"));
        }

        [Test]
        public void SandboxRulesSeeAliasesFunctionStatementsAndStaticFieldsAndCannotBeSuppressed()
        {
            var o = new LlunaOptions();
            o.RemovedGlobals.Add("io");
            o.RemovedGlobals.Add("math.random");
            o.ForbiddenMetamethods.Add("__gc");
            o.ForbiddenMetamethods.Add("__mode");
            const string src = @"local a = _G.io
local b = _ENV['io']
local c = math['random']
local d = require('io')
local mt = {}
function mt.__gc() end
function mt:__mode() end
class C
  static __mode: string = 'k'
end
--@lluna-ignore LN5004
io.write('x')
";
            CompileResult r = Compile(src, o);
            Assert.That(r.Diagnostics.Items.Select(d => d.Id + "@" + r.Tree.Source.GetLinePosition(d.Span.Start).Line),
                Is.EqualTo(new[] { "LN5004@1", "LN5004@2", "LN5004@3", "LN5004@4", "LN4008@6", "LN4008@7", "LN4008@9", "LN0003@11", "LN5004@12" }));
        }

        [Test]
        public void MisspeltHooksInTablesBuiltStepByStep()
        {
            var compiler = new LlunaCompiler(new[] { SourceText.FromString("pop.d.lluna", Hooks) });
            CompileResult Script(string src) => compiler.Compile(SourceText.FromString("level.lluna", src), SourceKind.Lluna, "LevelScript");
            Assert.That(Codes(Script("local M = {}\nfunction M.OnTik() end\nreturn M\n")), Is.EqualTo(new[] { "LN2007" }));
            Assert.That(Codes(Script("local M = {}\nfunction M.OnTick(t: integer) end\nreturn M\n")), Is.Empty);
            Assert.That(Codes(Script("class S\n  OnTik()\n  end\nend\nreturn S.new()\n")), Is.EqualTo(new[] { "LN2007" }));
        }

        [Test]
        public void CacheKeysFollowHowRequiresResolve()
        {
            var files = new MemoryResolver();
            files.Files["b.lluna"] = "return { n = 1 }\n";
            const string src = "local b = require('b')\nlocal c = require('c')\nreturn b.n\n";
            var compiler = new LlunaCompiler(Array.Empty<SourceText>(), files);
            var source = SourceText.FromString("a.lluna", src);
            CompileResult r = compiler.Compile(source, SourceKind.Lluna);
            Assert.That(r.Dependencies.Select(d => d.Request + ":" + d.Found), Is.EqualTo(new[] { "b:True", "c:False" }));
            Assert.That(compiler.CurrentCacheKey(source, SourceKind.Lluna, r.Dependencies), Is.EqualTo(r.CacheKey));
            files.Files["c.lluna"] = "return {}\n"; // a module that was missing appears
            Assert.That(compiler.CurrentCacheKey(source, SourceKind.Lluna, r.Dependencies), Is.Not.EqualTo(r.CacheKey));
            files.Files.Remove("c.lluna");
            files.Files["b.lluna"] = "return { n = 2 }\n";
            Assert.That(compiler.CurrentCacheKey(source, SourceKind.Lluna, r.Dependencies), Is.Not.EqualTo(r.CacheKey));
        }

        [Test]
        public void CheckedModeLetsNilThroughInNonstrictFilesAndHostObjectsThroughRecords()
        {
            const string src = "--!nonstrict\nlocal function f(x: integer, r: { hp: integer }, t: integer[])\nend\nreturn f\n";
            string lua = Encoding.UTF8.GetString(Compile(src, new LlunaOptions { CheckedMode = true }).Output!);
            Assert.That(lua, Does.Contain("__lluna_arg(x, \"in\"").And.Contain("__lluna_arg(r, \"tun\"").And.Contain("__lluna_arg(t, \"tn\""));
        }
    }
}
