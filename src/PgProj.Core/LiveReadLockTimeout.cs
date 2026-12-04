using Npgsql;

namespace PgProj.Core;

/// <summary>
/// The live database is read with a <c>lock_timeout</c> (G-399). Most of the read is catalog tables, which take no lock on what they describe, but the functions
/// that render a definition (<c>pg_get_expr</c> on a column default or a check, <c>pg_get_indexdef</c>, <c>pg_get_viewdef</c>, <c>pg_get_constraintdef</c>,
/// <c>pg_get_triggerdef</c>, <c>pg_get_ruledef</c>, <c>pg_get_partkeydef</c>, <c>pg_get_statisticsobjdef</c>, <c>pg_get_functiondef</c> of a SQL-standard body)
/// take <c>ACCESS SHARE</c> on the table they render, and wait while another session holds <c>ACCESS EXCLUSIVE</c> on it. Without a bound the read waited for
/// Npgsql's command timeout, which closes the connection ("Exception while reading from stream"). With one, it fails after the wait with
/// <see cref="LiveReadLockedException"/>, which names the tables. Only the read is changed: the session's own setting is put back afterwards.
/// </summary>
internal static class LiveReadLockTimeout
{
    /// <summary>Sets the session's <c>lock_timeout</c> to <paramref name="lockTimeout"/> and returns the value it had, for <see cref="RestoreAsync"/>.</summary>
    public static async Task<string?> PinAsync(NpgsqlConnection connection, string lockTimeout, CancellationToken cancellationToken)
    {
        await using var read = new NpgsqlCommand("select pg_catalog.current_setting('lock_timeout')", connection);
        var previous = (string?)await read.ExecuteScalarAsync(cancellationToken);
        await SetAsync(connection, lockTimeout.Trim(), cancellationToken);
        return previous;
    }

    public static Task RestoreAsync(NpgsqlConnection connection, string? previous, CancellationToken cancellationToken)
        => previous is null ? Task.CompletedTask : SetAsync(connection, previous, cancellationToken);

    private static async Task SetAsync(NpgsqlConnection connection, string value, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("select pg_catalog.set_config('lock_timeout', @value, false)", connection);
        command.Parameters.AddWithValue("value", value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
/// Reading the live database stopped because a lock on a table was not granted within the read's lock timeout (G-399): another session holds
/// <c>ACCESS EXCLUSIVE</c> on it (or waits for it, and the read queued behind). Nothing is compared, written, or changed; the message names the tables and says to
/// run it again.
/// </summary>
public sealed class LiveReadLockedException : Exception
{
    public LiveReadLockedException(IReadOnlyList<string> heldTables, IReadOnlyList<string> awaitedTables, string lockTimeout, string? lockTimeoutOption, Exception? innerException)
        : base(Describe(heldTables, awaitedTables, lockTimeout, lockTimeoutOption), innerException)
    {
        HeldTables = heldTables ?? throw new ArgumentNullException(nameof(heldTables));
        AwaitedTables = awaitedTables ?? throw new ArgumentNullException(nameof(awaitedTables));
        LockTimeout = lockTimeout ?? throw new ArgumentNullException(nameof(lockTimeout));
        LockTimeoutOption = lockTimeoutOption;
    }

    /// <summary>The tables another session holds <c>ACCESS EXCLUSIVE</c> on, as <c>schema.name</c> (quoted where a name needs it).</summary>
    public IReadOnlyList<string> HeldTables { get; }

    /// <summary>The tables another session waits for <c>ACCESS EXCLUSIVE</c> on, which the read queued behind, when no session holds it.</summary>
    public IReadOnlyList<string> AwaitedTables { get; }

    /// <summary>The wait that ran out, as it was given (<c>2s</c>).</summary>
    public string LockTimeout { get; }

    /// <summary>The option that sets the wait (<c>--lock-timeout</c>), or null when the command has none.</summary>
    public string? LockTimeoutOption { get; }

    /// <summary>True when the tables are not known yet: the read ran in a transaction that the timeout aborted, so they could not be looked up on its connection.</summary>
    public bool TablesUnknown => HeldTables.Count == 0 && AwaitedTables.Count == 0;

    /// <summary>The message: what was locked, how long the read waited, and what to do.</summary>
    public static string Describe(IReadOnlyList<string> heldTables, IReadOnlyList<string> awaitedTables, string lockTimeout, string? lockTimeoutOption)
    {
        ArgumentNullException.ThrowIfNull(heldTables);
        ArgumentNullException.ThrowIfNull(awaitedTables);
        ArgumentException.ThrowIfNullOrWhiteSpace(lockTimeout);

        var reasons = new List<string>();
        if (heldTables.Count > 0)
        {
            reasons.Add(heldTables.Count == 1
                ? $"another session holds a lock on {heldTables[0]} (ACCESS EXCLUSIVE) that was not released within {lockTimeout}"
                : $"other sessions hold locks on {string.Join(", ", heldTables)} (ACCESS EXCLUSIVE) that were not released within {lockTimeout}");
        }

        if (awaitedTables.Count > 0)
        {
            reasons.Add(awaitedTables.Count == 1
                ? $"another session is waiting for a lock on {awaitedTables[0]} (ACCESS EXCLUSIVE), and the read waited behind it for {lockTimeout}"
                : $"other sessions are waiting for locks on {string.Join(", ", awaitedTables)} (ACCESS EXCLUSIVE), and the read waited behind them for {lockTimeout}");
        }

        if (reasons.Count == 0)
        {
            reasons.Add($"a lock another session holds on a table was not released within {lockTimeout}");
        }

        var retry = lockTimeoutOption is null ? "Run it again once the lock is released." : $"Run it again once the lock is released, or with a longer {lockTimeoutOption}.";
        return $"the database could not be read, because {string.Join("; and ", reasons)}. {retry}";
    }

    /// <summary>
    /// The exception for a read that stopped on <paramref name="lockNotAvailable"/> (<c>55P03</c>), with the tables other sessions lock looked up on
    /// <paramref name="connection"/>. In a transaction the timeout aborted, they cannot be: the exception then has none (<see cref="TablesUnknown"/>), and the
    /// caller that owns the transaction rolls it back and calls this again.
    /// </summary>
    public static async Task<LiveReadLockedException> CreateAsync(NpgsqlConnection connection, string lockTimeout, string? lockTimeoutOption, Exception? lockNotAvailable, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var held = new List<string>();
        var awaited = new List<string>();
        try
        {
            // ACCESS SHARE, which the read takes, conflicts only with ACCESS EXCLUSIVE: held by another session, or requested by one the read queued behind.
            await using var command = new NpgsqlCommand(
                """
                select format('%I.%I', ns.nspname, cls.relname) as table_name, bool_or(l.granted) as held
                from pg_catalog.pg_locks l
                inner join pg_catalog.pg_class cls on cls.oid = l.relation
                inner join pg_catalog.pg_namespace ns on ns.oid = cls.relnamespace
                where l.locktype = 'relation'
                  and l.database = (select oid from pg_catalog.pg_database where datname = pg_catalog.current_database())
                  and l.mode = 'AccessExclusiveLock'
                  and l.pid <> pg_catalog.pg_backend_pid()
                group by ns.nspname, cls.relname
                order by ns.nspname, cls.relname
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                (reader.GetBoolean(1) ? held : awaited).Add(reader.GetString(0));
            }
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            // The read's transaction is aborted; the caller that owns it looks the tables up after rolling it back.
        }

        // A table both held and waited for is named once, as held.
        return new LiveReadLockedException(held, [.. awaited.Where(table => !held.Contains(table, StringComparer.Ordinal))], lockTimeout, lockTimeoutOption, lockNotAvailable);
    }
}
