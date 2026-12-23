#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Lluna.Syntax
{
    /// <summary>Values of literal tokens (the lexer already validated them), as Lua 5.5 reads them.</summary>
    public static class Literals
    {
        /// <summary>The value of a numeral: an integer (wrapping hex, as Lua) or a float.</summary>
        public static bool TryParseNumber(ReadOnlySpan<byte> s, out bool isInteger, out long integer, out double number)
        {
            isInteger = false;
            integer = 0;
            number = 0;
            string text = Encoding.ASCII.GetString(s.ToArray());
            bool hex = text.Length >= 2 && text[0] == '0' && (text[1] == 'x' || text[1] == 'X');
            if (hex)
            {
                string body = text.Substring(2);
                int p = body.IndexOfAny(new[] { 'p', 'P' });
                if (body.IndexOf('.') < 0 && p < 0)
                {
                    ulong v = 0;
                    foreach (char c in body) v = unchecked((v << 4) | (uint)HexDigit(c)); // wraps around (l_str2int)
                    isInteger = true;
                    integer = unchecked((long)v);
                    return true;
                }
                string mantissa = p < 0 ? body : body.Substring(0, p);
                int exponent = p < 0 ? 0 : HexExponent(body.Substring(p + 1));
                double m = 0;
                int scale = 0;
                bool dot = false;
                foreach (char c in mantissa)
                {
                    if (c == '.') { dot = true; continue; }
                    m = m * 16 + HexDigit(c);
                    if (dot) scale -= 4;
                }
                number = m == 0 ? 0 : m * Math.Pow(2, Math.Max(-4000, Math.Min(4000, (long)exponent + scale)));
                return true;
            }
            if (text.IndexOf('.') < 0 && text.IndexOf('e') < 0 && text.IndexOf('E') < 0 &&
                long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out integer))
            {
                isInteger = true;
                return true; // a decimal integer that overflows reads as a float (l_str2d)
            }
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }

        /// <summary>The binary exponent after 'p', saturated (huge exponents only mean 0 or infinity).</summary>
        private static int HexExponent(string digits)
        {
            int i = 0, sign = 1;
            if (i < digits.Length && (digits[i] == '+' || digits[i] == '-')) sign = digits[i++] == '-' ? -1 : 1;
            long e = 0;
            for (; i < digits.Length; i++) e = Math.Min(100000, e * 10 + (digits[i] - '0'));
            return (int)(sign * e);
        }

        private static int HexDigit(char c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

        /// <summary>The bytes of a string literal (short or long), escapes decoded; returned as UTF-8 text.</summary>
        private static readonly HashSet<string> Reserved = new HashSet<string>(System.StringComparer.Ordinal)
        {
            "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if", "in", "local", "nil",
            "not", "or", "repeat", "return", "then", "true", "until", "while",
        };

        /// <summary>Whether <paramref name="s"/> is a Lua name (letters, digits, '_', not a reserved word): <c>t.name</c> can reach it.</summary>
        public static bool IsName(string s)
        {
            if (s.Length == 0 || Reserved.Contains(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = c == '_' || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (i > 0 && c >= '0' && c <= '9');
                if (!ok) return false;
            }
            return true;
        }

        public static string DecodeString(ReadOnlySpan<byte> s)
        {
            var bytes = new List<byte>(s.Length);
            if (s.Length > 0 && s[0] == '[')
            {
                int level = 1;
                while (s[level] == '=') level++;
                int start = level + 1, end = s.Length - level - 1;
                if (start < end && s[start] == '\r') { start++; if (start < end && s[start] == '\n') start++; }
                else if (start < end && s[start] == '\n') { start++; if (start < end && s[start] == '\r') start++; }
                for (int i = start; i < end; i++) bytes.Add(s[i]);
                return Encoding.UTF8.GetString(bytes.ToArray());
            }
            for (int i = 1; i < s.Length - 1; i++)
            {
                byte c = s[i];
                if (c != '\\') { bytes.Add(c); continue; }
                c = s[++i];
                switch (c)
                {
                    case (byte)'a': bytes.Add(7); break;
                    case (byte)'b': bytes.Add(8); break;
                    case (byte)'f': bytes.Add(12); break;
                    case (byte)'n': bytes.Add(10); break;
                    case (byte)'r': bytes.Add(13); break;
                    case (byte)'t': bytes.Add(9); break;
                    case (byte)'v': bytes.Add(11); break;
                    case (byte)'\n': case (byte)'\r':
                        bytes.Add(10);
                        if (i + 1 < s.Length - 1 && (s[i + 1] == '\n' || s[i + 1] == '\r') && s[i + 1] != c) i++;
                        break;
                    case (byte)'x':
                        bytes.Add((byte)(HexDigit((char)s[i + 1]) * 16 + HexDigit((char)s[i + 2])));
                        i += 2;
                        break;
                    case (byte)'z':
                        while (i + 1 < s.Length - 1 && (s[i + 1] == ' ' || (s[i + 1] >= 9 && s[i + 1] <= 13))) i++;
                        break;
                    case (byte)'u':
                    {
                        uint v = 0;
                        i += 2; // 'u{'
                        while (s[i] != '}') v = (v << 4) | (uint)HexDigit((char)s[i++]);
                        Utf8Extended(v, bytes);
                        break;
                    }
                    default:
                        if (c >= '0' && c <= '9')
                        {
                            int v = 0, n = 0;
                            while (n < 3 && s[i] >= '0' && s[i] <= '9') { v = v * 10 + (s[i] - '0'); i++; n++; }
                            i--;
                            bytes.Add((byte)v);
                        }
                        else
                        {
                            bytes.Add(c); // \\ \" \'
                        }
                        break;
                }
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        /// <summary>luaO_utf8esc: up to 6 bytes (values up to 7FFFFFFF).</summary>
        private static void Utf8Extended(uint x, List<byte> into)
        {
            if (x < 0x80) { into.Add((byte)x); return; }
            var buf = new byte[8];
            int n = 1;
            uint mfb = 0x3f;
            do
            {
                buf[8 - n++] = (byte)(0x80 | (x & 0x3f));
                x >>= 6;
                mfb >>= 1;
            } while (x > mfb);
            buf[8 - n] = (byte)((~mfb << 1) | x);
            for (int i = 8 - n; i < 8; i++) into.Add(buf[i]);
        }
    }
}
