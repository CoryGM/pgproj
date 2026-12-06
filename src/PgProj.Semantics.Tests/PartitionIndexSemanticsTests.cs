using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-414: a partition's index attached to its parent's keeps <see cref="IndexDefinition.AttachedTo"/> through the passes. An attach PostgreSQL would refuse is a build
/// error (Q10): a child not equivalent to its parent, a parent the project does not have, a child on a table that is not a partition of the parent's, two children of one
/// parent on one partition. An <c>ON ONLY</c> parent that only some partitions' indexes are attached to is deployed as written, with a warning naming the partitions left
/// without an index (Q5).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PartitionIndexSemanticsTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b text, c integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);

        """;

    [TestMethod]
    public void ThePgDumpFormBuildsWithEachChildAttached()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
            CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
            CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
            """);

        Assert.IsEmpty(model.Diagnostics, Messages(model));
        Assert.IsTrue(model.Indexes["public.p_a_idx"].IsOnly);
        Assert.IsNull(model.Indexes["public.p_a_idx"].AttachedTo);
        Assert.AreEqual("public.p_a_idx", model.Indexes["public.p1_a_idx"].AttachedTo);
        Assert.AreEqual("public.p_a_idx", model.Indexes["public.p2_a_idx"].AttachedTo);
    }

    [TestMethod]
    public void AnEquivalentChildWrittenAnotherWayIsNoError()
    {
        var model = Build(Partitioned + """
            CREATE UNIQUE INDEX p_k ON ONLY public.p USING btree (a, lower(b)) INCLUDE (c) WHERE c > 0;
            CREATE UNIQUE INDEX p1_k ON public.p1 (a, LOWER( b )) INCLUDE (c) WHERE (c > 0);
            CREATE UNIQUE INDEX p2_k ON public.p2 USING BTREE (a, lower(b)) INCLUDE (c) WHERE c>0;
            ALTER INDEX public.p_k ATTACH PARTITION public.p1_k;
            ALTER INDEX public.p_k ATTACH PARTITION public.p2_k;
            """);

        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), Messages(model));
    }

    [TestMethod]
    [DataRow("CREATE INDEX p1_x ON public.p1 (c);", "keys")]
    [DataRow("CREATE INDEX p1_x ON public.p1 (a, c);", "keys")]
    [DataRow("CREATE INDEX p1_x ON public.p1 ((a + 1));", "keys")]
    [DataRow("CREATE INDEX p1_x ON public.p1 USING hash (a);", "method")]
    [DataRow("CREATE UNIQUE INDEX p1_x ON public.p1 (a);", "unique")]
    [DataRow("CREATE INDEX p1_x ON public.p1 (a) INCLUDE (c);", "include")]
    [DataRow("CREATE INDEX p1_x ON public.p1 (a) WHERE c > 1;", "predicate")]
    public void AChildNotEquivalentToItsParentIsAnError(string child, string what)
    {
        var model = Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);\n" + child + "\nALTER INDEX public.p_a ATTACH PARTITION public.p1_x;");

        var error = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "public.p1_x");
        StringAssert.Contains(error.Message, "public.p_a");
        StringAssert.Contains(error.Message, what);
    }

    [TestMethod]
    public void AnExpressionKeyThatDiffersIsAnError()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_e ON ONLY public.p ((lower(b)));
            CREATE INDEX p1_e ON public.p1 ((upper(b)));
            ALTER INDEX public.p_e ATTACH PARTITION public.p1_e;
            """);

        StringAssert.Contains(model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message, "keys");
    }

    [TestMethod]
    public void AnOperatorClassOrCollationThatDiffersIsAnError()
    {
        var opclass = Build(Partitioned + """
            CREATE INDEX p_b ON ONLY public.p (b text_pattern_ops);
            CREATE INDEX p1_b ON public.p1 (b varchar_pattern_ops);
            ALTER INDEX public.p_b ATTACH PARTITION public.p1_b;
            """);
        var collation = Build(Partitioned + """
            CREATE INDEX p_b ON ONLY public.p (b COLLATE "C");
            CREATE INDEX p1_b ON public.p1 (b COLLATE "POSIX");
            ALTER INDEX public.p_b ATTACH PARTITION public.p1_b;
            """);

        StringAssert.Contains(opclass.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message, "operator class");
        StringAssert.Contains(collation.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message, "collation");
    }

    [TestMethod]
    public void AnAttachToAMissingParentIsAnError()
    {
        var model = Build(Partitioned + "CREATE INDEX p1_a ON public.p1 (a);\nALTER INDEX public.nope ATTACH PARTITION public.p1_a;");

        StringAssert.Contains(model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message, "declares no index public.nope");
    }

    [TestMethod]
    public void AChildOnATableThatIsNotAPartitionOfTheParentsIsAnError()
    {
        var model = Build(Partitioned + """
            CREATE TABLE public.other (a integer);
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX other_a ON public.other (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.other_a;
            """);

        StringAssert.Contains(model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message, "public.other is not a partition of public.p");
    }

    [TestMethod]
    public void TwoChildrenOfOneParentOnOnePartitionIsAnError()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_a ON public.p1 (a);
            CREATE INDEX p1_a2 ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a;
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a2;
            """);

        var error = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "public.p1_a");
        StringAssert.Contains(error.Message, "public.p1_a2");
    }

    [TestMethod]
    public void APartialAttachWarnsNamingThePartitionsLeftWithoutAnIndex()
    {
        var model = Build(Partitioned + """
            CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES IN (3);
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_a ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a;
            """);

        var warning = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Warning);
        StringAssert.Contains(warning.Message, "public.p_a");
        StringAssert.Contains(warning.Message, "public.p2, public.p3");
        StringAssert.Contains(warning.Message, "invalid");
        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), Messages(model));
    }

    [TestMethod]
    public void AnOnOnlyIndexWithNoAttachIsNotWarnedAbout()
    {
        // G-412's own case: an index ON ONLY the parent alone is deployed so, on purpose.
        Assert.IsEmpty(Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);").Diagnostics);
    }

    [TestMethod]
    public void AWholeParentWithACustomChildIsNotWarnedAbout()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_custom;
            """);

        Assert.IsEmpty(model.Diagnostics, Messages(model));
        Assert.AreEqual("public.p_a", model.Indexes["public.p1_custom"].AttachedTo);
    }

    [TestMethod]
    public void ASubPartitionChainBuilds()
    {
        var model = Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.p11 PARTITION OF public.p1 FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON ONLY public.p1 (a);
            CREATE INDEX p11_a_idx ON public.p11 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p1_a_idx ATTACH PARTITION public.p11_a_idx;
            """);

        Assert.IsEmpty(model.Diagnostics, Messages(model));
        Assert.AreEqual("public.p1_a_idx", model.Indexes["public.p11_a_idx"].AttachedTo);
    }

    [TestMethod]
    public void AnIndexCopiedByLikeIsAttachedToNothing()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_a ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a;
            CREATE TABLE public.q (LIKE public.p1 INCLUDING INDEXES);
            """);

        Assert.IsNull(model.Indexes.Values.Single(static index => index.TableName == "q").AttachedTo);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static string Messages(DatabaseModel model) => string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message));
}
