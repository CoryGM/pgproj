using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>G-423: which whole indexes on a partitioned table have a rival there, and so are created <c>ON ONLY</c> it with their partitions' indexes attached by name.</summary>
[TestClass]
public sealed class RivalPartitionIndexesTests
{
    private const string Partitioned = """
        CREATE TABLE public.r (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);

        """;

    [TestMethod]
    [DataRow("CREATE INDEX x ON public.r (a, b DESC);", DisplayName = "key order")]
    [DataRow("CREATE INDEX x ON public.r (a NULLS FIRST, b);", DisplayName = "nulls order")]
    [DataRow("CREATE INDEX x ON public.r (a, b);", DisplayName = "the same index twice")]
    public void AnEquivalentWholeIndexOnTheSameTableIsARival(string other)
    {
        var model = Build(Partitioned + "CREATE INDEX y ON public.r (a, b);\n" + other);

        Assert.IsTrue(IsCreatedOnOnly(model, "public.y"));
        Assert.IsTrue(IsCreatedOnOnly(model, "public.x"));
    }

    [TestMethod]
    [DataRow("CREATE INDEX x ON public.r (a, b) WHERE a > 0;", DisplayName = "a predicate")]
    [DataRow("CREATE UNIQUE INDEX x ON public.r (a, b);", DisplayName = "unique")]
    [DataRow("CREATE INDEX x ON public.r USING hash (a);", DisplayName = "another method")]
    [DataRow("CREATE INDEX x ON public.r (b, a);", DisplayName = "other keys")]
    [DataRow("CREATE INDEX x ON ONLY public.r (a, b DESC);", DisplayName = "ON ONLY, which adopts nothing")]
    [DataRow("CREATE INDEX x ON public.r1 (a, b DESC);", DisplayName = "on a partition")]
    public void AnIndexThatIsNotEquivalentOrNotWholeIsNoRival(string other)
    {
        var model = Build(Partitioned + "CREATE INDEX y ON public.r (a, b);\n" + other);

        Assert.IsFalse(IsCreatedOnOnly(model, "public.y"));
    }

    [TestMethod]
    public void TwoEquivalentIndexesOnATableThatIsNotPartitionedAreNotRivals()
    {
        var model = Build("CREATE TABLE public.t (a integer, b integer);\nCREATE INDEX y ON public.t (a, b);\nCREATE INDEX x ON public.t (a, b DESC);\n");

        Assert.IsFalse(IsCreatedOnOnly(model, "public.y"));
    }

    [TestMethod]
    public void RivalsOverAForeignPartitionAreCreatedWholeAsBefore()
    {
        var model = Build(Partitioned + """
            CREATE FOREIGN DATA WRAPPER w;
            CREATE SERVER s FOREIGN DATA WRAPPER w;
            CREATE FOREIGN TABLE public.r2 PARTITION OF public.r FOR VALUES IN (2) SERVER s;
            CREATE INDEX y ON public.r (a, b);
            CREATE INDEX x ON public.r (a, b DESC);
            """);

        Assert.IsFalse(IsCreatedOnOnly(model, "public.y"));
    }

    [TestMethod]
    public void ThePartitionsOfATableAreListedInKeyOrder()
    {
        var model = Build(Partitioned + "CREATE TABLE public.r0 PARTITION OF public.r FOR VALUES IN (0);\n");

        CollectionAssert.AreEqual(new[] { "public.r0", "public.r1" }, RivalPartitionIndexes.PartitionsOf("public.r", model.Tables).Select(static table => table.Key).ToArray());
    }

    private static bool IsCreatedOnOnly(DatabaseModel model, string key) => RivalPartitionIndexes.IsCreatedOnOnly(model.Indexes[key], model.Tables, model.Indexes.Values);

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
