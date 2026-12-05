namespace PgProj.Parser;

/// <summary>
/// PostgreSQL's own lexer (<c>pg_query_scan</c>) for the code outside the parser that looks for words in SQL text (G-380): the live loader's adjustments of
/// a catalog definition, the check of what a pre-deploy script creates. A word found among the tokens is a real word of the statement, never one inside a
/// quoted name, a string, a comment, or a dollar-quoted body.
/// </summary>
public static class SqlLexer
{
    /// <summary>
    /// The tokens of <paramref name="sql"/>, as character ranges in it, in order; the comments are tokens too (see <see cref="IsComment"/>). Null when the
    /// lexer reports an error (an unterminated string or comment).
    /// </summary>
    public static IReadOnlyList<(int Start, int End)>? Tokens(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return SourceText.Scan(sql);
    }

    /// <summary>True when <paramref name="token"/>, the text of one token, is a comment: <c>-- ...</c> or <c>/* ... */</c>.</summary>
    public static bool IsComment(ReadOnlySpan<char> token)
        => token.StartsWith("--", StringComparison.Ordinal) || token.StartsWith("/*", StringComparison.Ordinal);

    /// <summary>True when <paramref name="token"/>, the text of one token, is the keyword <paramref name="keyword"/> (written in any case, not quoted).</summary>
    public static bool IsKeyword(ReadOnlySpan<char> token, string keyword)
        => token.Equals(keyword, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="sql"/> with each comment replaced by a space, the comments inside a dollar-quoted body (a function's or a <c>DO</c> block's) too, read
    /// with the same lexer. A body the lexer cannot read is kept as it is. Null when the lexer cannot read <paramref name="sql"/> itself.
    /// </summary>
    public static string? WithoutComments(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Tokens(sql) is not { } tokens)
        {
            return null;
        }

        var output = new System.Text.StringBuilder(sql.Length);
        var copied = 0;
        foreach (var (start, end) in tokens)
        {
            var token = sql.AsSpan(start, end - start);
            if (IsComment(token))
            {
                output.Append(sql, copied, start - copied).Append(' ');
                copied = end;
            }
            else if (DollarBody(token) is var (bodyStart, bodyLength) && bodyLength > 0)
            {
                var body = sql.Substring(start + bodyStart, bodyLength);
                output.Append(sql, copied, start + bodyStart - copied).Append(WithoutComments(body) ?? body);
                copied = start + bodyStart + bodyLength;
            }
        }

        return output.Append(sql, copied, sql.Length - copied).ToString();
    }

    /// <summary>Where the body of a dollar-quoted string token starts within it, and its length; (0, 0) for any other token.</summary>
    private static (int Start, int Length) DollarBody(ReadOnlySpan<char> token)
    {
        if (token.Length < 2 || token[0] != '$')
        {
            return (0, 0);
        }

        var tagEnd = token[1..].IndexOf('$');
        if (tagEnd < 0)
        {
            return (0, 0);
        }

        var tagLength = tagEnd + 2;
        return token.Length >= 2 * tagLength ? (tagLength, token.Length - 2 * tagLength) : (0, 0);
    }
}
