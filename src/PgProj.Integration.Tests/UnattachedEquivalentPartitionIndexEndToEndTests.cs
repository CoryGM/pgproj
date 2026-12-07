using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-422 against a real server, on every version: a partition's index equivalent to its partitioned table's whole index and attached to nothing is left apart, as written.
/// PostgreSQL's <c>CREATE INDEX</c> on the partitioned table adopts such an index when it exists first, which left the parent invalid and the sub-partitions without an index;
/// it is now created after the parent's, and a live one is built again around a parent index the publish creates. <c>init</c> of such a database publishes the same tree.
/// </summary>
[TestClass]
public sealed class UnattachedEquivalentPartitionIndexEndToEndTests
{
    private const string Tables = """
        CREATE TABLE public.p (a integer) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (1) TO (100) PARTITION BY RANGE (a);
        CREATE TABLE public.p1_1 PARTITION OF public.p1 FOR VALUES FROM (1) TO (10);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);

        """;

    private const string PartitionIndexes = """
        CREATE INDEX p1_only ON ONLY public.p1 (a);
        CREATE INDEX p2_extra ON public.p2 (a);

        """;

    private const string ParentIndex = "CREATE INDEX p_idx ON public.p (a);\n";

    private static string ValidityQuery(string index) => $"SELECT indisvalid::text FROM pg_index WHERE indexrelid = 'public.{index}'::regclass";

    private static string OidQuery(string index) => $"SELECT 'public.{index}'::regclass::oid::text";

    private static string ParentQuery(string index)
        => $"SELECT coalesce((SELECT inhparent::regclass::text FROM pg_inherits WHERE inhrelid = 'public.{index}'::regclass), '')";

    /// <summary>The index of <paramref name="table"/> attached to another, and that one's parent: the chain under <c>p_idx</c>.</summary>
    private static string AttachedIndexOf(string table)
        => $"SELECT coalesce(string_agg(i.inhparent::regclass::text, ','), '') FROM pg_index x JOIN pg_inherits i ON i.inhrelid = x.indexrelid WHERE x.indrelid = 'public.{table}'::regclass";

    [TestMethod]
    public async Task AnEquivalentIndexAttachedToNothingIsLeftApartAndTheTreeIsIndexed()
    {
        await WithProjectAsync("g422a", async (connectionString, projectFile, projectDirectory) =>
        {
            WriteSchema(projectDirectory, Tables + ParentIndex + PartitionIndexes);

            await PublishAsync(projectFile, connectionString);

            await AssertTreeAsWrittenAsync(connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await AssertRepublishKeepsAsync(projectFile, connectionString, "p_idx", "p1_only", "p2_extra");
        });
    }

    [TestMethod]
    public async Task TwoCrossingPairsOnOnePartitionArePublishedAsWritten()
    {
        // The regression suite's indexing case, as init scaffolds it: each parent index has an equivalent index on idxpart1 attached to nothing. The project used to be
        // refused with a dependency cycle.
        const string Schema = """
            CREATE TABLE public.idxpart (a integer, b integer, c text) PARTITION BY RANGE (a);
            CREATE TABLE public.idxpart1 PARTITION OF public.idxpart FOR VALUES FROM (0) TO (1000);
            CREATE INDEX idxpart_a_b_idx ON public.idxpart (a, b);
            CREATE UNIQUE INDEX idxpart_a_idx9 ON public.idxpart (a);
            CREATE INDEX idxpart1_2_a_b ON public.idxpart1 (a, b);
            CREATE UNIQUE INDEX idxpart1_a_idx14 ON public.idxpart1 (a);

            """;
        await WithProjectAsync("g422e", async (connectionString, projectFile, projectDirectory) =>
        {
            WriteSchema(projectDirectory, Schema);

            await PublishAsync(projectFile, connectionString);

            foreach (var parent in new[] { "idxpart_a_b_idx", "idxpart_a_idx9" })
            {
                Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery(parent)), $"{parent} is valid");
            }

            Assert.AreEqual(string.Empty, await ScalarTextAsync(connectionString, ParentQuery("idxpart1_2_a_b")), "idxpart1_2_a_b is attached to nothing");
            Assert.AreEqual(string.Empty, await ScalarTextAsync(connectionString, ParentQuery("idxpart1_a_idx14")), "idxpart1_a_idx14 is attached to nothing");
            Assert.AreEqual("idxpart_a_b_idx,idxpart_a_idx9", await ScalarTextAsync(connectionString,
                "SELECT string_agg(i.inhparent::regclass::text, ',' ORDER BY i.inhparent::regclass::text) FROM pg_index x JOIN pg_inherits i ON i.inhrelid = x.indexrelid WHERE x.indrelid = 'public.idxpart1'::regclass"),
                "idxpart1 has an index of each parent's own");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await AssertRepublishKeepsAsync(projectFile, connectionString, "idxpart_a_b_idx", "idxpart_a_idx9", "idxpart1_2_a_b", "idxpart1_a_idx14");
        });
    }

    [TestMethod]
    public async Task ALiveEquivalentIndexIsBuiltAgainAroundANewParentIndex()
    {
        await WithProjectAsync("g422b", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Tables + PartitionIndexes);
            WriteSchema(projectDirectory, Tables + ParentIndex + PartitionIndexes);

            var dryRun = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, dryRun.ExitCode, dryRun.Output);
            StringAssert.Contains(dryRun.Output, "would take it over as its own index on the partition");

            await PublishAsync(projectFile, connectionString);

            await AssertTreeAsWrittenAsync(connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task UnderConcurrentlyALiveEquivalentIndexIsLeftApart()
    {
        await WithProjectAsync("g422c", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Tables + PartitionIndexes);
            WriteSchema(projectDirectory, Tables + ParentIndex + PartitionIndexes);

            await PublishAsync(projectFile, connectionString, "--concurrently");

            await AssertTreeAsWrittenAsync(connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task InitOfSuchADatabasePublishesTheSameTree()
    {
        var sourceName = await CreateDatabaseAsync("g422ds");
        var targetName = await CreateDatabaseAsync("g422dt");
        var projectDirectory = CreateProjectDirectory("g422d");
        try
        {
            // Written in this order, PostgreSQL clones p_idx onto every partition and leaves p1_only and p2_extra apart (the regression suite's parted_inval case).
            var source = ConnectionStringFor(sourceName);
            await ExecuteAsync(source, Tables + ParentIndex + PartitionIndexes);
            await AssertTreeAsWrittenAsync(source);

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", source, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, source);

            var target = ConnectionStringFor(targetName);
            await PublishAsync(scaffoldProject, target);

            await AssertTreeAsWrittenAsync(target);
            await AssertDiffIsEmptyAsync(scaffoldProject, target);
        }
        finally
        {
            await DropDatabaseAsync(sourceName);
            await DropDatabaseAsync(targetName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    /// <summary>p_idx valid, with its own index on every partition (p1's on p1_1 too); p1_only and p2_extra attached to nothing.</summary>
    private static async Task AssertTreeAsWrittenAsync(string connectionString)
    {
        Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_idx")), "p_idx is valid");
        Assert.AreEqual(string.Empty, await ScalarTextAsync(connectionString, ParentQuery("p1_only")), "p1_only is attached to nothing");
        Assert.AreEqual(string.Empty, await ScalarTextAsync(connectionString, ParentQuery("p2_extra")), "p2_extra is attached to nothing");
        Assert.AreEqual("p_idx", await ScalarTextAsync(connectionString, AttachedIndexOf("p1")), "p1 has p_idx's own index");
        Assert.AreEqual("p_idx", await ScalarTextAsync(connectionString, AttachedIndexOf("p2")), "p2 has p_idx's own index");
        var p1Index = await ScalarTextAsync(connectionString,
            "SELECT i.inhrelid::regclass::text FROM pg_inherits i WHERE i.inhparent = 'public.p_idx'::regclass AND i.inhrelid IN (SELECT indexrelid FROM pg_index WHERE indrelid = 'public.p1'::regclass)");
        Assert.AreEqual(p1Index, await ScalarTextAsync(connectionString, AttachedIndexOf("p1_1")), "p1_1 has an index under p1's");
    }

    private static async Task<string> PublishAsync(string projectFile, string connectionString, params string[] extra)
    {
        var published = await RunAsync(["publish", "--project", projectFile, "--target-connection", connectionString, "--execute", .. extra]);
        Assert.AreEqual(0, published.ExitCode, published.Output);
        return published.Output;
    }

    private static async Task AssertRepublishKeepsAsync(string projectFile, string connectionString, params string[] indexes)
    {
        var oids = new List<string>();
        foreach (var index in indexes)
        {
            oids.Add(await ScalarTextAsync(connectionString, OidQuery(index)));
        }

        await PublishAsync(projectFile, connectionString);
        for (var i = 0; i < indexes.Length; i++)
        {
            Assert.AreEqual(oids[i], await ScalarTextAsync(connectionString, OidQuery(indexes[i])), $"{indexes[i]} was not rebuilt");
        }
    }

    private static async Task WithProjectAsync(string prefix, Func<string, string, string, Task> test)
    {
        var databaseName = await CreateDatabaseAsync(prefix);
        var projectDirectory = CreateProjectDirectory(prefix);
        try
        {
            await test(ConnectionStringFor(databaseName), ProjectFile(projectDirectory), projectDirectory);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
