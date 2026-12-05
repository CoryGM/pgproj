using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-403: a publication that publishes UPDATE or DELETE on a table with no replica identity key (no primary key and the default identity, or NOTHING) makes
/// every UPDATE and DELETE on the table fail, with or without a row filter. <c>build</c> warns, for each table the publication covers.
/// </summary>
[TestClass]
public sealed class PublicationKeylessTableSemanticsTests
{
    private const string Keyless = "CREATE TABLE public.log (at timestamptz, msg text);";

    [TestMethod]
    public void ATableWithNoPrimaryKeyInAForTablePublicationWarnsAndNamesThePublicationAndTheTable()
    {
        var model = Build(Keyless + "CREATE PUBLICATION p FOR TABLE public.log;");

        var warning = Single(model);
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
        StringAssert.Contains(warning.Message, "The publication p, table public.log: the table has no replica identity key (it has no primary key and its replica identity is the default)");
        StringAssert.Contains(warning.Message, "publishes update and delete");
        Assert.IsFalse(model.HasErrors);
    }

    [TestMethod]
    public void IdentityNothingIsKeylessEvenWithAPrimaryKey()
    {
        var model = Build("CREATE TABLE public.t (id int PRIMARY KEY); ALTER TABLE public.t REPLICA IDENTITY NOTHING; CREATE PUBLICATION p FOR TABLE public.t;");

        StringAssert.Contains(Single(model).Message, "(its replica identity is NOTHING)");
    }

    [TestMethod]
    [DataRow("publish = 'insert'", false, "")]
    [DataRow("publish = 'truncate'", false, "")]
    [DataRow("publish = 'insert, truncate'", false, "")]
    [DataRow("publish = 'insert, update'", true, "update")]
    [DataRow("publish = 'insert, delete'", true, "delete")]
    [DataRow("publish_via_partition_root = false", true, "update and delete")]
    public void OnlyUpdateAndDeleteNeedAKey(string options, bool warns, string operations)
    {
        var model = Build(Keyless + $"CREATE PUBLICATION p FOR TABLE public.log WITH ({options});");

        if (warns)
        {
            StringAssert.Contains(Single(model).Message, $"publishes {operations},");
        }
        else
        {
            AssertClean(model);
        }
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.log (id int PRIMARY KEY, msg text);")]
    [DataRow("CREATE TABLE public.log (id int, msg text); ALTER TABLE public.log REPLICA IDENTITY FULL;")]
    [DataRow("CREATE TABLE public.log (id int NOT NULL, msg text); CREATE UNIQUE INDEX log_id ON public.log (id); ALTER TABLE public.log REPLICA IDENTITY USING INDEX log_id;")]
    public void AKeyedTableIsQuiet(string table)
    {
        AssertClean(Build(table + "CREATE PUBLICATION p FOR TABLE public.log; CREATE PUBLICATION q FOR ALL TABLES;"));
    }

    [TestMethod]
    public void ForAllTablesCoversEveryTableOfTheProjectButNotForeignUnloggedOrPartitionedOnes()
    {
        var model = Build(
            Keyless
            + "CREATE TABLE public.keyed (id int PRIMARY KEY);"
            + "CREATE TABLE public.audit (a int);"
            + "CREATE UNLOGGED TABLE public.scratch (a int);"
            + "CREATE TABLE public.parted (a int, b int, PRIMARY KEY (a)) PARTITION BY LIST (a);"
            + "CREATE TABLE public.parted_1 PARTITION OF public.parted FOR VALUES IN (1);"
            + "CREATE PUBLICATION p FOR ALL TABLES;");

        CollectionAssert.AreEquivalent(
            new[] { "public.audit", "public.log" },
            Replica(model).Select(static d => d.Message.Split("table ")[1].Split(':')[0]).ToArray());
    }

    [TestMethod]
    public void ForTablesInSchemaCoversEveryTableOfThatSchemaOnly()
    {
        var model = Build("CREATE SCHEMA app; CREATE SCHEMA other; CREATE TABLE app.a (x int); CREATE TABLE app.b (id int PRIMARY KEY); CREATE TABLE other.c (x int); CREATE PUBLICATION p FOR TABLES IN SCHEMA app;");

        var warning = Single(model);
        StringAssert.Contains(warning.Message, "table app.a:");
    }

    [TestMethod]
    public void ATableNamedAndInASchemaOfTheSamePublicationIsReportedOnce()
    {
        var model = Build("CREATE SCHEMA app; CREATE TABLE app.a (x int); CREATE TABLE other_t (x int); CREATE PUBLICATION p FOR TABLE app.a, TABLES IN SCHEMA app;");

        Assert.AreEqual(1, Replica(model).Count);
    }

    [TestMethod]
    public void EachPublicationThatCoversTheTableWarnsOnItsOwn()
    {
        var model = Build(Keyless + "CREATE PUBLICATION p FOR TABLE public.log; CREATE PUBLICATION q FOR TABLE public.log WITH (publish = 'insert'); CREATE PUBLICATION r FOR ALL TABLES;");

        CollectionAssert.AreEquivalent(new[] { "p", "r" }, Replica(model).Select(static d => d.Message.Split(' ')[2].TrimEnd(',')).ToArray());
    }

    [TestMethod]
    public void ARowFilterOnAKeylessTableGetsOneMessageNotTwo()
    {
        var model = Build(Keyless + "CREATE PUBLICATION p FOR TABLE public.log WHERE (msg = 'x');");

        var warning = Single(model);
        StringAssert.Contains(warning.Message, "the table has no replica identity key");
        Assert.IsFalse(warning.Message.Contains("its row filter uses", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ARowFilterOnAKeyedTableStillGetsTheFilterWarning()
    {
        var model = Build("CREATE TABLE public.t (id int PRIMARY KEY, region text); CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu');");

        StringAssert.Contains(Single(model).Message, "its row filter uses the column region");
    }

    [TestMethod]
    public void APartitionedTableAndItsPartitionsAreNotChecked()
    {
        var model = Build(
            "CREATE TABLE public.parted (a int, b int) PARTITION BY LIST (a); CREATE TABLE public.parted_1 PARTITION OF public.parted FOR VALUES IN (1);"
            + "CREATE PUBLICATION p FOR TABLE public.parted, public.parted_1;");

        AssertClean(model);
    }

    [TestMethod]
    public void TheWarningIsPlacedAtThePublication()
    {
        var tree = new PgQueryParser().Parse(Keyless + "CREATE PUBLICATION p FOR TABLE public.log;") with { FilePath = "/project/sql/p.sql" };
        var model = new SemanticPipeline().Execute([tree]);

        Assert.AreEqual("/project/sql/p.sql", Single(model).Location?.FilePath);
    }

    private static IReadOnlyList<SemanticDiagnostic> Replica(DatabaseModel model)
        => [.. model.Diagnostics.Where(static d => d.Message.Contains("replica identity", StringComparison.Ordinal))];

    private static SemanticDiagnostic Single(DatabaseModel model) => Replica(model).Single();

    private static void AssertClean(DatabaseModel model)
        => Assert.AreEqual(0, model.Diagnostics.Count, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
