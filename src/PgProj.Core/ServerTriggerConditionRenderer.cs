using Npgsql;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core;

/// <summary>
/// Gives triggers a <see cref="TriggerDefinition.ServerRenderedWhenCondition"/> (G-352). PostgreSQL stores a trigger's <c>WHEN</c> condition as a tree and prints it back its
/// own way: a row comparison such as <c>(OLD.a, OLD.b) IS DISTINCT FROM (NEW.a, NEW.b)</c> comes back one column at a time, joined by <c>OR</c>, besides the casts and
/// parentheses it adds. So a project trigger that also exists in the database, both with a condition, is compared by replacing the live trigger with it inside a
/// transaction that is always rolled back, and reading back <c>pg_get_triggerdef</c>. Everything happens under a savepoint per trigger, so one the server rejects (its
/// function is yet to be created, or the connecting role does not own the table) is left without a rendering and compared by its canonical form, as before.
/// <para>
/// Dropping a trigger takes an <c>ACCESS EXCLUSIVE</c> lock on its table, kept until the transaction ends. So each trigger is rendered in a transaction of its own,
/// which holds one table's lock for as long as one rendering takes, and that transaction waits at most <see cref="LockTimeout"/> for the lock: a table that is busy
/// is left without a rendering, rather than <c>diff</c> stalling the queries behind it.
/// </para>
/// </summary>
public sealed class ServerTriggerConditionRenderer
{
    /// <summary>How long a rendering waits for its table's lock before the trigger is compared by its canonical form instead (G-358): <c>--lock-timeout</c>, or <see cref="RenderingTransaction.DefaultLockTimeout"/>.</summary>
    public string LockTimeout { get; init; } = RenderingTransaction.DefaultLockTimeout;

    /// <summary>Where a rendering that gives up for a lock is recorded (G-358), for the run's warning; null records nothing.</summary>
    public RenderingLockWaits? LockWaits { get; init; }

    private readonly PgQueryParser _parser;

    public ServerTriggerConditionRenderer(PgQueryParser parser)
    {
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
    }

    /// <summary>
    /// Sets the rendering on each trigger of <paramref name="projectModel"/> with a <c>WHEN</c> condition that also exists in <paramref name="liveModel"/> with a rendered
    /// condition of its own.
    /// </summary>
    public async Task RenderAsync(NpgsqlConnection connection, DatabaseModel projectModel, DatabaseModel liveModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);
        ArgumentNullException.ThrowIfNull(liveModel);

        var candidates = projectModel.Triggers.Values
            .Where(trigger => !string.IsNullOrWhiteSpace(trigger.RawWhenCondition)
                && !string.IsNullOrWhiteSpace(trigger.RawStatement)
                && !string.IsNullOrWhiteSpace(trigger.TableName)
                && liveModel.Triggers.TryGetValue(trigger.Key, out var liveTrigger)
                && liveTrigger.ServerRenderedWhenCondition is not null)
            .OrderBy(static trigger => trigger.Key, StringComparer.Ordinal)
            .ToArray();

        if (candidates.Length == 0)
        {
            return;
        }

        var renderings = new Dictionary<string, string>(SqlIdentifiers.NameComparer);
        var lockWaits = LockWaits ?? new RenderingLockWaits();
        for (var index = 0; index < candidates.Length; index++)
        {
            // A table whose lock was not granted for one trigger is not waited for again (G-358): its other triggers are compared without the rendering.
            var table = $"{SqlIdentifiers.Quote(candidates[index].SchemaName ?? "public")}.{SqlIdentifiers.Quote(candidates[index].TableName!)}";
            if (lockWaits.HasTimedOut(table))
            {
                lockWaits.Add($"trigger {SqlIdentifiers.Quote(candidates[index].Name)} on {table}", table);
                continue;
            }

            await using var transaction = await RenderingTransaction.BeginAsync(connection, LockTimeout, cancellationToken);
            try
            {
                var rendering = await TryRenderAsync(connection, transaction, candidates[index], index, lockWaits, cancellationToken);
                if (rendering is not null)
                {
                    renderings[candidates[index].Key] = rendering;
                }
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }

        if (renderings.Count > 0)
        {
            projectModel.Triggers = WithRenderings(projectModel.Triggers, trigger => renderings.GetValueOrDefault(trigger.Key));
        }
    }

    /// <summary>
    /// Gives each live trigger with a condition its rendering (G-352): the live model is read from <c>pg_get_triggerdef</c>, so its condition, read out of that statement
    /// the way a project rendering is, is already the server's.
    /// </summary>
    internal static void AttachLiveRenderings(DatabaseModel liveModel)
    {
        if (liveModel.Triggers.Count == 0)
        {
            return;
        }

        liveModel.Triggers = WithRenderings(liveModel.Triggers, static trigger => string.IsNullOrWhiteSpace(trigger.RawWhenCondition) ? null : trigger.RawWhenCondition.Trim());
    }

    private async Task<string?> TryRenderAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TriggerDefinition trigger, int position, RenderingLockWaits lockWaits, CancellationToken cancellationToken)
    {
        var table = $"{SqlIdentifiers.Quote(trigger.SchemaName ?? "public")}.{SqlIdentifiers.Quote(trigger.TableName!)}";
        var literalTable = table.Replace("'", "''", StringComparison.Ordinal);
        var literalName = trigger.Name.Replace("'", "''", StringComparison.Ordinal);
        var definition = await RolledBackRendering.TryRenderAsync(
            connection,
            transaction,
            $"pgproj_trigger_{position}",
            [$"DROP TRIGGER {SqlIdentifiers.Quote(trigger.Name)} ON {table};", trigger.RawStatement!],
            $"SELECT pg_catalog.pg_get_triggerdef(trg.oid) FROM pg_catalog.pg_trigger trg WHERE trg.tgrelid = '{literalTable}'::regclass AND trg.tgname = '{literalName}';",
            cancellationToken,
            lockWaits,
            $"trigger {SqlIdentifiers.Quote(trigger.Name)} on {table}",
            table,
            SchemaElementSearchPath.SchemaOf(trigger));

        // Read out of the statement the way the live model reads it, so the same tree gives the same text.
        return definition is null ? null : _parser.Parse(definition).Triggers.FirstOrDefault()?.RawWhenCondition?.Trim();
    }

    private static Dictionary<string, TriggerDefinition> WithRenderings(IReadOnlyDictionary<string, TriggerDefinition> triggers, Func<TriggerDefinition, string?> renderingFor)
    {
        var result = new Dictionary<string, TriggerDefinition>(SqlIdentifiers.NameComparer);
        foreach (var (key, trigger) in triggers)
        {
            var rendering = renderingFor(trigger);
            result[key] = rendering is null ? trigger : trigger with { ServerRenderedWhenCondition = rendering };
        }

        return result;
    }
}
