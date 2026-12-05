namespace PgProj.Parser.Tests;

/// <summary>
/// G-412: <c>CREATE INDEX ... ON ONLY t</c> was read without its <c>ONLY</c> (the relation's <c>inh</c>), so the index was published on every partition. It is read into
/// <see cref="IndexNode.IsOnly"/>.
/// </summary>
[TestClass]
public sealed class OnOnlyIndexParsingTests
{
    [TestMethod]
    [DataRow("CREATE INDEX p_a ON ONLY public.p (a);")]
    [DataRow("create index p_a on only p (a);")]
    [DataRow("CREATE UNIQUE INDEX p_a ON ONLY public.p USING btree (a) WHERE a > 0;")]
    [DataRow("CREATE INDEX ON ONLY public.p (a);")]
    [DataRow("CREATE INDEX IF NOT EXISTS p_a ON ONLY public.p (a);")]
    public void OnOnlyIsRead(string sql)
    {
        var tree = new PgQueryParser().Parse(sql);

        Assert.IsFalse(tree.HasErrors, string.Join(Environment.NewLine, tree.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var index = tree.Indexes.Single();
        Assert.IsTrue(index.IsOnly);
        Assert.AreEqual("p", index.TableName);
    }

    [TestMethod]
    [DataRow("CREATE INDEX p_a ON public.p (a);")]
    [DataRow("CREATE INDEX p_a ON public.p * (a);")]
    [DataRow("CREATE UNIQUE INDEX p_a ON p USING btree (a);")]
    public void AnIndexWithoutOnlyIsNotOnly(string sql)
    {
        Assert.IsFalse(new PgQueryParser().Parse(sql).Indexes.Single().IsOnly);
    }

    [TestMethod]
    public void OnOnlyIsNotReportedAsAnUnreadClause()
    {
        var tree = new PgQueryParser().Parse("CREATE INDEX p_a ON ONLY public.p (a);");

        Assert.IsFalse(tree.Diagnostics.Any(static diagnostic => diagnostic.Message.Contains("not modeled", StringComparison.Ordinal)), string.Join("; ", tree.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    public void AnIndexCopiedByLikeIsAWholeIndex()
    {
        // LIKE ... INCLUDING INDEXES copies the index as a whole one, whatever ONLY its source was created with.
        var (trees, _) = TableLikeExpander.Apply([new PgQueryParser().Parse("CREATE TABLE public.p (a int); CREATE INDEX p_a ON ONLY public.p (a); CREATE TABLE public.q (LIKE public.p INCLUDING INDEXES);")]);
        var indexes = trees.Single().Nodes.OfType<IndexNode>().ToArray();

        Assert.IsTrue(indexes.Single(static index => index.TableName == "p").IsOnly);
        Assert.IsFalse(indexes.Single(static index => index.TableName == "q").IsOnly);
    }
}
