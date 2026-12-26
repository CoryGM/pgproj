namespace Hkmast.Parser;

/// <summary>
/// The name PostgreSQL gives the sequence of a <c>serial</c> or an identity column (G-476): <c>ChooseRelationName(table, column, "seq")</c>, which is
/// <c>&lt;table&gt;_&lt;column&gt;_seq</c> clipped to 63 bytes (the longer name first), then <c>..._seq1</c>, <c>..._seq2</c>, and so on while a relation in the
/// schema has the name.
/// </summary>
public static class GeneratedSequenceNames
{
    /// <summary>The name before any relation is looked at: what the sequence is called when nothing in its schema has the name already.</summary>
    public static string First(string tableName, string columnName)
    {
        ArgumentNullException.ThrowIfNull(tableName);
        ArgumentNullException.ThrowIfNull(columnName);

        return DefaultConstraintNamer.MakeObjectName(tableName, columnName, "seq");
    }

    /// <summary>The names PostgreSQL tries, in order: <see cref="First"/>, then <c>..._seq1</c>, <c>..._seq2</c>, and so on, each clipped to fit.</summary>
    public static IEnumerable<string> Candidates(string tableName, string columnName)
    {
        yield return First(tableName, columnName);
        for (var pass = 1; ; pass++)
        {
            yield return DefaultConstraintNamer.MakeObjectName(tableName, columnName, "seq" + pass.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>The first of <see cref="Candidates"/> that <paramref name="isTaken"/> does not say a relation of the schema has.</summary>
    public static string Choose(string tableName, string columnName, Func<string, bool> isTaken)
    {
        ArgumentNullException.ThrowIfNull(isTaken);

        return Candidates(tableName, columnName).First(name => !isTaken(name));
    }

    /// <summary>
    /// The default PostgreSQL gives a <c>serial</c> column, <c>nextval('&lt;schema&gt;.&lt;sequence&gt;'::regclass)</c>. The sequence is schema-qualified when the
    /// schema is known so it resolves whatever the search path is: an unqualified name would fail for a table outside it (G-58). A name is quoted only when it has
    /// to be.
    /// </summary>
    public static string SerialDefault(string? schemaName, string sequenceName)
    {
        ArgumentNullException.ThrowIfNull(sequenceName);

        var reference = string.IsNullOrWhiteSpace(schemaName)
            ? QuoteIfNeeded(sequenceName)
            : $"{QuoteIfNeeded(schemaName)}.{QuoteIfNeeded(sequenceName)}";

        return $"nextval('{reference.Replace("'", "''", StringComparison.Ordinal)}'::regclass)";
    }

    /// <summary>
    /// <paramref name="serialDefault"/>, a default <see cref="SerialDefault"/> made for <paramref name="sequenceName"/>, naming <paramref name="newSequenceName"/>
    /// instead, its schema kept as it was written.
    /// </summary>
    public static string RenameInSerialDefault(string serialDefault, string sequenceName, string newSequenceName)
    {
        ArgumentNullException.ThrowIfNull(serialDefault);

        var oldTail = SerialDefault(null, sequenceName)["nextval('".Length..];
        return serialDefault.EndsWith(oldTail, StringComparison.Ordinal)
            ? serialDefault[..^oldTail.Length] + SerialDefault(null, newSequenceName)["nextval('".Length..]
            : serialDefault;
    }

    private static string QuoteIfNeeded(string identifier)
        => identifier.Length > 0
            && (identifier[0] is (>= 'a' and <= 'z') or '_')
            && identifier.All(static character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '$')
                ? identifier
                : "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
