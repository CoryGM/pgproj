using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-412: an index written <c>ON ONLY</c> its table keeps <see cref="IndexDefinition.IsOnly"/> through the passes and the comparison normalization, as written: on a
/// partitioned table, on a plain one (where <c>ONLY</c> changes nothing), and not on a table <c>LIKE</c> copies the index to.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OnOnlyIndexSemanticsTests
{
    private const string Partitioned = "CREATE TABLE public.p (a int) PARTITION BY RANGE (a); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);";

    [TestMethod]
    public void AnOnOnlyIndexOnAPartitionedTableIsOnly()
    {
        var model = Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);");

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.IsTrue(model.Indexes.Values.Single().IsOnly);
    }

    [TestMethod]
    public void AnIndexWithoutOnlyIsNotOnly()
    {
        Assert.IsFalse(Build(Partitioned + "CREATE INDEX p_a ON public.p (a);").Indexes.Values.Single().IsOnly);
    }

    [TestMethod]
    public void OnOnlyOnAPlainTableIsKeptAsWritten()
    {
        Assert.IsTrue(Build("CREATE TABLE public.t (a int); CREATE INDEX t_a ON ONLY public.t (a);").Indexes.Values.Single().IsOnly);
    }

    [TestMethod]
    public void AnIndexCopiedByLikeIsNotOnly()
    {
        var model = Build("CREATE TABLE public.t (a int); CREATE INDEX t_a ON ONLY public.t (a); CREATE TABLE public.q (LIKE public.t INCLUDING INDEXES);");

        Assert.IsTrue(model.Indexes.Values.Single(static index => index.TableName == "t").IsOnly);
        Assert.IsFalse(model.Indexes.Values.Single(static index => index.TableName == "q").IsOnly);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
