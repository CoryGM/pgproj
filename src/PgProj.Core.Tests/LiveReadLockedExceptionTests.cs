namespace PgProj.Core.Tests;

/// <summary>
/// G-399: a read of the live database that waited out its lock timeout says which tables another session locked, how long it waited, and to run it again
/// (with a longer <c>--lock-timeout</c> where the command has one). The read against a real server is in <c>LiveReadLockEndToEndTests</c>.
/// </summary>
[TestClass]
public sealed class LiveReadLockedExceptionTests
{
    [TestMethod]
    public void OneHeldTableIsNamedWithTheWaitAndTheOption()
    {
        // Act
        var message = LiveReadLockedException.Describe(["public.orders"], [], "2s", "--lock-timeout");

        // Assert
        Assert.AreEqual(
            "the database could not be read, because another session holds a lock on public.orders (ACCESS EXCLUSIVE) that was not released within 2s. "
                + "Run it again once the lock is released, or with a longer --lock-timeout.",
            message);
    }

    [TestMethod]
    public void SeveralHeldTablesAreListed()
    {
        // Act
        var message = LiveReadLockedException.Describe(["app.a", "public.\"Mixed\""], [], "500ms", "--lock-timeout");

        // Assert
        StringAssert.StartsWith(message, "the database could not be read, because other sessions hold locks on app.a, public.\"Mixed\" (ACCESS EXCLUSIVE) that were not released within 500ms.");
    }

    [TestMethod]
    public void ATableAnotherSessionWaitsForSaysTheReadQueuedBehindIt()
    {
        // Act
        var message = LiveReadLockedException.Describe([], ["public.a"], "1s", "--lock-timeout");

        // Assert
        StringAssert.StartsWith(message, "the database could not be read, because another session is waiting for a lock on public.a (ACCESS EXCLUSIVE), and the read waited behind it for 1s.");
    }

    [TestMethod]
    public void HeldAndAwaitedTablesAreBothNamed()
    {
        // Act
        var message = LiveReadLockedException.Describe(["public.a"], ["public.b", "public.c"], "1s", "--lock-timeout");

        // Assert
        StringAssert.Contains(message, "another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 1s; and other sessions are waiting for locks on public.b, public.c (ACCESS EXCLUSIVE), and the read waited behind them for 1s.");
    }

    [TestMethod]
    public void WithoutTheTablesTheLockIsStillTheReason()
    {
        // Act: the lock was released before the tables could be looked up.
        var message = LiveReadLockedException.Describe([], [], "2s", "--lock-timeout");

        // Assert
        StringAssert.StartsWith(message, "the database could not be read, because a lock another session holds on a table was not released within 2s.");
    }

    [TestMethod]
    public void ACommandWithoutTheOptionOnlySaysToRunItAgain()
    {
        // Act: init and document have no --lock-timeout.
        var message = LiveReadLockedException.Describe(["public.a"], [], "2s", null);

        // Assert
        StringAssert.EndsWith(message, "within 2s. Run it again once the lock is released.");
        Assert.DoesNotContain("--lock-timeout", message);
    }

    [TestMethod]
    public void TheExceptionKeepsWhatItWasMadeOf()
    {
        // Act
        var exception = new LiveReadLockedException(["public.a"], [], "2s", "--lock-timeout", null);
        var unknown = new LiveReadLockedException([], [], "2s", null, null);

        // Assert
        Assert.AreEqual(LiveReadLockedException.Describe(["public.a"], [], "2s", "--lock-timeout"), exception.Message);
        Assert.IsFalse(exception.TablesUnknown);
        Assert.IsTrue(unknown.TablesUnknown);
    }
}
