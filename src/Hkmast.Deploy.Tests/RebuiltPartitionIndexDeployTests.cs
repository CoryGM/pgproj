// G-459 (package P3)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-414, G-422 and G-452: a partitioned table's index that the cascade of drops builds again after all is built again only. It is not also validated in place by
/// attaching a partition's index again, not left for the work after the commit, and a removed parent index is dropped before its partitions' indexes are created again.
/// </summary>
[TestClass]
public sealed class RebuiltPartitionIndexDeployTests
{
    private const string Tables = "CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1); ";

    [TestMethod]
    public void AnInvalidIndexTheCascadeBuildsAgainIsNotAlsoAttachedAgain()
    {
        // p2_a_idx is invalid and its one partition has an index attached, so it would be validated in place; but dropping p_a_idx takes it, so it is created anew.
        const string Nested = Tables + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2) PARTITION BY LIST (b); CREATE TABLE public.p21 PARTITION OF public.p2 FOR VALUES IN (1);\n";
        var live = Invalid(Build(Nested + "CREATE INDEX p_a_idx ON ONLY public.p (a); CREATE INDEX p1_a_idx ON public.p1 (a); ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;"
            + " CREATE INDEX p2_a_idx ON ONLY public.p2 (a); ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx; CREATE INDEX p21_a_idx ON public.p21 (a); ALTER INDEX public.p2_a_idx ATTACH PARTITION public.p21_a_idx;"),
            "public.p2_a_idx");
        var project = Build(Nested + "CREATE INDEX p1_a_idx ON public.p1 (a); CREATE INDEX p2_a_idx ON public.p2 (a); CREATE INDEX p21_a_idx ON public.p21 (a); ALTER INDEX public.p2_a_idx ATTACH PARTITION public.p21_a_idx;");
        var statements = Statements(live, project);

        Assert.IsLessThan(IndexOf(statements, "CREATE INDEX \"p2_a_idx\""), IndexOf(statements, "DROP INDEX \"public\".\"p_a_idx\""), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("ALTER INDEX", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AnIndexTheCascadeBuildsAgainIsNotLeftForAfterTheCommit()
    {
        // p_a_idx lacks p2's index and could be finished after the commit; but its invalid partition's index is built again, which drops it, so it is created whole.
        const string Flat = Tables + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);\n";
        var live = Invalid(Build(Flat + "CREATE INDEX p_a_idx ON ONLY public.p (a); CREATE INDEX p1_a_idx ON public.p1 (a); ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;"), "public.p1_a_idx");
        var project = Build(Flat + "CREATE INDEX p_a_idx ON public.p (a); CREATE INDEX p1_a_idx ON public.p1 (a); ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;");
        var batch = new ScriptGenerator { FinishPartitionedIndexesAfterCommit = true }.Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
        var statements = Statements(batch);

        Assert.IsGreaterThan(IndexOf(statements, "DROP INDEX \"public\".\"p_a_idx\""), IndexOf(statements, "CREATE INDEX \"p_a_idx\" ON \"public\".\"p\""), Show(statements));
        Assert.IsEmpty(batch.UnfinishedPartitionedIndexes);
    }

    [TestMethod]
    public void ARemovedParentIndexIsDroppedBeforeItsPartitionsIndexIsCreatedAgain()
    {
        // The project keeps p1_a_idx attached to nothing: PostgreSQL drops it with p_a_idx, so p_a_idx goes first and p1_a_idx is created after.
        const string Flat = Tables + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);\n";
        var statements = Statements(
            Build(Flat + "CREATE INDEX p_a_idx ON ONLY public.p (a); CREATE INDEX p1_a_idx ON public.p1 (a); ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx; CREATE INDEX p2_b ON public.p2 (b);"),
            Build(Flat + "CREATE INDEX p1_a_idx ON public.p1 (a); CREATE INDEX p2_b ON public.p2 (b);"));

        Assert.IsLessThan(IndexOf(statements, "CREATE INDEX \"p1_a_idx\""), IndexOf(statements, "DROP INDEX \"public\".\"p_a_idx\""), Show(statements));
    }

    private static DatabaseModel Invalid(DatabaseModel model, string key)
    {
        model.Indexes = model.Indexes.ToDictionary(static pair => pair.Key, pair => pair.Key == key ? pair.Value with { IsValid = false } : pair.Value, SqlIdentifiers.NameComparer);
        return model;
    }
}
