using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-402: when a publication publishes UPDATE or DELETE, every column of a table's row filter must be in the table's replica identity, or the table's own UPDATE
/// or DELETE fails. PostgreSQL checks it only then, so <c>publish</c> succeeds and the application breaks: <c>build</c> warns.
/// </summary>
[TestClass]
public sealed class PublicationReplicaIdentitySemanticsTests
{
    private const string Pk = "CREATE TABLE public.t (id int PRIMARY KEY, region text, other text);";

    [TestMethod]
    public void AFilterOnAColumnOutsideThePrimaryKeyWarnsAndNamesThePublicationTheTableAndTheColumn()
    {
        var model = Build(Pk + "CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu');");

        var warning = Single(model);
        StringAssert.Contains(warning.Message, "The publication p, table public.t: its row filter uses the column region, which is not in the replica identity");
        StringAssert.Contains(warning.Message, "the replica identity is the primary key (id)");
        StringAssert.Contains(warning.Message, "update and delete");
    }

    [TestMethod]
    public void SeveralColumnsOutsideTheIdentityAreAllNamed()
    {
        var model = Build(Pk + "CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu' AND other IS NOT NULL AND id > 0);");

        StringAssert.Contains(Single(model).Message, "the columns other, region, which are not in the replica identity");
    }

    [TestMethod]
    public void AFilterOnThePrimaryKeyOnlyIsClean()
    {
        var model = Build(Pk + "CREATE PUBLICATION p FOR TABLE public.t WHERE (id > 0);");

        AssertClean(model);
    }

    [TestMethod]
    [DataRow("publish = 'insert'", false, "")]
    [DataRow("publish = 'truncate'", false, "")]
    [DataRow("publish = 'insert, update'", true, "update")]
    [DataRow("publish = 'insert, delete'", true, "delete")]
    [DataRow("publish = 'insert, update, delete, truncate'", true, "update and delete")]
    [DataRow("publish_via_partition_root = false", true, "update and delete")]
    public void OnlyThePublishedOperationsThatNeedTheIdentityCount(string options, bool warns, string operations)
    {
        var model = Build(Pk + $"CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu') WITH ({options});");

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
    public void ATableWithNoPrimaryKeyHasNoIdentityForTheFilter()
    {
        var model = Build("CREATE TABLE public.t (id int, region text); CREATE PUBLICATION p FOR TABLE public.t WHERE (id > 0);");

        StringAssert.Contains(Single(model).Message, "the table has no replica identity key (it has no primary key and its replica identity is the default)");
    }

    [TestMethod]
    public void IdentityFullAcceptsAnyColumn()
    {
        var model = Build(Pk + "ALTER TABLE public.t REPLICA IDENTITY FULL; CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu');");

        AssertClean(model);
    }

    [TestMethod]
    public void IdentityNothingAcceptsNoColumn()
    {
        var model = Build(Pk + "ALTER TABLE public.t REPLICA IDENTITY NOTHING; CREATE PUBLICATION p FOR TABLE public.t WHERE (id > 0);");

        StringAssert.Contains(Single(model).Message, "the table has no replica identity key (its replica identity is NOTHING)");
    }

    [TestMethod]
    public void IdentityUsingIndexAcceptsTheColumnsOfThatIndexOnly()
    {
        const string table = "CREATE TABLE public.t (id int NOT NULL, region text NOT NULL, other text); CREATE UNIQUE INDEX t_u ON public.t (id, region); ALTER TABLE public.t REPLICA IDENTITY USING INDEX t_u; ";

        AssertClean(Build(table + "CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu' AND id > 0);"));
        var model = Build(table + "CREATE PUBLICATION p FOR TABLE public.t WHERE (other = 'x');");
        var warning = Single(model);
        StringAssert.Contains(warning.Message, "the column other");
        StringAssert.Contains(warning.Message, "the replica identity index covers only (id, region)");
    }

    [TestMethod]
    public void TheIdentityIndexIsNotThePrimaryKeyWhenAnotherIndexIsChosen()
    {
        var model = Build("CREATE TABLE public.t (id int PRIMARY KEY, region text NOT NULL); CREATE UNIQUE INDEX t_r ON public.t (region); ALTER TABLE public.t REPLICA IDENTITY USING INDEX t_r; CREATE PUBLICATION p FOR TABLE public.t WHERE (id > 0);");

        StringAssert.Contains(Single(model).Message, "the column id");
    }

    [TestMethod]
    public void AUniqueConstraintCanBeTheIdentity()
    {
        const string table = "CREATE TABLE public.t (id int PRIMARY KEY, region text NOT NULL, CONSTRAINT t_region UNIQUE (region)); ALTER TABLE public.t REPLICA IDENTITY USING INDEX t_region; ";

        AssertClean(Build(table + "CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu');"));
    }

    [TestMethod]
    public void AColumnTheFilterDoesNotUseDoesNotMatter()
    {
        AssertClean(Build(Pk + "CREATE PUBLICATION p FOR TABLE public.t (id, other) WHERE (id > 0);"));
    }

    [TestMethod]
    public void EachTableIsCheckedAgainstItsOwnIdentity()
    {
        var model = Build(Pk + "CREATE TABLE public.u (id int PRIMARY KEY, region text); ALTER TABLE public.u REPLICA IDENTITY FULL; CREATE PUBLICATION p FOR TABLE public.t WHERE (id > 0), public.u WHERE (region = 'eu');");

        AssertClean(model);
    }

    [TestMethod]
    public void APartitionedTableIsNotChecked()
    {
        var model = Build("CREATE TABLE public.t (id int, region text, PRIMARY KEY (id, region)) PARTITION BY LIST (region); CREATE PUBLICATION p FOR TABLE public.t WHERE (id > 0);");

        AssertClean(model);
    }

    [TestMethod]
    public void ThePublicationWithNoFilterIsNotChecked()
    {
        AssertClean(Build(Pk + "CREATE PUBLICATION p FOR TABLE public.t; CREATE PUBLICATION q FOR ALL TABLES;"));
    }

    [TestMethod]
    public void TheWarningIsPlacedAtThePublicationAndIsNotAnError()
    {
        var tree = new PgQueryParser().Parse(Pk + "CREATE PUBLICATION p FOR TABLE public.t WHERE (region = 'eu');") with { FilePath = "/project/sql/p.sql" };
        var model = new SemanticPipeline().Execute([tree]);

        var warning = Single(model);
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual("/project/sql/p.sql", warning.Location?.FilePath);
        Assert.IsFalse(model.HasErrors);
    }

    private static IReadOnlyList<SemanticDiagnostic> Replica(DatabaseModel model)
        => [.. model.Diagnostics.Where(static d => d.Message.Contains("replica identity", StringComparison.Ordinal))];

    private static SemanticDiagnostic Single(DatabaseModel model)
        => model.Diagnostics.Single(static d => d.Message.Contains("replica identity", StringComparison.Ordinal));

    private static void AssertClean(DatabaseModel model)
        => Assert.AreEqual(0, model.Diagnostics.Count, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
