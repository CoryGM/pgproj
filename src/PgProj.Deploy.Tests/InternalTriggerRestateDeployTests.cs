// G-459 (package P3)
using PgProj.Semantics;
using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-261: <c>ALTER TABLE t DISABLE TRIGGER ALL</c> at the end of the script reaches the declared triggers too, so each one whose own state differs from the table's is
/// written again after it, in name order, and only the triggers of that table; a foreign key created again restores the state of both of its tables, in whichever
/// schema each is.
/// </summary>
[TestClass]
public sealed class InternalTriggerRestateDeployTests
{
    private const string Tables = """
        CREATE SCHEMA s1;
        CREATE SCHEMA s2;
        CREATE TABLE s1.p (id integer PRIMARY KEY);
        CREATE TABLE s1.c (id integer, p_id integer REFERENCES s1.p (id));
        CREATE TABLE s2.c (id integer);
        CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER b_trg BEFORE INSERT ON s1.c FOR EACH ROW EXECUTE FUNCTION public.f();
        CREATE TRIGGER a_trg BEFORE UPDATE ON s1.c FOR EACH ROW EXECUTE FUNCTION public.f();
        CREATE TRIGGER quiet BEFORE DELETE ON s1.c FOR EACH ROW EXECUTE FUNCTION public.f();
        CREATE TRIGGER other BEFORE INSERT ON s2.c FOR EACH ROW EXECUTE FUNCTION public.f();
        ALTER TABLE s2.c ENABLE ALWAYS TRIGGER other;
        ALTER TABLE s1.c DISABLE TRIGGER ALL;
        ALTER TABLE s1.c ENABLE ALWAYS TRIGGER b_trg;
        ALTER TABLE s1.c ENABLE TRIGGER a_trg;
        """;

    [TestMethod]
    public void TheTablesTriggersWithAnotherStateAreWrittenAgainAfterAll_InNameOrder()
    {
        var batch = Batch(DatabaseModel.Empty, Build(Tables));

        var restate = batch.Operations.OfType<InternalTriggerStateOperation>().Single();
        Assert.AreEqual(
            """
            ALTER TABLE "s1"."c" DISABLE TRIGGER ALL;
            ALTER TABLE "s1"."c" ENABLE TRIGGER "a_trg";
            ALTER TABLE "s1"."c" ENABLE ALWAYS TRIGGER "b_trg";
            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            restate.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.AreEqual("the table's internal (foreign-key) triggers are enabled or disabled after every foreign key exists", restate.Reason);
    }

    [TestMethod]
    public void AForeignKeyCreatedAgainRestatesTheStateOfTheTableItReferencesInAnotherSchema()
    {
        const string Before = "CREATE SCHEMA s1; CREATE SCHEMA s2; CREATE TABLE s2.p (id int PRIMARY KEY); ALTER TABLE s2.p DISABLE TRIGGER ALL; "
            + "CREATE TABLE s1.c (pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES s2.p (id)";

        var statements = Statements(Before + ");", Before + " ON DELETE CASCADE);");

        var add = IndexOf(statements, "ALTER TABLE \"s1\".\"c\"\nADD CONSTRAINT \"c_fk\"");
        var restate = statements.IndexOf("ALTER TABLE \"s2\".\"p\" DISABLE TRIGGER ALL;");
        Assert.IsTrue(add >= 0 && restate > add, Show(statements));
    }

    [TestMethod]
    public void ATableChangedWithItsInternalTriggerStateHasTheStateWrittenAtTheEnd()
    {
        const string Before = "CREATE TABLE public.p (id int PRIMARY KEY); CREATE TABLE public.c (id int, p_id int REFERENCES public.p (id));";

        var statements = Statements(Before, Before.Replace("p_id int", "p_id int, note text", StringComparison.Ordinal) + " ALTER TABLE public.c DISABLE TRIGGER ALL;");

        var add = IndexOf(statements, "ALTER TABLE \"public\".\"c\" ADD COLUMN \"note\" text");
        Assert.IsGreaterThanOrEqualTo(0, add, Show(statements));
        Assert.AreEqual("ALTER TABLE \"public\".\"c\" DISABLE TRIGGER ALL;", statements[^1], Show(statements));
    }

    private const string TriggerFunction = " CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;";

    [TestMethod]
    public void AStateStatedWithAnotherChangeToTheTableIsStillWritten()
    {
        const string Sql = "CREATE TABLE public.t (id int);" + TriggerFunction;

        var statements = Statements(Sql, Sql + " ALTER TABLE public.t DISABLE TRIGGER ALL; COMMENT ON TABLE public.t IS 'c';");

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" DISABLE TRIGGER ALL;", statements[^1], Show(statements));
    }

    [TestMethod]
    public void TriggersTheTableEnablesWithAllAreNotRestated()
    {
        // ENABLE TRIGGER ALL states ENABLE for every trigger the project declares on the table, wherever it is declared: ENABLE TRIGGER ALL leaves each as the project has it.
        const string Trigger = TriggerFunction + " CREATE TRIGGER t_trg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();";

        var batch = Batch("CREATE TABLE public.t (id int); ALTER TABLE public.t DISABLE TRIGGER ALL;" + Trigger, "CREATE TABLE public.t (id int); ALTER TABLE public.t ENABLE TRIGGER ALL;" + Trigger);

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" ENABLE TRIGGER ALL;", batch.Operations.OfType<InternalTriggerStateOperation>().Single().GenerateSql().Trim());
    }
}
