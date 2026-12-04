using Npgsql;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-358 against a real server: <c>diff</c> renders each rule, policy, and trigger in a transaction of its own, so while it waits for one table's lock it holds no
/// lock on the table it rendered before; and it waits as long as <c>--lock-timeout</c> says, then compares the object without the rendering.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RenderingLockTimeoutEndToEndTests
{
    private const string Function = "CREATE FUNCTION public.on_change() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$;\n";

    [TestMethod]
    [DataRow("CREATE RULE {0}_r AS ON INSERT TO public.{0} DO ALSO NOTIFY {0};\n", DisplayName = "rule")]
    [DataRow("ALTER TABLE public.{0} ENABLE ROW LEVEL SECURITY; CREATE POLICY {0}_p ON public.{0} USING (n > 0);\n", DisplayName = "policy")]
    [DataRow("CREATE TRIGGER {0}_t AFTER UPDATE ON public.{0} FOR EACH ROW WHEN ((OLD.n, OLD.m) IS DISTINCT FROM (NEW.n, NEW.m)) EXECUTE FUNCTION public.on_change();\n", DisplayName = "trigger")]
    public async Task WhileWaitingForOneTableItHoldsNoLockOnTheTableItRenderedBefore(string objectOn)
    {
        var databaseName = await CreateDatabaseAsync("g358h");
        var projectDirectory = CreateProjectDirectory("g358h");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Function + Table("a") + Table("b") + string.Format(System.Globalization.CultureInfo.InvariantCulture, objectOn, "a")
                + string.Format(System.Globalization.CultureInfo.InvariantCulture, objectOn, "b"));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            // Another session reads b in an open transaction: rendering b's object waits for it, after a's was rendered.
            await using var reader = await OpenLockingAsync(connectionString, "b");
            var diff = RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--lock-timeout", "30s");
            Assert.IsTrue(await WaitForAsync(connectionString, "SELECT count(*) FROM pg_locks WHERE relation = 'public.b'::regclass AND NOT granted"), "diff never waited for b");

            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*) FROM pg_locks WHERE relation = 'public.a'::regclass AND mode = 'AccessExclusiveLock'"), "a is still locked");

            await reader.DisposeAsync();
            var finished = await diff;
            Assert.AreEqual(0, finished.ExitCode, finished.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ItWaitsAsLongAsTheLockTimeoutSaysThenComparesWithoutTheRendering()
    {
        var databaseName = await CreateDatabaseAsync("g358w");
        var projectDirectory = CreateProjectDirectory("g358w");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            // A row comparison: without the server's rendering it reads as changed (G-352), which shows whether the rendering was made.
            WriteSchema(projectDirectory, Function + Table("a") + "CREATE TRIGGER a_t AFTER UPDATE ON public.a FOR EACH ROW WHEN ((OLD.n, OLD.m) IS DISTINCT FROM (NEW.n, NEW.m)) EXECUTE FUNCTION public.on_change();\n");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            // Held until diff has waited 3 seconds: past the default 2 seconds, the trigger is compared without its rendering, and diff says so.
            await using (var reader = await OpenLockingAsync(connectionString, "a"))
            {
                var defaultWait = RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
                var released = ReleaseOnceWaitedAsync(reader, connectionString, "a", TimeSpan.FromSeconds(3));
                var gaveUp = await defaultWait;
                await released;
                Assert.AreEqual(2, gaveUp.ExitCode, "the default wait gave up, so the trigger read as changed: " + gaveUp.Output);
                StringAssert.Contains(gaveUp.Output, "Compared without the server's rendering, because another session held a lock for longer than 2s");
                StringAssert.Contains(gaveUp.Output, "trigger \"a_t\" on \"public\".\"a\"");
            }

            // The same, with --lock-timeout 30s: it waits, renders, and finds nothing.
            await using (var reader = await OpenLockingAsync(connectionString, "a"))
            {
                var longWait = RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code", "--lock-timeout", "30s");
                var released = ReleaseOnceWaitedAsync(reader, connectionString, "a", TimeSpan.FromSeconds(3));
                var found = await longWait;
                await released;
                Assert.AreEqual(0, found.ExitCode, found.Output);
                Assert.DoesNotContain("Compared without the server's rendering", found.Output);
            }

            // publish --lock-timeout bounds the renderings too: 30s waits them out, and the plan changes nothing.
            await using (var reader = await OpenLockingAsync(connectionString, "a"))
            {
                var plan = RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--lock-timeout", "30s");
                var released = ReleaseOnceWaitedAsync(reader, connectionString, "a", TimeSpan.FromSeconds(3));
                var planned = await plan;
                await released;
                Assert.AreEqual(0, planned.ExitCode, planned.Output);
                Assert.DoesNotContain("DROP TRIGGER", planned.Output);
                Assert.DoesNotContain("Compared without the server's rendering", planned.Output);
            }

            // ... and without it, publish waits the default 2 seconds, warns, and its plan recreates the trigger.
            await using (var reader = await OpenLockingAsync(connectionString, "a"))
            {
                var plan = RunAsync("publish", "--project", projectFile, "--target-connection", connectionString);
                var released = ReleaseOnceWaitedAsync(reader, connectionString, "a", TimeSpan.FromSeconds(3));
                var planned = await plan;
                await released;
                Assert.AreEqual(0, planned.ExitCode, planned.Output);
                StringAssert.Contains(planned.Output, "The script may drop and create it again for nothing.");
            }
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AfterOneRenderingOnABusyTableGivesUpTheOthersOnItAreNotWaitedFor()
    {
        var databaseName = await CreateDatabaseAsync("g358s");
        var projectDirectory = CreateProjectDirectory("g358s");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Table("a") + "ALTER TABLE public.a ENABLE ROW LEVEL SECURITY;\n"
                + "CREATE POLICY p1 ON public.a USING (n > 0);\nCREATE POLICY p2 ON public.a USING (n > 1);\nCREATE POLICY p3 ON public.a USING (n > 2);\n");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            // Held for the whole diff: the first policy waits 3 seconds and gives up; the other two are not waited for (all three would take 9). Timed from
            // when the first wait began, so the time diff takes to start does not count.
            await using var reader = await OpenLockingAsync(connectionString, "a");
            var running = RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--lock-timeout", "3s", "--format", "json");
            Assert.IsTrue(await WaitForAsync(connectionString, "SELECT count(*) FROM pg_locks WHERE relation = 'public.a'::regclass AND NOT granted"), "diff never waited for a");
            var waitBegan = DateTime.UtcNow;
            var diff = await running;
            var elapsed = DateTime.UtcNow - waitBegan;

            Assert.AreEqual(0, diff.ExitCode, diff.Output);
            StringAssert.Contains(diff.Output, "policy \"p1\" on \"public\".\"a\"; policy \"p2\" on \"public\".\"a\"; policy \"p3\" on \"public\".\"a\"");
            StringAssert.Contains(diff.Output, "\"renderingLockWaits\": [");
            Assert.IsLessThan(6.0, elapsed.TotalSeconds, "waited for more than one policy");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AColumnRenameOnABusyTableIsWaitedForOnceAndItsTriggersAreNotWaitedForAfter()
    {
        var databaseName = await CreateDatabaseAsync("g358r");
        var projectDirectory = CreateProjectDirectory("g358r");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string Trigger = "CREATE TRIGGER a_t AFTER UPDATE ON public.a FOR EACH ROW WHEN ((OLD.n, OLD.m) IS DISTINCT FROM (NEW.n, NEW.m)) EXECUTE FUNCTION public.on_change();\n";
            WriteSchema(projectDirectory, "CREATE TABLE public.a (id int PRIMARY KEY, n int, m int, x int, y int, z int);\n" + Function + Trigger + "CREATE VIEW public.v AS SELECT id, x, y, z FROM public.a;\n");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            // The project renames three columns of a; the view uses the new names. The table is the file's first statement: a rename annotation in a table
            // after another statement or a comment is not read (a gap of its own).
            WriteSchema(projectDirectory, "CREATE TABLE public.a (id int PRIMARY KEY, n int, m int,\n  -- @renamed-from: x\n  x2 int,\n  -- @renamed-from: y\n  y2 int,\n  -- @renamed-from: z\n  z2 int);\n"
                + Function + Trigger + "CREATE VIEW public.v AS SELECT id, x2, y2, z2 FROM public.a;\n");

            // Held for the whole diff: the first rename waits 3 seconds and gives up; the other two renames and the trigger on a are not waited for (each
            // rename waiting would take 9 seconds, and the trigger 3 more).
            await using var reader = await OpenLockingAsync(connectionString, "a");
            var running = RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--lock-timeout", "3s");
            Assert.IsTrue(await WaitForAsync(connectionString, "SELECT count(*) FROM pg_locks WHERE relation = 'public.a'::regclass AND NOT granted"), "diff never waited for a");
            var waitBegan = DateTime.UtcNow;
            var diff = await running;
            var elapsed = DateTime.UtcNow - waitBegan;

            Assert.AreEqual(0, diff.ExitCode, diff.Output);
            StringAssert.Contains(diff.Output, "the views that use the column renamed by ALTER TABLE \"public\".\"a\" RENAME COLUMN \"x\" TO \"x2\"");
            StringAssert.Contains(diff.Output, "the views that use the column renamed by ALTER TABLE \"public\".\"a\" RENAME COLUMN \"y\" TO \"y2\"");
            StringAssert.Contains(diff.Output, "trigger \"a_t\" on \"public\".\"a\"");
            Assert.IsLessThan(6.0, elapsed.TotalSeconds, "waited for more than the first rename");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static string Table(string name) => $"CREATE TABLE public.{name} (id int PRIMARY KEY, n int, m int);\n";

    /// <summary>A session that reads <paramref name="table"/> in an open transaction (<c>ACCESS SHARE</c>), so a rendering that drops something on it waits.</summary>
    private static async Task<NpgsqlConnection> OpenLockingAsync(string connectionString, string table)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"BEGIN; LOCK TABLE public.{table} IN ACCESS SHARE MODE;", connection);
        await command.ExecuteNonQueryAsync();
        return connection;
    }

    /// <summary>
    /// Closes <paramref name="connection"/> once a session has waited <paramref name="held"/> for a lock on <paramref name="table"/>, so a wait is measured from
    /// when it began, not from when the command started.
    /// </summary>
    private static async Task ReleaseOnceWaitedAsync(NpgsqlConnection connection, string connectionString, string table, TimeSpan held)
    {
        Assert.IsTrue(await WaitForAsync(connectionString, $"SELECT count(*) FROM pg_locks WHERE relation = 'public.{table}'::regclass AND NOT granted"), $"nothing waited for {table}");
        await Task.Delay(held);
        await connection.CloseAsync();
    }

    /// <summary>Polls <paramref name="countSql"/> until it is above zero, for up to 20 seconds.</summary>
    private static async Task<bool> WaitForAsync(string connectionString, string countSql)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (await ScalarTextAsync(connectionString, countSql) != "0")
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }
}
