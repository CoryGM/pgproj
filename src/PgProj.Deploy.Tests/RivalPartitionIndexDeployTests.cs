using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-423: two whole indexes on one partitioned table that PostgreSQL finds equivalent (here, differing only in key order) are rivals: either's <c>CREATE INDEX</c> could adopt
/// the index of the other's that the project attaches on a partition. Each is created <c>ON ONLY</c> the table, the partitions' indexes the project declares are attached to it
/// by name, and every other partition gets an index PostgreSQL names, attached to it. A live tree attached the wrong way is built again; a whole index with no rival is created
/// whole, as before.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RivalPartitionIndexDeployTests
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

        """;

    private const string AsWritten = """
        ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_asc_desc;
        ALTER INDEX public.r_desc_desc ATTACH PARTITION public.r1_desc_desc;

        """;

    private const string Crossed = """
        ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_desc_desc;
        ALTER INDEX public.r_desc_desc ATTACH PARTITION public.r1_asc_desc;

        """;

    [TestMethod]
    public void EachRivalIsCreatedOnOnlyAndItsPartitionsIndexesAreAttachedByName()
    {
        var script = Script(DatabaseModel.Empty, Build(Tables + Indexes + AsWritten));

        var ascParent = script.IndexOf("CREATE INDEX \"r_asc_desc\" ON ONLY \"public\".\"r\" USING btree (\"created_at\", \"id\" DESC);", StringComparison.Ordinal);
        var ascChild = script.IndexOf("CREATE INDEX \"r1_asc_desc\" ON \"public\".\"r1\" USING btree (\"created_at\", \"id\" DESC);\nALTER INDEX \"public\".\"r_asc_desc\" ATTACH PARTITION \"public\".\"r1_asc_desc\";", StringComparison.Ordinal);
        var descParent = script.IndexOf("CREATE INDEX \"r_desc_desc\" ON ONLY \"public\".\"r\" USING btree (\"created_at\" DESC, \"id\" DESC);", StringComparison.Ordinal);
        var descChild = script.IndexOf("CREATE INDEX \"r1_desc_desc\" ON \"public\".\"r1\" USING btree (\"created_at\" DESC, \"id\" DESC);\nALTER INDEX \"public\".\"r_desc_desc\" ATTACH PARTITION \"public\".\"r1_desc_desc\";", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, ascParent, script);
        Assert.IsGreaterThan(ascParent, ascChild, script);
        Assert.IsGreaterThanOrEqualTo(0, descParent, script);
        Assert.IsGreaterThan(descParent, descChild, script);
    }

    [TestMethod]
    public void APartitionWithoutADeclaredIndexGetsOneThatPostgreSqlNames()
    {
        var script = Script(DatabaseModel.Empty, Build(Tables + Indexes + AsWritten));

        // r2 has no index of the project's: each rival gives it one created without a name, found as the index r2 did not have before, and attached.
        StringAssert.Contains(script, "EXECUTE 'CREATE INDEX ON \"public\".\"r2\" USING btree (\"created_at\", \"id\" DESC)';");
        StringAssert.Contains(script, "EXECUTE 'CREATE INDEX ON \"public\".\"r2\" USING btree (\"created_at\" DESC, \"id\" DESC)';");
        StringAssert.Contains(script, "SELECT indexrelid::regclass INTO STRICT made1 FROM pg_catalog.pg_index WHERE indrelid = '\"public\".\"r2\"'::regclass AND indexrelid <> ALL (known);");
        StringAssert.Contains(script, "EXECUTE format('ALTER INDEX %s ATTACH PARTITION %s', '\"public\".\"r_asc_desc\"'::regclass, made1);");
        StringAssert.Contains(script, "EXECUTE format('ALTER INDEX %s ATTACH PARTITION %s', '\"public\".\"r_desc_desc\"'::regclass, made1);");
        Assert.DoesNotContain("\"public\".\"r1\" USING btree (\"created_at\", \"id\" DESC)'", script);
    }

    [TestMethod]
    public void ASubPartitionedPartitionWithoutADeclaredIndexGetsOneOnOnlyItWithItsOwnPartitionsIndexes()
    {
        const string SubPartitioned = """
            CREATE TABLE public.r (created_at integer, id integer) PARTITION BY LIST (id);
            CREATE TABLE public.r2 PARTITION OF public.r FOR VALUES IN (2) PARTITION BY LIST (created_at);
            CREATE TABLE public.r2_1 PARTITION OF public.r2 FOR VALUES IN (1);
            CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
            CREATE INDEX r_desc_desc ON public.r (created_at DESC, id DESC);

            """;
        var script = Script(DatabaseModel.Empty, Build(SubPartitioned));

        var intermediate = script.IndexOf("EXECUTE 'CREATE INDEX ON ONLY \"public\".\"r2\" USING btree (\"created_at\", \"id\" DESC)';", StringComparison.Ordinal);
        var leaf = script.IndexOf("EXECUTE 'CREATE INDEX ON \"public\".\"r2_1\" USING btree (\"created_at\", \"id\" DESC)';", StringComparison.Ordinal);
        var leafAttached = script.IndexOf("EXECUTE format('ALTER INDEX %s ATTACH PARTITION %s', made1, made2);", StringComparison.Ordinal);
        var intermediateAttached = script.IndexOf("EXECUTE format('ALTER INDEX %s ATTACH PARTITION %s', '\"public\".\"r_asc_desc\"'::regclass, made1);", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, intermediate, script);
        Assert.IsGreaterThan(intermediate, leaf, script);
        Assert.IsGreaterThan(leaf, leafAttached, script);
        Assert.IsGreaterThan(leafAttached, intermediateAttached, script);
    }

    [TestMethod]
    public void AWholeIndexWithoutARivalIsCreatedWholeAsBefore()
    {
        var script = Script(DatabaseModel.Empty, Build(Tables + """
            CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
            CREATE INDEX r_id ON public.r (id);
            CREATE INDEX r1_asc_desc ON public.r1 (created_at, id DESC);
            ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_asc_desc;

            """));

        StringAssert.Contains(script, "CREATE INDEX \"r_asc_desc\" ON \"public\".\"r\" USING btree (\"created_at\", \"id\" DESC);");
        StringAssert.Contains(script, "CREATE INDEX \"r_id\" ON \"public\".\"r\" USING btree (\"id\");");
        Assert.DoesNotContain("ON ONLY", script);
        Assert.DoesNotContain("ATTACH PARTITION", script);
        Assert.DoesNotContain("DO $pgproj$", script);
    }

    [TestMethod]
    public void ALiveTreeAttachedTheWrongWayIsBuiltAgainNotRefused()
    {
        var live = Build(Tables + Indexes + Crossed);
        var target = Build(Tables + Indexes + AsWritten);
        var batch = Batch(live, target);
        var script = Script(live, target);

        Assert.IsEmpty(batch.Operations.OfType<BlockedOperation>().ToList(), script);
        var ascDrop = script.IndexOf("DROP INDEX \"public\".\"r_asc_desc\"", StringComparison.Ordinal);
        var descDrop = script.IndexOf("DROP INDEX \"public\".\"r_desc_desc\"", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, ascDrop, script);
        Assert.IsGreaterThanOrEqualTo(0, descDrop, script);
        Assert.DoesNotContain("DROP INDEX \"public\".\"r1_", script);
        var ascParent = script.IndexOf("CREATE INDEX \"r_asc_desc\" ON ONLY \"public\".\"r\"", StringComparison.Ordinal);
        Assert.IsGreaterThan(Math.Max(ascDrop, descDrop), ascParent, script);
        StringAssert.Contains(script, "ALTER INDEX \"public\".\"r_asc_desc\" ATTACH PARTITION \"public\".\"r1_asc_desc\";");
        StringAssert.Contains(script, "ALTER INDEX \"public\".\"r_desc_desc\" ATTACH PARTITION \"public\".\"r1_desc_desc\";");
        var reasons = batch.Operations.Where(static operation => operation.NodeId is "public.r_asc_desc" or "public.r_desc_desc").Select(static operation => operation.Reason ?? string.Empty).ToArray();
        Assert.IsTrue(reasons.Any(static reason => reason.Contains("PostgreSQL cannot detach a partition's index", StringComparison.Ordinal)), string.Join(" | ", reasons));
    }

    [TestMethod]
    public void ALiveTreeAttachedAsWrittenIsLeftAlone()
    {
        var script = Script(Build(Tables + Indexes + AsWritten), Build(Tables + Indexes + AsWritten));

        Assert.AreEqual(string.Empty, script);
    }

    [TestMethod]
    public void MovingAnAttachedIndexToAParentThatIsNoRivalIsStillRefused()
    {
        const string Parents = """
            CREATE INDEX r_a ON public.r (created_at);
            CREATE INDEX r_a_partial ON public.r (created_at) WHERE id > 0;
            CREATE INDEX r1_a ON public.r1 (created_at);

            """;
        var batch = Batch(
            Build(Tables + Parents + "ALTER INDEX public.r_a ATTACH PARTITION public.r1_a;\n"),
            Build(Tables + Parents.Replace("CREATE INDEX r1_a ON public.r1 (created_at);", "CREATE INDEX r1_a ON public.r1 (created_at) WHERE id > 0;", StringComparison.Ordinal)
                + "ALTER INDEX public.r_a_partial ATTACH PARTITION public.r1_a;\n"));

        Assert.IsTrue(batch.Operations.OfType<BlockedOperation>().Any(static blocked => blocked.Message.Contains("cannot detach", StringComparison.Ordinal)),
            string.Join(" | ", batch.Operations.Select(static operation => operation.GenerateSql())));
    }

    [TestMethod]
    public void UnderConcurrentlyRivalsOnALiveTableAreBuiltByThePartitionStepsNotInTheTransaction()
    {
        var live = Build(Tables);
        var plan = ConcurrentPublishPlan.Create(Batch(live, Build(Tables + Indexes + AsWritten)), live, 18, new HashSet<(string, string)>());

        var transactional = string.Join("\n", plan.Transactional.Operations.Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal)));
        StringAssert.Contains(transactional, "CREATE INDEX \"r_asc_desc\" ON ONLY \"public\".\"r\"");
        StringAssert.Contains(transactional, "CREATE INDEX \"r_desc_desc\" ON ONLY \"public\".\"r\"");
        Assert.DoesNotContain("DO $pgproj$", transactional);

        var afterCommit = string.Join("\n", plan.AfterCommit.Select(static step => step.Sql));
        StringAssert.Contains(afterCommit, "CREATE INDEX CONCURRENTLY \"r1_asc_desc\" ON \"public\".\"r1\"");
        StringAssert.Contains(afterCommit, "ALTER INDEX \"public\".\"r_asc_desc\" ATTACH PARTITION \"public\".\"r1_asc_desc\";");
        StringAssert.Contains(afterCommit, "ALTER INDEX \"public\".\"r_desc_desc\" ATTACH PARTITION \"public\".\"r1_desc_desc\";");
        StringAssert.Contains(afterCommit, "ON \"public\".\"r2\" USING btree (\"created_at\", \"id\" DESC);");
        StringAssert.Contains(afterCommit, "ON \"public\".\"r2\" USING btree (\"created_at\" DESC, \"id\" DESC);");
    }

    private static OperationBatch Batch(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static string Script(DatabaseModel oldModel, DatabaseModel newModel)
    {
        var lines = Batch(oldModel, newModel).Operations.Where(static operation => operation is not SchemaCreateOperation)
            .SelectMany(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            .Where(static line => line.Length > 0);
        return string.Join("\n", lines).Trim();
    }

    private static DatabaseModel Build(string sql)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
        return model;
    }
}
