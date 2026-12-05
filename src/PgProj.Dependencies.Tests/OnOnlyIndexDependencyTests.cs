using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-412: an index <c>ON ONLY</c> a partitioned table is made on the parent alone only if the partitions exist first (one created after it gets a clone of it), so it
/// depends on every partition of its table, at every level.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OnOnlyIndexDependencyTests
{
    private const string Partitioned = """
        CREATE INDEX p_a ON ONLY public.p (a);
        CREATE TABLE public.p (a integer, b integer) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10) PARTITION BY RANGE (b);
        CREATE TABLE public.p1a PARTITION OF public.p1 FOR VALUES FROM (0) TO (10);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (10) TO (20);
        """;

    [TestMethod]
    public void AnOnOnlyIndexDependsOnEveryPartition()
    {
        var graph = new DependencyAnalyzer().Analyze(Build(Partitioned));

        var dependencies = graph.GetDependencies("public.p_a").Select(static node => node.NodeId).ToArray();
        CollectionAssert.IsSubsetOf(new[] { "public.p", "public.p1", "public.p1a", "public.p2" }, dependencies, string.Join(",", dependencies));

        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        foreach (var partition in (string[])["public.p1", "public.p1a", "public.p2"])
        {
            Assert.IsGreaterThan(order.IndexOf(partition), order.IndexOf("public.p_a"), string.Join(",", order));
        }
    }

    [TestMethod]
    public void AWholeIndexNeedNotWaitForThePartitions()
    {
        var graph = new DependencyAnalyzer().Analyze(Build(Partitioned.Replace("ON ONLY", "ON", StringComparison.Ordinal)));

        Assert.IsFalse(graph.GetDependencies("public.p_a").Any(static node => node.NodeId is "public.p1" or "public.p2"));
    }

    [TestMethod]
    public void AnOnOnlyIndexOnAPlainTableDependsOnlyOnItsTable()
    {
        var graph = new DependencyAnalyzer().Analyze(Build("CREATE TABLE public.t (a int); CREATE TABLE public.c () INHERITS (public.t); CREATE INDEX t_a ON ONLY public.t (a);"));

        Assert.IsFalse(graph.GetDependencies("public.t_a").Any(static node => string.Equals(node.NodeId, "public.c", StringComparison.Ordinal)));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
