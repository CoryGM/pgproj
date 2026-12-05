namespace PgProj.Parser;

/// <summary>
/// The end of a deploy script's last statement (G-379). <c>build</c> checks each pre- or post-deploy script file on its own, and psql ends a file's last
/// statement at the end of the file, so a script whose last statement has no <c>;</c> is valid. Where pgproj puts such a script before other SQL (the next
/// operation, the next script, what follows an <c>:r</c> line), the statement is given its <c>;</c>, or it would run into what follows. Found with
/// PostgreSQL's lexer, so a <c>;</c> inside a string, a comment, or a dollar-quoted body is not taken for one.
/// </summary>
public static class ScriptStatementEnd
{
    /// <summary>
    /// <paramref name="script"/> with a <c>;</c> just after its last token when that token, comments aside, is not already a <c>;</c>; unchanged when it is,
    /// when the script has nothing but comments and white space, or when the lexer cannot read it (an unterminated string, which <c>build</c> reports). A
    /// comment after the last statement stays after it.
    /// </summary>
    public static string Terminate(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (SourceText.Scan(script) is not { } tokens)
        {
            return script;
        }

        for (var index = tokens.Count - 1; index >= 0; index--)
        {
            var (start, end) = tokens[index];
            var token = script.AsSpan(start, end - start);
            if (token.StartsWith("--", StringComparison.Ordinal) || token.StartsWith("/*", StringComparison.Ordinal))
            {
                continue;
            }

            return token is ";" ? script : script.Insert(end, ";");
        }

        return script;
    }
}
