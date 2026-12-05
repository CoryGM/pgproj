using Npgsql;

namespace PgProj.Core;

/// <summary>
/// Asks the server to render a piece of project SQL the way it renders the live object (G-96, G-101): the caller's
/// statements create temporary objects under a savepoint inside a transaction the caller always rolls back, and a query
/// reads back PostgreSQL's rendering. A statement the server rejects rolls back to the savepoint and yields no rendering,
/// so one failure doesn't affect the others. A lock not granted within the transaction's <c>lock_timeout</c> (G-358) is recorded in the caller's
/// <see cref="RenderingLockWaits"/> with the object's table, and later renderings on that table are then not tried.
/// </summary>
internal static class RolledBackRendering
{
    public static async Task<string?> TryRenderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string savepointName,
        IReadOnlyList<string> setupStatements,
        string renderingQuery,
        CancellationToken cancellationToken,
        RenderingLockWaits? lockWaits = null,
        string? subject = null,
        string? table = null,
        string? schemaElementOf = null)
    {
        // A table whose lock was not granted for another rendering in this run is not waited for again (G-358): the object is compared without the
        // rendering, and the run's warning names it.
        if (table is not null && lockWaits is not null && lockWaits.HasTimedOut(table) && subject is not null)
        {
            lockWaits.Add(subject, table);
            return null;
        }

        await ExecuteAsync(connection, transaction, $"SAVEPOINT {savepointName};", cancellationToken);
        try
        {
            // An object written as an element of CREATE SCHEMA s is created, as PostgreSQL creates it, with s first on the path (G-415), and the path is put
            // back once it is read: a released savepoint keeps the setting.
            var pathBeforeElement = schemaElementOf is null ? null : await PutFirstOnPathAsync(connection, transaction, schemaElementOf, cancellationToken);
            foreach (var statement in setupStatements)
            {
                await ExecuteAsync(connection, transaction, statement, cancellationToken);
            }

            // Created under the session's path (the project's searchPath, G-93), rendered under the path the live model is read with,
            // so both sides are printed alike. The setting is local to this savepoint.
            var previousSearchPath = await LiveReadSearchPath.PinAsync(connection, transaction, cancellationToken);
            await using var command = new NpgsqlCommand(renderingQuery, connection, transaction);
            var rendering = await command.ExecuteScalarAsync(cancellationToken) as string;
            await LiveReadSearchPath.RestoreAsync(connection, transaction, previousSearchPath, cancellationToken);
            await LiveReadSearchPath.RestoreAsync(connection, transaction, pathBeforeElement, cancellationToken);
            await ExecuteAsync(connection, transaction, $"RELEASE SAVEPOINT {savepointName};", cancellationToken);
            return rendering;
        }
        catch (PostgresException exception)
        {
            await ExecuteAsync(connection, transaction, $"ROLLBACK TO SAVEPOINT {savepointName};", CancellationToken.None);

            // A lock not granted within the rendering's lock_timeout (G-358): the run warns that this object was compared without the rendering.
            if (exception.SqlState == PostgresErrorCodes.LockNotAvailable && subject is not null)
            {
                lockWaits?.Add(subject, table);
            }

            return null;
        }
    }

    /// <summary>Puts <paramref name="schema"/> ahead of the session's path, as PostgreSQL does for an element of <c>CREATE SCHEMA</c>; returns the path it had.</summary>
    private static async Task<string?> PutFirstOnPathAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, CancellationToken cancellationToken)
    {
        await using var read = new NpgsqlCommand("select pg_catalog.current_setting('search_path')", connection, transaction);
        var previous = (string?)await read.ExecuteScalarAsync(cancellationToken);
        var quoted = PgProj.Parser.SqlIdentifiers.QuoteName(schema);
        await using var command = new NpgsqlCommand("select pg_catalog.set_config('search_path', @path, true)", connection, transaction);
        command.Parameters.AddWithValue("path", string.IsNullOrWhiteSpace(previous) ? quoted : quoted + ", " + previous);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return previous;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        // A batch command is sent as written; a plain command would be split at the semicolons of a BEGIN ATOMIC body (G-95).
        await using var batch = new NpgsqlBatch(connection, transaction) { BatchCommands = { new NpgsqlBatchCommand(sql) } };
        await batch.ExecuteNonQueryAsync(cancellationToken);
    }
}
