using System.Text.Json;
using Npgsql;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Core;

/// <summary>
/// Gives partitioned tables whose key has an expression a <see cref="TableDefinition.ServerRenderedPartitionKey"/> (G-365). PostgreSQL stores a key expression's
/// tree and prints it back with its own parentheses, case, and spacing, and with the casts it gives a constant (<c>'month'::text</c>, <c>'english'::regconfig</c>),
/// so a project table's key is compared by putting it on a temporary copy of the live table (<c>LIKE</c>) and reading back <c>pg_get_partkeydef</c>, as the live
/// table's key is read. Everything happens in a transaction that is always rolled back; the copy takes only <c>ACCESS SHARE</c> on the live table.
/// </summary>
public sealed class ServerPartitionKeyRenderer
{
    /// <summary>How long each rendering waits for a lock (G-358): <c>--lock-timeout</c>, or <see cref="RenderingTransaction.DefaultLockTimeout"/>.</summary>
    public string LockTimeout { get; init; } = RenderingTransaction.DefaultLockTimeout;

    /// <summary>Where a rendering that gives up for a lock is recorded (G-358), for the run's warning; null records nothing.</summary>
    public RenderingLockWaits? LockWaits { get; init; }

    private readonly PgQueryParser _parser;

    public ServerPartitionKeyRenderer(PgQueryParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parser = parser;
    }

    /// <summary>
    /// Sets <see cref="TableDefinition.ServerRenderedPartitionKey"/> on each partitioned table of <paramref name="projectModel"/> whose key has an expression and
    /// whose live table has its rendering. A key the server rejects (it uses a column or function the database does not have yet) is left without one and
    /// compared by its canonical form.
    /// </summary>
    public async Task RenderAsync(NpgsqlConnection connection, DatabaseModel projectModel, DatabaseModel liveModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);
        ArgumentNullException.ThrowIfNull(liveModel);

        var candidates = projectModel.Tables.Values
            .Where(table => table.PartitionStrategy is not null
                && table.PartitionKeyElements.Any(static element => element.RawExpression is not null)
                && liveModel.Tables.TryGetValue(table.Key, out var liveTable)
                && liveTable.ServerRenderedPartitionKey is not null
                && IsPartitionKey(table.PartitionStrategy, KeySql(table), table.PartitionKeyElements.Count))
            .OrderBy(static table => table.Key, StringComparer.Ordinal)
            .ToArray();

        if (candidates.Length == 0)
        {
            return;
        }

        var renderings = new Dictionary<string, string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        await using (var transaction = await RenderingTransaction.BeginAsync(connection, LockTimeout, cancellationToken))
        {
            try
            {
                for (var position = 0; position < candidates.Length; position++)
                {
                    var rendering = await TryRenderAsync(connection, transaction, candidates[position], position, LockWaits, cancellationToken);
                    if (rendering is not null)
                    {
                        renderings[candidates[position].Key] = rendering;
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
            projectModel.Tables = WithRenderings(projectModel.Tables, table => renderings.GetValueOrDefault(table.Key));
        }
    }

    /// <summary>Gives each live partitioned table the key it was read with (<c>pg_get_partkeydef</c>, G-365).</summary>
    internal static void AttachLiveRenderings(DatabaseModel liveModel, IReadOnlyList<LiveTableSnapshot> snapshots)
    {
        if (!snapshots.Any(static snapshot => !string.IsNullOrWhiteSpace(snapshot.PartitionKeyDef)))
        {
            return;
        }

        var bySchemaAndName = new Dictionary<(string Schema, string Name), string>();
        foreach (var snapshot in snapshots)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.PartitionKeyDef))
            {
                bySchemaAndName.TryAdd((snapshot.SchemaName, snapshot.TableName), snapshot.PartitionKeyDef.Trim());
            }
        }

        liveModel.Tables = WithRenderings(liveModel.Tables, table => bySchemaAndName.GetValueOrDefault((table.SchemaName ?? "public", table.Name)));
    }

    /// <summary>The key's elements as SQL: each column (quoted) or expression as written, then its <c>COLLATE</c> and operator class.</summary>
    internal static string KeySql(TableDefinition table)
        => string.Join(", ", table.PartitionKeyElements.Select(element =>
            (element.RawExpression is { } expression ? element with { RawExpression = OwnTableQualifiers.StripText(expression, table.SchemaName, table.Name) } : element).ToSql(QuoteDottedName)));

    /// <summary>
    /// The key is project SQL placed inside <c>PARTITION BY strategy (...)</c> of a temporary <c>CREATE TABLE</c>, so it must be that many key elements and
    /// nothing else; PgQuery confirms that before anything is sent to the server.
    /// </summary>
    internal bool IsPartitionKey(string strategy, string keySql, int elementCount)
    {
        if (strategy is not ("RANGE" or "LIST" or "HASH"))
        {
            return false;
        }

        var tree = _parser.Parse($"CREATE TABLE hkmast_key_check (LIKE hkmast_key_table) PARTITION BY {strategy} ({keySql})");
        if (tree.HasErrors || string.IsNullOrWhiteSpace(tree.RawJsonAst))
        {
            return false;
        }

        using var document = PgQueryJson.Parse(tree.RawJsonAst);
        return document.RootElement.TryGetProperty("stmts", out var statements)
            && statements.ValueKind == JsonValueKind.Array
            && statements.GetArrayLength() == 1
            && statements[0].TryGetProperty("stmt", out var statement)
            && statement.TryGetProperty("CreateStmt", out var create)
            && create.TryGetProperty("partspec", out var partitionSpec)
            && partitionSpec.TryGetProperty("partParams", out var parameters)
            && parameters.ValueKind == JsonValueKind.Array
            && parameters.GetArrayLength() == elementCount;
    }

    private static async Task<string?> TryRenderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        TableDefinition table,
        int position,
        RenderingLockWaits? lockWaits,
        CancellationToken cancellationToken)
    {
        var liveTable = $"{SqlIdentifiers.Quote(table.SchemaName ?? "public")}.{SqlIdentifiers.Quote(table.Name)}";
        var tableCopy = $"hkmast_partition_key_{position}";
        var rendering = await RolledBackRendering.TryRenderAsync(
            connection,
            transaction,
            tableCopy,
            [$"CREATE TEMPORARY TABLE {tableCopy} (LIKE {liveTable}) PARTITION BY {table.PartitionStrategy} ({KeySql(table)});"],
            $"SELECT pg_catalog.pg_get_partkeydef('pg_temp.{tableCopy}'::regclass);",
            cancellationToken,
            lockWaits,
            $"the partition key of {liveTable}",
            liveTable,
            SchemaElementSearchPath.SchemaOf(table));
        return rendering?.Trim();
    }

    private static string QuoteDottedName(string name) => string.Join('.', Hkmast.Parser.SqlIdentifiers.SplitKey(name).Select(SqlIdentifiers.Quote));

    private static Dictionary<string, TableDefinition> WithRenderings(
        IReadOnlyDictionary<string, TableDefinition> tables,
        Func<TableDefinition, string?> renderingFor)
    {
        var result = new Dictionary<string, TableDefinition>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var (key, table) in tables)
        {
            var rendering = renderingFor(table);
            result[key] = rendering is null ? table : table with { ServerRenderedPartitionKey = rendering };
        }

        return result;
    }
}
