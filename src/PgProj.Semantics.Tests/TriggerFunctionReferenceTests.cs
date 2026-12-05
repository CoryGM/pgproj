using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-385: the function a trigger, an event trigger, a rule or a policy calls is checked like the function a view or a default calls, with the same
/// severity rules: nothing for a project function, an aggregate or a built-in; otherwise a warning, or an error when the project lists its <c>schemas</c>
/// and declares no extension.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TriggerFunctionReferenceTests
{
    private const string Table = "CREATE TABLE public.t (x int, owner_name text);";

    [TestMethod]
    public void ATriggerFunctionTheProjectDoesNotDeclareIsAWarningWithoutSchemas()
    {
        var model = Build(Table + " CREATE TRIGGER tg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION missing_fn();");

        var diagnostic = Missing(model, "missing_fn");
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.AreEqual("Trigger 'public.t.tg' references missing function 'missing_fn'.", diagnostic.Message);
        Assert.IsFalse(model.HasErrors);
    }

    [TestMethod]
    public void ATriggerFunctionTheProjectDoesNotDeclareIsAnErrorWithSchemas()
    {
        var model = Build(Table + " CREATE TRIGGER tg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION missing_fn();", ["public"]);

        Assert.AreEqual(SemanticDiagnosticSeverity.Error, Missing(model, "missing_fn").Severity);
        Assert.IsTrue(model.HasErrors);
    }

    [TestMethod]
    public void AQualifiedTriggerFunctionOutsideTheProjectsSchemasIsAWarning()
    {
        var model = Build(Table + " CREATE TRIGGER tg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION other.missing_fn();", ["public"]);

        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Missing(model, "other.missing_fn").Severity);
        Assert.IsFalse(model.HasErrors);
    }

    [TestMethod]
    public void ATriggerFunctionTheProjectDeclaresIsNotMissing()
    {
        var model = Build(
            Table + " CREATE FUNCTION public.on_change() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;"
            + " CREATE TRIGGER tg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.on_change();",
            ["public"]);

        AssertNoMissingFunction(model);
    }

    [TestMethod]
    public void ATriggerFunctionInAnotherProjectSchemaFoundOnTheSearchPathIsNotMissing()
    {
        var model = Build(
            "CREATE SCHEMA app; CREATE TABLE app.t (x int);"
            + " CREATE FUNCTION public.on_change() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;"
            + " CREATE TRIGGER tg BEFORE INSERT ON app.t FOR EACH ROW EXECUTE FUNCTION on_change();",
            ["public", "app"]);

        AssertNoMissingFunction(model);
    }

    [TestMethod]
    public void AnExtensionTriggerFunctionIsAWarningWhenAnExtensionIsDeclared()
    {
        var model = Build(
            "CREATE EXTENSION moddatetime; CREATE TABLE public.t (x int, modified timestamptz);"
            + " CREATE TRIGGER tg BEFORE UPDATE ON public.t FOR EACH ROW EXECUTE FUNCTION moddatetime(modified);",
            ["public"]);

        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Missing(model, "moddatetime").Severity);
        Assert.IsFalse(model.HasErrors, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    [DataRow("tsvector_update_trigger(doc, 'pg_catalog.english', body)")]
    [DataRow("suppress_redundant_updates_trigger()")]
    [DataRow("pg_catalog.suppress_redundant_updates_trigger()")]
    public void ACoreTriggerFunctionOfPgCatalogIsNotMissing(string call)
    {
        var model = Build(
            "CREATE TABLE public.t (x int, doc tsvector, body text);"
            + $" CREATE TRIGGER tg BEFORE UPDATE ON public.t FOR EACH ROW EXECUTE FUNCTION {call};",
            ["public"]);

        AssertNoMissingFunction(model);
    }

    [TestMethod]
    public void AnEventTriggerFunctionTheProjectDoesNotDeclareIsReported()
    {
        var sql = "CREATE EVENT TRIGGER et ON ddl_command_end EXECUTE FUNCTION missing_fn();";

        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Missing(Build(sql), "missing_fn").Severity);
        var withSchemas = Build(sql, ["public"]);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, Missing(withSchemas, "missing_fn").Severity);
        Assert.AreEqual("EventTrigger 'event trigger:et' references missing function 'missing_fn'.", Missing(withSchemas, "missing_fn").Message);
    }

    [TestMethod]
    public void AnEventTriggerFunctionTheProjectDeclaresIsNotMissing()
    {
        var model = Build(
            "CREATE FUNCTION public.audit_ddl() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN NULL; END $$;"
            + " CREATE EVENT TRIGGER et ON ddl_command_end EXECUTE FUNCTION public.audit_ddl();",
            ["public"]);

        AssertNoMissingFunction(model);
    }

    [TestMethod]
    public void AFunctionARuleCallsIsReportedWhenMissingAndNotWhenDeclaredOrBuiltIn()
    {
        var missing = Build(Table + " CREATE RULE r AS ON INSERT TO public.t DO ALSO SELECT missing_fn(NEW.x);", ["public"]);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, Missing(missing, "missing_fn").Severity);
        StringAssert.StartsWith(Missing(missing, "missing_fn").Message, "Rule ");

        var declared = Build(
            Table + " CREATE FUNCTION public.log_it(x int) RETURNS int LANGUAGE sql AS $$ SELECT x $$;"
            + " CREATE RULE r AS ON INSERT TO public.t DO ALSO SELECT public.log_it(NEW.x), pg_catalog.now(), lower('A');",
            ["public"]);
        AssertNoMissingFunction(declared);
    }

    [TestMethod]
    public void AFunctionAPolicyCallsIsReportedWhenMissingAndNotWhenDeclaredOrBuiltIn()
    {
        var missing = Build(Table + " CREATE POLICY p ON public.t USING (missing_fn(owner_name));", ["public"]);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, Missing(missing, "missing_fn").Severity);
        StringAssert.StartsWith(Missing(missing, "missing_fn").Message, "Policy ");
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Missing(Build(Table + " CREATE POLICY p ON public.t USING (missing_fn(owner_name));"), "missing_fn").Severity);

        var declared = Build(
            Table + " CREATE FUNCTION public.can_see(o text) RETURNS boolean LANGUAGE sql AS $$ SELECT true $$;"
            + " CREATE POLICY p ON public.t USING (public.can_see(owner_name) AND owner_name = pg_catalog.current_setting('app.user') AND lower(owner_name) = 'x');",
            ["public"]);
        AssertNoMissingFunction(declared);
    }

    [TestMethod]
    public void AFunctionInATriggersWhenConditionAndInAPolicySubqueryIsReportedOnceEach()
    {
        var model = Build(
            Table + " CREATE FUNCTION public.on_change() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;"
            + " CREATE TRIGGER tg BEFORE UPDATE ON public.t FOR EACH ROW WHEN (missing_when(NEW.x)) EXECUTE FUNCTION public.on_change();"
            + " CREATE POLICY p ON public.t USING (EXISTS (SELECT 1 FROM public.t o WHERE missing_sub(o.x))) WITH CHECK (missing_sub(x));",
            ["public"]);

        Assert.AreEqual("Trigger 'public.t.tg' references missing function 'missing_when'.", Missing(model, "missing_when").Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, Missing(model, "missing_sub").Severity);
    }

    private static SemanticDiagnostic Missing(DatabaseModel model, string function)
    {
        var matches = model.Diagnostics
            .Where(d => d.Message.EndsWith($"references missing function '{function}'.", StringComparison.Ordinal))
            .ToArray();
        Assert.AreEqual(1, matches.Length, string.Join(Environment.NewLine, model.Diagnostics.Select(static d => d.Message)));
        return matches[0];
    }

    private static void AssertNoMissingFunction(DatabaseModel model)
        => Assert.IsFalse(
            model.Diagnostics.Any(static d => d.Message.Contains("missing function", StringComparison.OrdinalIgnoreCase)),
            string.Join(Environment.NewLine, model.Diagnostics.Select(static d => d.Message)));

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], schemas);
}
