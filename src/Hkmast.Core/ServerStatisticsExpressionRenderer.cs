using System.Text.Json;
using Npgsql;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Core;

/// <summary>
/// Gives extended statistics objects with expressions a <see cref="StatisticsDefinition.ServerRenderedExpressions"/> (G-366). PostgreSQL stores each expression as a
/// tree and prints it back its own way (<c>'-1.5'::numeric</c>, <c>lower((code)::text)</c> on a <c>char</c> column), so a project object is created over a temporary copy
/// of the live table (<c>LIKE</c>) and read back with <c>pg_get_statisticsobjdef_expressions</c>, as the live object is. Everything happens in a transaction that is
/// always rolled back; the copy takes only <c>ACCESS SHARE</c> on the live table.
/// </summary>
public sealed class ServerStatisticsExpressionRenderer
{
    /// <summary>How long each rendering waits for a lock (G-358): <c>--lock-timeout</c>, or <see cref="RenderingTransaction.DefaultLockTimeout"/>.</summary>
    public string LockTimeout { get; init; } = RenderingTransaction.DefaultLockTimeout;

    /// <summary>Where a rendering that gives up for a lock is recorded (G-358), for the run's warning; null records nothing.</summary>
    public RenderingLockWaits? LockWaits { get; init; }

    private readonly PgQueryParser _parser;

    public ServerStatisticsExpressionRenderer(PgQueryParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parser = parser;
    }

    /// <summary>
    /// Sets the rendering on each statistics object of <paramref name="projectModel"/> with an expression whose object in <paramref name="liveModel"/> has one too, and on
    /// that live object, when the server renders both. An object the server rejects (an expression on a column the live table does not have yet) is left without
    /// one and compared by its canonical form.
    /// </summary>
    public async Task RenderAsync(NpgsqlConnection connection, DatabaseModel projectModel, DatabaseModel liveModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);
        ArgumentNullException.ThrowIfNull(liveModel);

        var candidates = projectModel.Statistics.Values
            .Where(statistics => !string.IsNullOrWhiteSpace(statistics.TableName)
                && statistics.Elements.Any(static element => element.Name is null)
                && liveModel.Statistics.TryGetValue(statistics.Key, out var live)
                && live.Elements.Any(static element => element.Name is null)
                && IsStatisticsElementList(ElementsSql(statistics)))
            .OrderBy(static statistics => statistics.Key, StringComparer.Ordinal)
            .ToArray();

        if (candidates.Length == 0)
        {
            return;
        }

        var projectRenderings = new Dictionary<string, IReadOnlyList<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var liveRenderings = new Dictionary<string, IReadOnlyList<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        await using (var transaction = await RenderingTransaction.BeginAsync(connection, LockTimeout, cancellationToken))
        {
            try
            {
                for (var position = 0; position < candidates.Length; position++)
                {
                    var statistics = candidates[position];
                    if (await TryRenderAsync(connection, transaction, liveModel.Statistics[statistics.Key], position, project: false, LockWaits, cancellationToken) is { } live
                        && await TryRenderAsync(connection, transaction, statistics, position, project: true, LockWaits, cancellationToken) is { } project)
                    {
                        liveRenderings[statistics.Key] = live;
                        projectRenderings[statistics.Key] = project;
                    }
                }
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }

        if (projectRenderings.Count > 0)
        {
            projectModel.Statistics = WithRenderings(projectModel.Statistics, projectRenderings);
            liveModel.Statistics = WithRenderings(liveModel.Statistics, liveRenderings);
        }
    }

    /// <summary>The object's columns (quoted) and expressions (in parentheses, as written), as <c>CREATE STATISTICS ... ON</c> lists them.</summary>
    internal static string ElementsSql(StatisticsDefinition statistics)
        => string.Join(", ", statistics.Elements.Select(element => element.Name is not null ? SqlIdentifiers.Quote(element.Name) : $"({OwnTableQualifiers.StripText(element.RawExpression!, statistics.TableSchemaName, statistics.TableName)})"));

    /// <summary>
    /// The element list is project SQL placed after <c>ON</c> in a temporary <c>CREATE STATISTICS</c>, so it must be that object's columns and expressions and nothing
    /// else; PgQuery confirms that before anything is sent to the server.
    /// </summary>
    internal bool IsStatisticsElementList(string elementsSql)
    {
        var tree = _parser.Parse($"CREATE STATISTICS hkmast_statistics ON {elementsSql} FROM hkmast_statistics_table");
        if (tree.HasErrors || string.IsNullOrWhiteSpace(tree.RawJsonAst))
        {
            return false;
        }

        using var document = PgQueryJson.Parse(tree.RawJsonAst);
        return document.RootElement.TryGetProperty("stmts", out var statements)
            && statements.ValueKind == JsonValueKind.Array
            && statements.GetArrayLength() == 1
            && statements[0].TryGetProperty("stmt", out var statement)
            && statement.TryGetProperty("CreateStatsStmt", out var create)
            && create.TryGetProperty("relations", out var relations)
            && relations.ValueKind == JsonValueKind.Array
            && relations.GetArrayLength() == 1;
    }

    private static async Task<IReadOnlyList<string>?> TryRenderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        StatisticsDefinition statistics,
        int position,
        bool project,
        RenderingLockWaits? lockWaits,
        CancellationToken cancellationToken)
    {
        var liveTable = $"{SqlIdentifiers.Quote(statistics.TableSchemaName ?? "public")}.{SqlIdentifiers.Quote(statistics.TableName!)}";
        var tableCopy = $"hkmast_statistics_{position}";
        var condition = project
            ? $"stx.stxrelid = 'pg_temp.{tableCopy}'::regclass AND stx.stxname = '{tableCopy}'"
            : $"stx.stxnamespace = {Literal(SqlIdentifiers.Quote(statistics.SchemaName ?? "public"))}::regnamespace AND stx.stxname = {Literal(statistics.Name)}";
        var json = await RolledBackRendering.TryRenderAsync(
            connection,
            transaction,
            project ? tableCopy : $"hkmast_statistics_live_{position}",
            project
                ? [$"CREATE TEMPORARY TABLE {tableCopy} (LIKE {liveTable});", $"CREATE STATISTICS pg_temp.{tableCopy} ON {ElementsSql(statistics)} FROM pg_temp.{tableCopy};"]
                : [],
            $"SELECT pg_catalog.array_to_json(pg_catalog.pg_get_statisticsobjdef_expressions(stx.oid))::text FROM pg_catalog.pg_statistic_ext stx WHERE {condition};",
            cancellationToken,
            lockWaits,
            $"statistics {SqlIdentifiers.Quote(statistics.SchemaName ?? "public")}.{SqlIdentifiers.Quote(statistics.Name)}",
            liveTable);
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? [.. document.RootElement.EnumerateArray().Select(static expression => expression.GetString()?.Trim() ?? string.Empty)]
            : null;
    }

    private static string Literal(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static Dictionary<string, StatisticsDefinition> WithRenderings(IReadOnlyDictionary<string, StatisticsDefinition> statistics, Dictionary<string, IReadOnlyList<string>> renderings)
    {
        var result = new Dictionary<string, StatisticsDefinition>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var (key, definition) in statistics)
        {
            result[key] = renderings.TryGetValue(key, out var rendering) ? definition with { ServerRenderedExpressions = rendering } : definition;
        }

        return result;
    }
}
