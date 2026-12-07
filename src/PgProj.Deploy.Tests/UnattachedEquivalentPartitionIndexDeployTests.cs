using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-422: a whole index created on a partitioned table adopts an equivalent index a partition has that is attached to nothing. A partition's index the project declares so,
/// attached to nothing, is created after the parent's whole index, so PostgreSQL makes the parent's own index on the partition and leaves the declared one apart. One the
/// database already has is dropped before a parent index this publish creates and created again after it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class UnattachedEquivalentPartitionIndexDeployTests
{
    private const string Tree = """
        CREATE TABLE public.p (a integer) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (1) TO (100) PARTITION BY RANGE (a);
        CREATE TABLE public.p1_1 PARTITION OF public.p1 FOR VALUES FROM (1) TO (10);

        """;

    private const string ParentIndex = "CREATE INDEX p_idx ON public.p (a);\n";

    private const string PartitionIndex = "CREATE INDEX p1_only ON ONLY public.p1 (a);\n";

    [TestMethod]
    public void TheParentsWholeIndexIsCreatedBeforeThePartitionsEquivalentOne()
    {
        var script = Script(DatabaseModel.Empty, Build(Tree + ParentIndex + PartitionIndex));

        var parent = script.IndexOf("CREATE INDEX \"p_idx\" ON \"public\".\"p\" USING btree (\"a\");", StringComparison.Ordinal);
        var partition = script.IndexOf("CREATE INDEX \"p1_only\" ON ONLY \"public\".\"p1\" USING btree (\"a\");", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, parent, script);
        Assert.IsGreaterThan(parent, partition, script);
        Assert.DoesNotContain("ATTACH PARTITION \"public\".\"p1_only\"", script);
    }

    [TestMethod]
    public void ALiveEquivalentIndexIsDroppedAndCreatedAgainAroundANewParentIndex()
    {
        var script = Script(Build(Tree + PartitionIndex), Build(Tree + ParentIndex + PartitionIndex));

        var drop = script.IndexOf("DROP INDEX \"public\".\"p1_only\"", StringComparison.Ordinal);
        var parent = script.IndexOf("CREATE INDEX \"p_idx\" ON \"public\".\"p\" USING btree (\"a\");", StringComparison.Ordinal);
        var create = script.IndexOf("CREATE INDEX \"p1_only\" ON ONLY \"public\".\"p1\" USING btree (\"a\");", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, drop, script);
        Assert.IsGreaterThan(drop, parent, script);
        Assert.IsGreaterThan(parent, create, script);
        var reasons = Batch(Build(Tree + PartitionIndex), Build(Tree + ParentIndex + PartitionIndex)).Operations
            .Where(static operation => operation.NodeId == "public.p1_only").Select(static operation => operation.Reason ?? string.Empty).ToArray();
        Assert.IsTrue(reasons.Any(static reason => reason.Contains("would take it over as its own index on the partition", StringComparison.Ordinal)), string.Join(" | ", reasons));
    }

    [TestMethod]
    public void ALiveEquivalentIndexIsNotRebuiltWhenTheParentIndexIsNotCreated()
    {
        var script = Script(Build(Tree + ParentIndex + PartitionIndex), Build(Tree + ParentIndex + PartitionIndex + "COMMENT ON INDEX public.p1_only IS 'kept';\n"));

        Assert.DoesNotContain("DROP INDEX", script);
        Assert.DoesNotContain("CREATE INDEX", script);
    }

    [TestMethod]
    public void ALiveIndexThatIsNotEquivalentIsNotRebuilt()
    {
        var script = Script(
            Build(Tree + "CREATE INDEX p1_only ON ONLY public.p1 (a) WHERE a > 5;\n"),
            Build(Tree + ParentIndex + "CREATE INDEX p1_only ON ONLY public.p1 (a) WHERE a > 5;\n"));

        Assert.DoesNotContain("DROP INDEX", script);
        StringAssert.Contains(script, "CREATE INDEX \"p_idx\" ON \"public\".\"p\" USING btree (\"a\");");
    }

    [TestMethod]
    public void ALiveIndexTheProjectAttachesIsAdoptedNotRebuilt()
    {
        var script = Script(
            Build(Tree + "CREATE INDEX p1_a ON public.p1 (a);\n"),
            Build(Tree + ParentIndex + "CREATE INDEX p1_a ON public.p1 (a);\nALTER INDEX public.p_idx ATTACH PARTITION public.p1_a;\n"));

        Assert.DoesNotContain("DROP INDEX", script);
    }

    [TestMethod]
    public void UnderConcurrentlyALiveEquivalentLeafIndexIsDroppedInTheTransactionAndBuiltAfter()
    {
        // The parent stays a plain CREATE INDEX in the transaction (p1 is sub-partitioned, so it cannot be made ON ONLY): p2_extra must be gone before it, not swapped
        // after the commit, or the parent adopts it and the concurrent drop fails.
        const string Tables = Tree + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);\n";
        const string Leaf = "CREATE INDEX p2_extra ON public.p2 (a);\n";
        var live = Build(Tables + Leaf);
        var plan = ConcurrentPublishPlan.Create(Batch(live, Build(Tables + ParentIndex + Leaf)), live, 18, new HashSet<(string, string)>());

        var transactional = string.Join("\n", plan.Transactional.Operations.Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal)));
        var drop = transactional.IndexOf("DROP INDEX \"public\".\"p2_extra\"", StringComparison.Ordinal);
        var parent = transactional.IndexOf("CREATE INDEX \"p_idx\" ON \"public\".\"p\" USING btree (\"a\");", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, drop, transactional);
        Assert.IsGreaterThan(drop, parent, transactional);
        Assert.DoesNotContain("p2_extra\" ON", transactional);

        var afterCommit = string.Join("\n", plan.AfterCommit.Select(static step => step.Sql));
        StringAssert.Contains(afterCommit, "CREATE INDEX CONCURRENTLY \"p2_extra\" ON \"public\".\"p2\" USING btree (\"a\");");
        Assert.DoesNotContain("_pgproj_new", afterCommit);
        Assert.DoesNotContain("DROP INDEX", afterCommit);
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
