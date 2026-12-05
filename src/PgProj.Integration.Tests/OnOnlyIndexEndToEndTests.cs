using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-412 against a real server, on every version. A project's <c>CREATE INDEX ... ON ONLY</c> a partitioned table is published as written: the index is made on the
/// parent alone and stays invalid, no partition gets an index, and <c>diff</c> does not report that. <c>init</c> reads <c>ON ONLY</c> back while the index shows it, and
/// once the user has attached every partition's index the whole index still satisfies the project. A project that states the index without <c>ONLY</c> against one
/// built <c>ON ONLY</c> is a change, and <c>publish</c> rebuilds it whole.
/// </summary>
[TestClass]
public sealed class OnOnlyIndexEndToEndTests
{
    private const string Tables = """
        CREATE TABLE public.p (a int, b int) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (10) TO (20);

        """;

    private const string OnOnly = Tables + "CREATE INDEX p_only_idx ON ONLY public.p (a);\n";

    private const string OidQuery = "SELECT 'public.p_only_idx'::regclass::oid::text";

    private const string ValidityQuery = "SELECT indisvalid::text FROM pg_index WHERE indexrelid = 'public.p_only_idx'::regclass";

    private const string PartitionIndexCountQuery = "SELECT count(*)::text FROM pg_index WHERE indrelid IN ('public.p1'::regclass, 'public.p2'::regclass)";

    [TestMethod]
    public async Task AnOnOnlyIndexIsPublishedOnOnlyTheParentAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g412a");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g412as");
        var projectDirectory = CreateProjectDirectory("g412a");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, OnOnly);

            var dryRun = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, dryRun.ExitCode, dryRun.Output);
            StringAssert.Contains(dryRun.Output, "CREATE INDEX \"p_only_idx\" ON ONLY \"public\".\"p\"");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("false", await ScalarTextAsync(connectionString, ValidityQuery), "the index is on the parent alone");
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, PartitionIndexCountQuery), "no partition has an index");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var oid = await ScalarTextAsync(connectionString, OidQuery);
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery), "a second publish changes nothing");

            // init reads ON ONLY back, and its project publishes the same state into another database.
            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            Assert.IsTrue(
                Directory.EnumerateFiles(scaffoldDirectory, "*.sql", SearchOption.AllDirectories).Any(static file => File.ReadAllText(file).Contains("p_only_idx ON ONLY ", StringComparison.Ordinal)),
                "init writes ON ONLY");
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);

            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var scaffoldPublished = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, scaffoldPublished.ExitCode, scaffoldPublished.Output);
            Assert.AreEqual("false", await ScalarTextAsync(scaffoldConnectionString, ValidityQuery));
            Assert.AreEqual("0", await ScalarTextAsync(scaffoldConnectionString, PartitionIndexCountQuery));
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnectionString);

            // The user attaches every partition's index: the index is whole, which still satisfies the project, and nothing is rebuilt.
            await ExecuteAsync(connectionString, """
                CREATE INDEX p1_a_idx ON public.p1 (a);
                ALTER INDEX public.p_only_idx ATTACH PARTITION public.p1_a_idx;
                CREATE INDEX p2_a_idx ON public.p2 (a);
                ALTER INDEX public.p_only_idx ATTACH PARTITION public.p2_a_idx;
                """);
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            var afterAttach = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, afterAttach.ExitCode, afterAttach.Output);
            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery), "a whole index is not rebuilt for a project that says ON ONLY");
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, PartitionIndexCountQuery), "the partitions keep their indexes");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AProjectWithoutOnlyRebuildsAnOnOnlyIndexWhole()
    {
        var databaseName = await CreateDatabaseAsync("g412b");
        var projectDirectory = CreateProjectDirectory("g412b");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, OnOnly);
            WriteSchema(projectDirectory, Tables + "CREATE INDEX p_only_idx ON public.p (a);\n");

            // Some partitions have no index, so the database is not what the project states.
            var diffed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.AreEqual(0, diffed.ExitCode, diffed.Output);
            StringAssert.Contains(diffed.Output, "~ Index public.p_only_idx");
            StringAssert.Contains(diffed.Output, "ON ONLY: 'True' -> 'False'");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery));
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, PartitionIndexCountQuery), "every partition has its index");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task UnderConcurrentlyAnOnOnlyIndexIsMadeInTheTransactionWithoutALockWarning()
    {
        var databaseName = await CreateDatabaseAsync("g412c");
        var projectDirectory = CreateProjectDirectory("g412c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Tables);
            WriteSchema(projectDirectory, OnOnly);

            var dryRun = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, dryRun.ExitCode, dryRun.Output);
            Assert.DoesNotContain("blocks writes", dryRun.Output, StringComparison.Ordinal);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--concurrently", "--execute", "--lock-timeout", "5s");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.DoesNotContain("CONCURRENTLY", published.Output, StringComparison.Ordinal);
            Assert.AreEqual("false", await ScalarTextAsync(connectionString, ValidityQuery));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, PartitionIndexCountQuery));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task OnOnlyOnAnInheritanceParentIsAWholeIndexAndConverges()
    {
        // ONLY changes nothing on a table that is not partitioned; PostgreSQL accepts it, with CONCURRENTLY too, and never shows it.
        var databaseName = await CreateDatabaseAsync("g412d");
        var projectDirectory = CreateProjectDirectory("g412d");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string Inherited = "CREATE TABLE public.t (a int);\nCREATE TABLE public.c () INHERITS (public.t);\n";
            await ExecuteAsync(connectionString, Inherited);
            WriteSchema(projectDirectory, Inherited + "CREATE INDEX t_a ON ONLY public.t (a);\n");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--concurrently", "--execute", "--lock-timeout", "5s");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, "SELECT indisvalid::text FROM pg_index WHERE indexrelid = 'public.t_a'::regclass"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var oid = await ScalarTextAsync(connectionString, "SELECT 'public.t_a'::regclass::oid::text");
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, "SELECT 'public.t_a'::regclass::oid::text"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
