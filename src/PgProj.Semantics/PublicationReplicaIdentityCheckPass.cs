using System.Text.Json;

namespace PgProj.Semantics;

/// <summary>
/// A row filter on a column outside the table's replica identity (G-402). When a publication publishes <c>UPDATE</c> or <c>DELETE</c>, PostgreSQL requires every
/// column its row filter uses to be part of the table's replica identity: the primary key by default, the index of <c>REPLICA IDENTITY USING INDEX</c>, or every
/// column with <c>FULL</c>. <c>CREATE PUBLICATION</c> and <c>ALTER PUBLICATION</c> do not check it (15 to 18); the table's own <c>UPDATE</c> or <c>DELETE</c> fails with
/// <c>42P10 cannot update table</c> (or <c>cannot delete from table</c>), only for the commands the publication publishes. So <c>publish</c> succeeds and the
/// application breaks later: a warning, not an error. A table with no replica identity key (no primary key, or <c>NOTHING</c>) has no column the filter may use.
/// Partitioned tables and partitions are not checked (the rule depends on <c>publish_via_partition_root</c> and on each partition's own identity).
/// </summary>
internal sealed class PublicationReplicaIdentityCheckPass
{
    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        foreach (var publication in model.Publications.Values)
        {
            var operations = Published(publication);
            if (operations.Count == 0)
            {
                continue;
            }

            foreach (var table in publication.Tables.Where(static table => !string.IsNullOrWhiteSpace(table.FilterAst)))
            {
                if (FindTable(model, table) is not { } definition || definition.PartitionStrategy is not null || definition.PartitionOfTableName is not null)
                {
                    continue;
                }

                var identity = (definition.ReplicaIdentity ?? "DEFAULT").Trim().ToUpperInvariant();
                if (identity == "FULL")
                {
                    continue;
                }

                var key = IdentityColumns(model, definition, identity);
                var used = FilterColumns(table.FilterAst!, definition);
                var outside = used.Where(column => !key.Contains(column, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                if (outside.Length == 0)
                {
                    continue;
                }

                var what = identity switch
                {
                    "NOTHING" => "the table's replica identity is NOTHING",
                    "USING INDEX" => $"the replica identity index covers only ({string.Join(", ", key)})",
                    _ => key.Count == 0 ? "the table has no primary key, so no replica identity" : $"the replica identity is the primary key ({string.Join(", ", key)})",
                };
                diagnostics.Add(SemanticDiagnostics.Warning(
                    $"The publication {publication.Name}, table {table.Key}: its row filter uses {(outside.Length == 1 ? "the column" : "the columns")} {string.Join(", ", outside)}, which {(outside.Length == 1 ? "is" : "are")} not in the replica identity ({what}). "
                    + $"The publication publishes {string.Join(" and ", operations)}, and PostgreSQL then fails the table's {string.Join(" and ", operations)} with 'cannot {(operations[0] == "update" ? "update table" : "delete from table")}'. "
                    + "publish succeeds, but the application's statements fail: use only replica identity columns in the filter, set REPLICA IDENTITY FULL or USING INDEX, or leave update and delete out of the publication's 'publish' option.",
                    publication.Location,
                    nameof(PublicationReplicaIdentityCheckPass)));
            }
        }
    }

    /// <summary>The published operations that need the replica identity: <c>update</c> and <c>delete</c>.</summary>
    private static List<string> Published(PublicationDefinition publication)
    {
        var published = publication.NormalizedOptions.TryGetValue("publish", out var value)
            ? value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : PublicationOptions.AllOperations.ToArray();
        return [.. new[] { "update", "delete" }.Where(operation => published.Contains(operation, StringComparer.Ordinal))];
    }

    private static TableDefinition? FindTable(DatabaseModel model, PublicationTableDefinition table)
    {
        if (model.TryGetTable(table.Key, out var exact) && exact is not null)
        {
            return exact;
        }

        return table.SchemaName is not null
            ? null
            : model.SearchPathFor(null)
                .Select(schema => model.TryGetTable(DatabaseModel.CreateKey(schema, table.TableName), out var onPath) ? onPath : null)
                .FirstOrDefault(static candidate => candidate is not null);
    }

    private static IReadOnlyList<string> IdentityColumns(DatabaseModel model, TableDefinition table, string identity)
    {
        var constraints = model.Constraints.Values.Where(constraint => SameTable(constraint.SchemaName, constraint.TableName, table)).ToArray();
        if (identity == "USING INDEX")
        {
            var index = model.Indexes.Values.FirstOrDefault(candidate => candidate.IsReplicaIdentity && SameTable(candidate.SchemaName, candidate.TableName, table));
            if (index is not null)
            {
                return index.KeyColumns;
            }

            var constraint = constraints.FirstOrDefault(static candidate => candidate.IsReplicaIdentity);
            return constraint is null ? [] : constraint.PrimaryKeyColumns.Count > 0 ? constraint.PrimaryKeyColumns : constraint.UniqueColumns;
        }

        if (identity == "NOTHING")
        {
            return [];
        }

        var primaryKey = constraints.FirstOrDefault(static candidate => string.Equals(candidate.ConstraintType, "PRIMARY KEY", StringComparison.OrdinalIgnoreCase));
        return primaryKey?.PrimaryKeyColumns ?? [];
    }

    private static bool SameTable(string? schemaName, string? tableName, TableDefinition table)
        => string.Equals(tableName, table.Name, StringComparison.Ordinal) && string.Equals(schemaName, table.SchemaName, StringComparison.Ordinal);

    private static IEnumerable<string> FilterColumns(string filterAst, TableDefinition table)
    {
        JsonDocument document;
        try
        {
            document = PgProj.Parser.PgQueryJson.Parse(filterAst);
        }
        catch (JsonException)
        {
            return [];
        }

        using (document)
        {
            var found = new List<string>();
            Walk(document.RootElement, table, found);
            return found;
        }
    }

    private static void Walk(JsonElement element, TableDefinition table, List<string> found)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, table, found);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("ColumnRef") && property.Value.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array
                        && fields.EnumerateArray().LastOrDefault().TryGetProperty("String", out var text) && text.TryGetProperty("sval", out var value)
                        && value.GetString() is { } name && table.Columns.Any(column => string.Equals(column.Name, name, StringComparison.Ordinal)))
                    {
                        found.Add(name);
                    }

                    Walk(property.Value, table, found);
                }

                break;
        }
    }
}
