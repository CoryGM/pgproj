using PgProj.Semantics;

namespace PgProj.Core.Tests;

/// <summary>
/// G-414: the live read keeps every partition's index attached to a partitioned table's index, with the index it is attached to, and the snapshot ties them with
/// <c>ALTER INDEX ... ATTACH PARTITION</c>, so the live model has the same links the project's statements make. <c>init</c> writes a partition's index with its attach when
/// nothing else makes it: one with a name of its own, or one attached to an index left invalid (written <c>ON ONLY</c>); one a whole parent's index clones is left to it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PartitionIndexLiveLoaderTests
{
    private static readonly LiveSchemaSnapshot[] Public = [new("public")];

    private static LiveIndexSnapshot Parent(bool isOnly)
        => new("public", "p", "p_a", LiveDatabaseModelLoader.WithOnlyAsShown("CREATE INDEX p_a ON ONLY public.p USING btree (a)", "p_a", isOnly)) { IsOnly = isOnly };

    private static LiveIndexSnapshot Child(string table, string name, bool isGeneratedName)
        => new("public", table, name, $"CREATE INDEX {name} ON public.{table} USING btree (a)") { ParentSchemaName = "public", ParentName = "p_a", IsGeneratedName = isGeneratedName };

    private static LiveTableSnapshot[] Tables =>
    [
        new LiveTableSnapshot("public", "p", [new LiveColumnSnapshot("a", "integer", true, null, false, null, null)], PartitionKeyDef: "LIST (a)"),
        new LiveTableSnapshot("public", "p1", [new LiveColumnSnapshot("a", "integer", true, null, false, null, null)], PartitionOfSchemaName: "public", PartitionOfTableName: "p", PartitionBoundRaw: "FOR VALUES IN (1)"),
        new LiveTableSnapshot("public", "p2", [new LiveColumnSnapshot("a", "integer", true, null, false, null, null)], PartitionOfSchemaName: "public", PartitionOfTableName: "p", PartitionBoundRaw: "FOR VALUES IN (2)"),
    ];

    [TestMethod]
    public void TheSnapshotWritesEachAttachedIndexAndItsAttach()
    {
        var snapshotSql = LiveDatabaseModelLoader.GenerateSnapshotSql(Public, [], [], [Parent(isOnly: false), Child("p1", "p1_a_idx", true), Child("p2", "p2_own", false)]);

        StringAssert.Contains(snapshotSql, "CREATE INDEX p1_a_idx ON public.p1 USING btree (a);");
        StringAssert.Contains(snapshotSql, "ALTER INDEX public.p_a ATTACH PARTITION public.p1_a_idx;");
        StringAssert.Contains(snapshotSql, "ALTER INDEX public.p_a ATTACH PARTITION public.p2_own;");
        Assert.IsGreaterThan(snapshotSql.IndexOf("CREATE INDEX p2_own", StringComparison.Ordinal), snapshotSql.IndexOf("ATTACH PARTITION public.p1_a_idx", StringComparison.Ordinal), snapshotSql);
    }

    [TestMethod]
    public void TheModelReadFromTheSnapshotHasTheLinks()
    {
        var snapshotSql = LiveDatabaseModelLoader.GenerateSnapshotSql(Public, Tables, [], [Parent(isOnly: true), Child("p1", "p1_a_idx", true)]);

        var model = new LiveDatabaseModelLoader(new PgProj.Parser.PgQueryParser(), new SemanticBuilder()).BuildModelFromSnapshotSql(snapshotSql);

        Assert.IsTrue(model.Indexes["public.p_a"].IsOnly);
        Assert.AreEqual("public.p_a", model.Indexes["public.p1_a_idx"].AttachedTo);
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity >= SemanticDiagnosticSeverity.Warning && diagnostic.Source == "PartitionIndexCheckPass"),
            string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    public void InitLeavesAWholeParentsClonesToItAndWritesACustomOneWithItsAttach()
    {
        var files = LiveDatabaseModelLoader.BuildScaffoldFiles(Public, Tables, [], [Parent(isOnly: false), Child("p1", "p1_a_idx", true), Child("p2", "p2_own", false)], [], [], [], [], [], [], []);

        var p1 = files.Single(static file => file.RelativePath == "Schema/public/Table/p1.sql").Content;
        var p2 = files.Single(static file => file.RelativePath == "Schema/public/Table/p2.sql").Content;
        Assert.DoesNotContain("p1_a_idx", p1);
        StringAssert.Contains(p2, "CREATE INDEX p2_own ON public.p2 USING btree (a);");
        Assert.IsGreaterThan(p2.IndexOf("CREATE INDEX p2_own", StringComparison.Ordinal), p2.IndexOf("ALTER INDEX public.p_a ATTACH PARTITION public.p2_own;", StringComparison.Ordinal), p2);
    }

    [TestMethod]
    public void InitWritesAnIndexWithACloneNameThatDiffersFromTheClone()
    {
        // G-424: under the name PostgreSQL gives a clone, but with storage parameters (or a comment, or a flag) a clone would not have: it is the partition's own.
        var own = new LiveIndexSnapshot("public", "p1", "p1_a_idx", "CREATE INDEX p1_a_idx ON public.p1 USING btree (a) WITH (fillfactor='50')")
        {
            ParentSchemaName = "public",
            ParentName = "p_a",
            IsGeneratedName = true,
            DiffersFromClone = true,
        };
        var files = LiveDatabaseModelLoader.BuildScaffoldFiles(Public, Tables, [], [Parent(isOnly: false), own, Child("p2", "p2_a_idx", true)], [], [], [], [], [], [], []);

        var p1 = files.Single(static file => file.RelativePath == "Schema/public/Table/p1.sql").Content;
        StringAssert.Contains(p1, "CREATE INDEX p1_a_idx ON public.p1 USING btree (a) WITH (fillfactor='50');");
        StringAssert.Contains(p1, "ALTER INDEX public.p_a ATTACH PARTITION public.p1_a_idx;");
        Assert.DoesNotContain("p2_a_idx", files.Single(static file => file.RelativePath == "Schema/public/Table/p2.sql").Content);
    }

    [TestMethod]
    public void InitWritesEveryIndexAttachedToAPartialParent()
    {
        // Defect 3: the generated-name partition indexes of a parent left ON ONLY were lost, so the scaffold made the parent with no partition index at all.
        var files = LiveDatabaseModelLoader.BuildScaffoldFiles(Public, Tables, [], [Parent(isOnly: true), Child("p1", "p1_a_idx", true)], [], [], [], [], [], [], []);

        var p1 = files.Single(static file => file.RelativePath == "Schema/public/Table/p1.sql").Content;
        StringAssert.Contains(p1, "CREATE INDEX p1_a_idx ON public.p1 USING btree (a);");
        StringAssert.Contains(p1, "ALTER INDEX public.p_a ATTACH PARTITION public.p1_a_idx;");
        StringAssert.Contains(files.Single(static file => file.RelativePath == "Schema/public/Table/p.sql").Content, "CREATE INDEX p_a ON ONLY public.p USING btree (a);");
    }

    [TestMethod]
    public void InitWritesTheChainAboveAnIncludedSubPartitionIndex()
    {
        LiveIndexSnapshot[] indexes =
        [
            Parent(isOnly: false),
            new("public", "p1", "p1_a_idx", "CREATE INDEX p1_a_idx ON ONLY public.p1 USING btree (a)") { ParentSchemaName = "public", ParentName = "p_a", IsGeneratedName = true },
            new("public", "p11", "p11_own", "CREATE INDEX p11_own ON public.p11 USING btree (a)") { ParentSchemaName = "public", ParentName = "p1_a_idx" },
        ];

        var names = LiveDatabaseModelLoader.ScaffoldedIndexes(indexes).Select(static index => index.IndexName).ToArray();

        CollectionAssert.AreEquivalent(new[] { "p_a", "p1_a_idx", "p11_own" }, names);
    }

    [TestMethod]
    public void AParentLeftInvalidWithEveryPartitionCoveredIsReadAsNotValid()
    {
        // Q11: PostgreSQL keeps it invalid after its uncovered partition is dropped or detached; read so, a publish validates it.
        var snapshotSql = LiveDatabaseModelLoader.GenerateSnapshotSql(Public, Tables, [], [Parent(isOnly: true) with { IsLeftInvalid = true }, Child("p1", "p1_a_idx", true), Child("p2", "p2_a_idx", true)]);
        var model = new LiveDatabaseModelLoader(new PgProj.Parser.PgQueryParser(), new SemanticBuilder()).BuildModelFromSnapshotSql(snapshotSql);

        LiveDatabaseModelLoader.AttachInvalidIndexes(model, [Parent(isOnly: true) with { IsLeftInvalid = true }]);

        Assert.IsFalse(model.Indexes["public.p_a"].IsValid);
    }
}
