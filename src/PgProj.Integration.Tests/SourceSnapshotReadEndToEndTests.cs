using Npgsql;
using PgProj.Engine;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-404 against a real server: a source database (<c>--source-connection</c>) is read in one consistent state, a snapshot one connection exports, but in short
/// transactions that import it on a second, so a lock the read takes (<c>ACCESS SHARE</c>, from the functions that render a definition) lasts one step of the read,
/// not the whole read. To catch the read in the middle, a session holds <c>ACCESS EXCLUSIVE</c> on a table that only a later step renders (its trigger), so
/// the read waits there, having rendered the view <c>public.v</c>, which locks the table it reads, <c>public.a</c>, in an earlier step.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SourceSnapshotReadEndToEndTests
{
    /// <summary>Long enough for any run here; a run that reaches it is the defect.</summary>
    private static readonly TimeSpan RunBound = TimeSpan.FromSeconds(120);

    // Rendering the view takes ACCESS SHARE on public.a; public.late is first locked by its trigger's WHEN, rendered in a later step, so the read waits there.
    private const string Schema = """
        CREATE TABLE public.a (id int PRIMARY KEY, n int DEFAULT 1 CHECK (n > 0));
        CREATE INDEX a_n ON public.a ((n + 1));
        CREATE VIEW public.v AS SELECT id, n FROM public.a;
        CREATE TABLE public.late (id int);
        CREATE FUNCTION public.late_touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER late_touch BEFORE INSERT ON public.late FOR EACH ROW WHEN (NEW.id > 0) EXECUTE FUNCTION public.late_touch();
        """;

    [TestMethod]
    public async Task AnAlterTableOnTheSourceIsNotBlockedWhileTheReadGoesOn()
    {
        await WhileTheSourceReadWaitsAsync("g404a", async (source, readerPid) =>
        {
            // The read has rendered public.v, which locks public.a (ACCESS SHARE), and holds no lock on it now.
            Assert.AreEqual(
                "0",
                await ScalarTextAsync(source, $"SELECT count(*) FROM pg_catalog.pg_locks WHERE pid = {readerPid} AND relation = 'public.a'::regclass"),
                "the read still holds a lock on public.a, which an earlier step of it rendered");

            // So a change to it goes through at once, not after the whole read.
            await ExecuteAsync(source, "SET lock_timeout = '5s'; ALTER TABLE public.a ADD COLUMN extra int;");
            Assert.AreEqual("1", await ScalarTextAsync(source, "SELECT count(*) FROM pg_catalog.pg_attribute WHERE attrelid = 'public.a'::regclass AND attname = 'extra'"));
        },
        // The change committed while the read went on is detected (G-413): the lock was not the only thing the ALTER TABLE did.
        finish: AssertTheSourceChangedAsync);
    }

    [TestMethod]
    public async Task AChangeCommittedOnTheSourceDuringTheReadIsReportedNotHalfSeen()
    {
        await WhileTheSourceReadWaitsAsync("g404c", async (source, _) =>
        {
            // A column and a policy that uses it, in one transaction. The table was read before it, the policies are read after: a read that saw the policy and
            // not the column would describe a state the source was never in. The read sees neither (the snapshot), and the run says the source changed (G-413).
            await ExecuteAsync(
                source,
                """
                SET lock_timeout = '5s';
                BEGIN;
                ALTER TABLE public.a ADD COLUMN x int;
                CREATE POLICY a_x ON public.a USING (x > 0);
                COMMIT;
                """);
            Assert.AreEqual("1", await ScalarTextAsync(source, "SELECT count(*) FROM pg_catalog.pg_policy WHERE polname = 'a_x'"));
        },
        finish: AssertTheSourceChangedAsync);
    }

    [TestMethod]
    public async Task EveryKindIsReadInTheExportedSnapshot()
    {
        // Objects of every kind made after the snapshot was exported, and changes to objects it has: a kind read outside the snapshot would show them.
        var databaseName = await CreateDatabaseAsync("g404k");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Schema);
            var loader = new PgProj.Core.LiveDatabaseModelLoader(new PgProj.Parser.PgQueryParser(), new PgProj.Semantics.SemanticBuilder());
            var cancellationToken = TestContext.CancellationToken;
            PgProj.Core.ScaffoldResult before;
            await using (var first = await OpenAsync(connectionString))
            {
                before = await loader.ScaffoldAsync(first, cancellationToken, new PgProj.Core.ScaffoldOptions());
            }

            await using var exporter = await OpenAsync(connectionString);
            await using var reader = await OpenAsync(connectionString);
            PgProj.Core.ScaffoldResult during;
            int steps;
            await using (var snapshot = await PgProj.Core.LiveReadSnapshot.ExportAsync(exporter, cancellationToken))
            {
                await ExecuteAsync(
                    connectionString,
                    """
                    CREATE SCHEMA later;
                    CREATE TYPE later.mood AS ENUM ('ok');
                    CREATE SEQUENCE later.s;
                    CREATE TABLE later.t (id int PRIMARY KEY DEFAULT nextval('later.s'), m later.mood CHECK (m IS NOT NULL));
                    CREATE INDEX t_m ON later.t (m);
                    CREATE VIEW later.v AS SELECT id FROM later.t;
                    CREATE FUNCTION later.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
                    CREATE TRIGGER t_f BEFORE INSERT ON later.t FOR EACH ROW EXECUTE FUNCTION later.f();
                    ALTER TABLE later.t ENABLE ROW LEVEL SECURITY;
                    CREATE POLICY t_p ON later.t USING (id > 0);
                    CREATE RULE t_r AS ON UPDATE TO later.t DO ALSO NOTIFY t;
                    CREATE AGGREGATE later.agg(int) (SFUNC = int4pl, STYPE = int);
                    CREATE OPERATOR later.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = int4eq);
                    CREATE COLLATION later.c (provider = icu, locale = 'und');
                    CREATE STATISTICS later.st ON id, m FROM later.t;
                    CREATE TEXT SEARCH CONFIGURATION later.ts (COPY = pg_catalog.simple);
                    CREATE PUBLICATION later_pub FOR TABLE later.t;
                    CREATE FOREIGN DATA WRAPPER later_fdw;
                    GRANT SELECT ON public.a TO PUBLIC;
                    COMMENT ON TABLE public.a IS 'later';
                    ALTER TABLE public.a ADD COLUMN later int;
                    """);
                during = await loader.ScaffoldAsync(reader, cancellationToken, new PgProj.Core.ScaffoldOptions(), snapshot);
                steps = snapshot.Steps;
            }

            CollectionAssert.AreEqual(
                before.Files.Select(static file => file.RelativePath + "\n" + file.Content).ToArray(),
                during.Files.Select(static file => file.RelativePath + "\n" + file.Content).ToArray(),
                "the read in the snapshot is the database as it was when the snapshot was exported");
            CollectionAssert.AreEqual(before.ModeledSchemas.ToArray(), during.ModeledSchemas.ToArray());
            CollectionAssert.AreEqual(before.ClusterWideObjects.Select(static item => item.ToString()).ToArray(), during.ClusterWideObjects.Select(static item => item.ToString()).ToArray());
            CollectionAssert.AreEqual(before.UnsupportedObjects.Select(static item => item.ToString()).ToArray(), during.UnsupportedObjects.Select(static item => item.ToString()).ToArray());
            Assert.IsGreaterThan(20, steps, "each kind of object is read in a short transaction of its own");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    public async Task AViewAlteredAndATableAddedDuringTheReadIsReportedAsTheSourceChanging()
    {
        await WhileTheSourceReadWaitsAsync(
            "g413v",
            async (source, _) =>
            {
                await ExecuteAsync(source, "SET lock_timeout = '5s'; CREATE OR REPLACE VIEW public.v AS SELECT id, n, n + 1 AS next FROM public.a; CREATE TABLE public.added (id int);");
            },
            finish: AssertTheSourceChangedAsync);
    }

    [TestMethod]
    public async Task AViewDroppedDuringTheReadIsReportedAsTheSourceChanging()
    {
        await WhileTheSourceReadWaitsAsync(
            "g413d",
            async (source, _) =>
            {
                await ExecuteAsync(source, "SET lock_timeout = '5s'; DROP VIEW public.v;");
            },
            finish: AssertTheSourceChangedAsync);
    }

    [TestMethod]
    public async Task AnObjectDroppedWhileALaterStepPrintsItIsReportedAsTheSourceChanging()
    {
        // The policy is read after the wait, in a step of its own: its table is dropped before then, so printing its qualification (pg_get_expr) reads a catalog
        // that no longer has the table. Whatever the server or the read does then (an empty text, an error), the run says the source changed.
        await WhileTheSourceReadWaitsAsync(
            "g413p",
            async (source, _) =>
            {
                await ExecuteAsync(source, "SET lock_timeout = '5s'; DROP TABLE public.pol;");
            },
            finish: AssertTheSourceChangedAsync,
            schema: Schema + "CREATE TABLE public.pol (id int); ALTER TABLE public.pol ENABLE ROW LEVEL SECURITY; CREATE POLICY pol_p ON public.pol USING (id > 0);");
    }

    [TestMethod]
    public async Task AnalyzeAndVacuumDuringTheReadAreNotAChange()
    {
        // The source is quiet as far as its definitions go: statistics, page counts, and frozen rows change in place, with no new row version. (Not public.late: the test holds it.)
        await WhileTheSourceReadWaitsAsync("g413q", async (source, _) =>
        {
            await ExecuteAsync(source, "INSERT INTO public.a (id) SELECT g FROM generate_series(1, 500) g");
            await ExecuteAsync(source, "ANALYZE public.a");
            await ExecuteAsync(source, "VACUUM public.a");
            await ExecuteAsync(source, "VACUUM (FREEZE, ANALYZE) public.a");
            await ExecuteAsync(source, "VACUUM pg_catalog.pg_class");
            await ExecuteAsync(source, "VACUUM pg_catalog.pg_attribute");
        });
    }

    [TestMethod]
    public async Task FreezingTheCatalogsAndAnalyzingEverythingIsNotAChange()
    {
        // VACUUM (FREEZE) freezes the catalogs' rows and ANALYZE updates their statistics; neither gives a row a new xmin. The exporting transaction is open
        // throughout, and must not pin a buffer an aggressive VACUUM needs (it would wait for it: BufferPin), which the statement bound below catches.
        var databaseName = await CreateDatabaseAsync("g413f");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Schema);
            await ExecuteAsync(connectionString, "INSERT INTO public.a (id) SELECT g FROM generate_series(1, 2000) g");
            var cancellationToken = TestContext.CancellationToken;
            await using var exporter = await OpenAsync(connectionString);
            await using var reader = await OpenAsync(connectionString);
            await using var snapshot = await PgProj.Core.LiveReadSnapshot.ExportAsync(exporter, cancellationToken);

            foreach (var statement in new[]
            {
                "ANALYZE",
                "VACUUM",
                "VACUUM (FREEZE, ANALYZE)",
                "VACUUM (FREEZE) pg_catalog.pg_class",
                "VACUUM (FREEZE) pg_catalog.pg_attribute",
                "VACUUM (FREEZE) pg_catalog.pg_proc",
                "VACUUM (FREEZE) pg_catalog.pg_type",
                "VACUUM (FREEZE) pg_catalog.pg_constraint",
                "VACUUM (FREEZE) pg_catalog.pg_trigger",
                "VACUUM (FREEZE) pg_catalog.pg_depend",
                "VACUUM (FREEZE) pg_catalog.pg_index",
            })
            {
                var running = ExecuteAsync(connectionString, statement);
                await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(10), cancellationToken));
                if (!running.IsCompleted)
                {
                    var waiting = await ScalarTextAsync(connectionString, "SELECT coalesce(string_agg(wait_event_type || '/' || wait_event || ': ' || left(query, 40), ', '), '') FROM pg_catalog.pg_stat_activity WHERE datname = current_database() AND wait_event IS NOT NULL AND state = 'active'");
                    Assert.Fail($"{statement} did not finish in 10 s; waiting: {waiting}");
                }

                await running;
            }

            await snapshot.VerifyUnchangedAsync(reader, cancellationToken);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    public async Task ATemporaryTableAnotherSessionMakesDuringTheReadIsNotAChange()
    {
        await WhileTheSourceReadWaitsAsync("g413t", async (source, _) =>
        {
            await using var session = new NpgsqlConnection(source);
            await session.OpenAsync(TestContext.CancellationToken);
            await using var command = new NpgsqlCommand("CREATE TEMP TABLE scratch (id int PRIMARY KEY, note text); CREATE TEMP VIEW scratch_v AS SELECT id FROM scratch; DROP TABLE scratch CASCADE;", session);
            await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
        });
    }

    [TestMethod]
    public async Task BuildAndPublishFromASourceThatChangedDuringTheReadFailAsTheCompareDoes()
    {
        var changeIt = async (string source, int _) => await ExecuteAsync(source, "SET lock_timeout = '5s'; ALTER TABLE public.a ADD COLUMN extra int;");

        await WhileTheSourceReadWaitsAsync(
            "g413b",
            (source, _, _) => new PgProjEngine().BuildAsync(new BuildRequest { SourceConnectionString = source }, TestContext.CancellationToken),
            changeIt,
            async build =>
            {
                var result = await build;
                Assert.AreEqual(BuildStatus.ConnectionFailed, result.Status, result.Message);
                Assert.AreEqual(PgProj.Core.SourceChangedException.Describe(), result.Message);
            });

        await WhileTheSourceReadWaitsAsync(
            "g413u",
            (source, target, lockTimeout) => new PgProjEngine().PublishAsync(
                new PublishRequest { SourceConnectionString = source, TargetConnectionString = target, LockTimeout = lockTimeout, Mode = PublishMode.Execute },
                TestContext.CancellationToken),
            changeIt,
            async publish =>
            {
                var result = await publish;
                Assert.AreEqual(PublishStatus.ConnectionFailed, result.Status, result.Message);
                Assert.AreEqual(PgProj.Core.SourceChangedException.Describe(), result.Message);
            });
    }

    [TestMethod]
    public async Task AReadThatFailedWhileTheCatalogsChangedIsExplainedAndOneThatFailedOnAQuietSourceIsNot()
    {
        var databaseName = await CreateDatabaseAsync("g413e");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Schema);
            var cancellationToken = TestContext.CancellationToken;
            await using var exporter = await OpenAsync(connectionString);
            await using var reader = await OpenAsync(connectionString);
            await using var snapshot = await PgProj.Core.LiveReadSnapshot.ExportAsync(exporter, cancellationToken);
            var failure = new InvalidOperationException("could not open relation with OID 16385");

            // Quiet: the failure is not the source's change, so it is not explained as one, and the check passes.
            Assert.IsNull(await snapshot.ExplainAsync(reader, failure, cancellationToken));
            await snapshot.VerifyUnchangedAsync(reader, cancellationToken);

            await ExecuteAsync(connectionString, "CREATE TABLE public.changed (id int)");

            var explained = await snapshot.ExplainAsync(reader, failure, cancellationToken);
            Assert.IsNotNull(explained);
            Assert.AreSame(failure, explained.InnerException);
            CollectionAssert.Contains(explained.ChangedCatalogs.ToArray(), "pg_class");
            await Assert.ThrowsExactlyAsync<PgProj.Core.SourceChangedException>(() => snapshot.VerifyUnchangedAsync(reader, cancellationToken));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    private static async Task AssertTheSourceChangedAsync(Task<CompareResult> comparison)
    {
        var result = await comparison;
        Assert.AreEqual(CompareStatus.ConnectionFailed, result.Status, result.Message);
        Assert.AreEqual(PgProj.Core.SourceChangedException.Describe(), result.Message);
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    [TestMethod]
    public async Task ACancelledReadLeavesNoTransactionOpenOnTheSource()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        await WhileTheSourceReadWaitsAsync(
            "g404x",
            async (_, _) =>
            {
                await cancel.CancelAsync();
            },
            cancel.Token,
            async comparison => await Assert.ThrowsAsync<OperationCanceledException>(() => comparison));
    }

    [TestMethod]
    public async Task AReadStoppedByTheLockTimeoutNamesTheTableAndLeavesNoTransactionOpen()
    {
        // The short transaction that waits is aborted by the lock timeout: it is rolled back, the locked table is looked up and named (G-399), and the
        // exporting transaction is closed too.
        await WhileTheSourceReadWaitsAsync(
            "g404l",
            async (_, _) => await Task.Delay(TimeSpan.FromSeconds(4), TestContext.CancellationToken),
            TestContext.CancellationToken,
            async comparison =>
            {
                var result = await comparison;
                Assert.AreEqual(CompareStatus.Locked, result.Status, result.Message);
                StringAssert.Contains(result.Message, "another session holds a lock on public.late (ACCESS EXCLUSIVE) that was not released within 3s.");
            },
            lockTimeout: "3s");
    }

    /// <summary>
    /// Makes a source database and a target with the same <see cref="Schema"/>, holds <c>ACCESS EXCLUSIVE</c> on <c>public.late</c>, starts a comparison of the
    /// source with the target, and once the read waits for that lock runs <paramref name="during"/> with the source's connection string and the waiting
    /// session's process id. Then it releases the lock and checks how the comparison ended: by default, that it found nothing to do (the read describes the
    /// source as it was when it started), otherwise with <paramref name="finish"/>. Either way no session of the read is left busy or in a transaction.
    /// </summary>
    private Task WhileTheSourceReadWaitsAsync(
        string prefix,
        Func<string, int, Task> during,
        CancellationToken? cancellationToken = null,
        Func<Task<CompareResult>, Task>? finish = null,
        string lockTimeout = "60s",
        string? schema = null)
        => WhileTheSourceReadWaitsAsync(
            prefix,
            (source, target, timeout) => new PgProjEngine().CompareAsync(
                new CompareRequest
                {
                    ProjectFilePath = Path.Combine(Path.GetTempPath(), $"pgproj-{prefix}-none", "pgproj.json"),
                    SourceConnectionString = source,
                    TargetConnectionString = target,
                    LockTimeout = timeout,
                },
                cancellationToken ?? TestContext.CancellationToken),
            during,
            finish ?? FoundNothingAsync,
            lockTimeout,
            schema);

    /// <summary>The same for any run <paramref name="start"/> begins (compare, publish, build): <paramref name="finish"/> checks how it ended.</summary>
    private async Task WhileTheSourceReadWaitsAsync<TResult>(
        string prefix,
        Func<string, string, string, Task<TResult>> start,
        Func<string, int, Task> during,
        Func<Task<TResult>, Task> finish,
        string lockTimeout = "60s",
        string? schema = null)
    {
        var sourceName = await CreateDatabaseAsync(prefix + "_src");
        var targetName = await CreateDatabaseAsync(prefix + "_tgt");
        try
        {
            var source = ConnectionStringFor(sourceName);
            var target = ConnectionStringFor(targetName);
            await ExecuteAsync(source, schema ?? Schema);
            await ExecuteAsync(target, schema ?? Schema);

            await using var holder = new NpgsqlConnection(source);
            await holder.OpenAsync(TestContext.CancellationToken);
            await using (var command = new NpgsqlCommand("BEGIN; LOCK TABLE public.late IN ACCESS EXCLUSIVE MODE;", holder))
            {
                await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }

            var run = start(source, target, lockTimeout);

            var readerPid = await WaitForTheReadToWaitAsync(source, holder.ProcessID, run);
            try
            {
                await during(source, readerPid);
            }
            finally
            {
                await using var release = new NpgsqlCommand("COMMIT;", holder);
                await release.ExecuteNonQueryAsync(TestContext.CancellationToken);
            }

            await finish(run.WaitAsync(RunBound, TestContext.CancellationToken));

            // Nothing of the read is left: no session of it runs a statement, waits, or holds a transaction open (the exporting one included).
            Assert.AreEqual(
                "0",
                await ScalarTextAsync(source, $"SELECT count(*) FROM pg_catalog.pg_stat_activity WHERE datname = '{sourceName}' AND pid NOT IN (pg_backend_pid(), {holder.ProcessID}) AND state <> 'idle'"),
                "a session of the read is still busy or in a transaction");
        }
        finally
        {
            await DropDatabaseAsync(sourceName);
            await DropDatabaseAsync(targetName);
        }
    }

    private static async Task FoundNothingAsync(Task<CompareResult> comparison)
    {
        var result = await comparison;
        Assert.AreEqual(CompareStatus.Succeeded, result.Status, result.Message);
        Assert.IsEmpty(result.Changes.Added, "added: " + string.Join(", ", result.Changes.Added.Select(static change => change.NodeId)));
        Assert.IsEmpty(result.Changes.Removed, "removed: " + string.Join(", ", result.Changes.Removed.Select(static change => change.NodeId)));
        Assert.IsEmpty(result.Changes.Modified, "modified: " + string.Join(", ", result.Changes.Modified.Select(static change => change.NodeId)));
    }

    /// <summary>The process id of the session that waits for a lock on the source, other than <paramref name="holderPid"/>, once there is one.</summary>
    private static async Task<int> WaitForTheReadToWaitAsync(string source, int holderPid, Task comparison)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (comparison.IsCompleted)
            {
                await comparison;
                Assert.Fail("The run ended before it waited for the lock on public.late.");
            }

            var pid = await ScalarTextAsync(
                source,
                $"SELECT coalesce(min(pid), 0) FROM pg_catalog.pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> {holderPid}");
            if (pid != "0")
            {
                return int.Parse(pid, System.Globalization.CultureInfo.InvariantCulture);
            }

            await Task.Delay(100);
        }

        Assert.Fail("The read never waited for the lock on public.late.");
        return 0;
    }

    public TestContext TestContext { get; set; } = null!;
}
