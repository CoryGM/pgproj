namespace PgProj.Deploy;

/// <summary>
/// The statements that put <c>s</c> first on the session's <c>search_path</c> for an object written inside <c>CREATE SCHEMA s ...</c> and hand the path back after it
/// (G-415, G-416): PostgreSQL creates such an object with <c>s</c> first, so the text it wrote without a schema is bound there. The transaction's script
/// (<see cref="ScriptWriter"/>) and the statements <c>publish --concurrently</c> runs after the commit (<see cref="ConcurrentPublishPlan"/>) both use them.
/// </summary>
public static class SchemaElementSession
{
    /// <summary>
    /// <c>SET search_path TO s, ...</c>: the schema of the <c>CREATE SCHEMA</c> first, then the session's own path (<c>public</c> when the script sets none), as
    /// PostgreSQL does. <paramref name="sessionSearchPath"/> is the path the script's session has: the project's <c>searchPath</c>, or a tenant's; null when none is set.
    /// </summary>
    public static string EnterStatement(string schema, IReadOnlyList<string>? sessionSearchPath)
    {
        ArgumentNullException.ThrowIfNull(schema);
        IReadOnlyList<string> path = [schema, .. (sessionSearchPath ?? [PgProj.Parser.DefaultSchema.Name]).Where(entry => !PgProj.Parser.SqlIdentifiers.NameComparer.Equals(entry, schema))];
        return $"SET search_path TO {string.Join(", ", path.Select(PgProj.Parser.SqlIdentifiers.QuoteName))};";
    }

    /// <summary>The comment that says why the path is set, then <see cref="EnterStatement"/>, as the script text writes them.</summary>
    public static string EnterScript(string schema, IReadOnlyList<string>? sessionSearchPath)
        => $"-- Written in CREATE SCHEMA {PgProj.Parser.SqlIdentifiers.QuoteName(schema)}: created with that schema first on the search path, as PostgreSQL creates it."
            + Environment.NewLine
            + EnterStatement(schema, sessionSearchPath);

    /// <summary>The statement that puts the session's path back: <c>SET search_path TO</c> its entries, or <c>RESET search_path</c> when the script sets none.</summary>
    public static string LeaveStatement(IReadOnlyList<string>? sessionSearchPath)
        => sessionSearchPath is { Count: > 0 }
            ? $"SET search_path TO {string.Join(", ", sessionSearchPath.Select(PgProj.Parser.SqlIdentifiers.QuoteName))};"
            : "RESET search_path;";
}
