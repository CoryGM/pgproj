using System.Text;

namespace PgProj.Parser;

/// <summary>
/// SQL text in a form for comparison that ignores letter case only where PostgreSQL does (G-363): keywords and unquoted names are lower-cased, as PostgreSQL folds
/// them, while a string literal, a dollar-quoted body, and a quoted name keep their case and their inner white space, because there a change of case or spacing
/// changes the meaning. The tokens come from PostgreSQL's own lexer, so a quote inside a comment or a dollar-quoted body is never taken for the start of a literal.
/// </summary>
public static class SqlCaseFolding
{
    /// <summary>
    /// <paramref name="text"/> with each token outside quotes lower-cased and the white space between tokens collapsed to one space; null when PostgreSQL's lexer
    /// cannot read it (an unterminated literal, for example), so a caller can fall back to the text as written.
    /// </summary>
    public static string? Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = SourceText.Scan(text);
        if (tokens is null)
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        var previousEnd = 0;
        foreach (var (start, end) in tokens)
        {
            if (start < previousEnd || end > text.Length || end < start)
            {
                return null;
            }

            if (builder.Length > 0 && start > previousEnd)
            {
                builder.Append(' ');
            }

            builder.Append(FoldToken(text.AsSpan(start, end - start)));
            previousEnd = end;
        }

        return builder.ToString();
    }

    // A literal or a quoted name keeps its text from the first quote on; a prefix before it (E, B, X, N, U&) is a keyword's letters, folded. A dollar-quoted
    // body ($$...$$, $tag$...$tag$) is kept whole; a parameter ($1) has nothing to fold.
    private static string FoldToken(ReadOnlySpan<char> token)
    {
        if (token.Length > 0 && token[0] == '$')
        {
            return token.ToString();
        }

        var quote = token.IndexOfAny('\'', '"');
        return quote < 0
            ? token.ToString().ToLowerInvariant()
            : string.Concat(token[..quote].ToString().ToLowerInvariant(), token[quote..]);
    }
}
