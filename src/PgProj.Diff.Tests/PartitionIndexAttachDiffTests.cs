using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-414: a partition's index attached to its parent's (<see cref="IndexDefinition.AttachedTo"/>). The live side has every attached partition index, those PostgreSQL made
/// itself included. The comparison rules the owner decided:
/// <list type="bullet">
/// <item><description>Q1: a live partition index the project does not name, under a parent the project has, is ignored (one way).</description></item>
/// <item><description>Q3: a live index the project attaches is a change of <c>AttachedTo</c> (attached in place); Q7: one attached to another parent is a change too (refused
/// by <c>publish</c>), while a project index written alone is satisfied by a live one that is attached.</description></item>
/// <item><description>Q6: a project child with another name than the live child attached to the same parent on the same partition is a rename.</description></item>
/// <item><description>Q11: an <c>ON ONLY</c> parent every partition's index is attached to is a whole index, so a live parent left invalid differs from it.</description></item>
/// </list>
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PartitionIndexAttachDiffTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);

        """;

    private const string PgDumpForm = Partitioned + """
        CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
        """;

    /// <summary>What the live read writes for a whole index: the parent without ONLY (it is valid), and every clone attached to it.</summary>
    private const string LiveWhole = Partitioned + """
        CREATE INDEX p_a_idx ON public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
        """;

    /// <summary>What the live read writes for a partial index: the parent ON ONLY (invalid), p1's index attached, p2 without one.</summary>
    private const string LivePartial = Partitioned + """
        CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        """;

    [TestMethod]
    public void ThePgDumpFormAgainstItselfIsNoChange()
    {
        AssertNoChange(Diff(PgDumpForm, PgDumpForm));
        AssertNoChange(Diff(LivePartial, LivePartial));
    }

    [TestMethod]
    [DataRow(Partitioned + """
        alter index p_a_idx attach partition p2_a_idx;
        ALTER INDEX P_A_IDX ATTACH PARTITION P1_A_IDX;
        CREATE INDEX p2_a_idx ON p2 (a);
        CREATE INDEX p1_a_idx ON p1 (a);
        CREATE INDEX p_a_idx ON ONLY p (a);
        """)]
    [DataRow(Partitioned + """
        CREATE INDEX "p_a_idx" ON ONLY "public"."p" ("a");
        CREATE INDEX "p1_a_idx" ON "public"."p1" ("a");
        CREATE INDEX "p2_a_idx" ON "public"."p2" ("a");
        ALTER INDEX "public"."p_a_idx" ATTACH PARTITION "public"."p1_a_idx";
        ALTER INDEX "public"."p_a_idx" ATTACH PARTITION "public"."p2_a_idx";
        """)]
    public void ThePgDumpFormWrittenAnotherWayIsNoChange(string other)
    {
        AssertNoChange(Diff(PgDumpForm, other));
        AssertNoChange(Diff(other, PgDumpForm));
    }

    [TestMethod]
    public void ThePgDumpFormIsSatisfiedByAWholeLiveIndexWithItsClones()
    {
        AssertNoChange(Diff(LiveWhole, PgDumpForm));
    }

    [TestMethod]
    public void APlainIndexIsSatisfiedByAWholeLiveIndexWithItsClones()
    {
        // Q1 and Q2: the project's one object; the live clones it does not name are not compared.
        AssertNoChange(Diff(LiveWhole, Partitioned + "CREATE INDEX p_a_idx ON public.p (a);"));
    }

    [TestMethod]
    public void AChildTheProjectNoLongerNamesIsNotReported()
    {
        AssertNoChange(Diff(LiveWhole, Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            """));
    }

    [TestMethod]
    public void AnUnattachedLiveIndexTheProjectAttachesIsAChange()
    {
        var live = Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            CREATE INDEX p2_a_idx ON public.p2 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            """;

        var diff = Diff(live, PgDumpForm);

        Assert.AreEqual(0, diff.Added.Count + diff.Removed.Count, Describe(diff));
        var child = diff.Modified.Single(static change => change.NodeId == "public.p2_a_idx");
        var attached = child.Details.Single(static detail => detail.PropertyName == nameof(IndexDefinition.AttachedTo));
        Assert.IsNull(attached.OldValue);
        Assert.AreEqual("public.p_a_idx", attached.NewValue);
        // The parent, invalid live, is whole once p2's index is attached (Q11): reported, and validated in place by that attach.
        var parent = diff.Modified.Single(static change => change.NodeId == "public.p_a_idx");
        Assert.AreEqual(nameof(IndexDefinition.IsOnly), parent.Details.Single().PropertyName);
    }

    [TestMethod]
    public void AChildAttachedToAnotherParentLiveIsAChange()
    {
        const string TwoParents = Partitioned + "CREATE INDEX p_a_idx ON ONLY public.p (a);\nCREATE INDEX p_a2_idx ON ONLY public.p (a);\nCREATE INDEX p1_a_idx ON public.p1 (a);\n";

        var diff = Diff(TwoParents + "ALTER INDEX public.p_a2_idx ATTACH PARTITION public.p1_a_idx;", TwoParents + "ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;");

        var attached = diff.Modified.Single(static change => change.NodeId == "public.p1_a_idx").Details.Single(static detail => detail.PropertyName == nameof(IndexDefinition.AttachedTo));
        Assert.AreEqual("public.p_a2_idx -> public.p_a_idx", $"{attached.OldValue} -> {attached.NewValue}");
    }

    [TestMethod]
    public void AChildWrittenAloneIsSatisfiedByAnAttachedLiveOne()
    {
        // Q7: one way; the project leaves the attachment unsaid.
        AssertNoChange(Diff(LivePartial, Partitioned + "CREATE INDEX p_a_idx ON ONLY public.p (a);\nCREATE INDEX p1_a_idx ON public.p1 (a);"));
    }

    [TestMethod]
    public void AnotherNameForTheChildOnTheSamePartitionIsARename()
    {
        var diff = Diff(LiveWhole, Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            """);

        Assert.AreEqual(0, diff.Added.Count + diff.Removed.Count, Describe(diff));
        var renamed = diff.Modified.Single(static change => change.NewNode is IndexDefinition);
        Assert.AreEqual("public.p1_custom", renamed.NodeId);
        var name = renamed.Details.Single();
        Assert.AreEqual("Name: p1_a_idx -> p1_custom", $"{name.PropertyName}: {name.OldValue} -> {name.NewValue}");
    }

    [TestMethod]
    public void AChildOnAnotherPartitionIsNotARename()
    {
        // The pairing is by the parent and the partition: a new name on p2 does not pair with p1's child.
        var diff = Diff(LivePartial, Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            CREATE INDEX p2_new ON public.p2 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_new;
            """);

        Assert.AreEqual("public.p2_new", diff.Added.Single().NodeId, Describe(diff));
        Assert.IsEmpty(diff.Removed, Describe(diff));
    }

    [TestMethod]
    public void AnInvalidLiveParentDiffersFromAProjectThatAttachesEveryPartition()
    {
        var diff = Diff(LivePartial, PgDumpForm);

        Assert.AreEqual("public.p2_a_idx", diff.Added.Single().NodeId, Describe(diff));
        var parent = diff.Modified.Single(static change => change.NodeId == "public.p_a_idx").Details.Single();
        Assert.AreEqual("IsOnly: True -> False", $"{parent.PropertyName}: {parent.OldValue} -> {parent.NewValue}");
    }

    [TestMethod]
    public void APartialProjectIsSatisfiedByAWholeLiveIndex()
    {
        // G-412's one-way rule still holds: a whole live index satisfies an ON ONLY project, attached children or not.
        AssertNoChange(Diff(LiveWhole, LivePartial));
    }

    [TestMethod]
    public void ARemovedPartitionDoesNotReportItsAttachedIndex()
    {
        var diff = Diff(LiveWhole, """
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON public.p (a);
            """);

        Assert.AreEqual("public.p2", diff.Removed.Single(static change => change.NodeKind == ChangeNodeKind.Table).NodeId, Describe(diff));
        Assert.IsFalse(diff.Removed.Any(static change => change.NodeKind == ChangeNodeKind.Index), Describe(diff));
    }

    [TestMethod]
    public void ARemovedParentDoesNotReportItsAttachedIndexes()
    {
        var diff = Diff(LiveWhole, Partitioned);

        Assert.AreEqual("public.p_a_idx", diff.Removed.Single().NodeId, Describe(diff));
    }

    [TestMethod]
    public void AChildsOwnChangeIsStillReported()
    {
        // The dangerous direction: an attached child's storage parameters are its own and compared.
        var diff = Diff(LivePartial, LivePartial.Replace("CREATE INDEX p1_a_idx ON public.p1 USING btree (a);", "CREATE INDEX p1_a_idx ON public.p1 USING btree (a) WITH (fillfactor = 70);", StringComparison.Ordinal));

        var detail = diff.Modified.Single(static change => change.NodeId == "public.p1_a_idx").Details.Single();
        Assert.AreEqual(nameof(IndexDefinition.StorageOptions), detail.PropertyName);
    }

    private static ChangeSet Diff(string live, string project) => new DiffEngine().Diff(Build(live), Build(project));

    private static void AssertNoChange(ChangeSet diff)
    {
        Assert.AreEqual(0, diff.Added.Count + diff.Removed.Count + diff.Modified.Count, Describe(diff));
    }

    private static string Describe(ChangeSet diff)
        => $"added: {string.Join(", ", diff.Added.Select(static change => change.NodeId))}; removed: {string.Join(", ", diff.Removed.Select(static change => change.NodeId))}; modified: "
            + string.Join("; ", diff.Modified.Select(static change => change.NodeId + " " + string.Join(", ", change.Details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}"))));

    private static DatabaseModel Build(string sql)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
        return model;
    }
}
