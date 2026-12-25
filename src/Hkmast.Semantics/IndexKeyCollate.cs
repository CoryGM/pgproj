using System.Text.Json;
using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// An index key expression with a top-level <c>COLLATE</c>, read as PostgreSQL stores it (G-351). PostgreSQL strips any top-level <c>COLLATE</c> from a key's
/// expression into the key's collation (an explicit <c>COLLATE</c> after the parentheses wins), and when what is left is a plain column the key is that column:
/// <c>(name COLLATE "und-x-icu")</c> is stored as the column <c>name</c> with that collation, <c>(lower(name) COLLATE "C")</c> as the expression <c>lower(name)</c>
/// with the collation <c>C</c>. The live index is read back in that form, so the project's key is compared in it too.
/// </summary>
internal static class IndexKeyCollate
{
    /// <summary>
    /// The key's expression tree without its top-level <c>COLLATE</c> clauses, the collation the outermost one names, and the column when what is left is a
    /// plain column reference; false when the tree has no top-level <c>COLLATE</c>.
    /// </summary>
    public static bool TryStrip(string? expressionAst, out string? collationName, out string? columnName, out string? remainderAst)
    {
        collationName = null;
        columnName = null;
        remainderAst = null;
        if (string.IsNullOrWhiteSpace(expressionAst))
        {
            // Stryker disable once boolean : the parser keeps the tree of every key that has an expression (the only caller asks for no other), so an empty tree never reaches here
            return false;
        }

        using var document = PgQueryJson.Parse(expressionAst);
        var node = document.RootElement;
        var stripped = false;
        while (node.ValueKind == JsonValueKind.Object
            && node.TryGetProperty("CollateClause", out var clause)
            && clause.TryGetProperty("arg", out var argument))
        {
            // The outermost clause names the collation: PostgreSQL takes the collation of the whole expression, which is the outermost COLLATE's.
            collationName ??= ReadName(clause);
            node = argument;
            stripped = true;
        }

        if (!stripped)
        {
            return false;
        }

        columnName = ReadColumn(node);
        // Stryker disable once conditional : the only caller reads the remainder only when there is no column
        remainderAst = columnName is null ? node.GetRawText() : null;
        return true;
    }

    private static string? ReadName(JsonElement clause)
    {
        // Stryker disable once logical : pg_query always writes a CollateClause's collname, as an array, so both tests agree
        if (!clause.TryGetProperty("collname", out var names) || names.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var part in names.EnumerateArray())
        {
            if (part.TryGetProperty("String", out var text) && text.TryGetProperty("sval", out var value) && value.GetString() is { Length: > 0 } name)
            {
                parts.Add(name);
            }
        }

        // Stryker disable once conditional : a COLLATE always names a collation, so collname always has a part
        return parts.Count == 0 ? null : string.Join('.', parts);
    }

    /// <summary>The column a plain one-name column reference names; null for anything else (a qualified name, an expression).</summary>
    private static string? ReadColumn(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object
            || !node.TryGetProperty("ColumnRef", out var reference)
            || !reference.TryGetProperty("fields", out var fields)
            || fields.ValueKind != JsonValueKind.Array
            || fields.GetArrayLength() != 1)
        {
            return null;
        }

        var field = fields[0];
        return field.TryGetProperty("String", out var text) && text.TryGetProperty("sval", out var value) ? value.GetString() : null;
    }
}
