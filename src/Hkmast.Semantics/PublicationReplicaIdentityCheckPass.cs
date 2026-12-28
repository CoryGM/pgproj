using System.Text.Json;

namespace Hkmast.Semantics;

/// <summary>
/// A row filter on a column outside the table's replica identity (G-402). When a publication publishes <c>UPDATE</c> or <c>DELETE</c>, PostgreSQL requires every
/// column its row filter uses to be part of the table's replica identity: the primary key by default, the index of <c>REPLICA IDENTITY USING INDEX</c>, or every
/// column with <c>FULL</c>. <c>CREATE PUBLICATION</c> and <c>ALTER PUBLICATION</c> do not check it (15 to 18); the table's own <c>UPDATE</c> or <c>DELETE</c> fails with
/// <c>42P10 cannot update table</c> (or <c>cannot delete from table</c>), only for the commands the publication publishes. So <c>publish</c> succeeds and the
/// application breaks later: a warning, not an error. A table with no replica identity key (no primary key, or <c>NOTHING</c>) fails its <c>UPDATE</c> or <c>DELETE</c>
/// with or without a row filter (G-403), so it is warned about once, for every table the publication covers (<c>FOR TABLE</c>, <c>FOR TABLES IN SCHEMA</c>, <c>FOR ALL TABLES</c>),
/// and its filter gets no second warning. Partitioned tables and partitions are not checked (the rule depends on <c>publish_via_partition_root</c> and on each partition's own identity).
/// </summary>
internal sealed class PublicationReplicaIdentityCheckPass
{
    public void Execute(DatabaseModel model)
    {
        // Stryker disable once statement : the class is internal and its one caller, SemanticPipeline, passes the model it builds, never null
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

            var reported = new HashSet<string>(StringComparer.Ordinal);

            // A table with no replica identity key fails its UPDATE or DELETE whatever its filter (G-403): one message for it, so the filter's own warning (G-402) is left out.
            foreach (var definition in TablesInScope(model, publication))
            {
                if (IsKeyless(model, definition) && reported.Add(definition.Key))
                {
                    // Stryker disable once string : the fallback is only compared with NOTHING, which no other fallback is either
                    var why = string.Equals((definition.ReplicaIdentity ?? "DEFAULT").Trim(), "NOTHING", StringComparison.OrdinalIgnoreCase) ? "its replica identity is NOTHING" : "it has no primary key and its replica identity is the default";
                    diagnostics.Add(SemanticDiagnostics.Warning(
                        $"The publication {publication.Name}, table {definition.Key}: the table has no replica identity key ({why}), and the publication publishes {string.Join(" and ", operations)}, "
                        + $"so PostgreSQL fails the table's {string.Join(" and ", operations)} with '{(operations[0] == "update" ? $"cannot update table \"{definition.Name}\" because it does not have a replica identity and publishes updates" : $"cannot delete from table \"{definition.Name}\" because it does not have a replica identity and publishes deletes")}', whatever the publication's row filter. "
                        + "publish succeeds, but the application's statements fail: add a primary key, set REPLICA IDENTITY FULL or USING INDEX, or leave update and delete out of the publication's 'publish' option.",
                        publication.Location,
                        nameof(PublicationReplicaIdentityCheckPass)));
                }
            }

            foreach (var table in publication.Tables.Where(static table => !string.IsNullOrWhiteSpace(table.FilterAst)))
            {
                var definition = FindTable(model, table);
                if (definition is null || !IsChecked(definition) || reported.Contains(definition.Key))
                {
                    continue;
                }

                // Stryker disable once string : the fallback is only compared with FULL, USING INDEX, and NOTHING, and a value that is none of them is read as DEFAULT is (the primary key)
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

                var what = identity == "USING INDEX"
                    ? $"the replica identity index covers only ({string.Join(", ", key)})"
                    : $"the replica identity is the primary key ({string.Join(", ", key)})";
                diagnostics.Add(SemanticDiagnostics.Warning(
                    $"The publication {publication.Name}, table {table.Key}: its row filter uses {(outside.Length == 1 ? "the column" : "the columns")} {string.Join(", ", outside)}, which {(outside.Length == 1 ? "is" : "are")} not in the replica identity ({what}). "
                    + $"The publication publishes {string.Join(" and ", operations)}, and PostgreSQL then fails the table's {string.Join(" and ", operations)} with '{(operations[0] == "update" ? "cannot update table" : "cannot delete from table")}'. "
                    + "publish succeeds, but the application's statements fail: use only replica identity columns in the filter, set REPLICA IDENTITY FULL or USING INDEX, or leave update and delete out of the publication's 'publish' option.",
                    publication.Location,
                    nameof(PublicationReplicaIdentityCheckPass)));
            }
        }
    }

    /// <summary>Not a partitioned table or a partition: the rule depends on <c>publish_via_partition_root</c> and on each partition's own identity, so those are skipped.</summary>
    private static bool IsChecked(TableDefinition table) => table.PartitionStrategy is null && table.PartitionOfTableName is null;

    /// <summary>
    /// The tables the publication publishes that can be checked: those of <c>FOR TABLE</c>, every table of <c>FOR TABLES IN SCHEMA</c>, or every table of the project for
    /// <c>FOR ALL TABLES</c>. A foreign or unlogged table is not published, and a partitioned table or partition is skipped (<see cref="IsChecked"/>).
    /// </summary>
    private static IEnumerable<TableDefinition> TablesInScope(DatabaseModel model, PublicationDefinition publication)
    {
        var named = publication.Tables.Select(table => FindTable(model, table)).OfType<TableDefinition>();
        var schemas = publication.Schemas.ToHashSet(StringComparer.Ordinal);
        var scoped = model.Tables.Values.Where(table => publication.IsAllTables || (table.SchemaName is not null && schemas.Contains(table.SchemaName)));
        return named.Concat(scoped).Where(static table => IsChecked(table) && !table.IsForeign && !table.IsUnlogged).DistinctBy(static table => table.Key, StringComparer.Ordinal);
    }

    /// <summary>A table with no replica identity key: <c>NOTHING</c>, or the default with no primary key. <c>FULL</c>, an index, and a primary key all have one.</summary>
    private static bool IsKeyless(DatabaseModel model, TableDefinition table)
    {
        var identity = (table.ReplicaIdentity ?? "DEFAULT").Trim().ToUpperInvariant();
        return identity == "NOTHING" || (identity == "DEFAULT" && IdentityColumns(model, table, identity).Count == 0);
    }

    /// <summary>The published operations that need the replica identity: <c>update</c> and <c>delete</c>.</summary>
    private static List<string> Published(PublicationDefinition publication)
    {
        var published = publication.NormalizedOptions.TryGetValue("publish", out var value)
            ?
                // Stryker disable once bitwise : the normalized publish option is joined with "," alone, with no spaces and no empty entries (PublicationOptions.Normalize), so no option of Split changes it
                value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : PublicationOptions.AllOperations.ToArray();
        return [.. new[] { "update", "delete" }.Where(operation => published.Contains(operation, StringComparer.Ordinal))];
    }

    private static TableDefinition? FindTable(DatabaseModel model, PublicationTableDefinition table)
    {
        // Stryker disable once logical : TryGetTable gives a table exactly when it returns true, so either test alone decides the same
        if (model.TryGetTable(table.Key, out var exact) && exact is not null)
        {
            return exact;
        }

        // Stryker disable once conditional,equality,linq : the parser gives every publication table a schema (the default one when none is written) and the search path qualifier resolves it, so SchemaName is never null and this search is never made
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

        // Stryker disable once block : a table whose identity is NOTHING is keyless, warned about first and skipped by the filter check, so this is never reached with NOTHING (an unlogged or foreign table, which the first check leaves out, cannot be published: PostgreSQL refuses it)
        if (identity ==
            // Stryker disable once string : a table whose identity is NOTHING is keyless, warned about first and skipped by the filter check, so this is never reached with NOTHING
            "NOTHING")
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
            document = Hkmast.Parser.PgQueryJson.Parse(filterAst);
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
