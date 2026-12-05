using Npgsql;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core;

/// <summary>
/// Resolves a project collation made <c>FROM</c> a collation the project does not declare (<c>FROM "C"</c>, <c>FROM "en-US-x-icu"</c>, <c>FROM pg_c_utf8</c>) through the
/// server it is compared with (G-397), as <see cref="ServerBaseTypeLikeResolver"/> does a base type's <c>LIKE</c>. <c>CREATE COLLATION ... FROM</c> copies the source's
/// provider, locale (<c>collcollate</c> and <c>collctype</c>, or the ICU or builtin locale), determinism, and rules, and a database stores those, never the <c>FROM</c>,
/// so the project's collation takes them from the server's <c>pg_collation</c> for the source and is compared by them. Only a read (<c>to_regcollation</c>, which does not
/// fail for a name the server lacks): a source the server does not have is left as written and compared by its name. A copy of a copy of a built-in collation takes the
/// built-in one's. Between two projects nothing is resolved: the copy is compared by the name it copies.
/// </summary>
public static class ServerCollationSourceResolver
{
    // The columns read the way LiveDatabaseModelLoader.ReadCollationsAsync reads a live collation: to_jsonb has only the columns the server's version has.
    private const string SourceSql =
        """
        select case c.collprovider::text when 'i' then 'icu' when 'b' then 'builtin' when 'd' then 'default' else 'libc' end,
               case when c.collprovider::text = 'i' and to_jsonb(c) ->> 'colllocale' is null and to_jsonb(c) ->> 'colliculocale' is null then null else to_jsonb(c) ->> 'collcollate' end,
               case when c.collprovider::text = 'i' and to_jsonb(c) ->> 'colllocale' is null and to_jsonb(c) ->> 'colliculocale' is null then null else to_jsonb(c) ->> 'collctype' end,
               coalesce(to_jsonb(c) ->> 'colllocale', to_jsonb(c) ->> 'colliculocale', case when c.collprovider::text = 'i' then to_jsonb(c) ->> 'collcollate' end),
               c.collisdeterministic,
               to_jsonb(c) ->> 'collicurules'
        from pg_catalog.pg_collation c
        where c.oid = pg_catalog.to_regcollation(@name)
        """;

    public static async Task ResolveAsync(NpgsqlConnection connection, DatabaseModel projectModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);

        var unresolved = projectModel.Collations.Values.Where(static collation => collation.FromName is not null && !collation.IsFromResolved).ToArray();
        if (unresolved.Length == 0)
        {
            return;
        }

        var collations = new Dictionary<string, CollationDefinition>(projectModel.Collations, SqlIdentifiers.NameComparer);
        var cache = new Dictionary<string, CollationDefinition?>(StringComparer.Ordinal);
        foreach (var collation in unresolved)
        {
            // Through the copies of the project's own collations, to the name that is not one of them.
            var terminalName = TerminalSourceName(projectModel, collation);
            if (terminalName is null)
            {
                continue;
            }

            if (!cache.TryGetValue(terminalName, out var source))
            {
                source = await ReadSourceAsync(connection, terminalName, cancellationToken);
                cache[terminalName] = source;
            }

            if (source is not null)
            {
                collations[collation.Key] = collation with
                {
                    Provider = source.Provider,
                    Locale = source.Locale,
                    LcCollate = source.LcCollate,
                    LcCtype = source.LcCtype,
                    IsDeterministic = source.IsDeterministic,
                    Rules = source.Rules,
                    IsFromResolved = true,
                };
            }
        }

        projectModel.Collations = collations;
    }

    private static string? TerminalSourceName(DatabaseModel model, CollationDefinition collation)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { collation.Key };
        var current = collation;
        while (current.FromName is { } fromName)
        {
            var source = CollationNames.FindDeclared(fromName, model, current.SchemaName);
            if (source is null)
            {
                return fromName;
            }

            if (!seen.Add(source.Key))
            {
                return null;
            }

            current = source;
        }

        return null;
    }

    private static async Task<CollationDefinition?> ReadSourceAsync(NpgsqlConnection connection, string name, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = new NpgsqlCommand(SourceSql, connection);
            command.Parameters.AddWithValue("name", string.Join('.', PgProj.Parser.SqlIdentifiers.SplitKey(name).Select(SqlIdentifiers.Quote)));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
            var provider = reader.GetString(0);

            // "default" cannot be copied (the server refuses it); the project reports that.
            return provider == "default"
                ? null
                : new CollationDefinition(string.Empty, string.Empty)
                {
                    Provider = provider,
                    LcCollate = Text(1),
                    LcCtype = Text(2),
                    Locale = Text(3),
                    IsDeterministic = reader.GetBoolean(4),
                    Rules = Text(5),
                };
        }
        catch (PostgresException)
        {
            // A name that is not a collation name (too many parts): the server will say so when the collation is created.
            return null;
        }
    }
}
