using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-414: a partition's index attached to its parent's. Attached to an index <c>ON ONLY</c> the parent, it is created after the parent (its <c>ATTACH</c> needs both), and
/// the parent, which makes no clones, does not wait for it. Attached to a whole parent, it is created first, so the parent's <c>CREATE INDEX</c> adopts it (G-237, G-250).
/// A sub-partition's chain orders each link the same way.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PartitionIndexAttachDependencyTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);

        """;

    [TestMethod]
    public void AChildOfAnOnOnlyParentIsCreatedAfterIt()
    {
        var graph = new DependencyAnalyzer().Analyze(Build(Partitioned + """
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            CREATE INDEX p2_a_idx ON public.p2 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p_a ATTACH PARTITION public.p2_a_idx;
            """));

        Assert.IsEmpty(graph.DetectCycles());
        CollectionAssert.Contains(graph.GetDependencies("public.p1_a_idx").Select(static node => node.NodeId).ToArray(), "public.p_a");
        Assert.IsFalse(graph.GetDependencies("public.p_a").Any(static node => node.NodeId is "public.p1_a_idx" or "public.p2_a_idx"));
        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        Assert.IsLessThan(order.IndexOf("public.p1_a_idx"), order.IndexOf("public.p_a"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.p_a"), order.IndexOf("public.p2"), string.Join(",", order));
    }

    [TestMethod]
    public void AChildOfAWholeParentIsCreatedBeforeIt()
    {
        var graph = new DependencyAnalyzer().Analyze(Build(Partitioned + """
            CREATE INDEX p_a ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_custom;
            """));

        Assert.IsEmpty(graph.DetectCycles());
        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        Assert.IsLessThan(order.IndexOf("public.p_a"), order.IndexOf("public.p1_custom"), string.Join(",", order));
    }

    [TestMethod]
    public void ASubPartitionChainHasNoCycleAndOrdersEachLink()
    {
        var graph = new DependencyAnalyzer().Analyze(Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.p11 PARTITION OF public.p1 FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON ONLY public.p1 (a);
            CREATE INDEX p11_a_idx ON public.p11 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p1_a_idx ATTACH PARTITION public.p11_a_idx;
            """));

        Assert.IsEmpty(graph.DetectCycles());
        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        Assert.IsLessThan(order.IndexOf("public.p1_a_idx"), order.IndexOf("public.p_a_idx"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.p11_a_idx"), order.IndexOf("public.p1_a_idx"), string.Join(",", order));
    }

    [TestMethod]
    public void AWholeGrandparentOverAnOnOnlyChildHasNoCycle()
    {
        var graph = new DependencyAnalyzer().Analyze(Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.p11 PARTITION OF public.p1 FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_own ON ONLY public.p1 (a);
            CREATE INDEX p11_own ON public.p11 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_own;
            ALTER INDEX public.p1_own ATTACH PARTITION public.p11_own;
            """));

        Assert.IsEmpty(graph.DetectCycles());
        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        Assert.IsLessThan(order.IndexOf("public.p_a_idx"), order.IndexOf("public.p1_own"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.p_a_idx"), order.IndexOf("public.p11_own"), string.Join(",", order));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
