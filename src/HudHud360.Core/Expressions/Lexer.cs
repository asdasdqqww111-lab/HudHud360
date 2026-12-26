using System.Globalization;
using System.Text;
using HudHud360.Core.Common;

namespace HudHud360.Core.Expressions;

internal enum TokenKind { Number, String, Identifier, Field, Operator, LParen, RParen, Comma, End }

internal readonly record struct Token(TokenKind Kind, string Text, int Position);

/// <summary>Tokenizer for the HudHud safe expression language.</summary>
internal static class Lexer
{
    private static readonly string[] Operators = ["==", "!=", "<>", ">=", "<=", "&&", "||", "+", "-", "*", "/", "%", "^", "=", ">", "<", "!", "&"];

    public static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            var start = i;
            if (char.IsDigit(c) || (c is '.' or '٫' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] is '.' or '٫')) i++;
                var num = NormalizeDigits(text[start..i]);
                if (!decimal.TryParse(num, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                    throw Error($"رقم غير صالح «{num}»", start);
                tokens.Add(new Token(TokenKind.Number, num, start));
                continue;
            }
            if (c is '"' or '\'')
            {
                var quote = c; i++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (i >= text.Length) throw Error("نص غير مغلق بعلامة تنصيص", start);
                    if (text[i] == quote)
                    {
                        if (i + 1 < text.Length && text[i + 1] == quote) { sb.Append(quote); i += 2; continue; }
                        i++; break;
                    }
                    sb.Append(text[i++]);
                }
                tokens.Add(new Token(TokenKind.String, sb.ToString(), start));
                continue;
            }
            if (c == '[')
            {
                var end = text.IndexOf(']', i + 1);
                if (end < 0) throw Error("مرجع حقل غير مغلق ]", start);
                var name = text[(i + 1)..end].Trim();
                if (name.Length == 0) throw Error("مرجع حقل فارغ", start);
                tokens.Add(new Token(TokenKind.Field, name, start));
                i = end + 1;
                continue;
            }
            if (char.IsLetter(c) || c is '_' or '$')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.' or '$')) i++;
                tokens.Add(new Token(TokenKind.Identifier, text[start..i], start));
                continue;
            }
            if (c == '(') { tokens.Add(new Token(TokenKind.LParen, "(", i++)); continue; }
            if (c == ')') { tokens.Add(new Token(TokenKind.RParen, ")", i++)); continue; }
            if (c is ',' or '؛' or '،') { tokens.Add(new Token(TokenKind.Comma, ",", i++)); continue; }
            var op = Operators.FirstOrDefault(o => string.CompareOrdinal(text, i, o, 0, o.Length) == 0);
            if (op is null) throw Error($"رمز غير متوقع «{c}»", i);
            tokens.Add(new Token(TokenKind.Operator, op, i));
            i += op.Length;
        }
        tokens.Add(new Token(TokenKind.End, "", text.Length));
        return tokens;
    }

    internal static HudHudException Error(string message, int pos) =>
        new(ErrorCategory.Expression, $"خطأ في المعادلة عند الموضع {pos + 1}: {message}");

    /// <summary>Converts Arabic-Indic (٠-٩) and Eastern Arabic-Indic (۰-۹) digits and the Arabic decimal separator to ASCII.</summary>
    public static string NormalizeDigits(string s)
    {
        var chars = s.ToCharArray();
        for (var k = 0; k < chars.Length; k++)
            chars[k] = chars[k] switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + chars[k] - '\u0660'),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + chars[k] - '\u06F0'),
                '٫' => '.',
                var ch => ch
            };
        return new string(chars);
    }
}
