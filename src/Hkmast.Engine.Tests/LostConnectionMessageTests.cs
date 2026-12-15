using Npgsql;

namespace Hkmast.Engine.Tests;

/// <summary>
/// G-451: a publish that lost its connection said only what the driver said (<c>Exception while reading from stream</c>, <c>Connection is not open</c>), not the statement, nor
/// what had been applied. During the <c>COMMIT</c> that is unknown, and the message says so.
/// </summary>
[TestClass]
public sealed class LostConnectionMessageTests
{
    private static readonly NpgsqlException Lost = new("Exception while reading from stream", new EndOfStreamException("Attempted to read past the end of the stream."));

    [TestMethod]
    public void AConnectionLostInTheTransactionNamesTheStatementAndThatNothingWasApplied()
    {
        var failure = ScriptExecution.DescribeFailedTransaction(Lost, "ALTER TABLE \"public\".\"t\"\n    ADD COLUMN \"a\" int;", committing: false);

        var lines = failure.Message.Split(Environment.NewLine);
        Assert.AreEqual("the connection to the server was lost: Exception while reading from stream (Attempted to read past the end of the stream)", lines[0]);
        Assert.AreEqual("  The statement that was running: ALTER TABLE \"public\".\"t\" ADD COLUMN \"a\" int;", lines[1]);
        Assert.AreEqual("  Nothing was applied: the script was rolled back.", lines[2]);
        Assert.IsNull(failure.SqlState);
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" ADD COLUMN \"a\" int;", failure.Statement);
    }

    [TestMethod]
    public void AConnectionLostDuringTheCommitSaysTheOutcomeIsNotKnown()
    {
        var ended = new PostgresException("terminating connection due to administrator command", "FATAL", "FATAL", "57P01");

        foreach (var exception in (Exception[])[Lost, ended])
        {
            var message = ScriptExecution.DescribeFailedTransaction(exception, statement: null, committing: true).Message;

            StringAssert.Contains(message, "may have been committed, whole, or rolled back");
            StringAssert.Contains(message, "Run hkmast diff to see which");
            Assert.DoesNotContain("Nothing was applied", message);
        }
    }

    [TestMethod]
    public void ACommitTheServerRefusedAppliedNothing()
    {
        // The severity is translated with lc_messages; the invariant one is not.
        var refused = new PostgresException("insert or update on table \"c\" violates foreign key constraint \"c_fkey\"", "FEHLER", "ERROR", "23503");

        var failure = ScriptExecution.DescribeFailedTransaction(refused, statement: null, committing: true);

        StringAssert.StartsWith(failure.Message, "23503: insert or update on table");
        StringAssert.Contains(failure.Message, "Nothing was applied: the script was rolled back.");
        Assert.DoesNotContain("may have been committed", failure.Message);
    }

    [TestMethod]
    public void ATimeoutIsNamedForWhatItIs()
        => Assert.AreEqual(
            "the server did not answer within the connection string's Command Timeout",
            ScriptExecution.DescribeError(new NpgsqlException("Exception while reading from stream", new TimeoutException("Timeout during reading attempt"))));
}
