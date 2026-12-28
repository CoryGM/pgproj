// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the partition index check reports (G-414) and in what words: which of two indexes differ and how (<see cref="PartitionIndexEquivalence"/>, G-422), the order of
/// its diagnostics, the partitions an <c>ON ONLY</c> index is left without; and which whole indexes are created <c>ON ONLY</c> for having a rival (G-423).
/// </summary>
[TestClass]
public sealed class PartitionIndexCheckSemanticsTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b text, c integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);

        """;

    [TestMethod]
    [DataRow("CREATE INDEX x ON public.p USING hash (a);", "CREATE INDEX y ON public.p1 (a);", "access method btree, not hash", DisplayName = "access method")]
    [DataRow("CREATE INDEX x ON public.p (a);", "CREATE UNIQUE INDEX y ON public.p1 (a);", "unique, while the parent's is not", DisplayName = "unique child")]
    [DataRow("CREATE UNIQUE INDEX x ON public.p (a);", "CREATE INDEX y ON public.p1 (a);", "not unique, while the parent's is", DisplayName = "unique parent")]
    [DataRow("CREATE UNIQUE INDEX x ON public.p (a);", "CREATE UNIQUE INDEX y ON public.p1 (a) NULLS NOT DISTINCT;", "NULLS NOT DISTINCT differs", DisplayName = "nulls not distinct")]
    [DataRow("CREATE INDEX x ON public.p (a, b);", "CREATE INDEX y ON public.p1 (a, c);", "keys (a, c), not (a, b)", DisplayName = "the second key")]
    [DataRow("CREATE INDEX x ON public.p (a);", "CREATE INDEX y ON public.p1 ((a + 1));", "keys ((a + 1)), not (a)", DisplayName = "an expression key")]
    [DataRow("CREATE INDEX x ON public.p (a, b text_pattern_ops);", "CREATE INDEX y ON public.p1 (a, b varchar_pattern_ops);", "operator class varchar_pattern_ops of key 2, not text_pattern_ops", DisplayName = "operator class")]
    [DataRow("CREATE INDEX x ON public.p (b myschema.text_pattern_ops);", "CREATE INDEX y ON public.p1 (b text_pattern_ops);", "operator class text_pattern_ops of key 1, not myschema.text_pattern_ops", DisplayName = "an operator class in another schema")]
    [DataRow("CREATE INDEX x ON public.p (a, b COLLATE \"C\");", "CREATE INDEX y ON public.p1 (a, b COLLATE \"POSIX\");", "collation POSIX of key 2, not C", DisplayName = "collation")]
    [DataRow("CREATE INDEX x ON public.p ((b COLLATE \"C\"));", "CREATE INDEX y ON public.p1 (b COLLATE \"POSIX\");", "collation POSIX of key 1, not C", DisplayName = "G-479: a column under a top-level COLLATE, another collation")]
    [DataRow("CREATE INDEX x ON public.p (b);", "CREATE INDEX y ON public.p1 ((b COLLATE \"C\"));", "collation C of key 1, not the column's", DisplayName = "G-479: a column under a top-level COLLATE, against the column's own")]
    [DataRow("CREATE INDEX x ON public.p (b COLLATE \"C\");", "CREATE INDEX y ON public.p1 (b);", "collation of the column of key 1, not C", DisplayName = "G-479: a column's own collation against another")]
    [DataRow("CREATE INDEX x ON public.p (a) INCLUDE (c, b);", "CREATE INDEX y ON public.p1 (a) INCLUDE (b, c);", "include (b, c), not (c, b)", DisplayName = "include")]
    [DataRow("CREATE INDEX x ON public.p (a);", "CREATE INDEX y ON public.p1 (a) WHERE c > 1;", "predicate WHERE c > 1, not none", DisplayName = "a predicate on the child")]
    [DataRow("CREATE INDEX x ON public.p (a) WHERE c > 1;", "CREATE INDEX y ON public.p1 (a);", "predicate none, not WHERE c > 1", DisplayName = "a predicate on the parent")]
    public void TheDifferenceSaysWhatDiffers(string parent, string child, string difference)
    {
        var model = Build(Partitioned + parent + "\n" + child);

        Assert.AreEqual(difference, PartitionIndexEquivalence.Difference(model.Indexes["public.x"], model.Indexes["public.y"]));
        Assert.IsFalse(PartitionIndexEquivalence.AreEquivalent(model.Indexes["public.x"], model.Indexes["public.y"]));
    }

    [TestMethod]
    [DataRow("CREATE INDEX x ON public.p (a, b);", "CREATE INDEX y ON public.p1 (a, b);", DisplayName = "the same keys")]
    [DataRow("CREATE INDEX x ON public.p (a, b text_pattern_ops);", "CREATE INDEX y ON public.p1 (a, b);", DisplayName = "an operator class stated on one side")]
    [DataRow("CREATE INDEX x ON public.p (a, b);", "CREATE INDEX y ON public.p1 (a, b text_pattern_ops);", DisplayName = "an operator class stated on the other side")]
    [DataRow("CREATE INDEX x ON public.p (b text_pattern_ops, a int4_ops);", "CREATE INDEX y ON public.p1 (b text_pattern_ops, a int4_ops);", DisplayName = "the same operator classes")]
    [DataRow("CREATE INDEX x ON public.p (b pg_catalog.text_pattern_ops);", "CREATE INDEX y ON public.p1 (b text_pattern_ops);", DisplayName = "pg_catalog")]
    [DataRow("CREATE INDEX x ON public.p (b text_pattern_ops);", "CREATE INDEX y ON public.p1 (b public.text_pattern_ops);", DisplayName = "public")]
    [DataRow("CREATE INDEX x ON public.p ((b COLLATE \"C\"));", "CREATE INDEX y ON public.p1 ((b COLLATE \"C\"));", DisplayName = "the same key under a top-level COLLATE")]
    [DataRow("CREATE INDEX x ON public.p (b COLLATE \"C\");", "CREATE INDEX y ON public.p1 ((b COLLATE \"C\"));", DisplayName = "G-479: the issue's keys, a collated column and the column under a top-level COLLATE")]
    [DataRow("CREATE INDEX x ON public.p ((b COLLATE \"C\"));", "CREATE INDEX y ON public.p1 (b COLLATE pg_catalog.\"C\");", DisplayName = "G-479: the other way round")]
    [DataRow("CREATE INDEX x ON public.p ((lower(b) COLLATE \"C\"));", "CREATE INDEX y ON public.p1 ((lower(b)) COLLATE \"C\");", DisplayName = "G-479: an expression under a top-level COLLATE and one with the COLLATE after it")]
    [DataRow("CREATE INDEX x ON public.p ((a + 1)) WHERE c > 1;", "CREATE INDEX y ON public.p1 (((a) + 1)) WHERE (c > 1);", DisplayName = "an expression and a predicate written another way")]
    public void EquivalentIndexesHaveNoDifference(string parent, string child)
    {
        var model = Build(Partitioned + parent + "\n" + child);

        Assert.IsNull(PartitionIndexEquivalence.Difference(model.Indexes["public.x"], model.Indexes["public.y"]));
    }

    [TestMethod]
    public void TheAttachErrorsAreInTheOrderOfTheChildrensKeys()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p1_b ON public.p1 (a);
            CREATE INDEX p1_a ON public.p1 (a);
            ALTER INDEX public.nope_b ATTACH PARTITION public.p1_b;
            ALTER INDEX public.nope_a ATTACH PARTITION public.p1_a;
            """);

        var errors = model.Diagnostics.Where(static diagnostic => diagnostic.Source == nameof(PartitionIndexCheckPass)).Select(static diagnostic => diagnostic.Message).ToArray();
        Assert.HasCount(2, errors);
        StringAssert.StartsWith(errors[0], "ALTER INDEX public.nope_a ATTACH PARTITION public.p1_a:");
        StringAssert.StartsWith(errors[1], "ALTER INDEX public.nope_b ATTACH PARTITION public.p1_b:");
    }

    [TestMethod]
    public void AChildThatIsNotOnAPartitionIsNotCountedAsAttached()
    {
        var model = Build(Partitioned + """
            CREATE TABLE public.other (a integer);
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX other_a ON public.other (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.other_a;
            """);

        Assert.HasCount(1, model.Diagnostics);
    }

    [TestMethod]
    public void AChildThatIsNotEquivalentIsNotCountedAsAttached()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_c ON public.p1 (c);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_c;
            """);

        Assert.HasCount(1, model.Diagnostics);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, model.Diagnostics[0].Severity);
    }

    [TestMethod]
    public void TwoChildrenOfOneParentOnOnePartitionAreNamedTogether()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON public.p (a);
            CREATE INDEX p1_a ON public.p1 (a);
            CREATE INDEX p1_a2 ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a;
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a2;
            """);

        StringAssert.StartsWith(model.Diagnostics.Single().Message, "The indexes public.p1_a and public.p1_a2 of the partition public.p1 are both attached to public.p_a;");
    }

    [TestMethod]
    public void AChildOnAPartitionInAnotherSchemaIsAttached()
    {
        var model = Build(Partitioned + """
            CREATE SCHEMA s;
            CREATE TABLE s.p3 PARTITION OF public.p FOR VALUES IN (3);
            CREATE INDEX p_a ON public.p (a);
            CREATE INDEX p3_a ON s.p3 (a);
            ALTER INDEX public.p_a ATTACH PARTITION s.p3_a;
            """);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.AreEqual("public.p", PartitionIndexCheckPass.PartitionParentKey(model.Tables["s.p3"]));
    }

    [TestMethod]
    public void APartialAttachWarnsInWordsForOnePartition()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_a ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a;
            """);

        Assert.AreEqual(
            "The index public.p_a is created ON ONLY public.p and the indexes of some partitions are attached to it, but not of the partition public.p2: "
                + "it is deployed as written, and PostgreSQL keeps it invalid until an index of each partition is attached to it.",
            model.Diagnostics.Single().Message);
    }

    [TestMethod]
    public void APartialAttachOfAUniqueIndexWarnsThatItsUniquenessIsNotEnforcedForEachPartitionLeft()
    {
        var model = Build(Partitioned + """
            CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES IN (3);
            CREATE UNIQUE INDEX p_a ON ONLY public.p (a);
            CREATE UNIQUE INDEX p1_a ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a;
            """);

        Assert.AreEqual(
            "The index public.p_a is created ON ONLY public.p and the indexes of some partitions are attached to it, but not of the partitions public.p2, public.p3: "
                + "it is deployed as written, and PostgreSQL keeps it invalid (and its uniqueness is not enforced there) until an index of each partition is attached to it.",
            model.Diagnostics.Single().Message);
    }

    [TestMethod]
    public void PartialAttachWarningsAreInTheOrderOfTheParentIndexesAndAnOnOnlyIndexWithNothingAttachedIsNotWarnedAbout()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_c ON ONLY public.p (c);
            CREATE INDEX p_b ON ONLY public.p (b);
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_c ON public.p1 (c);
            CREATE INDEX p1_a ON public.p1 (a);
            ALTER INDEX public.p_c ATTACH PARTITION public.p1_c;
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a;
            """);

        var warnings = model.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();
        Assert.HasCount(2, warnings);
        StringAssert.StartsWith(warnings[0], "The index public.p_a ");
        StringAssert.StartsWith(warnings[1], "The index public.p_c ");
    }

    [TestMethod]
    public void AnIndexCopiedByLikeOrCreatedOnOnlyIsNotCreatedOnOnlyForARival()
    {
        var model = Build("""
            CREATE TABLE public.src (a integer, b integer);
            CREATE INDEX src_a ON public.src (a);
            CREATE TABLE public.r (LIKE public.src INCLUDING INDEXES) PARTITION BY LIST (a);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);
            CREATE INDEX whole ON public.r (a);
            CREATE INDEX only_one ON ONLY public.r (a DESC);
            """);
        var copied = model.Indexes.Values.Single(static index => index.TableName == "r" && index.CopiedByLike is not null);

        Assert.IsFalse(RivalPartitionIndexes.IsCreatedOnOnly(copied, model.Tables, model.Indexes.Values));
        Assert.IsFalse(RivalPartitionIndexes.IsCreatedOnOnly(model.Indexes["public.only_one"], model.Tables, model.Indexes.Values));
    }

    [TestMethod]
    public void RivalsOverAForeignSubPartitionAreCreatedWhole()
    {
        var model = Build("""
            CREATE TABLE public.r (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE FOREIGN DATA WRAPPER w;
            CREATE SERVER s FOREIGN DATA WRAPPER w;
            CREATE FOREIGN TABLE public.r11 PARTITION OF public.r1 FOR VALUES IN (1) SERVER s;
            CREATE INDEX y ON public.r (a, b);
            CREATE INDEX x ON public.r (a, b DESC);
            """);

        Assert.IsFalse(RivalPartitionIndexes.IsCreatedOnOnly(model.Indexes["public.y"], model.Tables, model.Indexes.Values));
    }

    [TestMethod]
    public void ThePartitionsOfATableIncludeOnesInAnotherSchema()
    {
        var model = Build(Partitioned + """
            CREATE SCHEMA s;
            CREATE TABLE s.p0 PARTITION OF public.p FOR VALUES IN (0);
            """);

        CollectionAssert.AreEqual(new[] { "public.p1", "public.p2", "s.p0" }, RivalPartitionIndexes.PartitionsOf("public.p", model.Tables).Select(static table => table.Key).ToArray());
    }

    [TestMethod]
    public void TheRivalHelpersRefuseAMissingArgument()
    {
        var model = Build(Partitioned + "CREATE INDEX x ON public.p (a);\nCREATE INDEX y ON ONLY public.p (a);");
        var index = model.Indexes["public.x"];

        // Refused before anything else is asked, even for an index that is never created ON ONLY for a rival.
        Assert.ThrowsExactly<ArgumentNullException>(() => RivalPartitionIndexes.IsCreatedOnOnly(model.Indexes["public.y"], model.Tables, null!));

        Assert.ThrowsExactly<ArgumentNullException>(() => RivalPartitionIndexes.IsCreatedOnOnly(null!, model.Tables, model.Indexes.Values));
        Assert.ThrowsExactly<ArgumentNullException>(() => RivalPartitionIndexes.IsCreatedOnOnly(index, null!, model.Indexes.Values));
        Assert.ThrowsExactly<ArgumentNullException>(() => RivalPartitionIndexes.IsCreatedOnOnly(index, model.Tables, null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => RivalPartitionIndexes.PartitionsOf(null!, model.Tables));
        Assert.ThrowsExactly<ArgumentNullException>(() => RivalPartitionIndexes.PartitionsOf("public.p", null!));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
