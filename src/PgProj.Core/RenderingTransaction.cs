using Npgsql;

namespace PgProj.Core;

/// <summary>
/// The transaction the server renders project objects in (G-358): always rolled back by its caller, and waiting at most a lock timeout for each lock it takes, so
/// <c>diff</c> and <c>publish</c> do not stall behind a long transaction on a table, and the queries that queue behind a lock it waits for wait no longer than that
/// timeout either. A statement whose lock is not
/// granted in time fails like any other the server rejects (<c>55P03</c>), so <see cref="RolledBackRendering"/> rolls back to its savepoint and that object is
/// compared without the server's rendering.
/// </summary>
public static class RenderingTransaction
{
    /// <summary>How long a rendering waits for a lock when <c>--lock-timeout</c> is not given.</summary>
    public const string DefaultLockTimeout = "2s";

    /// <summary>Begins the transaction and sets its <c>lock_timeout</c> to <paramref name="lockTimeout"/>, a duration PostgreSQL takes (<c>2s</c>, <c>500ms</c>; <c>0</c> waits as long as the server allows).</summary>
    public static async Task<NpgsqlTransaction> BeginAsync(NpgsqlConnection connection, string lockTimeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(lockTimeout);

        var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            // set_config(..., true) is SET LOCAL, with the value as a parameter rather than in the statement's text.
            await using var command = new NpgsqlCommand("SELECT pg_catalog.set_config('lock_timeout', @value, true);", connection, transaction);
            command.Parameters.AddWithValue("value", lockTimeout.Trim());
            await command.ExecuteNonQueryAsync(cancellationToken);
            return transaction;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await transaction.DisposeAsync();
            throw;
        }
    }
}
