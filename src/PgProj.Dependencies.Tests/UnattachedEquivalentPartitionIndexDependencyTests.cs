using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-422: a whole index on a partitioned table adopts an equivalent index a partition already has that is attached to nothing, so a partition's index the project declares
/// equivalent to an ancestor's whole index, and attaches to nothing, is created after that index: PostgreSQL then makes the parent's own index on the partition and leaves
/// the declared one apart, as written. Any other index of a partition is still created first (G-250), and a declared child is still adopted (G-414).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class UnattachedEquivalentPartitionIndexDependencyTests
{
    [TestMethod]
    public void AnOnOnlyIndexOfASubPartitionedPartitionIsCreatedAfterTheWholeParent()
    {
        var order = Order("""
            CREATE TABLE public.p (a integer) PARTITION BY RANGE (a);
            CREATE INDEX p_idx ON public.p (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (1) TO (100) PARTITION BY RANGE (a);
            CREATE INDEX p1_only ON ONLY public.p1 (a);
            CREATE TABLE public.p1_1 PARTITION OF public.p1 FOR VALUES FROM (1) TO (10);
            """);

        Assert.IsLessThan(order.IndexOf("public.p1_only"), order.IndexOf("public.p_idx"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.p_idx"), order.IndexOf("public.p1_1"), string.Join(",", order));
    }

    [TestMethod]
    public void AnEquivalentIndexOfALeafPartitionIsCreatedAfterTheWholeParent()
    {
        var order = Order("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_b ON public.p (b);
            CREATE INDEX p1_extra_b ON public.p1 (b);
            """);

        Assert.IsLessThan(order.IndexOf("public.p1_extra_b"), order.IndexOf("public.p_b"), string.Join(",", order));
    }

    [TestMethod]
    public void AnIndexOfAPartitionThatIsNotEquivalentIsStillCreatedFirstWhenTheCloneCouldTakeItsName()
    {
        var order = Order("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_b ON public.p (b);
            CREATE INDEX p1_b_idx ON public.p1 (b) WHERE a > 0;
            CREATE UNIQUE INDEX p1_b_idx1 ON public.p1 (b);
            CREATE INDEX p1_b_idx2 ON public.p1 USING hash (b);
            """);

        foreach (var index in new[] { "public.p1_b_idx", "public.p1_b_idx1", "public.p1_b_idx2" })
        {
            Assert.IsLessThan(order.IndexOf("public.p_b"), order.IndexOf(index), $"{index}: {string.Join(",", order)}");
        }
    }

    [TestMethod]
    public void AnIndexOfAPartitionWhoseNameTheCloneCannotTakeIsNotWaitedFor()
    {
        var graph = new DependencyAnalyzer().Analyze(Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_b ON public.p (b);
            CREATE UNIQUE INDEX p1_b_key ON public.p1 (b);
            """));

        Assert.DoesNotContain("public.p1_b_key", graph.GetDependencies("public.p_b").Select(static node => node.NodeId).ToList());
    }

    [TestMethod]
    public void TwoCrossingPairsOnOnePartitionDoNotWaitOnEachOther()
    {
        // The regression suite's indexing case: each parent index has an equivalent index on idxpart1 attached to nothing, so each of those waits for its parent (G-422);
        // neither parent may then wait for the other's, whose name its clone cannot take, or the four make a cycle.
        var order = Order("""
            CREATE TABLE public.idxpart (a integer, b integer, c text) PARTITION BY RANGE (a);
            CREATE TABLE public.idxpart1 PARTITION OF public.idxpart FOR VALUES FROM (0) TO (1000);
            CREATE INDEX idxpart_a_b_idx ON public.idxpart (a, b);
            CREATE UNIQUE INDEX idxpart_a_idx9 ON public.idxpart (a);
            CREATE INDEX idxpart1_2_a_b ON public.idxpart1 (a, b);
            CREATE UNIQUE INDEX idxpart1_a_idx14 ON public.idxpart1 (a);
            """);

        Assert.IsLessThan(order.IndexOf("public.idxpart1_2_a_b"), order.IndexOf("public.idxpart_a_b_idx"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.idxpart1_a_idx14"), order.IndexOf("public.idxpart_a_idx9"), string.Join(",", order));
    }

    [TestMethod]
    public void AnEquivalentIndexOfAGrandchildWaitsForEveryWholeAncestorThatWouldAdoptIt()
    {
        var order = Order("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.p11 PARTITION OF public.p1 FOR VALUES IN (1);
            CREATE INDEX p_b ON public.p (b);
            CREATE INDEX p1_b ON public.p1 (b);
            ALTER INDEX public.p_b ATTACH PARTITION public.p1_b;
            CREATE INDEX p11_spare ON public.p11 (b);
            """);

        Assert.IsLessThan(order.IndexOf("public.p_b"), order.IndexOf("public.p1_b"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.p11_spare"), order.IndexOf("public.p1_b"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.p11_spare"), order.IndexOf("public.p_b"), string.Join(",", order));
    }

    [TestMethod]
    public void AnEquivalentIndexAttachedToTheParentIsStillCreatedFirst()
    {
        var order = Order("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_b ON public.p (b);
            CREATE INDEX p1_custom ON public.p1 (b);
            ALTER INDEX public.p_b ATTACH PARTITION public.p1_custom;
            """);

        Assert.IsLessThan(order.IndexOf("public.p_b"), order.IndexOf("public.p1_custom"), string.Join(",", order));
    }

    [TestMethod]
    public void AnEquivalentIndexOfAPartitionIsNotOrderedAfterAnOnOnlyParent()
    {
        var graph = new DependencyAnalyzer().Analyze(Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_b ON ONLY public.p (b);
            CREATE INDEX p1_b_idx ON public.p1 (b);
            """));

        Assert.IsEmpty(graph.DetectCycles());
        Assert.IsFalse(graph.GetDependencies("public.p1_b_idx").Any(static node => node.NodeId == "public.p_b"));
    }

    private static List<string> Order(string sql)
    {
        var graph = new DependencyAnalyzer().Analyze(Build(sql));
        Assert.IsEmpty(graph.DetectCycles());
        return graph.TopologicalSort().Select(static node => node.NodeId).ToList();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
