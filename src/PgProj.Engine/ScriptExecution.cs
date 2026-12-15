using Npgsql;
using PgProj.Core;
using PgProj.Deploy;
using PgProj.Parser;

namespace PgProj.Engine;

/// <summary>
/// A statement of the script failed (G-309c). Its message is what <c>pgproj publish</c> prints; <see cref="Failure"/> is the same in parts. The server's own
/// exception is the inner one.
/// </summary>
internal sealed class ScriptExecutionException : InvalidOperationException
{
    public ScriptExecutionException(PublishFailure failure, Exception inner)
        : base(failure.Message, inner)
    {
        Failure = failure;
    }

    public PublishFailure Failure { get; }
}

/// <summary>
/// Runs what a publish planned (G-309c; this was in <c>CliContext</c>): the transactional script in one transaction, then the statements <c>--concurrently</c> leaves for after
/// the commit.
/// </summary>
internal static class ScriptExecution
{
    /// <summary>
    /// Runs <paramref name="script"/> in one transaction. With <paramref name="lockTimeout"/> (G-270), the transaction starts with <c>SET LOCAL lock_timeout</c>, so a
    /// statement that cannot get its lock in time fails, the whole script is rolled back, and the error names the statement, instead of waiting behind a long transaction
    /// and blocking everything that queues behind it.
    /// </summary>
    public static Task ExecuteScriptAsync(NpgsqlConnection connection, string script, string? lockTimeout, CancellationToken cancellationToken)
        => ExecuteScriptAsync(connection, script, lockTimeout, new Dictionary<string, string>(), cancellationToken);

    /// <summary>
    /// As above, each statement's variables (G-336) filled in with <paramref name="variables"/> only as it is sent: a failure names the statement as written,
    /// with its placeholders, and every value is masked in what the server said about it.
    /// </summary>
    public static async Task ExecuteScriptAsync(NpgsqlConnection connection, string script, string? lockTimeout, IReadOnlyDictionary<string, string> variables, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(variables);

        var statements = SqlStatementSplitter.Split(script);
        if (statements.Count == 0)
        {
            return;
        }

        // What was being done when the connection was lost (G-451): the statement, or the commit, whose outcome is then unknown.
        string? running = null;
        var committing = false;
        await using var transaction = await BeginAsync(connection, cancellationToken);
        try
        {
            if (lockTimeout is not null)
            {
                await using var setTimeout = new NpgsqlBatch(connection, transaction) { BatchCommands = { new NpgsqlBatchCommand($"SET LOCAL lock_timeout = '{lockTimeout}'") } };
                await setTimeout.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var statement in statements)
            {
                // A batch command is sent as written. A plain command is split at every semicolon by Npgsql, which cuts a
                // BEGIN ATOMIC routine body (G-95) apart.
                // The values go only into what is sent (G-336); everything said about the statement uses it as written.
                var sent = variables.Count == 0 ? statement : ScriptVariables.Substitute(statement, variables).Text;
                await using var batch = new NpgsqlBatch(connection, transaction) { BatchCommands = { new NpgsqlBatchCommand(sent) } };
                running = statement;
                try
                {
                    await batch.ExecuteNonQueryAsync(cancellationToken);
                }
                catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable && lockTimeout is not null)
                {
                    throw new ScriptExecutionException(
                        MaskValues(
                            new PublishFailure(
                                $"a lock was not granted within --lock-timeout {lockTimeout}, so nothing was applied (the script was rolled back). The statement waiting for it: {UnmodeledStatementSnippet(statement)}",
                                exception.SqlState,
                                null,
                                null,
                                UnmodeledStatementSnippet(statement),
                                AfterCommit: false,
                                []),
                            variables),
                        exception);
                }
                catch (PostgresException exception)
                {
                    throw new ScriptExecutionException(
                        MaskValues(
                            new PublishFailure(
                                DescribeFailedStatement(exception, statement),
                                exception.SqlState,
                                ShownDetail(exception),
                                string.IsNullOrWhiteSpace(exception.Hint) ? null : exception.Hint,
                                UnmodeledStatementSnippet(statement),
                                AfterCommit: false,
                                []),
                            variables),
                        exception);
                }
            }

            running = null;
            committing = true;
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            // A rollback that fails too (the server ran out of shared memory, the connection broke) must not hide the error that caused it (G-279):
            // the server rolls the transaction back itself when the session ends.
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception)
            {
            }

            if (exception is ScriptExecutionException or OperationCanceledException)
            {
                throw;
            }

            throw new ScriptExecutionException(MaskValues(DescribeFailedTransaction(exception, running, committing), variables), exception);
        }
    }

    /// <summary>Opens the transaction; a connection that is already gone (it was lost after the part before this one, G-451) is reported as any other failure of it.</summary>
    private static async Task<NpgsqlTransaction> BeginAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            return await connection.BeginTransactionAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ScriptExecutionException(DescribeFailedTransaction(exception, statement: null, committing: false), exception);
        }
    }

    /// <summary>
    /// A failure of the transaction that is not the server's answer to a statement (G-451): the connection was lost, the session was ended, or the commit failed. Nothing was
    /// applied unless the commit had been sent and its answer never came: then the server may have done either, and only the database can say which.
    /// </summary>
    internal static PublishFailure DescribeFailedTransaction(Exception exception, string? statement, bool committing)
    {
        var server = exception as PostgresException;
        var message = new System.Text.StringBuilder(DescribeError(exception));
        if (server is not null && ShownDetail(server) is { } detail)
        {
            message.Append($"{Environment.NewLine}  Detail: {detail}");
        }

        if (!string.IsNullOrWhiteSpace(server?.Hint))
        {
            message.Append($"{Environment.NewLine}  Hint: {server.Hint}");
        }

        if (statement is not null)
        {
            message.Append($"{Environment.NewLine}  The statement that was running: {UnmodeledStatementSnippet(statement)}");
        }

        // An ERROR is the server's answer: the commit was refused (a deferred constraint). FATAL and PANIC end the session, as a lost connection does.
        message.Append(committing && server?.InvariantSeverity != "ERROR"
            ? $"{Environment.NewLine}  This happened during the COMMIT, so the transaction may have been committed, whole, or rolled back."
                + $"{Environment.NewLine}  Run pgproj diff to see which, or publish again: it does what is left."
            : $"{Environment.NewLine}  Nothing was applied: the script was rolled back.");
        return new PublishFailure(
            message.ToString(),
            server?.SqlState,
            server is null ? null : ShownDetail(server),
            string.IsNullOrWhiteSpace(server?.Hint) ? null : server.Hint,
            statement is null ? null : UnmodeledStatementSnippet(statement),
            AfterCommit: false,
            []);
    }

    /// <summary>
    /// The error in one line: the server's <c>SQLSTATE: message</c>, or what the driver says with its cause, which is where the reason is (<c>Exception while reading from
    /// stream</c> is all it says itself).
    /// </summary>
    internal static string DescribeError(Exception exception) => exception switch
    {
        PostgresException server => $"{server.SqlState}: {server.MessageText}",
        NpgsqlException { InnerException: TimeoutException } => "the server did not answer within the connection string's Command Timeout",
        NpgsqlException { InnerException: { } cause } => $"the connection to the server was lost: {exception.Message.TrimEnd('.')} ({cause.Message.TrimEnd('.')})",
        NpgsqlException => $"the connection to the server was lost: {exception.Message.TrimEnd('.')}",
        _ => exception.Message,
    };

    /// <summary>
    /// Runs the statements <c>publish --concurrently</c> leaves for after the commit (G-271), one at a time, each in a transaction of its own (<c>CREATE INDEX CONCURRENTLY</c>
    /// cannot run in a transaction block), with <paramref name="lockTimeout"/> set for the session. When one fails, its <see cref="AfterCommitStep.CleanupSql"/> drops what it
    /// was building, and the error names the step, PostgreSQL's error, and the steps not done; what was committed before stays. A lost connection is reported the same way
    /// (G-451), and one lost after the last step, when only the session's settings are left to put back, is no failure.
    /// </summary>
    public static async Task ExecuteAfterCommitAsync(
        NpgsqlConnection connection, IReadOnlyList<AfterCommitStep> steps, string? lockTimeout, IReadOnlyList<string>? sessionSearchPath, Action<string> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(progress);

        if (steps.Count == 0)
        {
            return;
        }

        // A step for an object written in CREATE SCHEMA s runs with s first on the search path, and the session's path is put back after the run of them (G-416).
        string? elementSchema = null;
        try
        {
            for (var index = 0; index < steps.Count; index++)
            {
                var step = steps[index];
                progress($"[{index + 1}/{steps.Count}] {step.Description}");
                var started = false;
                try
                {
                    if (index == 0 && lockTimeout is not null)
                    {
                        await RunAsync(connection, $"SET lock_timeout = '{lockTimeout}'", cancellationToken);
                    }

                    if (!string.Equals(step.SchemaElementOf, elementSchema, StringComparison.Ordinal))
                    {
                        if (elementSchema is not null)
                        {
                            elementSchema = null;
                            await RunAsync(connection, SchemaElementSession.LeaveStatement(sessionSearchPath), cancellationToken);
                        }

                        if (step.SchemaElementOf is { } schema)
                        {
                            elementSchema = schema;
                            await RunAsync(connection, SchemaElementSession.EnterStatement(schema, sessionSearchPath), cancellationToken);
                        }
                    }

                    started = true;
                    await RunAsync(connection, step.Sql, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    var server = exception as PostgresException;
                    var lost = connection.State != System.Data.ConnectionState.Open;
                    var cleanup = string.Empty;
                    if (lost)
                    {
                        cleanup = started
                            ? $"{Environment.NewLine}  The connection is gone, so it is not known whether the statement finished"
                                + (step.CleanupSql is null ? "." : ", and what it was building could not be dropped: the next publish deals with it.")
                            : string.Empty;
                    }
                    else if (step is { CleanupSql: not null, CleanupDropsFinished: true }
                        && (exception is NpgsqlException { InnerException: TimeoutException }
                            || server?.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.QueryCanceled))
                    {
                        // The index is finished and nothing is wrong with it (G-452): building it again could take hours.
                        cleanup = $"{Environment.NewLine}  Kept the finished index: the next publish --concurrently uses it.";
                    }
                    else if (step.CleanupSql is not null)
                    {
                        try
                        {
                            await RunAsync(connection, step.CleanupSql, CancellationToken.None);
                            cleanup = $"{Environment.NewLine}  Dropped what it was building: {UnmodeledStatementSnippet(step.CleanupSql)}";
                        }
                        catch (Exception cleanupException)
                        {
                            cleanup = $"{Environment.NewLine}  Could not drop what it was building ({cleanupException.Message}); drop it yourself: {UnmodeledStatementSnippet(step.CleanupSql)}";
                        }
                    }

                    var error = server?.SqlState == PostgresErrorCodes.LockNotAvailable && lockTimeout is not null
                        ? $"a lock was not granted within --lock-timeout {lockTimeout}"
                        : DescribeError(exception);
                    var detail = server is not null && ShownDetail(server) is { } shown ? $"{Environment.NewLine}  Detail: {shown}" : string.Empty;
                    var notDone = steps.Skip(index).Select(static remaining => remaining.Description).ToArray();
                    throw new ScriptExecutionException(
                        new PublishFailure(
                            $"step {index + 1} of {steps.Count} after the commit failed ({step.Description}): {error}{detail}"
                            + $"{Environment.NewLine}  {(lost && started ? "The statement that was running" : "The statement that failed")}: {UnmodeledStatementSnippet(step.Sql)}{cleanup}"
                            + $"{Environment.NewLine}  The transaction and the steps before this one were committed. Not done:{string.Concat(notDone.Select(static description => $"{Environment.NewLine}    {description}"))}"
                            + $"{Environment.NewLine}  Run pgproj publish --execute --concurrently again to do the rest.",
                            server?.SqlState,
                            server is null ? null : ShownDetail(server),
                            string.IsNullOrWhiteSpace(server?.Hint) ? null : server.Hint,
                            UnmodeledStatementSnippet(step.Sql),
                            AfterCommit: true,
                            notDone),
                        exception);
                }
            }
        }
        finally
        {
            // The session's settings go back whether the steps ended or one failed. A connection that broke has none to put back, and must not hide the error, or make a
            // failure of a publish that did everything (G-451).
            if (elementSchema is not null)
            {
                await TryRunAsync(connection, SchemaElementSession.LeaveStatement(sessionSearchPath));
            }

            if (lockTimeout is not null)
            {
                await TryRunAsync(connection, "RESET lock_timeout");
            }
        }
    }

    /// <summary>
    /// A failure with every variable's value (G-336) masked as <c>*****</c>, as written and as SQL quotes it (<c>'</c> doubled): the server's message, detail,
    /// or hint may quote what it was sent. The longest values first, so one that holds another is masked whole.
    /// </summary>
    internal static PublishFailure MaskValues(PublishFailure failure, IReadOnlyDictionary<string, string> variables)
    {
        if (variables.Count == 0)
        {
            return failure;
        }

        var values = variables.Values
            .Where(static value => value.Length > 0)
            .SelectMany(static value => new[] { value, value.Replace("'", "''", StringComparison.Ordinal), value.Replace("\"", "\"\"", StringComparison.Ordinal) })
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(static value => value.Length)
            .ToArray();
        string? Mask(string? text) => text is null ? null : values.Aggregate(text, static (masked, value) => masked.Replace(value, "*****", StringComparison.Ordinal));
        return failure with
        {
            Message = Mask(failure.Message)!,
            Detail = Mask(failure.Detail),
            Hint = Mask(failure.Hint),
            Statement = Mask(failure.Statement),
        };
    }

    /// <summary>One statement outside any transaction block: a batch of one command, which Npgsql does not wrap in one.</summary>
    private static async Task RunAsync(NpgsqlConnection connection, string statement, CancellationToken cancellationToken)
    {
        await using var batch = new NpgsqlBatch(connection) { BatchCommands = { new NpgsqlBatchCommand(statement) } };
        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>As <see cref="RunAsync"/>, for a statement that only puts a session's setting back: its failure is not reported.</summary>
    private static async Task TryRunAsync(NpgsqlConnection connection, string statement)
    {
        try
        {
            await RunAsync(connection, statement, CancellationToken.None);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The server's detail with any password masked, or null when it gave none or the connection string redacts it.</summary>
    private static string? ShownDetail(PostgresException exception)
        => !string.IsNullOrWhiteSpace(exception.Detail) && !exception.Detail.StartsWith("Detail redacted", StringComparison.Ordinal)
            ? SecretRedactor.Redact(exception.Detail)
            : null;

    /// <summary>
    /// The error of a statement that failed in <c>publish --execute</c> (G-279): the server's <c>SQLSTATE: message</c> first, as before, then its detail
    /// (when the connection string does not leave it out), its hint, and the statement, as one short line with any password masked.
    /// </summary>
    public static string DescribeFailedStatement(PostgresException exception, string statement)
    {
        var message = new System.Text.StringBuilder($"{exception.SqlState}: {exception.MessageText}");
        if (ShownDetail(exception) is { } detail)
        {
            message.Append($"{Environment.NewLine}  Detail: {detail}");
        }

        if (!string.IsNullOrWhiteSpace(exception.Hint))
        {
            message.Append($"{Environment.NewLine}  Hint: {exception.Hint}");
        }

        message.Append($"{Environment.NewLine}  The statement that failed: {UnmodeledStatementSnippet(statement)}");
        message.Append($"{Environment.NewLine}  Nothing was applied: the script was rolled back.");
        return message.ToString();
    }

    /// <summary>A statement as one short line, with any password masked (G-142) and its whole-line <c>--</c> comments left out (G-279), for an error message.</summary>
    private static string UnmodeledStatementSnippet(string statement)
    {
        var code = string.Join('\n', statement.Split('\n').Where(static line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal)));
        var line = System.Text.RegularExpressions.Regex.Replace(SecretRedactor.Redact(code), @"\s+", " ").Trim();
        return PgProj.Parser.TextClipping.Shorten(line, 120);
    }
}
