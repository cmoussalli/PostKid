namespace PostKid.Core.Text;

public enum JsonTokenKind { Key, String, Number, Literal, Punctuation, Variable, Comment }

/// <summary>A coloured run of text: <see cref="Start"/> and <see cref="Length"/> are UTF-16 offsets.</summary>
public readonly record struct JsonToken(int Start, int Length, JsonTokenKind Kind);

/// <summary>
/// Lenient JSON tokenizer for syntax colouring. It never throws and copes with half-typed or
/// invalid input, <c>{{variables}}</c> (inside or outside strings) and // or /* */ comments.
/// Tokens never overlap and are returned in order; text between tokens keeps the default colour.
/// </summary>
public static class JsonHighlighter
{
    /// <summary>True when the text starts like a JSON object or array (after whitespace / a variable).</summary>
    public static bool LooksLikeJson(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
                continue;
            return c is '{' or '[';
        }
        return false;
    }

    public static List<JsonToken> Tokenize(string? text)
    {
        var tokens = new List<JsonToken>();
        if (string.IsNullOrEmpty(text))
            return tokens;

        var n = text.Length;
        var i = 0;
        while (i < n)
        {
            var c = text[i];

            if (c == '{' && TryVariable(text, i, out var varEnd))
            {
                tokens.Add(new JsonToken(i, varEnd - i, JsonTokenKind.Variable));
                i = varEnd;
            }
            else if (c == '"')
            {
                i = ReadString(text, i, tokens);
            }
            else if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                var end = i + 2;
                while (end < n && text[end] is not ('\n' or '\r'))
                    end++;
                tokens.Add(new JsonToken(i, end - i, JsonTokenKind.Comment));
                i = end;
            }
            else if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var end = close < 0 ? n : close + 2;
                tokens.Add(new JsonToken(i, end - i, JsonTokenKind.Comment));
                i = end;
            }
            else if (c == '-' || char.IsAsciiDigit(c))
            {
                var end = ReadNumber(text, i);
                if (end > i + (c == '-' ? 1 : 0))
                {
                    tokens.Add(new JsonToken(i, end - i, JsonTokenKind.Number));
                    i = end;
                }
                else
                {
                    i++;
                }
            }
            else if (char.IsAsciiLetter(c))
            {
                var end = i + 1;
                while (end < n && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_'))
                    end++;
                var word = text.AsSpan(i, end - i);
                if (word is "true" or "false" or "null")
                    tokens.Add(new JsonToken(i, end - i, JsonTokenKind.Literal));
                i = end;
            }
            else if (c is '{' or '}' or '[' or ']' or ',' or ':')
            {
                tokens.Add(new JsonToken(i, 1, JsonTokenKind.Punctuation));
                i++;
            }
            else
            {
                i++;
            }
        }
        return tokens;
    }

    /// <summary>Matches <c>{{name}}</c> on a single line (same shape the variable resolver accepts).</summary>
    private static bool TryVariable(string text, int start, out int end)
    {
        end = start;
        if (start + 1 >= text.Length || text[start + 1] != '{')
            return false;
        var j = start + 2;
        var hasName = false;
        while (j < text.Length)
        {
            var ch = text[j];
            if (ch == '}')
            {
                if (hasName && j + 1 < text.Length && text[j + 1] == '}')
                {
                    end = j + 2;
                    return true;
                }
                return false;
            }
            if (ch is '{' or '"' or '\n' or '\r')
                return false;
            if (!char.IsWhiteSpace(ch))
                hasName = true;
            j++;
        }
        return false;
    }

    /// <summary>Reads a string starting at the opening quote; splits out variables; returns the index after it.</summary>
    private static int ReadString(string text, int start, List<JsonToken> tokens)
    {
        var n = text.Length;
        var j = start + 1;
        var closed = false;
        while (j < n)
        {
            var ch = text[j];
            if (ch == '\\')
            {
                j += 2;
                continue;
            }
            if (ch is '\n' or '\r')
                break; // unterminated: stop at end of line so the rest of the document still colours
            j++;
            if (ch == '"')
            {
                closed = true;
                break;
            }
        }
        var end = Math.Min(j, n);

        var kind = JsonTokenKind.String;
        if (closed)
        {
            var k = end;
            while (k < n && char.IsWhiteSpace(text[k]))
                k++;
            if (k < n && text[k] == ':')
                kind = JsonTokenKind.Key;
        }

        // Emit the string in pieces so {{variables}} inside it stand out.
        var runStart = start;
        var p = start + 1;
        while (p < end)
        {
            if (text[p] == '{' && TryVariable(text, p, out var varEnd) && varEnd <= end)
            {
                if (p > runStart)
                    tokens.Add(new JsonToken(runStart, p - runStart, kind));
                tokens.Add(new JsonToken(p, varEnd - p, JsonTokenKind.Variable));
                runStart = p = varEnd;
            }
            else
            {
                p++;
            }
        }
        if (end > runStart)
            tokens.Add(new JsonToken(runStart, end - runStart, kind));
        return end;
    }

    private static int ReadNumber(string text, int start)
    {
        var n = text.Length;
        var j = start;
        if (j < n && text[j] == '-')
            j++;
        var digitsStart = j;
        while (j < n && char.IsAsciiDigit(text[j]))
            j++;
        if (j == digitsStart)
            return start;
        if (j + 1 < n && text[j] == '.' && char.IsAsciiDigit(text[j + 1]))
        {
            j++;
            while (j < n && char.IsAsciiDigit(text[j]))
                j++;
        }
        if (j < n && text[j] is 'e' or 'E')
        {
            var k = j + 1;
            if (k < n && text[k] is '+' or '-')
                k++;
            if (k < n && char.IsAsciiDigit(text[k]))
            {
                j = k;
                while (j < n && char.IsAsciiDigit(text[j]))
                    j++;
            }
        }
        return j;
    }
}
