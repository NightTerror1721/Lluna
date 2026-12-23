#nullable enable

namespace Lluna.Syntax
{
    /// <summary>Kinds of tokens. Lua 5.5 reserved words and symbols, plus the three Lluna symbols <c>! ? @</c>.
    /// Lluna keywords are contextual: the lexer reads them as <see cref="Name"/> (docs/Grammar.md R1, R9).</summary>
    public enum TokenKind : byte
    {
        BadToken = 0,
        EndOfFile,

        Name,
        Number,
        String,

        // Reserved words (Lua 5.5, llex.c). 'global' is not one: the stock build defines LUA_COMPAT_GLOBAL,
        // so it is a Name that the parser recognises at statement start (as lparser.c does).
        And, Break, Do, Else, ElseIf, End, False, For, Function, Goto, If, In,
        Local, Nil, Not, Or, Repeat, Return, Then, True, Until, While,

        // Symbols.
        Plus, Minus, Star, Slash, SlashSlash, Percent, Caret, Hash,
        Ampersand, Tilde, Pipe, LessLess, GreaterGreater,
        EqualEqual, TildeEqual, LessEqual, GreaterEqual, Less, Greater, Equal,
        OpenParen, CloseParen, OpenBrace, CloseBrace, OpenBracket, CloseBracket,
        ColonColon, Semicolon, Colon, Comma, Dot, DotDot, DotDotDot,

        // Lluna symbols (not Lua tokens).
        Bang, Question, At,

        // Lluna compound assignment (lexed only in Lluna files: none is a Lua token sequence that a program can use).
        PlusEqual, MinusEqual, StarEqual, SlashEqual, SlashSlashEqual, PercentEqual, CaretEqual, DotDotEqual,
        // Lluna v0.10 (lexed only in Lluna files): '??' (nil default), '=>' (short function), interpolated strings
        // (`text`, `text{ … }text{ … }text`: head, middles and tail around the embedded expressions).
        QuestionQuestion, Arrow, TemplateString, TemplateHead, TemplateMiddle, TemplateTail,
    }

    public static class TokenKinds
    {
        public static bool IsReservedWord(TokenKind kind) => kind >= TokenKind.And && kind <= TokenKind.While;

        /// <summary>Whether <paramref name="text"/> is one of Lua's reserved words.</summary>
        public static bool IsReservedWord(string text)
        {
            for (TokenKind k = TokenKind.And; k <= TokenKind.While; k++)
                if (Text(k) == text) return true;
            return false;
        }

        /// <summary>Fixed text of a word or symbol; null for names, numbers, strings and end of file.</summary>
        public static string? Text(TokenKind kind)
        {
            switch (kind)
            {
                case TokenKind.And: return "and";
                case TokenKind.Break: return "break";
                case TokenKind.Do: return "do";
                case TokenKind.Else: return "else";
                case TokenKind.ElseIf: return "elseif";
                case TokenKind.End: return "end";
                case TokenKind.False: return "false";
                case TokenKind.For: return "for";
                case TokenKind.Function: return "function";
                case TokenKind.Goto: return "goto";
                case TokenKind.If: return "if";
                case TokenKind.In: return "in";
                case TokenKind.Local: return "local";
                case TokenKind.Nil: return "nil";
                case TokenKind.Not: return "not";
                case TokenKind.Or: return "or";
                case TokenKind.Repeat: return "repeat";
                case TokenKind.Return: return "return";
                case TokenKind.Then: return "then";
                case TokenKind.True: return "true";
                case TokenKind.Until: return "until";
                case TokenKind.While: return "while";
                case TokenKind.Plus: return "+";
                case TokenKind.Minus: return "-";
                case TokenKind.Star: return "*";
                case TokenKind.Slash: return "/";
                case TokenKind.SlashSlash: return "//";
                case TokenKind.Percent: return "%";
                case TokenKind.Caret: return "^";
                case TokenKind.Hash: return "#";
                case TokenKind.Ampersand: return "&";
                case TokenKind.Tilde: return "~";
                case TokenKind.Pipe: return "|";
                case TokenKind.LessLess: return "<<";
                case TokenKind.GreaterGreater: return ">>";
                case TokenKind.EqualEqual: return "==";
                case TokenKind.TildeEqual: return "~=";
                case TokenKind.LessEqual: return "<=";
                case TokenKind.GreaterEqual: return ">=";
                case TokenKind.Less: return "<";
                case TokenKind.Greater: return ">";
                case TokenKind.Equal: return "=";
                case TokenKind.OpenParen: return "(";
                case TokenKind.CloseParen: return ")";
                case TokenKind.OpenBrace: return "{";
                case TokenKind.CloseBrace: return "}";
                case TokenKind.OpenBracket: return "[";
                case TokenKind.CloseBracket: return "]";
                case TokenKind.ColonColon: return "::";
                case TokenKind.Semicolon: return ";";
                case TokenKind.Colon: return ":";
                case TokenKind.Comma: return ",";
                case TokenKind.Dot: return ".";
                case TokenKind.DotDot: return "..";
                case TokenKind.DotDotDot: return "...";
                case TokenKind.Bang: return "!";
                case TokenKind.Question: return "?";
                case TokenKind.At: return "@";
                case TokenKind.PlusEqual: return "+=";
                case TokenKind.MinusEqual: return "-=";
                case TokenKind.StarEqual: return "*=";
                case TokenKind.SlashEqual: return "/=";
                case TokenKind.SlashSlashEqual: return "//=";
                case TokenKind.PercentEqual: return "%=";
                case TokenKind.CaretEqual: return "^=";
                case TokenKind.DotDotEqual: return "..=";
                case TokenKind.QuestionQuestion: return "??";
                case TokenKind.Arrow: return "=>";
                default: return null;
            }
        }

        /// <summary>The binary operator of a compound assignment token (<c>+=</c> → <c>+</c>); <see cref="TokenKind.BadToken"/> otherwise.</summary>
        public static TokenKind CompoundOperator(TokenKind kind)
        {
            switch (kind)
            {
                case TokenKind.PlusEqual: return TokenKind.Plus;
                case TokenKind.MinusEqual: return TokenKind.Minus;
                case TokenKind.StarEqual: return TokenKind.Star;
                case TokenKind.SlashEqual: return TokenKind.Slash;
                case TokenKind.SlashSlashEqual: return TokenKind.SlashSlash;
                case TokenKind.PercentEqual: return TokenKind.Percent;
                case TokenKind.CaretEqual: return TokenKind.Caret;
                case TokenKind.DotDotEqual: return TokenKind.DotDot;
                default: return TokenKind.BadToken;
            }
        }

        /// <summary>Name used in "expected X, found Y" messages.</summary>
        public static string Describe(TokenKind kind)
        {
            switch (kind)
            {
                case TokenKind.EndOfFile: return "<eof>";
                case TokenKind.Name: return "<name>";
                case TokenKind.Number: return "<number>";
                case TokenKind.String: return "<string>";
                case TokenKind.BadToken: return "<bad token>";
                case TokenKind.TemplateString: case TokenKind.TemplateHead: return "<interpolated string>";
                case TokenKind.TemplateMiddle: case TokenKind.TemplateTail: return "'}'";
                default: return "'" + Text(kind) + "'";
            }
        }
    }
}
