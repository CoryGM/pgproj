using System.Diagnostics;
using System.Text.Json;
using Npgsql;
using PgProj.Engine;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-399 against a real server: while another session holds <c>ACCESS EXCLUSIVE</c> on a table, reading the database (<c>diff</c>, <c>publish</c>, <c>init</c>,
/// <c>document</c>, and a source database) waits at most the lock timeout, then stops with the status <c>Locked</c> and a message that names the table,
/// instead of waiting for Npgsql's command timeout and failing with "Exception while reading from stream". The catalog functions the read calls (<c>pg_get_expr</c> on a column default,
/// <c>pg_get_indexdef</c>, <c>pg_get_viewdef</c>, and the rest) take <c>ACCESS SHARE</c> on the table they render, which waits behind the other session's lock.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class LiveReadLockEndToEndTests
{
    /// <summary>Long enough for any run here; the read itself is bounded by the lock timeout, so a run that reaches this is the defect.</summary>
    private static readonly TimeSpan RunBound = TimeSpan.FromSeconds(90);

    private const string Schema = """
        CREATE TABLE public.a (id int PRIMARY KEY, n int DEFAULT 1 CHECK (n > 0));
        CREATE INDEX a_n ON public.a ((n + 1));
        CREATE VIEW public.v AS SELECT id, n FROM public.a;
        CREATE TABLE public.b (id int PRIMARY KEY);
        """;

    [TestMethod]
    public async Task DiffWhileATableIsLockedFailsWithinTheLockTimeoutAndNamesTheTable()
    {
        await WithLockedTableAsync("g399d", async (projectFile, connectionString) =>
        {
            var (result, elapsed) = await TimedAsync(() => RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--lock-timeout", "1s"));

            Assert.AreEqual(1, result.ExitCode, result.Output);
            StringAssert.Contains(result.Output, "Diff failed: the database could not be read, because another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 1s.");
            StringAssert.Contains(result.Output, "--lock-timeout");
            Assert.DoesNotContain("Exception while reading from stream", result.Output);
            Assert.IsLessThan(20.0, elapsed.TotalSeconds, "the read waited longer than its lock timeout: " + result.Output);
        });
    }

    [TestMethod]
    public async Task DiffWithFormatJsonWritesTheLockedStatusAndExitsOneEvenWithExitCode()
    {
        await WithLockedTableAsync("g399j", async (projectFile, connectionString) =>
        {
            var (result, _) = await TimedAsync(() => RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--lock-timeout", "1s", "--format", "json", "--exit-code"));

            Assert.AreEqual(1, result.ExitCode, result.Output);
            StringAssert.Contains(result.Output, "\"status\": \"locked\"");
            StringAssert.Contains(result.Output, "\"message\": \"the database could not be read, because another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 1s.");
            StringAssert.Contains(result.Output, "Diff failed: the database could not be read");
        });
    }

    [TestMethod]
    public async Task EveryEngineCallThatReadsADatabaseReturnsTheLockedStatus()
    {
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), $"pgproj-g399e-{Guid.NewGuid():N}");
        try
        {
            await WithLockedTableAsync("g399e", async (projectFile, connectionString) =>
            {
                var engine = new PgProjEngine();
                var cancellationToken = TestContext.CancellationToken;
                const string Named = "another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 1s.";

                var compared = await engine.CompareAsync(new CompareRequest { ProjectFilePath = projectFile, TargetConnectionString = connectionString, LockTimeout = "1s" }, cancellationToken);
                Assert.AreEqual(CompareStatus.Locked, compared.Status, compared.Message);
                StringAssert.Contains(compared.Message, Named);
                Assert.IsEmpty(compared.Changes.Added);
                using (var json = JsonDocument.Parse(compared.ToJson()))
                {
                    Assert.AreEqual("locked", json.RootElement.GetProperty("status").GetString());
                    StringAssert.Contains(json.RootElement.GetProperty("message").GetString(), Named);
                }

                var published = await engine.PublishAsync(
                    new PublishRequest { ProjectFilePath = projectFile, TargetConnectionString = connectionString, LockTimeout = "1s", Mode = PublishMode.Execute },
                    cancellationToken);
                Assert.AreEqual(PublishStatus.Locked, published.Status, published.Message);
                Assert.AreEqual(CompareStatus.Locked, published.Compare.Status);
                StringAssert.Contains(published.Message, Named);
                Assert.IsNull(published.Execution);

                // The commands without --lock-timeout wait the default 2 seconds.
                var built = await engine.BuildAsync(new BuildRequest { SourceConnectionString = connectionString }, cancellationToken);
                Assert.AreEqual(BuildStatus.Locked, built.Status, built.Message);
                StringAssert.Contains(built.Message, "holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 2s.");
                Assert.IsNull(built.Model);
                using (var json = JsonDocument.Parse(built.ToJson()))
                {
                    Assert.AreEqual("locked", json.RootElement.GetProperty("status").GetString());
                }

                var scaffolded = await engine.ScaffoldAsync(
                    new ScaffoldRequest { SourceConnectionString = connectionString, ProjectFilePath = Path.Combine(scaffoldDirectory, "pgproj.json"), OutputDirectory = scaffoldDirectory },
                    cancellationToken);
                Assert.AreEqual(InitStatus.Locked, scaffolded.Status, scaffolded.Message);
                StringAssert.Contains(scaffolded.Message, "holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 2s.");

                var documented = await engine.DocumentAsync(new DocumentRequest { SourceConnectionString = connectionString }, cancellationToken);
                Assert.AreEqual(DocumentStatus.Locked, documented.Status, documented.Message);
                StringAssert.Contains(documented.Message, "holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 2s.");
                Assert.IsEmpty(documented.Files);
            });
        }
        finally
        {
            TryDeleteDirectory(scaffoldDirectory);
        }
    }

    [TestMethod]
    public async Task BuildFromADatabaseWithALockedTableFailsAndNamesTheTable()
    {
        await WithLockedTableAsync("g399b", async (_, connectionString) =>
        {
            var (result, elapsed) = await TimedAsync(() => RunAsync("build", "--project", Path.Combine(Path.GetTempPath(), "pgproj-g399-none", "pgproj.json"), "--source-connection", connectionString, "--format", "json"));

            Assert.AreEqual(1, result.ExitCode, result.Output);
            StringAssert.Contains(result.Output, "\"status\": \"locked\"");
            StringAssert.Contains(result.Output, "Build failed: the database could not be read, because another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 2s.");
            Assert.IsLessThan(20.0, elapsed.TotalSeconds, "the read waited longer than its lock timeout: " + result.Output);
        });
    }

    [TestMethod]
    public async Task WithoutLockTimeoutTheReadWaitsTheDefaultTwoSeconds()
    {
        await WithLockedTableAsync("g399w", async (projectFile, connectionString) =>
        {
            var (result, elapsed) = await TimedAsync(() => RunAsync("diff", "--project", projectFile, "--target-connection", connectionString));

            Assert.AreEqual(1, result.ExitCode, result.Output);
            StringAssert.Contains(result.Output, "holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 2s.");
            Assert.IsLessThan(20.0, elapsed.TotalSeconds, "the read waited longer than its lock timeout: " + result.Output);
        });
    }

    [TestMethod]
    public async Task PublishWhileATableIsLockedFailsBeforeAnythingIsApplied()
    {
        await WithLockedTableAsync("g399p", async (projectFile, connectionString) =>
        {
            // A change to b, which is not locked: nothing of it may be applied when the read fails.
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(projectFile)!, "sql", "schema.sql"), "\nCREATE TABLE public.c (id int);\n");
            var (result, elapsed) = await TimedAsync(() => RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--lock-timeout", "1s"));

            Assert.AreEqual(1, result.ExitCode, result.Output);
            StringAssert.Contains(result.Output, "Publish failed: the database could not be read, because another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 1s.");
            Assert.IsLessThan(20.0, elapsed.TotalSeconds, "the read waited longer than its lock timeout: " + result.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*) FROM pg_class WHERE relname = 'c'"), "something was applied");
            WriteSchema(Path.GetDirectoryName(projectFile)!, Schema);
        });
    }

    [TestMethod]
    public async Task InitFromADatabaseWithALockedTableFailsAndNamesTheTable()
    {
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), $"pgproj-g399i-{Guid.NewGuid():N}");
        try
        {
            await WithLockedTableAsync("g399i", async (_, connectionString) =>
            {
                var (result, elapsed) = await TimedAsync(() => RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", Path.Combine(scaffoldDirectory, "pgproj.json")));

                Assert.AreEqual(1, result.ExitCode, result.Output);
                StringAssert.Contains(result.Output, "Init failed: the database could not be read, because another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 2s.");
                Assert.IsLessThan(20.0, elapsed.TotalSeconds, "the read waited longer than its lock timeout: " + result.Output);
            });
        }
        finally
        {
            TryDeleteDirectory(scaffoldDirectory);
        }
    }

    [TestMethod]
    public async Task DocumentFromADatabaseWithALockedTableFailsAndNamesTheTable()
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"pgproj-g399o-{Guid.NewGuid():N}");
        try
        {
            await WithLockedTableAsync("g399o", async (_, connectionString) =>
            {
                var (result, elapsed) = await TimedAsync(() => RunAsync("document", "--source-connection", connectionString, "--output", outputDirectory, "--format", "json"));

                Assert.AreEqual(1, result.ExitCode, result.Output);
                StringAssert.Contains(result.Output, "Document failed: the database could not be read, because another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 2s.");
                Assert.IsLessThan(20.0, elapsed.TotalSeconds, "the read waited longer than its lock timeout: " + result.Output);
            });
        }
        finally
        {
            TryDeleteDirectory(outputDirectory);
        }
    }

    [TestMethod]
    public async Task DiffFromASourceDatabaseWithALockedTableFailsAndNamesTheTable()
    {
        // The source is read in short read-only transactions that import one exported snapshot (G-404); the lock timeout aborts one, which is rolled back, and the table is still named.
        var targetName = await CreateDatabaseAsync("g399t");
        try
        {
            var target = ConnectionStringFor(targetName);
            await WithLockedTableAsync("g399s", async (projectFile, source) =>
            {
                var (result, elapsed) = await TimedAsync(() => RunAsync("diff", "--project", projectFile, "--source-connection", source, "--target-connection", target, "--lock-timeout", "1s"));

                Assert.AreEqual(1, result.ExitCode, result.Output);
                StringAssert.Contains(result.Output, "Diff failed: the database could not be read, because another session holds a lock on public.a (ACCESS EXCLUSIVE) that was not released within 1s.");
                Assert.IsLessThan(20.0, elapsed.TotalSeconds, "the read waited longer than its lock timeout: " + result.Output);
            });
        }
        finally
        {
            await DropDatabaseAsync(targetName);
        }
    }

    /// <summary>
    /// Publishes <see cref="Schema"/> to a new database, holds <c>ACCESS EXCLUSIVE</c> on <c>public.a</c> from a second session while <paramref name="act"/> runs,
    /// then checks from a third that nothing but the holder has a lock on the table or waits for one: the read left no session queued behind the lock. The lock
    /// is always released, and the database dropped.
    /// </summary>
    private static async Task WithLockedTableAsync(string prefix, Func<string, string, Task> act)
    {
        var databaseName = await CreateDatabaseAsync(prefix);
        var projectDirectory = CreateProjectDirectory(prefix);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute").WaitAsync(RunBound);
            Assert.AreEqual(0, published.ExitCode, published.Output);

            await using (var holder = new NpgsqlConnection(connectionString))
            {
                await holder.OpenAsync();
                await using (var command = new NpgsqlCommand("BEGIN; LOCK TABLE public.a IN ACCESS EXCLUSIVE MODE;", holder))
                {
                    await command.ExecuteNonQueryAsync();
                }

                await act(projectFile, connectionString);

                var others = await ScalarTextAsync(
                    connectionString,
                    $"SELECT count(*) FROM pg_catalog.pg_locks WHERE relation = 'public.a'::regclass AND pid <> {holder.ProcessID}");
                Assert.AreEqual("0", others, "a session other than the holder still holds or waits for a lock on public.a");
                Assert.AreEqual(
                    "0",
                    await ScalarTextAsync(connectionString, $"SELECT count(*) FROM pg_catalog.pg_stat_activity WHERE datname = '{databaseName}' AND wait_event_type = 'Lock'"),
                    "a session still waits for a lock");
            }

            // Released: the same diff reads the database and finds nothing to do.
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    public TestContext TestContext { get; set; } = null!;

    private static async Task<((int ExitCode, string Output) Result, TimeSpan Elapsed)> TimedAsync(Func<Task<(int ExitCode, string Output)>> run)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = await run().WaitAsync(RunBound);
        return (result, stopwatch.Elapsed);
    }
}
