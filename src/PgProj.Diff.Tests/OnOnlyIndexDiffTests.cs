using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-412: <c>ON ONLY</c> is how an index is built, so it is compared one way. A live index reads as <c>ON ONLY</c> only while some partition has no index attached to
/// it: against a project index without <c>ONLY</c> that is a change (<c>IsOnly: True -&gt; False</c>), since those partitions have no index and a unique one is not
/// enforced on them. A whole live index (every partition's attached, or none to attach) satisfies a project that says <c>ON ONLY</c>.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OnOnlyIndexDiffTests
{
    private const string Partitioned = "CREATE TABLE public.p (a int, b int) PARTITION BY RANGE (a); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);";

    private const string OnOnly = Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);";

    private const string Whole = Partitioned + "CREATE INDEX p_a ON public.p (a);";

    [TestMethod]
    public void AnOnOnlyIndexAgainstItselfIsNoChange()
    {
        AssertNoChange(new DiffEngine().Diff(Build(OnOnly), Build(OnOnly)));
    }

    [TestMethod]
    [DataRow(Partitioned + "create index p_a on only public.p (a);")]
    [DataRow(Partitioned + "CREATE INDEX p_a\n    ON ONLY p\n    USING btree (a);")]
    [DataRow(Partitioned + "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" (\"a\");")]
    public void OnOnlyWrittenAnotherWayIsNoChange(string other)
    {
        AssertNoChange(new DiffEngine().Diff(Build(OnOnly), Build(other)));
        AssertNoChange(new DiffEngine().Diff(Build(other), Build(OnOnly)));
    }

    [TestMethod]
    public void AWholeLiveIndexSatisfiesAProjectThatSaysOnOnly()
    {
        // Every partition's index attached: PostgreSQL shows a whole index, which is what ON ONLY becomes.
        AssertNoChange(new DiffEngine().Diff(Build(Whole), Build(OnOnly)));
    }

    [TestMethod]
    public void AnOnOnlyLiveIndexIsAChangeForAProjectWithoutOnly()
    {
        var diff = new DiffEngine().Diff(Build(OnOnly), Build(Whole));

        var details = diff.Modified.Where(static change => change.NewNode is IndexDefinition).SelectMany(static change => change.Details).ToArray();
        var detail = details.Single();
        Assert.AreEqual(nameof(IndexDefinition.IsOnly), detail.PropertyName);
        Assert.AreEqual("True -> False", $"{detail.OldValue} -> {detail.NewValue}");
    }

    [TestMethod]
    public void OnOnlyOnAPlainTableIsNoChange()
    {
        // ONLY changes nothing on a table that is not partitioned, and PostgreSQL never shows it there.
        const string Plain = "CREATE TABLE public.t (a int); CREATE TABLE public.c () INHERITS (public.t);";
        AssertNoChange(new DiffEngine().Diff(Build(Plain + "CREATE INDEX t_a ON public.t (a);"), Build(Plain + "CREATE INDEX t_a ON ONLY public.t (a);")));
    }

    [TestMethod]
    public void AnotherChangeToAnOnOnlyIndexIsStillReported()
    {
        // The dangerous direction: ON ONLY on both sides must not hide a change of the key.
        var diff = new DiffEngine().Diff(Build(OnOnly), Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (b);"));

        var details = diff.Modified.Where(static change => change.NewNode is IndexDefinition).SelectMany(static change => change.Details).Select(static detail => detail.PropertyName).ToArray();
        CollectionAssert.Contains(details, nameof(IndexDefinition.KeyColumns));
        CollectionAssert.DoesNotContain(details, nameof(IndexDefinition.IsOnly));
    }

    private static void AssertNoChange(ChangeSet diff)
    {
        Assert.AreEqual(0, diff.Added.Count + diff.Removed.Count + diff.Modified.Count, string.Join("; ", diff.Modified.SelectMany(static change => change.Details).Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
