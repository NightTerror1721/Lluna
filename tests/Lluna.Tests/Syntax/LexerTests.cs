using System.Collections.Generic;
using System.Linq;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Syntax
{
    public sealed class LexerTests
    {
        private static (List<Token> Tokens, DiagnosticBag Diags, SourceText Src, IReadOnlyList<Comment> Comments) Lex(string text)
        {
            var src = SourceText.FromString("t.lluna", text);
            var diags = new DiagnosticBag();
            var tokens = Lexer.Tokenize(src, diags, out var comments);
            return (tokens, diags, src, comments);
        }

        private static string Kinds(string text) =>
            string.Join(" ", Lex(text).Tokens.Select(t => t.Kind.ToString()));

        [Test]
        public void GlobalIsContextualAsInStockLua55()
        {
            Assert.That(Kinds("global local function type class"),
                Is.EqualTo("Name Local Function Name Name EndOfFile"));
        }

        [Test]
        public void LongestMatchSymbols()
        {
            Assert.That(Kinds("... .. . // / :: : ~= ~ == = <= << < >= >> >"),
                Is.EqualTo("DotDotDot DotDot Dot SlashSlash Slash ColonColon Colon TildeEqual Tilde EqualEqual Equal " +
                           "LessEqual LessLess Less GreaterEqual GreaterGreater Greater EndOfFile"));
        }

        [Test]
        public void LlunaSymbols()
        {
            Assert.That(Kinds("x! y? @flags"), Is.EqualTo("Name Bang Name Question At Name EndOfFile"));
        }

        [TestCase("3")]
        [TestCase("3.0")]
        [TestCase("3.1416")]
        [TestCase("314.16e-2")]
        [TestCase("0.31416E1")]
        [TestCase("34e1")]
        [TestCase("0xff")]
        [TestCase("0xBEBADA")]
        [TestCase("0x0.1E")]
        [TestCase("0xA23p-4")]
        [TestCase("0X1.921FB54442D18P+1")]
        [TestCase(".5")]
        [TestCase("5.")]
        public void ValidNumbers(string n)
        {
            var r = Lex(n);
            Assert.That(r.Diags.Count, Is.Zero);
            Assert.That(r.Tokens[0].Kind, Is.EqualTo(TokenKind.Number));
            Assert.That(r.Src.ToString(r.Tokens[0].Span), Is.EqualTo(n));
        }

        [TestCase("3..2")]
        [TestCase("1e")]
        [TestCase("0x")]
        [TestCase("12abc")]
        [TestCase("0x1p")]
        [TestCase("1.2.3")]
        public void MalformedNumbers(string n)
        {
            var r = Lex(n);
            Assert.That(r.Diags.Items.Select(d => d.Code), Has.Member(1004));
        }

        [Test]
        public void StringsAndEscapes()
        {
            var r = Lex("'a\\tb' \"q\\\"\" '\\x41\\u{7FFFFFFF}\\65\\z   \n  x' [==[ ]] ]=] ]==]");
            Assert.That(r.Diags.Count, Is.Zero);
            Assert.That(r.Tokens.Take(4).Select(t => t.Kind), Is.All.EqualTo(TokenKind.String));
            Assert.That(r.Src.ToString(r.Tokens[3].Span), Is.EqualTo("[==[ ]] ]=] ]==]"));
        }

        [TestCase("'\\q'", 1005)]
        [TestCase("'\\256'", 1005)]
        [TestCase("'\\x4'", 1005)]
        [TestCase("'\\u{80000000}'", 1005)]
        [TestCase("'abc", 1002)]
        [TestCase("'ab\nc'", 1002)]
        [TestCase("[[abc", 1003)]
        [TestCase("--[==[ abc ]]", 1003)]
        [TestCase("$", 1001)]
        [TestCase("t[=] = 1", 1003)]
        public void LexicalErrors(string text, int code)
        {
            Assert.That(Lex(text).Diags.Items.Select(d => d.Code), Has.Member(code));
        }

        [Test]
        public void CommentsAreKeptAndShebangSkipped()
        {
            var r = Lex("#!/usr/bin/lua\n--!strict\nx --[[ long\n comment ]] y --[= not long\nz");
            Assert.That(r.Diags.Count, Is.Zero);
            Assert.That(r.Comments.Select(c => c.Kind),
                Is.EqualTo(new[] { CommentKind.Shebang, CommentKind.Line, CommentKind.Long, CommentKind.Line }));
            Assert.That(r.Src.ToString(r.Comments[1].Span), Is.EqualTo("--!strict"));
            Assert.That(Kinds("x --[[ a ]] y"), Is.EqualTo("Name Name EndOfFile"));
        }

        [Test]
        public void StartsLineTracksBreaksBetweenTokens()
        {
            var t = Lex("a b\nc --[[\n]] d 'x\\\ny' e").Tokens;
            Assert.That(t.Select(x => x.StartsLine), Is.EqualTo(new[] { false, false, true, true, false, false, false }));
        }

        [Test]
        public void NonAsciiOutsideStringsIsOneError()
        {
            var r = Lex("x = é");
            Assert.That(r.Diags.Count, Is.EqualTo(1));
            Assert.That(r.Diags.Items[0].Message, Does.Contain("é"));
            Assert.That(Lex("s = 'é' -- ñ").Diags.Count, Is.Zero);
        }

        [Test]
        public void SpansCoverTheSourceExactly()
        {
            const string text = "local x <const>: integer = f::<T>(a)! --c\nreturn {[1]=2}";
            var r = Lex(text);
            Assert.That(r.Diags.Count, Is.Zero);
            int prev = 0;
            foreach (var tok in r.Tokens)
            {
                Assert.That(tok.Span.Start, Is.GreaterThanOrEqualTo(prev));
                prev = tok.Span.End;
            }
            Assert.That(r.Tokens[^1].Span.Start, Is.EqualTo(r.Src.Length));
        }
    }
}
