using Npgsql;

namespace PgProj.Core;

/// <summary>
/// A cheap fingerprint of the catalogs a source read describes (G-413): for each, how many rows it has and the sum of their <c>xmin</c> (the transaction that wrote
/// each row). Any change committed to an object of those kinds (created, altered, or dropped) writes a row with a new, larger <c>xmin</c> or removes one, so the
/// count or the sum differs; reading the catalogs changes nothing and takes no lock on what they describe. A row frozen by <c>VACUUM</c> keeps its raw
/// <c>xmin</c> (PostgreSQL 9.4 and later), and <c>ANALYZE</c> and <c>VACUUM</c> update <c>pg_class</c> in place without a new <c>xmin</c>, so a quiet source has the same
/// fingerprint before and after. Other sessions' temporary tables, which come and go as a matter of course, are left out.
/// </summary>
/// <remarks>
/// It is conservative about what the read could not tell apart from its snapshot: any committed change to these catalogs counts, including one the snapshot would
/// have read consistently anyway (a <c>GRANT</c>, which rewrites the object's row) and one that changes no definition (<c>TRUNCATE</c>, <c>VACUUM FULL</c>, <c>CLUSTER</c> and
/// <c>REINDEX</c>, which give a table or index a new file). What it does not cover: comments, dependencies other than an extension's members, statistics, the
/// values of sequences, and cluster-wide objects (roles, tablespaces), which the read does not print with a server function that reads the catalog as it is now.
/// </remarks>
internal static class LiveReadFingerprint
{
    /// <summary>Each catalog's name, its row count, and the sum of its rows' <c>xmin</c>, as <c>name:count:sum</c>, in a fixed order.</summary>
    public static async Task<IReadOnlyList<string>> TakeAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await using var command = new NpgsqlCommand(Sql(connection.PostgreSqlVersion.Major), connection);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(reader.GetString(0) + ":" + reader.GetString(1));
        }

        return rows;
    }

    /// <summary>The catalogs whose fingerprint differs between <paramref name="before"/> and <paramref name="after"/>, by name; empty when they are the same.</summary>
    public static IReadOnlyList<string> Differences(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changed = new List<string>();
        var left = before.ToDictionary(static row => Name(row), StringComparer.Ordinal);
        var right = after.ToDictionary(static row => Name(row), StringComparer.Ordinal);
        foreach (var name in left.Keys.Union(right.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!left.TryGetValue(name, out var was) || !right.TryGetValue(name, out var now) || !string.Equals(was, now, StringComparison.Ordinal))
            {
                changed.Add(name);
            }
        }

        return changed;
    }

    private static string Name(string row) => row[..row.IndexOf(':', StringComparison.Ordinal)];

    internal static string Sql(int majorVersion)
    {
        // A relation or a namespace of another session's temporary objects is left out: they appear and disappear without the project's objects changing.
        var parts = new List<string>
        {
            Part("pg_namespace", "pg_catalog.pg_namespace", "oid not in (select oid from tmpns)"),
            Part("pg_class", "pg_catalog.pg_class", "relpersistence <> 't'"),
            Part("pg_attribute", "pg_catalog.pg_attribute", "attrelid not in (select oid from tmprel)"),
            Part("pg_attrdef", "pg_catalog.pg_attrdef", "adrelid not in (select oid from tmprel)"),
            Part("pg_constraint", "pg_catalog.pg_constraint", "conrelid not in (select oid from tmprel)"),
            Part("pg_index", "pg_catalog.pg_index", "indrelid not in (select oid from tmprel)"),
            Part("pg_inherits", "pg_catalog.pg_inherits", "inhrelid not in (select oid from tmprel)"),
            Part("pg_partitioned_table", "pg_catalog.pg_partitioned_table", "partrelid not in (select oid from tmprel)"),
            Part("pg_sequence", "pg_catalog.pg_sequence", "seqrelid not in (select oid from tmprel)"),
            Part("pg_trigger", "pg_catalog.pg_trigger", "tgrelid not in (select oid from tmprel)"),
            Part("pg_rewrite", "pg_catalog.pg_rewrite", "ev_class not in (select oid from tmprel)"),
            Part("pg_policy", "pg_catalog.pg_policy", "polrelid not in (select oid from tmprel)"),
            Part("pg_proc", "pg_catalog.pg_proc", "pronamespace not in (select oid from tmpns)"),
            Part("pg_type", "pg_catalog.pg_type", "typnamespace not in (select oid from tmpns)"),
            Part("pg_enum", "pg_catalog.pg_enum", null),
            Part("pg_range", "pg_catalog.pg_range", null),
            Part("pg_statistic_ext", "pg_catalog.pg_statistic_ext", "stxnamespace not in (select oid from tmpns)"),
            Part("pg_publication", "pg_catalog.pg_publication", null),
            Part("pg_publication_rel", "pg_catalog.pg_publication_rel", null),
            Part("pg_collation", "pg_catalog.pg_collation", null),
            Part("pg_operator", "pg_catalog.pg_operator", null),
            Part("pg_cast", "pg_catalog.pg_cast", null),
            Part("pg_aggregate", "pg_catalog.pg_aggregate", null),
            Part("pg_event_trigger", "pg_catalog.pg_event_trigger", null),
            Part("pg_default_acl", "pg_catalog.pg_default_acl", null),
            Part("pg_ts_config", "pg_catalog.pg_ts_config", null),
            Part("pg_ts_dict", "pg_catalog.pg_ts_dict", null),
            Part("pg_foreign_data_wrapper", "pg_catalog.pg_foreign_data_wrapper", null),
            Part("pg_foreign_server", "pg_catalog.pg_foreign_server", null),
            Part("pg_foreign_table", "pg_catalog.pg_foreign_table", null),
            Part("pg_extension", "pg_catalog.pg_extension", null),
            Part("pg_depend (extension members)", "pg_catalog.pg_depend", "refclassid = 'pg_catalog.pg_extension'::regclass and deptype = 'e'"),
        };
        if (majorVersion >= 15)
        {
            parts.Add(Part("pg_publication_namespace", "pg_catalog.pg_publication_namespace", null));
        }

        return
            "with tmpns as materialized (select oid from pg_catalog.pg_namespace where nspname ~ '^pg_(toast_)?temp_'),\n"
            + "tmprel as materialized (select oid from pg_catalog.pg_class where relpersistence = 't')\n"
            + string.Join("\nunion all\n", parts);
    }

    private static string Part(string name, string table, string? where)
        => $"select '{name}', count(*)::text || ':' || coalesce(sum(xmin::text::bigint), 0)::text from {table}" + (where is null ? string.Empty : " where " + where);
}
