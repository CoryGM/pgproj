using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-423 against a real server, on every version: two whole indexes on one partitioned table that differ only in key order, each with an index of its own on a partition
/// attached to it. PostgreSQL compares neither key order when it adopts nor when it attaches, so a whole <c>CREATE INDEX</c> could adopt the other's; publish creates each
/// <c>ON ONLY</c> the table and attaches the partitions' indexes by name, gives a partition without one an index PostgreSQL names, and builds a live tree attached the wrong
/// way again. <c>init</c> of such a database publishes the same tree.
/// </summary>
[TestClass]
public sealed class RivalPartitionIndexEndToEndTests
{
    private const string Tables = """
        CREATE TABLE public.r (created_at integer, id integer) PARTITION BY LIST (id);
        CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);
        CREATE TABLE public.r2 PARTITION OF public.r FOR VALUES IN (2);

        """;

    private const string Indexes = """
        CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
        CREATE INDEX r_desc_desc ON public.r (created_at DESC, id DESC);
        CREATE INDEX r1_asc_desc ON public.r1 (created_at, id DESC);
        CREATE INDEX r1_desc_desc ON public.r1 (created_at DESC, id DESC);
        ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_asc_desc;
        ALTER INDEX public.r_desc_desc ATTACH PARTITION public.r1_desc_desc;

        """;

    /// <summary>The tree as PostgreSQL makes it when the partition's indexes exist first and the parents' whole CREATE INDEX adopts them (the defect): crossed.</summary>
    private const string CrossedByAdoption = """
        CREATE INDEX r1_asc_desc ON public.r1 (created_at, id DESC);
        CREATE INDEX r1_desc_desc ON public.r1 (created_at DESC, id DESC);
        CREATE INDEX r_desc_desc ON public.r (created_at DESC, id DESC);
        CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);

        """;

    private static string ParentQuery(string index)
        => $"SELECT coalesce((SELECT inhparent::regclass::text FROM pg_inherits WHERE inhrelid = 'public.{index}'::regclass), '')";

    private static string ValidityQuery(string index) => $"SELECT indisvalid::text FROM pg_index WHERE indexrelid = 'public.{index}'::regclass";

    /// <summary>The definitions of r2's indexes attached to <paramref name="parent"/>, as PostgreSQL prints them.</summary>
    private static string IndexOf(string table, string parent)
        => $"SELECT coalesce(string_agg(pg_get_indexdef(x.indexrelid), ','), '') FROM pg_index x JOIN pg_inherits i ON i.inhrelid = x.indexrelid WHERE x.indrelid = 'public.{table}'::regclass AND i.inhparent = 'public.{parent}'::regclass";

    [TestMethod]
    public async Task EachPartitionsIndexIsAttachedToTheParentTheProjectGivesIt()
    {
        await WithProjectAsync("g423a", async (connectionString, projectFile, projectDirectory) =>
        {
            WriteSchema(projectDirectory, Tables + Indexes);

            await PublishAsync(projectFile, connectionString);

            await AssertTreeAsWrittenAsync(connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await AssertRepublishKeepsAsync(projectFile, connectionString, "r_asc_desc", "r_desc_desc", "r1_asc_desc", "r1_desc_desc");
        });
    }

    [TestMethod]
    public async Task ALiveTreeAttachedTheWrongWayIsBuiltAgainAsWritten()
    {
        await WithProjectAsync("g423b", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Tables + CrossedByAdoption);
            Assert.AreEqual("r_desc_desc", await ScalarTextAsync(connectionString, ParentQuery("r1_asc_desc")), "PostgreSQL's adoption crossed them, as the defect did");
            WriteSchema(projectDirectory, Tables + Indexes);

            var dryRun = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, dryRun.ExitCode, dryRun.Output);
            StringAssert.Contains(dryRun.Output, "PostgreSQL cannot detach a partition's index");

            await PublishAsync(projectFile, connectionString);

            await AssertTreeAsWrittenAsync(connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task UnderConcurrentlyRivalsOnATableWithRowsArePublishedAsWritten()
    {
        await WithProjectAsync("g423c", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Tables + "INSERT INTO public.r SELECT g, 1 + g % 2 FROM generate_series(1, 100) g;\n");
            WriteSchema(projectDirectory, Tables + Indexes);

            await PublishAsync(projectFile, connectionString, "--concurrently");

            await AssertTreeAsWrittenAsync(connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task ASubPartitionedPartitionWithoutAnIndexOfItsOwnGetsATreeOfIndexes()
    {
        const string Schema = """
            CREATE TABLE public.r (created_at integer, id integer) PARTITION BY LIST (id);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);
            CREATE TABLE public.r2 PARTITION OF public.r FOR VALUES IN (2) PARTITION BY LIST (created_at);
            CREATE TABLE public.r2_1 PARTITION OF public.r2 FOR VALUES IN (1);
            CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
            CREATE INDEX r_desc_desc ON public.r (created_at DESC, id DESC);
            CREATE INDEX r1_asc_desc ON public.r1 (created_at, id DESC);
            CREATE INDEX r1_desc_desc ON public.r1 (created_at DESC, id DESC);
            ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_asc_desc;
            ALTER INDEX public.r_desc_desc ATTACH PARTITION public.r1_desc_desc;

            """;
        await WithProjectAsync("g423d", async (connectionString, projectFile, projectDirectory) =>
        {
            WriteSchema(projectDirectory, Schema);

            await PublishAsync(projectFile, connectionString);

            foreach (var parent in new[] { "r_asc_desc", "r_desc_desc" })
            {
                Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery(parent)), $"{parent} is valid");
            }

            // PostgreSQL named r2's and r2_1's indexes, as it names a clone.
            Assert.AreEqual("CREATE INDEX r2_created_at_id_idx ON ONLY public.r2 USING btree (created_at, id DESC)", await ScalarTextAsync(connectionString, IndexOf("r2", "r_asc_desc")));
            Assert.AreEqual("CREATE INDEX r2_created_at_id_idx1 ON ONLY public.r2 USING btree (created_at DESC, id DESC)", await ScalarTextAsync(connectionString, IndexOf("r2", "r_desc_desc")));
            Assert.AreEqual("CREATE INDEX r2_1_created_at_id_idx ON public.r2_1 USING btree (created_at, id DESC)", await ScalarTextAsync(connectionString, IndexOf("r2_1", "r2_created_at_id_idx")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await AssertRepublishKeepsAsync(projectFile, connectionString, "r_asc_desc", "r_desc_desc", "r2_created_at_id_idx", "r2_1_created_at_id_idx1");
        });
    }

    [TestMethod]
    public async Task InitOfSuchADatabasePublishesTheSameTree()
    {
        var sourceName = await CreateDatabaseAsync("g423es");
        var targetName = await CreateDatabaseAsync("g423et");
        var projectDirectory = CreateProjectDirectory("g423e");
        try
        {
            var source = ConnectionStringFor(sourceName);
            await ExecuteAsync(source, Tables + Indexes.Replace("ON public.r (", "ON ONLY public.r (", StringComparison.Ordinal)
                + "CREATE INDEX r2_a ON public.r2 (created_at, id DESC);\nALTER INDEX public.r_asc_desc ATTACH PARTITION public.r2_a;\n"
                + "CREATE INDEX r2_b ON public.r2 (created_at DESC, id DESC);\nALTER INDEX public.r_desc_desc ATTACH PARTITION public.r2_b;\n");
            await AssertTreeAsWrittenAsync(source);

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", source, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, source);

            var target = ConnectionStringFor(targetName);
            await PublishAsync(scaffoldProject, target);

            await AssertTreeAsWrittenAsync(target);
            Assert.AreEqual("r_asc_desc", await ScalarTextAsync(target, ParentQuery("r2_a")));
            Assert.AreEqual("r_desc_desc", await ScalarTextAsync(target, ParentQuery("r2_b")));
            await AssertDiffIsEmptyAsync(scaffoldProject, target);
        }
        finally
        {
            await DropDatabaseAsync(sourceName);
            await DropDatabaseAsync(targetName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    /// <summary>Both parents valid; each of r1's indexes under the parent with its own key order; r2 with one index under each.</summary>
    private static async Task AssertTreeAsWrittenAsync(string connectionString)
    {
        foreach (var parent in new[] { "r_asc_desc", "r_desc_desc" })
        {
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery(parent)), $"{parent} is valid");
        }

        Assert.AreEqual("r_asc_desc", await ScalarTextAsync(connectionString, ParentQuery("r1_asc_desc")), "r1_asc_desc is under r_asc_desc");
        Assert.AreEqual("r_desc_desc", await ScalarTextAsync(connectionString, ParentQuery("r1_desc_desc")), "r1_desc_desc is under r_desc_desc");
        StringAssert.EndsWith(await ScalarTextAsync(connectionString, IndexOf("r2", "r_asc_desc")), "(created_at, id DESC)", "r2's index under r_asc_desc");
        StringAssert.EndsWith(await ScalarTextAsync(connectionString, IndexOf("r2", "r_desc_desc")), "(created_at DESC, id DESC)", "r2's index under r_desc_desc");
    }

    private static async Task PublishAsync(string projectFile, string connectionString, params string[] extra)
    {
        var published = await RunAsync(["publish", "--project", projectFile, "--target-connection", connectionString, "--execute", .. extra]);
        Assert.AreEqual(0, published.ExitCode, published.Output);
    }

    private static async Task AssertRepublishKeepsAsync(string projectFile, string connectionString, params string[] indexes)
    {
        var oids = new List<string>();
        foreach (var index in indexes)
        {
            oids.Add(await ScalarTextAsync(connectionString, $"SELECT 'public.{index}'::regclass::oid::text"));
        }

        await PublishAsync(projectFile, connectionString);
        for (var i = 0; i < indexes.Length; i++)
        {
            Assert.AreEqual(oids[i], await ScalarTextAsync(connectionString, $"SELECT 'public.{indexes[i]}'::regclass::oid::text"), $"{indexes[i]} was not rebuilt");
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
