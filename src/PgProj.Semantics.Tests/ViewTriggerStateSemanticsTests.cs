using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-382: PostgreSQL does not let the triggers of a view be disabled or switched to replica or always mode (42809), but <c>build</c> accepted
/// <c>ALTER TABLE view DISABLE TRIGGER t</c> and <c>publish --execute</c> then failed and rolled back. It is now an error at build, on the statement, and
/// so is a view's rule state, which PostgreSQL refuses the same way; a table's trigger and rule state are unchanged.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ViewTriggerStateSemanticsTests
{
    private const string File = "/project/sql/a.sql";

    private const string Objects = """
        CREATE TABLE public.t (id integer);
        CREATE VIEW public.v AS SELECT id FROM public.t;
        CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER trg INSTEAD OF INSERT ON public.v FOR EACH ROW EXECUTE FUNCTION public.f();
        CREATE TRIGGER ttrg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();

        """;

    [TestMethod]
    [DataRow("DISABLE TRIGGER trg", "ALTER TABLE public.v DISABLE TRIGGER trg: public.v is a view")]
    [DataRow("ENABLE REPLICA TRIGGER trg", "ALTER TABLE public.v ENABLE REPLICA TRIGGER trg: public.v is a view")]
    [DataRow("ENABLE ALWAYS TRIGGER trg", "ALTER TABLE public.v ENABLE ALWAYS TRIGGER trg: public.v is a view")]
    [DataRow("ENABLE TRIGGER trg", "ALTER TABLE public.v ENABLE TRIGGER trg: public.v is a view")]
    [DataRow("DISABLE TRIGGER USER", "ALTER TABLE public.v DISABLE TRIGGER USER: public.v is a view")]
    [DataRow("ENABLE TRIGGER USER", "ALTER TABLE public.v ENABLE TRIGGER USER: public.v is a view")]
    [DataRow("DISABLE TRIGGER ALL", "ALTER TABLE public.v DISABLE TRIGGER ALL: public.v is a view")]
    [DataRow("ENABLE TRIGGER ALL", "ALTER TABLE public.v ENABLE TRIGGER ALL: public.v is a view")]
    public void ATriggerStateOnAViewIsAnErrorOnTheStatement(string action, string expectedStart)
    {
        var model = Build(Objects + $"ALTER TABLE public.v {action};");

        var error = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.StartsWith(error.Message, expectedStart);
        StringAssert.Contains(error.Message, "the publish would fail and be rolled back");
        StringAssert.Contains(error.Message, "remove the statement");
        Assert.IsFalse(error.Message.Contains("does not declare", StringComparison.Ordinal), error.Message);
        var length = $"ALTER TABLE public.v {action}".Length;
        Assert.AreEqual(new SemanticLocation(File, 6) { Column = 1, EndLine = 6, EndColumn = 1 + length }, error.Location, error.Location?.ToString());
        Assert.AreEqual(AlterTableColumnApplier.DiagnosticSource, error.Source);
    }

    [TestMethod]
    public void TheStatementMayComeBeforeTheViewOrInAnotherFile()
    {
        var parser = new PgQueryParser();
        var model = new SemanticPipeline().Execute(
        [
            parser.Parse("ALTER TABLE public.v DISABLE TRIGGER trg; ALTER TABLE public.v DISABLE TRIGGER USER;"),
            parser.Parse(Objects),
        ]);

        Assert.AreEqual(2, model.Diagnostics.Count(static d => d.Severity == SemanticDiagnosticSeverity.Error), Dump(model));
    }

    [TestMethod]
    public void ATriggerStateOnAMaterializedViewIsAnErrorToo()
    {
        var model = Build("CREATE TABLE public.t (id integer); CREATE MATERIALIZED VIEW public.m AS SELECT id FROM public.t; ALTER TABLE public.m DISABLE TRIGGER ALL;");

        var error = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "public.m is a materialized view");
    }

    [TestMethod]
    [DataRow("DISABLE RULE r", "ALTER TABLE public.v DISABLE RULE r: public.v is a view")]
    [DataRow("ENABLE REPLICA RULE r", "ALTER TABLE public.v ENABLE REPLICA RULE r: public.v is a view")]
    [DataRow("ENABLE ALWAYS RULE r", "ALTER TABLE public.v ENABLE ALWAYS RULE r: public.v is a view")]
    [DataRow("ENABLE RULE r", "ALTER TABLE public.v ENABLE RULE r: public.v is a view")]
    public void ARuleStateOnAViewIsAnErrorOnTheStatementToo(string action, string expectedStart)
    {
        // PostgreSQL refuses a view's rule state as it does its triggers' (42809, "This operation is not supported for views").
        var model = Build(Objects + $"CREATE RULE r AS ON INSERT TO public.v DO INSTEAD NOTHING;\nALTER TABLE public.v {action};");

        var error = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.StartsWith(error.Message, expectedStart);
        StringAssert.Contains(error.Message, "does not let the rules of a view be enabled or disabled (only those of a table)");
        StringAssert.Contains(error.Message, "remove the statement");
        var length = $"ALTER TABLE public.v {action}".Length;
        Assert.AreEqual(new SemanticLocation(File, 7) { Column = 1, EndLine = 7, EndColumn = 1 + length }, error.Location, error.Location?.ToString());
        Assert.AreEqual(AlterTableColumnApplier.DiagnosticSource, error.Source);
    }

    [TestMethod]
    public void ARuleStateOnATableIsStillApplied()
    {
        var model = Build(Objects + "CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTHING; ALTER TABLE public.t DISABLE RULE r;");

        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), Dump(model));
        Assert.AreEqual("DISABLE", model.Rules.Values.Single(static r => r.Name == "r").EnabledState);
    }

    [TestMethod]
    [DataRow("DISABLE TRIGGER ttrg", "DISABLE")]
    [DataRow("ENABLE REPLICA TRIGGER ttrg", "ENABLE REPLICA")]
    [DataRow("ENABLE ALWAYS TRIGGER ttrg", "ENABLE ALWAYS")]
    [DataRow("DISABLE TRIGGER USER", "DISABLE")]
    [DataRow("DISABLE TRIGGER ALL", "DISABLE")]
    public void ATableTriggerStateIsStillApplied(string action, string expectedState)
    {
        var model = Build(Objects + $"ALTER TABLE public.t {action};");

        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), Dump(model));
        Assert.AreEqual(expectedState, model.Triggers.Values.Single(static t => t.Name == "ttrg").EnabledState);
    }

    [TestMethod]
    public void AViewWithoutAStatementAndATableOfTheSameNameInAnotherSchemaAreNotConfused()
    {
        var model = Build(Objects + "CREATE SCHEMA other; CREATE TABLE other.v (id integer); CREATE TRIGGER otrg BEFORE INSERT ON other.v FOR EACH ROW EXECUTE FUNCTION public.f(); ALTER TABLE other.v DISABLE TRIGGER otrg;");

        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), Dump(model));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }]);

    private static string Dump(DatabaseModel model) => string.Join(Environment.NewLine, model.Diagnostics.Select(static d => $"{d.Severity}: {d.Message}"));
}
