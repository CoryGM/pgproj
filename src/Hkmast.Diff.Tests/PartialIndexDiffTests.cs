using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: what <see cref="PartitionIndexAttachDiffTests"/> leaves out of G-414 and G-452. An index <c>ON ONLY</c> a partitioned table is whole when each partition, in
/// whatever schema, has an index attached to it, and partial when a partition has none or the table has no partitions. A project partition index attached to a parent
/// no live one is attached to is added, and a renamed one does not make its table look changed. <see cref="DiffEngine.IsSameIndex"/> compares against both models, and
/// never matches a live index that is invalid.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PartialIndexDiffTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);

        """;

    private const string Whole = Partitioned + """
        CREATE INDEX p_a_idx ON ONLY public.p (a);
        CREATE INDEX p1_a_idx ON public.p1 (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        """;

    [TestMethod]
    public void AnIndexOnlyOnATableWithoutPartitionsIsPartial()
    {
        const string Table = "CREATE TABLE public.p (a integer) PARTITION BY LIST (a);";

        var diff = Diff(Table + "CREATE INDEX p_a_idx ON ONLY public.p (a);", Table + "CREATE INDEX p_a_idx ON public.p (a);");

        Assert.AreEqual(nameof(IndexDefinition.IsOnly), diff.Modified.Single(static change => change.NodeId == "public.p_a_idx").Details.Single().PropertyName);
    }

    [TestMethod]
    [DataRow("CREATE SCHEMA s2; CREATE TABLE public.p (a integer) PARTITION BY LIST (a); CREATE TABLE s2.p1 PARTITION OF public.p FOR VALUES IN (1);", "s2.p1", "public.p")]
    [DataRow("CREATE TABLE p (a integer) PARTITION BY LIST (a); CREATE TABLE p1 PARTITION OF p FOR VALUES IN (1);", "p1", "p")]
    public void AnIndexOnlyWhosePartitionsAllHaveOneAttachedIsWhole(string tables, string partition, string parent)
    {
        // A partition in another schema than its table's, and names written without a schema.
        var children = $"CREATE INDEX p1_a_idx ON {partition} (a); ALTER INDEX p_a_idx ATTACH PARTITION {partition[..^2]}p1_a_idx;";
        var whole = tables + $"CREATE INDEX p_a_idx ON ONLY {parent} (a);" + children;
        var plain = tables + $"CREATE INDEX p_a_idx ON {parent} (a);" + children;

        AssertNoChange(Diff(whole, plain));
        AssertNoChange(Diff(plain, whole));
    }

    [TestMethod]
    public void AChildAttachedToAParentNoLiveChildIsAttachedToIsAdded()
    {
        const string Parents = Partitioned + "CREATE INDEX p_a_idx ON ONLY public.p (a); CREATE INDEX p_b_idx ON ONLY public.p (b);";

        var diff = Diff(
            Parents + "CREATE INDEX p1_a_idx ON public.p1 (a); ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;",
            Parents + "CREATE INDEX p1_b_idx ON public.p1 (b); ALTER INDEX public.p_b_idx ATTACH PARTITION public.p1_b_idx;");

        Assert.AreEqual("public.p1_b_idx", diff.Added.Single().NodeId, Describe(diff));
    }

    [TestMethod]
    public void ARenamedChildDoesNotChangeItsTable()
    {
        var diff = Diff(Whole, Whole.Replace("p1_a_idx", "p1_x_idx", StringComparison.Ordinal));

        // The table lists the renamed index among its modified ones, but its own list of indexes is the same.
        Assert.AreEqual("~public.p1 [ModifiedIndexes:  -> p1_x_idx]; ~public.p1_x_idx [Name: p1_a_idx -> p1_x_idx]", Describe(diff));
    }

    [TestMethod]
    public void AWholeIndexWrittenOnlyIsTheSameAsTheLiveOne()
    {
        // The project's ON ONLY index, whose partition has one attached, is whole as the live one is.
        var live = Build(Partitioned + "CREATE INDEX p_a_idx ON public.p (a); CREATE INDEX p1_a_idx ON public.p1 (a); ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;");
        var project = Build(Whole);

        Assert.IsTrue(DiffEngine.IsSameIndex(live, project, live.Indexes["public.p_a_idx"], project.Indexes["public.p_a_idx"]));
    }

    [TestMethod]
    public void IsSameIndexResolvesNamesInTheModels()
    {
        // An unqualified collation is the one along the search path, which app is not on: in the models it is not app.ci (G-355), though the names alone could be.
        const string Objects = "CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'und', deterministic = false); CREATE TABLE app.t (a text);";
        var live = Build(Objects + "CREATE INDEX t_a_idx ON app.t (a COLLATE app.ci);");
        var project = Build(Objects + "CREATE INDEX t_a_idx ON app.t (a COLLATE ci);");

        Assert.IsFalse(DiffEngine.IsSameIndex(live, project, live.Indexes["app.t_a_idx"], project.Indexes["app.t_a_idx"]));
        Assert.IsTrue(DiffEngine.IsSameIndex(live, live, live.Indexes["app.t_a_idx"], live.Indexes["app.t_a_idx"]));
    }

    [TestMethod]
    public void ALiveIndexOnlyOnItsTableIsNeverTheSame()
    {
        var model = Build("CREATE TABLE public.p (a integer) PARTITION BY LIST (a); CREATE INDEX p_a_idx ON ONLY public.p (a);");
        var index = model.Indexes["public.p_a_idx"];

        Assert.IsTrue(index.IsValid);
        Assert.IsFalse(DiffEngine.IsSameIndex(model, model, index, index));
    }

    [TestMethod]
    public void AnInvalidLiveIndexIsNeverTheSame()
    {
        var model = Build("CREATE TABLE public.t (a integer); CREATE INDEX t_a_idx ON public.t (a);");
        var index = model.Indexes["public.t_a_idx"];

        Assert.IsTrue(DiffEngine.IsSameIndex(model, model, index, index));
        Assert.IsFalse(DiffEngine.IsSameIndex(model, model, index with { IsValid = false }, index));
    }

    [TestMethod]
    public void IsSameIndexRefusesANullByName()
    {
        var model = Build("CREATE TABLE public.t (a integer); CREATE INDEX t_a_idx ON public.t (a);");
        var index = model.Indexes["public.t_a_idx"];

        Assert.AreEqual("liveModel", Assert.ThrowsExactly<ArgumentNullException>(() => DiffEngine.IsSameIndex(null!, model, index, index)).ParamName);
        Assert.AreEqual("projectModel", Assert.ThrowsExactly<ArgumentNullException>(() => DiffEngine.IsSameIndex(model, null!, index, index)).ParamName);
        Assert.AreEqual("liveIndex", Assert.ThrowsExactly<ArgumentNullException>(() => DiffEngine.IsSameIndex(model, model, null!, index)).ParamName);
        Assert.AreEqual("projectIndex", Assert.ThrowsExactly<ArgumentNullException>(() => DiffEngine.IsSameIndex(model, model, index, null!)).ParamName);
    }

    private static void AssertNoChange(ChangeSet diff) => Assert.AreEqual(0, diff.Added.Count + diff.Removed.Count + diff.Modified.Count, Describe(diff));

    private static string Describe(ChangeSet diff)
        => string.Join("; ", diff.Added.Select(static change => "+" + change.NodeId)
            .Concat(diff.Removed.Select(static change => "-" + change.NodeId))
            .Concat(diff.Modified.Select(static change => "~" + change.NodeId + " [" + string.Join(", ", change.Details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")) + "]")));

    private static ChangeSet Diff(string oldSql, string newSql) => new DiffEngine().Diff(Build(oldSql), Build(newSql));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
