using System.Text.Json;
using Npgsql;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core;

/// <summary>
/// Gives a publication's tables a <see cref="PublicationTableDefinition.ServerRenderedFilter"/> (G-366). PostgreSQL stores a row filter as a tree and prints it back
/// its own way: a constant typed by the column it meets (<c>'Y'::bpchar</c>, <c>'on'::app.st</c>, <c>'2024-01-01'::date</c>), <c>SIMILAR TO</c> as
/// <c>~ similar_to_escape(...)</c>, <c>IN</c> as <c>= ANY (ARRAY[...])</c>. So a project table's filter is put on a scratch copy of the live table (<c>LIKE</c>) in a scratch
/// publication, and both it and the live table's filter are read back with <c>pg_get_expr</c>. A publication cannot hold a temporary table, so the copy is an
/// ordinary table in the live table's schema, made in a transaction that is always rolled back: no other session sees it, and it takes only
/// <c>ACCESS SHARE</c> on the live table. A role without the right to create a table there, or a publication, gets no rendering, and the filter is compared by its
/// canonical form.
/// </summary>
public sealed class ServerPublicationFilterRenderer
{
    /// <summary>How long each rendering waits for a lock (G-358): <c>--lock-timeout</c>, or <see cref="RenderingTransaction.DefaultLockTimeout"/>.</summary>
    public string LockTimeout { get; init; } = RenderingTransaction.DefaultLockTimeout;

    /// <summary>Where a rendering that gives up for a lock is recorded (G-358), for the run's warning; null records nothing.</summary>
    public RenderingLockWaits? LockWaits { get; init; }

    private readonly PgQueryParser _parser;

    public ServerPublicationFilterRenderer(PgQueryParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parser = parser;
    }

    /// <summary>
    /// Sets the rendering on each table of a publication of <paramref name="projectModel"/> with a row filter whose publication in <paramref name="liveModel"/> has
    /// the same table with a filter too, and on that live table, when the server renders both.
    /// </summary>
    public async Task RenderAsync(NpgsqlConnection connection, DatabaseModel projectModel, DatabaseModel liveModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);
        ArgumentNullException.ThrowIfNull(liveModel);

        var candidates = projectModel.Publications.Values
            .Where(publication => liveModel.Publications.ContainsKey(publication.Key))
            .SelectMany(publication => publication.Tables
                .Where(table => !string.IsNullOrWhiteSpace(table.RawFilter)
                    && liveModel.Publications[publication.Key].Tables.Any(live => SqlIdentifiers.NameComparer.Equals(live.Key, table.Key) && !string.IsNullOrWhiteSpace(live.RawFilter))
                    && IsRowFilter(table.RawFilter!))
                .Select(table => (Publication: publication, Table: table)))
            .OrderBy(static candidate => candidate.Publication.Key, StringComparer.Ordinal)
            .ThenBy(static candidate => candidate.Table.Key, StringComparer.Ordinal)
            .ToArray();

        if (candidates.Length == 0)
        {
            return;
        }

        var renderings = new Dictionary<string, (string Live, string Project)>(PgProj.Parser.SqlIdentifiers.NameComparer);
        await using (var transaction = await RenderingTransaction.BeginAsync(connection, LockTimeout, cancellationToken))
        {
            try
            {
                for (var position = 0; position < candidates.Length; position++)
                {
                    var (publication, table) = candidates[position];
                    if (await TryRenderLiveAsync(connection, transaction, publication, table, position, LockWaits, cancellationToken) is { } live
                        && await TryRenderProjectAsync(connection, transaction, publication, table, position, LockWaits, cancellationToken) is { } project)
                    {
                        renderings[RenderingKey(publication.Key, table.Key)] = (live, project);
                    }
                }
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }

        if (renderings.Count > 0)
        {
            projectModel.Publications = WithRenderings(projectModel.Publications, renderings, static pair => pair.Project);
            liveModel.Publications = WithRenderings(liveModel.Publications, renderings, static pair => pair.Live);
        }
    }

    /// <summary>
    /// The filter is project SQL placed inside <c>WHERE (...)</c> of a scratch <c>CREATE PUBLICATION</c>, so it must be one table's row filter and nothing else;
    /// PgQuery confirms that before anything is sent to the server.
    /// </summary>
    internal bool IsRowFilter(string filter)
    {
        var tree = _parser.Parse($"CREATE PUBLICATION pgproj_publication FOR TABLE pgproj_publication_table WHERE ({filter})");
        if (tree.HasErrors || string.IsNullOrWhiteSpace(tree.RawJsonAst))
        {
            return false;
        }

        using var document = PgQueryJson.Parse(tree.RawJsonAst);
        return document.RootElement.TryGetProperty("stmts", out var statements)
            && statements.ValueKind == JsonValueKind.Array
            && statements.GetArrayLength() == 1
            && statements[0].TryGetProperty("stmt", out var statement)
            && statement.TryGetProperty("CreatePublicationStmt", out var create)
            && create.TryGetProperty("pubobjects", out var objects)
            && objects.ValueKind == JsonValueKind.Array
            && objects.GetArrayLength() == 1;
    }

    private static Task<string?> TryRenderLiveAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        PublicationDefinition publication,
        PublicationTableDefinition table,
        int position,
        RenderingLockWaits? lockWaits,
        CancellationToken cancellationToken)
    {
        var liveTable = LiveTable(table);
        return RenderAsync(
            connection,
            transaction,
            $"pgproj_publication_live_{position}",
            [],
            FilterQuery(publication.Name, liveTable),
            lockWaits,
            Subject(publication, liveTable),
            liveTable,
            cancellationToken);
    }

    private static Task<string?> TryRenderProjectAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        PublicationDefinition publication,
        PublicationTableDefinition table,
        int position,
        RenderingLockWaits? lockWaits,
        CancellationToken cancellationToken)
    {
        var liveTable = LiveTable(table);
        var scratch = $"pgproj_publication_{position}";
        var tableCopy = $"{SqlIdentifiers.Quote(table.SchemaName ?? "public")}.{scratch}";
        return RenderAsync(
            connection,
            transaction,
            scratch,
            [
                $"CREATE TABLE {tableCopy} (LIKE {liveTable});",
                $"CREATE PUBLICATION {scratch} FOR TABLE {tableCopy} WHERE ({OwnTableQualifiers.StripText(table.RawFilter!, table.SchemaName, table.TableName)});",
            ],
            FilterQuery(scratch, tableCopy),
            lockWaits,
            Subject(publication, liveTable),
            liveTable,
            cancellationToken);
    }

    private static async Task<string?> RenderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string savepoint,
        IReadOnlyList<string> setup,
        string query,
        RenderingLockWaits? lockWaits,
        string subject,
        string liveTable,
        CancellationToken cancellationToken)
        => (await RolledBackRendering.TryRenderAsync(connection, transaction, savepoint, setup, query, cancellationToken, lockWaits, subject, liveTable))?.Trim();

    private static string FilterQuery(string publication, string table)
        => $"SELECT pg_catalog.pg_get_expr(rel.prqual, rel.prrelid) FROM pg_catalog.pg_publication_rel rel JOIN pg_catalog.pg_publication pub ON pub.oid = rel.prpubid "
            + $"WHERE pub.pubname = {Literal(publication)} AND rel.prrelid = {Literal(table)}::regclass;";

    private static string LiveTable(PublicationTableDefinition table)
        => $"{SqlIdentifiers.Quote(table.SchemaName ?? "public")}.{SqlIdentifiers.Quote(table.TableName)}";

    private static string Subject(PublicationDefinition publication, string liveTable)
        => $"the row filter of {liveTable} in publication {SqlIdentifiers.Quote(publication.Name)}";

    private static string Literal(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string RenderingKey(string publication, string table) => publication + "\u0001" + table;

    private static Dictionary<string, PublicationDefinition> WithRenderings(
        IReadOnlyDictionary<string, PublicationDefinition> publications,
        Dictionary<string, (string Live, string Project)> renderings,
        Func<(string Live, string Project), string> side)
    {
        var result = new Dictionary<string, PublicationDefinition>(PgProj.Parser.SqlIdentifiers.NameComparer);
        foreach (var (key, publication) in publications)
        {
            result[key] = publication.Tables.Any(table => renderings.ContainsKey(RenderingKey(key, table.Key)))
                ? publication with
                {
                    Tables = [.. publication.Tables.Select(table => renderings.TryGetValue(RenderingKey(key, table.Key), out var pair) ? table with { ServerRenderedFilter = side(pair) } : table)],
                }
                : publication;
        }

        return result;
    }
}
