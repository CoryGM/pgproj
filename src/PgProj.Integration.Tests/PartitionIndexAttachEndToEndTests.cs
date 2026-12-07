using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-414 against a real server, on every version: a partition's index attached to its partitioned table's index (<c>ALTER INDEX ... ATTACH PARTITION</c>) is its own
/// object, deployed as written. The <c>pg_dump</c> form converges, a partial attach deploys an invalid parent that the missing attach later validates in place, a live
/// index is renamed or attached in place (same oid), a partition with a custom attached index is dropped, <c>--concurrently</c> builds a declared partition's index once,
/// a sub-partition chain converges, and <c>init</c> keeps the partition indexes nothing else would make.
/// </summary>
[TestClass]
public sealed class PartitionIndexAttachEndToEndTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);

        """;

    private const string PgDumpForm = Partitioned + """
        CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
        """;

    private const string Partial = Partitioned + """
        CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        """;

    private const string SubPartitioned = """
        CREATE TABLE public.s (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.s1 PARTITION OF public.s FOR VALUES IN (1) PARTITION BY LIST (b);
        CREATE TABLE public.s11 PARTITION OF public.s1 FOR VALUES IN (1);
        CREATE TABLE public.s12 PARTITION OF public.s1 FOR VALUES IN (2);
        CREATE INDEX s_a_idx ON ONLY public.s USING btree (a);
        CREATE INDEX s1_a_idx ON ONLY public.s1 USING btree (a);
        CREATE INDEX s11_a_idx ON public.s11 USING btree (a);
        CREATE INDEX s12_own ON public.s12 USING btree (a);
        ALTER INDEX public.s_a_idx ATTACH PARTITION public.s1_a_idx;
        ALTER INDEX public.s1_a_idx ATTACH PARTITION public.s11_a_idx;
        ALTER INDEX public.s1_a_idx ATTACH PARTITION public.s12_own;
        """;

    private static string ValidityQuery(string index) => $"SELECT indisvalid::text FROM pg_index WHERE indexrelid = 'public.{index}'::regclass";

    private static string OidQuery(string index) => $"SELECT 'public.{index}'::regclass::oid::text";

    private static string ParentQuery(string index)
        => $"SELECT coalesce((SELECT inhparent::regclass::text FROM pg_inherits WHERE inhrelid = 'public.{index}'::regclass), '')";

    private const string IndexesOfP1 = "SELECT string_agg(indexrelid::regclass::text, ',' ORDER BY 1) FROM pg_index WHERE indrelid = 'public.p1'::regclass";

    [TestMethod]
    public async Task ThePgDumpFormPublishesWholeAndConverges()
    {
        await WithProjectAsync("g414a", async (connectionString, projectFile, projectDirectory) =>
        {
            WriteSchema(projectDirectory, PgDumpForm);
            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(connectionString, ParentQuery("p1_a_idx")));
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(connectionString, ParentQuery("p2_a_idx")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await AssertRepublishKeepsAsync(projectFile, connectionString, "p_a_idx", "p1_a_idx");
        });
    }

    [TestMethod]
    public async Task APartialAttachDeploysAnInvalidParentAndTheMissingAttachValidatesItInPlace()
    {
        await WithProjectAsync("g414b", async (connectionString, projectFile, projectDirectory) =>
        {
            WriteSchema(projectDirectory, Partial);
            var published = await PublishAsync(projectFile, connectionString);
            StringAssert.Contains(published, "public.p2", "the build warns of the partition left without an index");
            Assert.AreEqual("false", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")), "deployed as written: the parent stays invalid");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var oid = await ScalarTextAsync(connectionString, OidQuery("p_a_idx"));
            WriteSchema(projectDirectory, PgDumpForm);
            await PublishAsync(projectFile, connectionString);
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")), "the attach validates the parent");
            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery("p_a_idx")), "in place, not rebuilt");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task AParentLeftInvalidByADroppedPartitionIsValidatedInPlace()
    {
        await WithProjectAsync("g414c", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partial + "\nDROP TABLE public.p2;");
            Assert.AreEqual("false", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")), "PostgreSQL keeps it invalid");
            var oid = await ScalarTextAsync(connectionString, OidQuery("p_a_idx"));

            WriteSchema(projectDirectory, """
                CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
                CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
                CREATE INDEX p_a_idx ON public.p USING btree (a);
                """);
            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery("p_a_idx")), "validated by attaching again, not rebuilt");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task APgDumpRoundTripConverges()
    {
        var sourceName = await CreateDatabaseAsync("g414ds");
        var targetName = await CreateDatabaseAsync("g414dt");
        var projectDirectory = CreateProjectDirectory("g414d");
        try
        {
            var source = ConnectionStringFor(sourceName);
            await ExecuteAsync(source, Partial + "\n" + SubPartitioned + """

                CREATE TABLE public.w (a integer) PARTITION BY LIST (a);
                CREATE TABLE public.w1 PARTITION OF public.w FOR VALUES IN (1);
                CREATE TABLE public.w2 PARTITION OF public.w FOR VALUES IN (2);
                CREATE INDEX w1_custom ON public.w1 (a);
                CREATE INDEX w_a_idx ON public.w (a);
                """);
            Assert.AreEqual("w_a_idx", await ScalarTextAsync(source, ParentQuery("w1_custom")), "the whole index adopted the custom one");

            WriteSchema(projectDirectory, Statements(await PostgresContainerFixture.PgDumpSchemaAsync(sourceName)));
            var projectFile = ProjectFile(projectDirectory);
            await AssertDiffIsEmptyAsync(projectFile, source);

            var target = ConnectionStringFor(targetName);
            await PublishAsync(projectFile, target);
            await AssertDiffIsEmptyAsync(projectFile, target);
            foreach (var index in (string[])["p_a_idx", "s_a_idx", "s1_a_idx", "w_a_idx"])
            {
                Assert.AreEqual(await ScalarTextAsync(source, ValidityQuery(index)), await ScalarTextAsync(target, ValidityQuery(index)), index);
            }

            Assert.AreEqual("w_a_idx", await ScalarTextAsync(target, ParentQuery("w1_custom")));
            Assert.AreEqual("s1_a_idx", await ScalarTextAsync(target, ParentQuery("s12_own")));
        }
        finally
        {
            await DropDatabaseAsync(sourceName);
            await DropDatabaseAsync(targetName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task InitKeepsThePartitionIndexesNothingElseMakes()
    {
        var sourceName = await CreateDatabaseAsync("g414es");
        var targetName = await CreateDatabaseAsync("g414et");
        var projectDirectory = CreateProjectDirectory("g414e");
        try
        {
            var source = ConnectionStringFor(sourceName);
            // Partial (defect 3: p1_a_idx, a generated name, was lost), whole with a custom child, and whole with clones only.
            await ExecuteAsync(source, Partial + """

                CREATE TABLE public.w (a integer) PARTITION BY LIST (a);
                CREATE TABLE public.w1 PARTITION OF public.w FOR VALUES IN (1);
                CREATE TABLE public.w2 PARTITION OF public.w FOR VALUES IN (2);
                CREATE INDEX w1_custom ON public.w1 (a);
                CREATE INDEX w_a_idx ON public.w (a);
                CREATE INDEX w_a_idx1 ON public.w (a);
                """);

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", source, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            var text = string.Join("\n", Directory.EnumerateFiles(scaffoldDirectory, "*.sql", SearchOption.AllDirectories).Select(File.ReadAllText));
            StringAssert.Contains(text, "ATTACH PARTITION public.p1_a_idx");
            StringAssert.Contains(text, "ATTACH PARTITION public.w1_custom");
            Assert.DoesNotContain("w2_a_idx", text, "a whole parent's clone is left to it");
            await AssertDiffIsEmptyAsync(scaffoldProject, source);

            var target = ConnectionStringFor(targetName);
            await PublishAsync(scaffoldProject, target);
            await AssertDiffIsEmptyAsync(scaffoldProject, target);
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(target, ParentQuery("p1_a_idx")), "the partial parent keeps its partition's index");
            Assert.AreEqual("false", await ScalarTextAsync(target, ValidityQuery("p_a_idx")));
            Assert.AreEqual("w_a_idx", await ScalarTextAsync(target, ParentQuery("w1_custom")));
        }
        finally
        {
            await DropDatabaseAsync(sourceName);
            await DropDatabaseAsync(targetName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AnotherNameForALiveAttachedIndexIsARename()
    {
        await WithProjectAsync("g414f", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partitioned + "CREATE INDEX p_a_idx ON public.p (a);");
            var oid = await ScalarTextAsync(connectionString, OidQuery("p1_a_idx"));

            WriteSchema(projectDirectory, Partitioned + """
                CREATE INDEX p_a_idx ON public.p USING btree (a);
                CREATE INDEX p1_custom ON public.p1 USING btree (a);
                ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
                """);
            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery("p1_custom")), "renamed in place");
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(connectionString, ParentQuery("p1_custom")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task AnUnattachedEquivalentIndexIsAttachedInPlace()
    {
        await WithProjectAsync("g414g", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partial + "\nCREATE INDEX p2_a_idx ON public.p2 (a);");
            var oid = await ScalarTextAsync(connectionString, OidQuery("p2_a_idx"));
            Assert.AreEqual(string.Empty, await ScalarTextAsync(connectionString, ParentQuery("p2_a_idx")));

            WriteSchema(projectDirectory, PgDumpForm);
            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery("p2_a_idx")), "attached in place");
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(connectionString, ParentQuery("p2_a_idx")));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task APartitionWithACustomAttachedIndexIsDropped()
    {
        // Defect 1: DROP INDEX of p2_custom came first, and PostgreSQL refused it (p_a_idx requires it).
        await WithProjectAsync("g414h", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partitioned + "CREATE INDEX p2_custom ON public.p2 (a);\nCREATE INDEX p_a_idx ON public.p (a);");
            WriteSchema(projectDirectory, """
                CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
                CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
                CREATE INDEX p_a_idx ON public.p USING btree (a);
                """);

            await PublishAsync(projectFile, connectionString, "--allow-destructive");

            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*) FROM pg_class WHERE relname IN ('p2', 'p2_custom')"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task UnderConcurrentlyADeclaredPartitionIndexIsBuiltOnce()
    {
        // Defect 2: p1 got p1_custom and a second clone, p1_a_idx, built by the parent's partition steps.
        await WithProjectAsync("g414i", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partitioned + "INSERT INTO public.p SELECT 1 + i % 2, i FROM generate_series(1, 100) i;");
            WriteSchema(projectDirectory, Partitioned + """
                CREATE INDEX p_a_idx ON public.p USING btree (a);
                CREATE INDEX p1_custom ON public.p1 USING btree (a);
                ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--concurrently", "--execute", "--lock-timeout", "5s");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            Assert.AreEqual("p1_custom", await ScalarTextAsync(connectionString, IndexesOfP1), "one index on p1");
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task ASubPartitionChainPublishesAndConverges()
    {
        await WithProjectAsync("g414j", async (connectionString, projectFile, projectDirectory) =>
        {
            WriteSchema(projectDirectory, SubPartitioned);
            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("s_a_idx")));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("s1_a_idx")));
            Assert.AreEqual("s1_a_idx", await ScalarTextAsync(connectionString, ParentQuery("s12_own")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await AssertRepublishKeepsAsync(projectFile, connectionString, "s_a_idx", "s12_own");
        });
    }

    private const string OnePartition = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);

        """;

    private const string AttachedToP = "SELECT count(*)::text FROM pg_inherits WHERE inhparent = 'public.p_a_idx'::regclass";

    [TestMethod]
    public async Task UnderConcurrentlyAChangedWholeParentWithLiveClonesConverges()
    {
        // Review finding 1: the live clones counted as declared, so the parent was made ON ONLY with no partition index and stayed invalid.
        await WithProjectAsync("g414k", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partitioned + "CREATE INDEX p_a_idx ON public.p (a);\nINSERT INTO public.p SELECT 1 + i % 2, i FROM generate_series(1, 100) i;");
            WriteSchema(projectDirectory, Partitioned + "CREATE INDEX p_a_idx ON public.p USING btree (a, b);");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--concurrently", "--execute", "--lock-timeout", "5s");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, AttachedToP), "each partition has its index");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task AnUnattachedIndexIsAdoptedByANewWholeParent()
    {
        // Review finding 2: the in-place ATTACH ran before the parent's CREATE INDEX, and failed.
        await WithProjectAsync("g414l", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partitioned + "CREATE INDEX p1_a_idx ON public.p1 (a);");
            var oid = await ScalarTextAsync(connectionString, OidQuery("p1_a_idx"));
            WriteSchema(projectDirectory, Partitioned + """
                CREATE INDEX p_a_idx ON public.p USING btree (a);
                CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
                ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
                """);

            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery("p1_a_idx")), "adopted, not rebuilt");
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(connectionString, ParentQuery("p1_a_idx")));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task ANewPartitionUnderTwoParentIndexesRenamesItsParentsClone()
    {
        // Review finding 3: p_a_idx's clone on p3 is p3_a_idx and p_a_hash's p3_a_idx1; the guessed name renamed the btree one.
        await WithProjectAsync("g414m", async (connectionString, projectFile, projectDirectory) =>
        {
            const string Parents = Partitioned + "CREATE INDEX p_a_idx ON public.p USING btree (a);\nCREATE INDEX p_a_hash ON public.p USING hash (a);\n";
            await ExecuteAsync(connectionString, Parents);
            WriteSchema(projectDirectory, Parents + """
                CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES IN (3);
                CREATE INDEX p3_hash ON public.p3 USING hash (a);
                ALTER INDEX public.p_a_hash ATTACH PARTITION public.p3_hash;
                """);

            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual("p_a_hash", await ScalarTextAsync(connectionString, ParentQuery("p3_hash")));
            Assert.AreEqual("hash", await ScalarTextAsync(connectionString, "SELECT am.amname FROM pg_class c JOIN pg_am am ON am.oid = c.relam WHERE c.oid = 'public.p3_hash'::regclass"));
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(connectionString, ParentQuery("p3_a_idx")), "the btree clone keeps its name");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task AChildMovedToAnotherParentWhileItsOldParentIsDroppedIsCreatedAgainUnderIt()
    {
        // Review finding 4: refused, though dropping p_a_idx takes p1_a_idx with it.
        await WithProjectAsync("g414n", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partial);
            WriteSchema(projectDirectory, Partitioned + """
                CREATE INDEX p_a_desc ON ONLY public.p USING btree (a DESC);
                CREATE INDEX p1_a_idx ON public.p1 USING btree (a DESC);
                ALTER INDEX public.p_a_desc ATTACH PARTITION public.p1_a_idx;
                """);

            await PublishAsync(projectFile, connectionString, "--allow-destructive");

            Assert.AreEqual("p_a_desc", await ScalarTextAsync(connectionString, ParentQuery("p1_a_idx")));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_class WHERE relname = 'p_a_idx'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task ARenamedChildOfAParentLeftInvalidValidatesIt()
    {
        // Review finding 5: the rename ran, but nothing attached again, so the parent stayed invalid and the diff never emptied.
        await WithProjectAsync("g414o", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partial + "\nDROP TABLE public.p2;");
            var oid = await ScalarTextAsync(connectionString, OidQuery("p_a_idx"));
            WriteSchema(projectDirectory, OnePartition + """
                CREATE INDEX p_a_idx ON public.p USING btree (a);
                CREATE INDEX p1_custom ON public.p1 USING btree (a);
                ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
                """);

            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            Assert.AreEqual(oid, await ScalarTextAsync(connectionString, OidQuery("p_a_idx")));
            Assert.AreEqual("p_a_idx", await ScalarTextAsync(connectionString, ParentQuery("p1_custom")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task AParentLeftInvalidThatIsRebuiltIsNotAttachedAgain()
    {
        // The re-attach named p1_own, which the parent's drop took with it.
        await WithProjectAsync("g414p", async (connectionString, projectFile, projectDirectory) =>
        {
            await ExecuteAsync(connectionString, Partitioned + "CREATE INDEX p_a_idx ON ONLY public.p (a);\nCREATE INDEX p1_own ON public.p1 (a);\nALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_own;\nDROP TABLE public.p2;");
            WriteSchema(projectDirectory, OnePartition + "CREATE INDEX p_a_idx ON public.p USING btree (a, b);");

            await PublishAsync(projectFile, connectionString);

            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ValidityQuery("p_a_idx")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    /// <summary>The statements of a <c>pg_dump</c> script: its settings, <c>psql</c> meta-commands, and comments left out.</summary>
    private static string Statements(string dump)
        => string.Join("\n", dump.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Where(static line => !line.StartsWith('\\') && !line.StartsWith("--", StringComparison.Ordinal) && !line.StartsWith("SET ", StringComparison.Ordinal)
                && !line.StartsWith("SELECT pg_catalog.set_config", StringComparison.Ordinal)));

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
