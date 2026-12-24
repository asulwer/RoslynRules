using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoslynRules.SourceGenerator;

/// <summary>
/// A tiny, dependency-free JSON reader. Source generators should not drag heavy packages into the
/// compiler host, so this parses the small rule-definition schema into dictionaries/lists/strings.
/// Supports objects, arrays, strings (with standard escapes), numbers, true/false/null.
/// </summary>
internal static class MiniJson
{
    public static object? Parse(string text)
    {
        int pos = 0;
        var value = ParseValue(text, ref pos);
        SkipWhitespace(text, ref pos);
        if (pos != text.Length)
            throw new FormatException($"Unexpected trailing content at position {pos}.");
        return value;
    }

    private static object? ParseValue(string s, ref int pos)
    {
        SkipWhitespace(s, ref pos);
        if (pos >= s.Length)
            throw new FormatException("Unexpected end of JSON.");

        char c = s[pos];
        switch (c)
        {
            case '{': return ParseObject(s, ref pos);
            case '[': return ParseArray(s, ref pos);
            case '"': return ParseString(s, ref pos);
            case 't': Expect(s, ref pos, "true"); return true;
            case 'f': Expect(s, ref pos, "false"); return false;
            case 'n': Expect(s, ref pos, "null"); return null;
            default: return ParseNumber(s, ref pos);
        }
    }

    private static Dictionary<string, object?> ParseObject(string s, ref int pos)
    {
        var result = new Dictionary<string, object?>();
        pos++; // {
        SkipWhitespace(s, ref pos);
        if (pos < s.Length && s[pos] == '}') { pos++; return result; }

        while (true)
        {
            SkipWhitespace(s, ref pos);
            var key = ParseString(s, ref pos);
            SkipWhitespace(s, ref pos);
            if (pos >= s.Length || s[pos] != ':')
                throw new FormatException($"Expected ':' at position {pos}.");
            pos++; // :
            var val = ParseValue(s, ref pos);
            result[key] = val;
            SkipWhitespace(s, ref pos);
            if (pos >= s.Length)
                throw new FormatException("Unterminated object.");
            if (s[pos] == ',') { pos++; continue; }
            if (s[pos] == '}') { pos++; break; }
            throw new FormatException($"Expected ',' or '}}' at position {pos}.");
        }
        return result;
    }

    private static List<object?> ParseArray(string s, ref int pos)
    {
        var result = new List<object?>();
        pos++; // [
        SkipWhitespace(s, ref pos);
        if (pos < s.Length && s[pos] == ']') { pos++; return result; }

        while (true)
        {
            var val = ParseValue(s, ref pos);
            result.Add(val);
            SkipWhitespace(s, ref pos);
            if (pos >= s.Length)
                throw new FormatException("Unterminated array.");
            if (s[pos] == ',') { pos++; continue; }
            if (s[pos] == ']') { pos++; break; }
            throw new FormatException($"Expected ',' or ']' at position {pos}.");
        }
        return result;
    }

    private static string ParseString(string s, ref int pos)
    {
        if (pos >= s.Length)
            throw new FormatException("Unexpected end of JSON.");
        if (s[pos] != '"')
            throw new FormatException($"Expected string at position {pos}.");
        pos++; // opening quote
        var sb = new StringBuilder();
        while (pos < s.Length)
        {
            char c = s[pos++];
            if (c == '"')
                return sb.ToString();
            if (c == '\\')
            {
                if (pos >= s.Length) break;
                char e = s[pos++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 > s.Length)
                            throw new FormatException("Invalid \\u escape.");
                        sb.Append((char)int.Parse(s.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        pos += 4;
                        break;
                    default: throw new FormatException($"Invalid escape '\\{e}'.");
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        throw new FormatException("Unterminated string.");
    }

    private static object ParseNumber(string s, ref int pos)
    {
        int start = pos;
        while (pos < s.Length && "+-0123456789.eE".IndexOf(s[pos]) >= 0)
            pos++;
        var token = s.Substring(start, pos - start);
        if (token.Length == 0)
            throw new FormatException($"Unexpected character '{s[start]}' at position {start}.");
        return double.Parse(token, CultureInfo.InvariantCulture);
    }

    private static void Expect(string s, ref int pos, string literal)
    {
        if (pos + literal.Length > s.Length || s.Substring(pos, literal.Length) != literal)
            throw new FormatException($"Expected '{literal}' at position {pos}.");
        pos += literal.Length;
    }

    private static void SkipWhitespace(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos]))
            pos++;
    }
}
