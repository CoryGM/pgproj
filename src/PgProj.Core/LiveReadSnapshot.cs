using Npgsql;

namespace PgProj.Core;

/// <summary>
/// One consistent state of a database, read in short transactions (G-404). A transaction on one connection exports its snapshot
/// (<c>pg_export_snapshot()</c>) and stays open, holding no lock on any table, until this is disposed; each step of the read runs on another connection in a
/// transaction of its own that imports the snapshot (<c>BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY; SET TRANSACTION SNAPSHOT ...</c>) and commits. Every step
/// sees the same state, as one transaction would, but the <c>ACCESS SHARE</c> locks the rendering functions take (<c>pg_get_expr</c>, <c>pg_get_indexdef</c>,
/// ...) last only to the end of their step, not to the end of the whole read, so an <c>ALTER TABLE</c> on the database waits for one step at most.
/// </summary>
/// <remarks>
/// A snapshot can be exported on a primary and, from PostgreSQL 10, on a hot standby, so on every version pgproj supports. The exporting transaction holds back
/// what <c>VACUUM</c> may remove for as long as it is open, as the single transaction it replaces did.
/// </remarks>
public sealed class LiveReadSnapshot : IAsyncDisposable
{
    private readonly NpgsqlTransaction _exporting;
    private bool _disposed;

    private LiveReadSnapshot(NpgsqlTransaction exporting, string id, IReadOnlyList<string> fingerprint)
    {
        _exporting = exporting;
        Id = id;
        Fingerprint = fingerprint;
    }

    /// <summary>
    /// The fingerprint of the catalogs the read describes (<see cref="LiveReadFingerprint"/>) in the state the snapshot holds (G-413), taken in the exporting
    /// transaction right after the export. <see cref="VerifyUnchangedAsync"/> compares it with the catalogs as they are when the read is over.
    /// </summary>
    internal IReadOnlyList<string> Fingerprint { get; }

    /// <summary>The exported snapshot's identifier, as <c>SET TRANSACTION SNAPSHOT</c> takes it.</summary>
    public string Id { get; }

    /// <summary>The number of steps <see cref="ReadAsync{T}"/> has run, each in a transaction of its own.</summary>
    public int Steps { get; private set; }

    /// <summary>
    /// Opens a <c>REPEATABLE READ</c>, <c>READ ONLY</c> transaction on <paramref name="exporter"/> and exports its snapshot. <paramref name="exporter"/> is used for
    /// nothing else (it also takes the catalogs' fingerprint, G-413) until this is disposed, which rolls the transaction back.
    /// </summary>
    public static async Task<LiveReadSnapshot> ExportAsync(NpgsqlConnection exporter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exporter);

        var transaction = await exporter.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand("SET TRANSACTION READ ONLY; SELECT pg_catalog.pg_export_snapshot();", exporter, transaction);
            var id = (string?)await command.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("pg_export_snapshot() returned no snapshot.");

            // The catalogs as the snapshot holds them (G-413), read in this transaction, which sees nothing newer.
            var fingerprint = await LiveReadFingerprint.TakeAsync(exporter, cancellationToken);

            // The fingerprint's finished query would stay open as the transaction's last portal, still pinning the catalog pages it scanned last for as long as the
            // transaction lasts, which makes an aggressive VACUUM (an anti-wraparound autovacuum, VACUUM FREEZE) wait for it (BufferPin). Any later statement ends it.
            await using (var release = new NpgsqlCommand("SELECT 1", exporter, transaction))
            {
                await release.ExecuteScalarAsync(cancellationToken);
            }

            return new LiveReadSnapshot(transaction, id, fingerprint);
        }
        catch
        {
            await RollBackQuietlyAsync(transaction);
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Runs <paramref name="read"/> on <paramref name="reader"/> in a <c>REPEATABLE READ</c>, <c>READ ONLY</c> transaction that imports the snapshot, and commits it.
    /// When <paramref name="read"/> fails (a lock not granted within the read's <c>lock_timeout</c>, a cancellation, any error), the transaction is rolled back
    /// before the exception goes on, so the connection can be used at once: to look up the locked tables (G-399), and to put the session's settings back.
    /// </summary>
    public async Task<T> ReadAsync<T>(NpgsqlConnection reader, Func<Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(read);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var transaction = await reader.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        try
        {
            // SET TRANSACTION SNAPSHOT takes no parameter; the identifier is a literal, quoted as one.
            await using (var import = new NpgsqlCommand(
                "SET TRANSACTION READ ONLY; SET TRANSACTION SNAPSHOT " + QuoteLiteral(Id) + ";",
                reader,
                transaction))
            {
                await import.ExecuteNonQueryAsync(cancellationToken);
            }

            var result = await read();
            await transaction.CommitAsync(cancellationToken);
            Steps++;
            return result;
        }
        catch
        {
            await RollBackQuietlyAsync(transaction);
            throw;
        }
        finally
        {
            await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// Checks that the source did not change while it was read (G-413): takes the fingerprint of its catalogs again on <paramref name="connection"/> with a
    /// statement of its own, outside any snapshot transaction (the read's connection, once the read is over, not in a transaction), and compares it with the one the
    /// snapshot was exported with. A server function that prints a definition reads the catalog as it is now, not as the snapshot sees it, so a change committed
    /// in between can leave the read a mix of two states.
    /// </summary>
    /// <exception cref="SourceChangedException">The catalogs differ.</exception>
    public async Task VerifyUnchangedAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var changed = LiveReadFingerprint.Differences(Fingerprint, await LiveReadFingerprint.TakeAsync(connection, cancellationToken));
        if (changed.Count > 0)
        {
            throw new SourceChangedException(changed, null);
        }
    }

    /// <summary>
    /// For a read that failed with <paramref name="failure"/>: the same check as <see cref="VerifyUnchangedAsync"/>, returning a <see cref="SourceChangedException"/>
    /// (with the failure inside it) when the catalogs changed, since a server error such as <c>could not open relation with OID</c> or <c>cache lookup failed</c> is then
    /// the change's doing, and null when they did not (or cannot be looked at, the connection having broken), so the failure is reported as it is.
    /// </summary>
    public async Task<SourceChangedException?> ExplainAsync(NpgsqlConnection connection, Exception failure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(failure);
        ObjectDisposedException.ThrowIf(_disposed, this);

        try
        {
            var changed = LiveReadFingerprint.Differences(Fingerprint, await LiveReadFingerprint.TakeAsync(connection, cancellationToken));
            return changed.Count > 0 ? new SourceChangedException(changed, failure) : null;
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            // The connection broke or is not usable: the read's own error is the one to report.
            return null;
        }
    }

    /// <summary>Ends the exporting transaction (rolled back: it changed nothing). Safe to call more than once, and on a connection that broke.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await RollBackQuietlyAsync(_exporting);
        await _exporting.DisposeAsync();
    }

    internal static string QuoteLiteral(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Rolls back <paramref name="transaction"/>, ignoring a connection that broke or a transaction already over: the error that led here is the one to report.</summary>
    private static async Task RollBackQuietlyAsync(NpgsqlTransaction transaction)
    {
        try
        {
            if (transaction.Connection is { State: System.Data.ConnectionState.Open })
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            // The connection broke, or the transaction was already completed.
        }
    }
}
