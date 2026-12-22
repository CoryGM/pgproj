// G-459 (package P3)
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// What PostgreSQL drops with an object this publish drops and creates again, made a rebuild of its own, dropped first and created again after it with the reason:
/// a foreign table's CHECKs, triggers and statistics when it moves server (G-133); a server's user mappings (G-132); a view's triggers and a materialized view's indexes
/// and statistics (G-171, G-367); the foreign keys on a key or unique index (G-368). What the project removes is only dropped, what it adds only created, and what
/// was not dropped (a grant, a key whose comment alone changes) is left as it is.
/// </summary>
[TestClass]
public sealed class CarriedRebuildDeployTests
{
    private const string Servers = "CREATE EXTENSION postgres_fdw; CREATE SERVER remote FOREIGN DATA WRAPPER postgres_fdw; CREATE SERVER other FOREIGN DATA WRAPPER postgres_fdw; "
        + "CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;";

    private const string ForeignTable = "CREATE FOREIGN TABLE public.ft (a int, b int, CONSTRAINT ft_a CHECK (a > 0), CONSTRAINT ft_old CHECK (b > 0)) SERVER remote; "
        + "CREATE TRIGGER ft_trg BEFORE INSERT ON public.ft FOR EACH ROW EXECUTE FUNCTION public.f(); CREATE STATISTICS public.ft_st ON a, b FROM public.ft; GRANT SELECT ON public.ft TO app;";

    [TestMethod]
    public void AForeignTableMovedToAnotherServerTakesItsChecksTriggersAndStatisticsWithIt()
    {
        var batch = Batch(Servers + ForeignTable, Servers + ForeignTable.Replace("SERVER remote", "SERVER other", StringComparison.Ordinal)
            .Replace(", CONSTRAINT ft_old CHECK (b > 0)", ", CONSTRAINT ft_new CHECK (b < 9)", StringComparison.Ordinal));
        var statements = Statements(batch);

        var dropTable = statements.IndexOf("DROP FOREIGN TABLE \"public\".\"ft\";");
        var createTable = IndexOf(statements, "CREATE FOREIGN TABLE \"public\".\"ft\"");
        foreach (var drop in new[] { "ALTER TABLE \"public\".\"ft\" DROP CONSTRAINT \"ft_a\";", "DROP TRIGGER \"ft_trg\" ON \"public\".\"ft\";", "DROP STATISTICS \"public\".\"ft_st\";", "ALTER TABLE \"public\".\"ft\" DROP CONSTRAINT \"ft_old\";" })
        {
            Assert.IsTrue(statements.IndexOf(drop) is var at && at >= 0 && at < dropTable, drop + "\n" + Show(statements));
        }

        const string Reason = "its foreign table public.ft is dropped and created again to move it to another server.";
        Assert.AreEqual("public.ft.ft_a is recreated: " + Reason, ReasonOf(batch, "ALTER TABLE \"public\".\"ft\"\nADD CONSTRAINT \"ft_a\""));
        Assert.AreEqual("public.ft.ft_trg is recreated: " + Reason, ReasonOf(batch, "CREATE TRIGGER ft_trg"));
        Assert.AreEqual("statistics:public.ft_st is recreated: " + Reason, ReasonOf(batch, "CREATE STATISTICS \"public\".\"ft_st\""));
        Assert.IsGreaterThan(createTable, IndexOf(statements, "CREATE STATISTICS \"public\".\"ft_st\""), Show(statements));
        Assert.AreEqual(-1, IndexOf(statements, "ALTER TABLE \"public\".\"ft\"\nADD CONSTRAINT \"ft_old\""), "the CHECK the project removes is only dropped\n" + Show(statements));
        Assert.AreEqual(1, statements.Count(static statement => statement.StartsWith("ALTER TABLE \"public\".\"ft\"\nADD CONSTRAINT \"ft_new\"", StringComparison.Ordinal)), Show(statements));
        Assert.AreEqual(1, statements.Count(static statement => statement.StartsWith("GRANT SELECT ON TABLE \"public\".\"ft\"", StringComparison.Ordinal)), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("REVOKE", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AServerCreatedAgainTakesItsUserMappingsWithIt_AndANewOneIsCreatedOnce()
    {
        const string Sql = "CREATE FOREIGN DATA WRAPPER w1; CREATE FOREIGN DATA WRAPPER w2; CREATE SERVER sv FOREIGN DATA WRAPPER w1; CREATE USER MAPPING FOR app SERVER sv;";

        var batch = Batch(Sql, Sql.Replace("WRAPPER w1;", "WRAPPER w2;", StringComparison.Ordinal) + "CREATE USER MAPPING FOR other SERVER sv;");
        var statements = Statements(batch);

        Assert.AreEqual("user mapping:app on sv is recreated: its server sv is dropped and created again, and its user mappings with it.",
            ReasonOf(batch, "CREATE USER MAPPING FOR \"app\""));
        Assert.AreEqual(1, statements.Count(static statement => statement.StartsWith("CREATE USER MAPPING FOR \"other\"", StringComparison.Ordinal)), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP USER MAPPING FOR \"other\"", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AViewDroppedToChangeItTakesItsTriggers_AndOneTheProjectRemovesIsNotCreatedAgain()
    {
        const string Sql = "CREATE TABLE public.t (a int, b int); CREATE VIEW public.v AS SELECT a, b FROM public.t; "
            + "CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; "
            + "CREATE TRIGGER v_trg INSTEAD OF INSERT ON public.v FOR EACH ROW EXECUTE FUNCTION public.f();";
        const string Gone = " CREATE TRIGGER v_gone INSTEAD OF UPDATE ON public.v FOR EACH ROW EXECUTE FUNCTION public.f();";
        var live = Build(Sql + Gone);
        live.Views = live.Views.ToDictionary(static pair => pair.Key, static pair => pair.Value with { ServerOutputColumns = ["a integer", "b integer"] });
        var project = Build(Sql.Replace("SELECT a, b", "SELECT b, a", StringComparison.Ordinal));
        project.Views = project.Views.ToDictionary(static pair => pair.Key, static pair => pair.Value with { ServerOutputColumns = ["b integer", "a integer"] });

        var batch = Batch(live, project);
        var statements = Statements(batch);

        Assert.AreEqual("public.v.v_trg is dropped here and recreated below: its view public.v is dropped and created again.", ReasonOf(batch, "DROP TRIGGER \"v_trg\""));
        Assert.IsGreaterThanOrEqualTo(0, statements.IndexOf("DROP TRIGGER \"v_gone\" ON \"public\".\"v\";"), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("CREATE TRIGGER v_gone", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AMaterializedViewChangedTakesItsIndexesAndStatistics_InWhicheverSchemaTheyAre()
    {
        const string Sql = "CREATE SCHEMA s1; CREATE SCHEMA s2; CREATE TABLE s1.t (a int, b int); CREATE MATERIALIZED VIEW s1.mv AS SELECT a, b FROM s1.t; "
            + "CREATE INDEX mv_a ON s1.mv (a); CREATE STATISTICS s2.mv_st ON a, b FROM s1.mv;";

        var batch = Batch(Sql, Sql.Replace("FROM s1.t;", "FROM s1.t WHERE a > 0;", StringComparison.Ordinal));

        Assert.AreEqual("s1.mv_a is dropped here and recreated below: its materialized view s1.mv is dropped and created again.", ReasonOf(batch, "DROP INDEX \"s1\".\"mv_a\""));
        Assert.AreEqual("statistics:s2.mv_st is dropped here and recreated below: its materialized view s1.mv is dropped and created again.", ReasonOf(batch, "DROP STATISTICS \"s2\".\"mv_st\""));
    }

    private const string Keyed = "CREATE TABLE public.p (id int, a int, b int, CONSTRAINT p_pk PRIMARY KEY (id)); CREATE TABLE public.c (pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES public.p (id));";

    [TestMethod]
    public void AKeyWhoseCommentAloneChangesLeavesItsForeignKeysAlone()
    {
        CollectionAssert.AreEqual(new[] { "COMMENT ON CONSTRAINT \"p_pk\" ON \"public\".\"p\" IS 'k';" }, Statements(Keyed, Keyed + "COMMENT ON CONSTRAINT p_pk ON public.p IS 'k';").ToArray());
    }

    [TestMethod]
    public void AKeyCreatedAgainTakesItsForeignKeysWithIt_AndANewOneIsCreatedOnce()
    {
        var batch = Batch(Keyed, Keyed.Replace("PRIMARY KEY (id)", "PRIMARY KEY (id) INCLUDE (a)", StringComparison.Ordinal)
            + "CREATE TABLE public.d (pid int, CONSTRAINT d_fk FOREIGN KEY (pid) REFERENCES public.p (id));");
        var statements = Statements(batch);

        Assert.AreEqual(
            "public.c.c_fk is dropped here and recreated below: it references public.p.p_pk, which is dropped and created again, and PostgreSQL refuses to drop a key that a foreign key uses.",
            ReasonOf(batch, "ALTER TABLE \"public\".\"c\" DROP CONSTRAINT \"c_fk\""));
        Assert.IsLessThan(statements.IndexOf("ALTER TABLE \"public\".\"p\" DROP CONSTRAINT \"p_pk\";"), statements.IndexOf("ALTER TABLE \"public\".\"c\" DROP CONSTRAINT \"c_fk\";"), Show(statements));
        Assert.AreEqual(1, statements.Count(static statement => statement.StartsWith("ALTER TABLE \"public\".\"d\"\nADD CONSTRAINT \"d_fk\"", StringComparison.Ordinal)), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.Contains("DROP CONSTRAINT \"d_fk\"", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AUniqueIndexCreatedAgainTakesItsForeignKeysWithIt()
    {
        const string Sql = "CREATE TABLE public.p (id int, a int); CREATE UNIQUE INDEX p_id ON public.p (id); CREATE TABLE public.c (pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES public.p (id));";

        var batch = Batch(Sql, Sql.Replace("ON public.p (id);", "ON public.p (id) INCLUDE (a);", StringComparison.Ordinal));

        Assert.AreEqual(
            "public.c.c_fk is dropped here and recreated below: it references public.p_id, which is dropped and created again, and PostgreSQL refuses to drop a key that a foreign key uses.",
            ReasonOf(batch, "ALTER TABLE \"public\".\"c\" DROP CONSTRAINT \"c_fk\""));
    }

    [TestMethod]
    public void AForeignKeyMovedToAnotherKeyIsDroppedBeforeTheKeyItUsedIsCreatedAgain()
    {
        // The project's foreign key, written first, references p_b; the database's references p_a, which changes: only the live model shows the use.
        const string Sql = "CREATE TABLE public.p (id int, a int, b int); CREATE TABLE public.c (pid int); ALTER TABLE public.c ADD CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES public.p (X); "
            + "ALTER TABLE public.p ADD CONSTRAINT p_a UNIQUE (a); ALTER TABLE public.p ADD CONSTRAINT p_b UNIQUE (b);";

        var batch = Batch(Sql.Replace("(X)", "(a)", StringComparison.Ordinal), Sql.Replace("(X)", "(b)", StringComparison.Ordinal).Replace("UNIQUE (a)", "UNIQUE (a, id)", StringComparison.Ordinal));
        var statements = Statements(batch);

        var dropForeignKey = statements.IndexOf("ALTER TABLE \"public\".\"c\" DROP CONSTRAINT \"c_fk\";");
        Assert.IsTrue(dropForeignKey >= 0 && dropForeignKey < statements.IndexOf("ALTER TABLE \"public\".\"p\" DROP CONSTRAINT \"p_a\";"), Show(statements));
        Assert.IsNull(batch.Operations[dropForeignKey].Reason, "its own change drops it");
    }
}
