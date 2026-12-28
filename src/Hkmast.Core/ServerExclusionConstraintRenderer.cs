using System.Text.Json;
using Npgsql;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Core;

/// <summary>
/// Gives exclusion constraints a <see cref="ConstraintDefinition.ServerRenderedExclusionPredicate"/> and <see cref="ConstraintDefinition.ServerRenderedExclusionKeys"/>
/// (G-366). PostgreSQL stores an exclusion constraint's <c>WHERE</c> and element expressions as trees and prints them back its own way (<c>'live'::text</c>,
/// <c>= ANY (ARRAY[...])</c>, <c>lower((code)::text)</c> on a <c>char</c> column, <c>'-1.5'::numeric</c>), so a project constraint is compared by adding it to a temporary
/// copy of the live table (<c>LIKE</c>) and reading back its index's predicate (<c>pg_get_expr</c>) and keys (<c>pg_get_indexdef(index, k, true)</c>); the live
/// constraint's are read the same way. Everything happens in a transaction that is always rolled back; the copy takes only <c>ACCESS SHARE</c> on the live table.
/// </summary>
public sealed class ServerExclusionConstraintRenderer
{
    /// <summary>How long each rendering waits for a lock (G-358): <c>--lock-timeout</c>, or <see cref="RenderingTransaction.DefaultLockTimeout"/>.</summary>
    public string LockTimeout { get; init; } = RenderingTransaction.DefaultLockTimeout;

    /// <summary>Where a rendering that gives up for a lock is recorded (G-358), for the run's warning; null records nothing.</summary>
    public RenderingLockWaits? LockWaits { get; init; }

    private readonly PgQueryParser _parser;

    public ServerExclusionConstraintRenderer(PgQueryParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parser = parser;
    }

    /// <summary>
    /// Sets the renderings on each exclusion constraint of <paramref name="projectModel"/> that is an exclusion constraint in <paramref name="liveModel"/> too, and on that
    /// live constraint, when the server renders both. A constraint the server rejects (it uses a column the live table does not have yet) is left without them and
    /// compared by its canonical form.
    /// </summary>
    public async Task RenderAsync(NpgsqlConnection connection, DatabaseModel projectModel, DatabaseModel liveModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);
        ArgumentNullException.ThrowIfNull(liveModel);

        var candidates = projectModel.Constraints.Values
            .Where(constraint => IsExclusion(constraint)
                && !string.IsNullOrWhiteSpace(constraint.TableName)
                && (constraint.RawExclusionPredicateExpression is not null || constraint.ExclusionElements.Any(static element => element.RawExpression is not null))
                && liveModel.Constraints.TryGetValue(constraint.Key, out var liveConstraint)
                && IsExclusion(liveConstraint)
                && IsExclusionConstraint(ConstraintSql(constraint)))
            .OrderBy(static constraint => constraint.Key, StringComparer.Ordinal)
            .ToArray();

        if (candidates.Length == 0)
        {
            return;
        }

        var projectRenderings = new Dictionary<string, Rendering>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var liveRenderings = new Dictionary<string, Rendering>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        await using (var transaction = await RenderingTransaction.BeginAsync(connection, LockTimeout, cancellationToken))
        {
            try
            {
                for (var position = 0; position < candidates.Length; position++)
                {
                    var constraint = candidates[position];
                    var live = liveModel.Constraints[constraint.Key];
                    if (await TryRenderAsync(connection, transaction, live, position, project: false, LockWaits, cancellationToken) is { } liveRendering
                        && await TryRenderAsync(connection, transaction, constraint, position, project: true, LockWaits, cancellationToken) is { } projectRendering
                        && liveRendering.Keys.Count == live.ExclusionElements.Count
                        && projectRendering.Keys.Count == constraint.ExclusionElements.Count)
                    {
                        liveRenderings[constraint.Key] = liveRendering;
                        projectRenderings[constraint.Key] = projectRendering;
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
            projectModel.Constraints = WithRenderings(projectModel.Constraints, projectRenderings);
            liveModel.Constraints = WithRenderings(liveModel.Constraints, liveRenderings);
        }
    }

    /// <summary>
    /// The constraint as SQL after <c>ADD CONSTRAINT name</c>: its access method, each element as the index key it is (a column quoted, an expression in parentheses
    /// as written, its <c>COLLATE</c>, operator class, and ordering) with its operator, and its <c>WHERE</c> as written.
    /// </summary>
    internal static string ConstraintSql(ConstraintDefinition constraint)
    {
        var method = string.IsNullOrWhiteSpace(constraint.ExclusionAccessMethod) ? string.Empty : $" USING {constraint.ExclusionAccessMethod}";
        var elements = string.Join(", ", constraint.ExclusionElements.Select(element =>
        {
            var key = element.Name is not null ? SqlIdentifiers.Quote(element.Name) : $"({OwnTableQualifiers.StripText(element.RawExpression!, constraint.SchemaName, constraint.TableName)})";
            var collation = string.IsNullOrWhiteSpace(element.CollationName) ? string.Empty : $" COLLATE {QuoteDottedName(element.CollationName)}";
            var operatorClass = string.IsNullOrWhiteSpace(element.OperatorClassName) ? string.Empty : $" {QuoteDottedName(element.OperatorClassName)}";
            var options = element.OperatorClassOptions.Count == 0 ? string.Empty : $" ({string.Join(", ", element.OperatorClassOptions)})";
            var direction = element.IsDescending ? " DESC" : string.Empty;
            var nulls = element.NullsFirst is null ? string.Empty : element.NullsFirst.Value ? " NULLS FIRST" : " NULLS LAST";
            return $"{key}{collation}{operatorClass}{options}{direction}{nulls} WITH {element.OperatorName}";
        }));
        var where = string.IsNullOrWhiteSpace(constraint.RawExclusionPredicateExpression) ? string.Empty : $" WHERE ({OwnTableQualifiers.StripText(constraint.RawExclusionPredicateExpression, constraint.SchemaName, constraint.TableName)})";
        return $"EXCLUDE{method} ({elements}){where}";
    }

    /// <summary>
    /// The constraint is project SQL placed after <c>ADD CONSTRAINT</c> in a temporary <c>ALTER TABLE</c>, so it must be one exclusion constraint and nothing else;
    /// PgQuery confirms that before anything is sent to the server.
    /// </summary>
    internal bool IsExclusionConstraint(string constraintSql)
    {
        var tree = _parser.Parse($"ALTER TABLE hkmast_exclusion_table ADD CONSTRAINT hkmast_exclusion {constraintSql}");
        if (tree.HasErrors || string.IsNullOrWhiteSpace(tree.RawJsonAst))
        {
            return false;
        }

        using var document = PgQueryJson.Parse(tree.RawJsonAst);
        return document.RootElement.TryGetProperty("stmts", out var statements)
            && statements.ValueKind == JsonValueKind.Array
            && statements.GetArrayLength() == 1
            && statements[0].TryGetProperty("stmt", out var statement)
            && statement.TryGetProperty("AlterTableStmt", out var alter)
            && alter.TryGetProperty("cmds", out var commands)
            && commands.GetArrayLength() == 1
            && commands[0].TryGetProperty("AlterTableCmd", out var command)
            && command.TryGetProperty("def", out var definition)
            && definition.TryGetProperty("Constraint", out var added)
            && added.TryGetProperty("contype", out var type)
            && type.GetString() == "CONSTR_EXCLUSION";
    }

    /// <summary>
    /// The live constraint's predicate and keys as stored, or the project constraint's as PostgreSQL stores them once it is added to a temporary copy of the live
    /// table; null when the server rejects it or a lock is not granted in time.
    /// </summary>
    private static async Task<Rendering?> TryRenderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ConstraintDefinition constraint,
        int position,
        bool project,
        RenderingLockWaits? lockWaits,
        CancellationToken cancellationToken)
    {
        var liveTable = $"{SqlIdentifiers.Quote(constraint.SchemaName ?? "public")}.{SqlIdentifiers.Quote(constraint.TableName!)}";
        var tableCopy = $"hkmast_exclusion_{position}";
        var table = project ? $"pg_temp.{tableCopy}" : liveTable;
        var name = project ? "hkmast_exclusion" : constraint.Name;
        var query = $"""
            SELECT pg_catalog.json_build_object(
                'where', pg_catalog.pg_get_expr(ind.indpred, ind.indrelid),
                'keys', (SELECT pg_catalog.json_agg(pg_catalog.pg_get_indexdef(ind.indexrelid, key, true) ORDER BY key) FROM pg_catalog.generate_series(1, ind.indnkeyatts) AS key))::text
            FROM pg_catalog.pg_constraint con
            JOIN pg_catalog.pg_index ind ON ind.indexrelid = con.conindid
            WHERE con.conrelid = {Literal(table)}::regclass AND con.conname = {Literal(name)} AND con.contype = 'x';
            """;
        var json = await RolledBackRendering.TryRenderAsync(
            connection,
            transaction,
            project ? tableCopy : $"hkmast_exclusion_live_{position}",
            project
                ? [$"CREATE TEMPORARY TABLE {tableCopy} (LIKE {liveTable});", $"ALTER TABLE {tableCopy} ADD CONSTRAINT hkmast_exclusion {ConstraintSql(constraint)};"]
                : [],
            query,
            cancellationToken,
            lockWaits,
            $"exclusion constraint {SqlIdentifiers.Quote(constraint.Name)} on {liveTable}",
            liveTable,
            project ? SchemaElementSearchPath.SchemaOf(constraint) : null);
        return json is null ? null : Rendering.Read(json);
    }

    private static bool IsExclusion(ConstraintDefinition constraint)
        => string.Equals(constraint.ConstraintType, "EXCLUDE", StringComparison.OrdinalIgnoreCase);

    private static string Literal(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string QuoteDottedName(string name) => string.Join('.', Hkmast.Parser.SqlIdentifiers.SplitKey(name).Select(SqlIdentifiers.Quote));

    private static Dictionary<string, ConstraintDefinition> WithRenderings(IReadOnlyDictionary<string, ConstraintDefinition> constraints, Dictionary<string, Rendering> renderings)
    {
        var result = new Dictionary<string, ConstraintDefinition>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var (key, constraint) in constraints)
        {
            result[key] = renderings.TryGetValue(key, out var rendering)
                ? constraint with { ServerRenderedExclusionPredicate = rendering.Where ?? string.Empty, ServerRenderedExclusionKeys = rendering.Keys }
                : constraint;
        }

        return result;
    }

    /// <summary>A constraint's predicate (null when it has none) and its keys, in order.</summary>
    internal sealed record Rendering(string? Where, IReadOnlyList<string?> Keys)
    {
        public static Rendering? Read(string json)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var where = root.TryGetProperty("where", out var predicate) && predicate.ValueKind == JsonValueKind.String ? predicate.GetString()!.Trim() : null;
            return new Rendering(where, [.. keys.EnumerateArray().Select(static key => key.ValueKind == JsonValueKind.String ? key.GetString()!.Trim() : null)]);
        }
    }
}
