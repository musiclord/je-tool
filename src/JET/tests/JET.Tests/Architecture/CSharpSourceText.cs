using System.Text;

namespace JET.Tests.Architecture;

/// <summary>把 C# 原始碼切成陳述句或字串內容，給讀原始碼文字的架構測試共用。</summary>
internal static class CSharpSourceText
{
    /// <summary>以分號與大括號切開原始碼並跳過字串、字元與註解，回傳每句的起點與去掉註解後的文字。</summary>
    internal static IEnumerable<(int Offset, string Text)> Statements(string text)
    {
        var buffer = new StringBuilder();
        var start = 0;
        var segment = 0;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '/' && Peek(text, i + 1) == '/')
            {
                buffer.Append(text, segment, i - segment);
                var newline = text.IndexOf('\n', i);
                i = newline < 0 ? text.Length : newline;
                segment = i;
                continue;
            }

            if (c == '/' && Peek(text, i + 1) == '*')
            {
                buffer.Append(text, segment, i - segment);
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                segment = i;
                continue;
            }

            if (c == '\'')
            {
                i = SkipCharLiteral(text, i);
                continue;
            }

            if (c is '$' or '@' or '"')
            {
                var end = SkipStringLiteral(text, i);
                if (end >= 0)
                {
                    i = end;
                    continue;
                }
            }

            if (c is ';' or '{' or '}')
            {
                buffer.Append(text, segment, i + 1 - segment);
                yield return (start, buffer.ToString());
                buffer.Clear();
                start = i + 1;
                segment = i + 1;
            }

            i++;
        }

        buffer.Append(text, segment, text.Length - segment);
        if (start < text.Length)
        {
            yield return (start, buffer.ToString());
        }
    }

    /// <summary>text[i] 是字串前綴（$、@）或引號時回傳字串結束後的位置，否則回傳 -1。處理一般、逐字、原始與插補字串。</summary>
    private static int SkipStringLiteral(string text, int i)
    {
        var j = i;
        while (j < text.Length && text[j] is '$' or '@')
        {
            j++;
        }

        if (j >= text.Length || text[j] != '"')
        {
            return -1;
        }

        var interpolated = text.AsSpan(i, j - i).Contains('$');
        var verbatim = text.AsSpan(i, j - i).Contains('@');
        if (text.AsSpan(j).StartsWith("\"\"\"", StringComparison.Ordinal))
        {
            var quotes = 0;
            while (j + quotes < text.Length && text[j + quotes] == '"')
            {
                quotes++;
            }

            var close = text.IndexOf(new string('"', quotes), j + quotes, StringComparison.Ordinal);
            return close < 0 ? text.Length : close + quotes;
        }

        j++;
        while (j < text.Length)
        {
            var c = text[j];
            if (verbatim)
            {
                if (c == '"')
                {
                    if (Peek(text, j + 1) == '"')
                    {
                        j += 2;
                        continue;
                    }

                    return j + 1;
                }
            }
            else
            {
                if (c == '\\')
                {
                    j += 2;
                    continue;
                }

                if (c == '"')
                {
                    return j + 1;
                }
            }

            if (interpolated && c == '{')
            {
                if (Peek(text, j + 1) == '{')
                {
                    j += 2;
                    continue;
                }

                j = SkipInterpolationHole(text, j + 1);
                continue;
            }

            j++;
        }

        return j;
    }

    private static int SkipInterpolationHole(string text, int i)
    {
        var depth = 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '$' or '@' or '"')
            {
                var end = SkipStringLiteral(text, i);
                if (end >= 0)
                {
                    i = end;
                    continue;
                }
            }

            if (c == '\'')
            {
                i = SkipCharLiteral(text, i);
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i + 1;
                }
            }

            i++;
        }

        return i;
    }

    private static int SkipCharLiteral(string text, int i)
    {
        var j = i + 1;
        while (j < text.Length)
        {
            if (text[j] == '\\')
            {
                j += 2;
                continue;
            }

            if (text[j] == '\'')
            {
                return j + 1;
            }

            if (text[j] == '\n')
            {
                return j;
            }

            j++;
        }

        return j;
    }

    private static char Peek(string text, int index) => index < text.Length ? text[index] : '\0';

    internal static int CountNewLines(string text, int endExclusive)
    {
        var count = 0;
        for (var i = 0; i < endExclusive && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 逐一回傳原始碼裡每個字串的起點與引號內的文字，跳過註解與字元。插補字串的大括號內容照原樣留在文字裡，
    /// 大括號裡的字串不另外回傳。
    /// </summary>
    internal static IEnumerable<(int Offset, string Text)> StringLiterals(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '/' && Peek(text, i + 1) == '/')
            {
                var newline = text.IndexOf('\n', i);
                i = newline < 0 ? text.Length : newline;
                continue;
            }

            if (c == '/' && Peek(text, i + 1) == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + 2;
                continue;
            }

            if (c == '\'')
            {
                i = SkipCharLiteral(text, i);
                continue;
            }

            if (c is '$' or '@' or '"')
            {
                var end = SkipStringLiteral(text, i);
                if (end >= 0)
                {
                    var literal = text[i..end];
                    var content = literal.TrimStart('$', '@').Trim('"');
                    yield return (i + literal.IndexOf(content, StringComparison.Ordinal), content);
                    i = end;
                    continue;
                }
            }

            i++;
        }
    }
}
