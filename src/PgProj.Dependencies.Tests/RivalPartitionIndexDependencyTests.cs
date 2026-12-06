using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-423: two whole indexes on one partitioned table that are equivalent as PostgreSQL compares them (here, differing only in key order) are rivals: either's
/// <c>CREATE INDEX</c> would adopt the index of the other's left on a partition. Publish creates each <c>ON ONLY</c> the table, so each waits for the partitions, as an index
/// the project writes <c>ON ONLY</c> does (G-412), and the partitions' indexes attached to it wait for it (G-414), instead of being made first for it to adopt.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RivalPartitionIndexDependencyTests
{
    private const string Rivals = """
        CREATE TABLE public.r (created_at integer, id integer) PARTITION BY LIST (id);
        CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);
        CREATE TABLE public.r2 PARTITION OF public.r FOR VALUES IN (2);
        CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
        CREATE INDEX r_desc_desc ON public.r (created_at DESC, id DESC);
        CREATE INDEX r1_asc_desc ON public.r1 (created_at, id DESC);
        CREATE INDEX r1_desc_desc ON public.r1 (created_at DESC, id DESC);
        ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_asc_desc;
        ALTER INDEX public.r_desc_desc ATTACH PARTITION public.r1_desc_desc;

        """;

    [TestMethod]
    public void EachRivalIsCreatedAfterThePartitionsAndBeforeTheIndexesAttachedToIt()
    {
        var order = Order(Rivals);

        foreach (var (parent, child) in new[] { ("public.r_asc_desc", "public.r1_asc_desc"), ("public.r_desc_desc", "public.r1_desc_desc") })
        {
            Assert.IsLessThan(order.IndexOf(parent), order.IndexOf("public.r1"), string.Join(",", order));
            Assert.IsLessThan(order.IndexOf(parent), order.IndexOf("public.r2"), string.Join(",", order));
            Assert.IsLessThan(order.IndexOf(child), order.IndexOf(parent), string.Join(",", order));
        }
    }

    [TestMethod]
    public void AWholeIndexWithoutARivalStillWaitsForTheIndexesAttachedToIt()
    {
        var order = Order("""
            CREATE TABLE public.r (created_at integer, id integer) PARTITION BY LIST (id);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);
            CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
            CREATE INDEX r_other ON public.r (id);
            CREATE INDEX r1_asc_desc ON public.r1 (created_at, id DESC);
            ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_asc_desc;
            """);

        Assert.IsLessThan(order.IndexOf("public.r_asc_desc"), order.IndexOf("public.r1_asc_desc"), string.Join(",", order));
    }

    [TestMethod]
    public void AnEquivalentIndexAttachedToNothingDoesNotWaitForARival()
    {
        // Neither rival adopts anything, so the G-422 edge from an equivalent partition index attached to nothing to the whole parent is not needed.
        var graph = new DependencyAnalyzer().Analyze(Build(Rivals + "CREATE INDEX r2_apart ON public.r2 (created_at, id);\n"));

        var dependencies = graph.GetDependencies("public.r2_apart").Select(static node => node.NodeId).ToList();
        Assert.DoesNotContain("public.r_asc_desc", dependencies);
        Assert.DoesNotContain("public.r_desc_desc", dependencies);
        Assert.IsEmpty(graph.DetectCycles());
    }

    [TestMethod]
    public void RivalsOnASubPartitionedTreeMakeNoCycle()
    {
        var order = Order("""
            CREATE TABLE public.r (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.r1_1 PARTITION OF public.r1 FOR VALUES IN (1);
            CREATE INDEX r_ab ON public.r (a, b);
            CREATE INDEX r_ab_desc ON public.r (a DESC, b);
            CREATE INDEX r1_ab ON public.r1 (a, b);
            CREATE INDEX r1_ab_desc ON public.r1 (a DESC, b);
            ALTER INDEX public.r_ab ATTACH PARTITION public.r1_ab;
            ALTER INDEX public.r_ab_desc ATTACH PARTITION public.r1_ab_desc;
            CREATE INDEX r1_1_ab ON public.r1_1 (a, b);
            ALTER INDEX public.r1_ab ATTACH PARTITION public.r1_1_ab;
            """);

        Assert.IsLessThan(order.IndexOf("public.r1_ab"), order.IndexOf("public.r_ab"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.r1_1_ab"), order.IndexOf("public.r1_ab"), string.Join(",", order));
        Assert.IsLessThan(order.IndexOf("public.r_ab"), order.IndexOf("public.r1_1"), string.Join(",", order));
    }

    private static List<string> Order(string sql)
    {
        var graph = new DependencyAnalyzer().Analyze(Build(sql));
        Assert.IsEmpty(graph.DetectCycles());
        return graph.TopologicalSort().Select(static node => node.NodeId).ToList();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
