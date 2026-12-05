using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-405 against a real server, on every version. An index created <c>ON ONLY</c> a partitioned table stays <c>INVALID</c> until every partition's index is attached, which is
/// normal for a partitioned table and not the half-built index of a failed <c>CREATE INDEX CONCURRENTLY</c>: <c>init</c> keeps it (<c>pg_dump</c> does), and <c>diff</c> and
/// <c>publish</c> take it for finished.
/// </summary>
[TestClass]
public sealed class OnOnlyPartitionedIndexEndToEndTests
{
    private const string Setup = """
        CREATE TABLE public.p (a int) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);
        CREATE INDEX p_only_idx ON ONLY public.p (a);
        """;

    private const string OidQuery = "SELECT 'public.p_only_idx'::regclass::oid::text";

    private const string ValidityQuery = "SELECT indisvalid::text FROM pg_index WHERE indexrelid = 'public.p_only_idx'::regclass";

    [TestMethod]
    public async Task AnOnOnlyIndexIsKeptByInitPublishesAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g405a");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g405as");
        var projectDirectory = CreateProjectDirectory("g405a");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Setup);
            Assert.AreEqual("false", await ScalarTextAsync(connectionString, ValidityQuery), "the index is invalid until a partition index is attached");

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            Assert.IsFalse(scaffolded.Output.Contains("Left out", StringComparison.Ordinal), "an ON ONLY index is not reported as left out.\n" + scaffolded.Output);
            Assert.IsTrue(Directory.EnumerateFiles(scaffoldDirectory, "*.sql", SearchOption.AllDirectories).Any(file => File.ReadAllText(file).Contains("p_only_idx", StringComparison.Ordinal)), "init kept the index");
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);

            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var published = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "the scaffold did not publish.\n" + published.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnectionString);

            var oid = await ScalarTextAsync(scaffoldConnectionString, OidQuery);
            var again = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.AreEqual(oid, await ScalarTextAsync(scaffoldConnectionString, OidQuery), "the index was not rebuilt");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AProjectThatStatesAnOnOnlyIndexConvergesWithoutARebuild()
    {
        var databaseName = await CreateDatabaseAsync("g405b");
        var projectDirectory = CreateProjectDirectory("g405b");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Setup);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var oid = await ScalarTextAsync(connectionString, OidQuery);
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery), "the index was not rebuilt");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AnOnOnlyIndexWhosePartitionIndexesAreAttachedIsValidAndKept()
    {
        var databaseName = await CreateDatabaseAsync("g405c");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g405cs");
        var projectDirectory = CreateProjectDirectory("g405c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Setup + "\nCREATE INDEX p1_a_idx ON public.p1 (a);\nALTER INDEX public.p_only_idx ATTACH PARTITION public.p1_a_idx;");
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery), "attaching the last partition's index makes it valid");

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            Assert.IsFalse(scaffolded.Output.Contains("Left out", StringComparison.Ordinal), scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);

            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var published = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnectionString);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
