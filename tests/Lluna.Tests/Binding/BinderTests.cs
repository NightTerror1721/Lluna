using System.Linq;
using Lluna.Binding;
using Lluna.Diagnostics;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Binding
{
    /// <summary>Lua 5.5 compile-time errors after parsing. Every case was checked against real Lua 5.5.1 (loadfile).</summary>
    public sealed class BinderTests
    {
        private static CompileResult Compile(string text, SourceKind kind = SourceKind.Lua) =>
            new LlunaCompiler().Compile(SourceText.FromString("t.lua", text + "\n"), kind);

        private static int FirstError(string text, SourceKind kind = SourceKind.Lua) =>
            Compile(text, kind).Diagnostics.Items.Where(d => d.Severity == Severity.Error).Select(d => d.Code).FirstOrDefault();

        [TestCase("break", 1017)]
        [TestCase("while true do break end", 0)]
        [TestCase("do break end", 1017)]
        [TestCase("for i=1,2 do local function f() break end end", 1017)]
        [TestCase("goto a", 1018)]
        [TestCase("goto a ::a::", 0)]
        [TestCase("do goto a end ::a::", 0)]
        [TestCase("goto a local x ::a:: print(x)", 1026)]
        [TestCase("goto a local x ::a::", 0)]
        [TestCase("do goto a local x ::a:: end", 0)]
        [TestCase("repeat goto a local x ::a:: until x", 1026)]
        [TestCase("repeat goto a local x ::a:: ; until true", 1026)]
        [TestCase("::a:: ::a::", 1019)]
        [TestCase("::a:: do ::a:: end", 1019)]
        [TestCase("do ::a:: end ::a::", 0)]
        [TestCase("local function f() goto a end ::a::", 1018)]
        [TestCase("::a:: local function f() goto a end", 1018)]
        [TestCase("local x <close>, y <close> = nil", 1027)]
        [TestCase("local x <close> = nil", 0)]
        [TestCase("local x <const> = 1 x = 2", 1028)]
        [TestCase("local x <const> = {} x = 2", 1028)]
        [TestCase("local x <const> = 1 local function f() x = 2 end", 1028)]
        [TestCase("local x <close> = nil x = 1", 1028)]
        [TestCase("for i=1,2 do i = 3 end", 1028)]
        [TestCase("for k,v in pairs({}) do k = 1 end", 1028)]
        [TestCase("for k,v in pairs({}) do v = 1 end", 0)]
        [TestCase("local function f(...t) t = 1 end", 1028)]
        [TestCase("local function f(...t) t[1] = 1 end", 0)]
        [TestCase("global x x = 1 y = 2", 1029)]
        [TestCase("global x x = 1", 0)]
        [TestCase("global x local function f() y = 1 end", 1029)]
        [TestCase("global x global * y = 1", 0)]
        [TestCase("global * global x y = 1", 0)]
        [TestCase("global<const> * x = 1", 1028)]
        [TestCase("global<const> * local x x = 1", 0)]
        [TestCase("global<const> x x = 1", 1028)]
        [TestCase("global x <const> x = 1", 1028)]
        [TestCase("global x global<const> * x = 1", 0)]
        [TestCase("global<const> * function f() end", 1028)]
        [TestCase("global<const> * global function f() end", 0)]
        [TestCase("global y function y.z() end function w.z() end", 1029)]
        [TestCase("global y function w() end", 1029)]
        [TestCase("global x local y = z", 1029)]
        [TestCase("local x <const> = 1 function x() end", 1028)]
        [TestCase("local <const> a, b = 1, 2 a = 1", 1028)]
        [TestCase("local <const> a, b = 1 b = 1", 1028)]
        [TestCase("local a <const>, b = 1 b = 1", 0)]
        [TestCase("global x = y", 0)]
        [TestCase("global x global function f() return y end", 1029)]
        [TestCase("global function f() return f end", 0)]
        [TestCase("global x = 1, global", 0)]
        [TestCase("goto continue local x ::continue::", 0)]
        [TestCase("while true do goto continue local x ::continue:: end", 0)]
        [TestCase("while true do goto continue local x ::continue:: ; ; end", 0)]
        [TestCase("while true do goto continue local x ::continue:: ::other:: end", 0)]
        [TestCase("while true do goto continue local x ::continue:: return end", 1026)]
        [TestCase("global *", 0)]
        [TestCase("do global x end y = 1", 0)]
        [TestCase("local function f() global x end y = 1", 0)]
        [TestCase("local function f() global x; return function() y = 1 end end", 1029)]
        [TestCase("global x local function f() local y; return function() z = 1 end end", 1029)]
        public void MatchesLua(string source, int expected)
        {
            Assert.That(FirstError(source), Is.EqualTo(expected));
            Assert.That(FirstError("--!nocheck\n" + source, SourceKind.Lluna), Is.EqualTo(expected)); // binder only
        }

        [Test]
        public void ResolvesLocalsUpvaluesAndGlobals()
        {
            CompileResult r = Compile("local a = 1\nlocal function f(b) return a + b + c end\nfor i = 1, 2 do print(i) end");
            BindResult b = r.Binding!;
            var kinds = b.References.Values.Select(x => x.Symbol.Name + ":" + x.Symbol.Kind).Distinct().OrderBy(x => x).ToArray();
            Assert.That(kinds, Is.EqualTo(new[] { "a:Local", "b:Parameter", "c:FreeGlobal", "f:Local", "i:ForVariable", "print:FreeGlobal" }
                .Where(k => k != "f:Local").ToArray()));
            Assert.That(b.Functions.Count, Is.EqualTo(2));
        }

        [Test]
        public void TooManyLocals()
        {
            string many = string.Join("\n", Enumerable.Range(0, 201).Select(i => "local v" + i));
            Assert.That(FirstError(many), Is.EqualTo(9005));
            string constants = string.Join("\n", Enumerable.Range(0, 250).Select(i => "local v" + i + " <const> = " + i));
            Assert.That(FirstError(constants), Is.EqualTo(0)); // compile-time constants take no register
        }

        [Test]
        public void TypeofDoesNotReportLuaGlobalErrors()
        {
            Assert.That(FirstError("--!nonstrict\nglobal x\nlocal y: typeof z = x", SourceKind.Lluna), Is.EqualTo(0));
        }
    }
}
