// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the error-recovery pass records on the model (written out by <c>build --dump-model</c>): the diagnostics in order of severity, source and message; each object an
/// error names marked as having errors; an object with references left unresolved (a built-in type is one) marked as recovered in part; and whether recovery is
/// active at all. The tables here have no columns, so that their types leave nothing unresolved.
/// </summary>
[TestClass]
public sealed class ErrorRecoverySemanticsTests
{
    [TestMethod]
    public void AnObjectAnErrorNamesHasErrorsAndTheOthersDoNot()
    {
        // The duplicate's error names it by key ('public.t') and not by its bare name or its kind before the key.
        var model = Build("""
            CREATE TABLE public.t ();
            CREATE TABLE public.t ();
            CREATE TABLE public.u ();
            """);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("'public.t'", StringComparison.Ordinal)));

        Assert.IsTrue(model.Tables["public.t"].HasErrors);
        Assert.IsTrue(model.Tables["public.t"].IsRecovered);
        Assert.IsFalse(model.Tables["public.u"].HasErrors);
        Assert.IsFalse(model.Tables["public.u"].IsRecovered);
        Assert.IsTrue(model.RecoveryActive);
    }

    [TestMethod]
    public void AnObjectOnlyAWarningNamesHasNoErrorsButIsRecoveredInPartWhenAReferenceIsUnresolved()
    {
        var model = Build("CREATE VIEW public.v AS SELECT * FROM public.missing;");
        var view = model.Views["public.v"];
        Assert.IsTrue(model.Diagnostics.All(static diagnostic => diagnostic.Severity != SemanticDiagnosticSeverity.Error));
        Assert.IsTrue(view.ReferencedTables.Count > view.ResolvedTables.Count);

        Assert.IsFalse(view.HasErrors);
        Assert.IsTrue(view.IsRecovered);
        Assert.IsTrue(model.RecoveryActive);
    }

    [TestMethod]
    public void AnObjectWhoseReferencesAreAllResolvedIsNotRecovered()
    {
        var model = Build("""
            CREATE TABLE public.t ();
            CREATE VIEW public.v AS SELECT 1 AS x FROM public.t;
            """);
        var view = model.Views["public.v"];
        Assert.IsTrue(view.ReferencedTables.Count > 0);

        Assert.IsFalse(view.IsRecovered);
        Assert.IsFalse(view.HasErrors);
        Assert.IsFalse(model.RecoveryActive);
    }

    [TestMethod]
    public void WarningsAloneDoNotMakeRecoveryActive()
    {
        var model = Build("""
            CREATE TABLE public.t ();
            ALTER TABLE public.t ALTER COLUMN a SET NOT NULL;
            """);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning));
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error));

        Assert.IsFalse(model.RecoveryActive);
        Assert.IsFalse(model.Tables["public.t"].IsRecovered);
    }

    [TestMethod]
    public void AnErrorThatNamesNoObjectStillMakesRecoveryActive()
    {
        var parser = new PgQueryParser();
        var model = new SemanticPipeline().Execute(
        [
            parser.Parse("CREATE TABLE public.b (y int,, z int);"),
            parser.Parse("CREATE TABLE public.t ();\nALTER TABLE public.t ALTER COLUMN a SET NOT NULL;"),
        ]);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error));
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning));
        Assert.IsFalse(model.GetAllNodes().Any(static node => node.IsRecovered));

        Assert.IsTrue(model.RecoveryActive);
    }

    [TestMethod]
    public void TheRecoveryDiagnosticsAreInOrderOfSeveritySourceAndMessage()
    {
        var model = Build("""
            CREATE TABLE public.t (a integer);
            CREATE TABLE public.t (a integer);
            CREATE TABLE public.u (b integer);
            CREATE TABLE public.w (c integer);
            ALTER TABLE public.w ALTER COLUMN c SET NOT NULL;
            ALTER TABLE public.u ALTER COLUMN b SET NOT NULL;
            CREATE VIEW public.v AS SELECT * FROM public.missing;
            """);
        var expected = model.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Severity)
            .ThenBy(static diagnostic => diagnostic.Source, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Message, StringComparer.Ordinal)
            .Select(Describe)
            .ToArray();
        var warnings = model.Diagnostics.Where(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning).ToArray();
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error));
        Assert.IsTrue(warnings.Select(static diagnostic => diagnostic.Source).Distinct().Count() > 1);
        Assert.IsTrue(warnings.GroupBy(static diagnostic => diagnostic.Source).Any(static group => group.Count() > 1));
        Assert.IsTrue(expected.Length > 3);

        CollectionAssert.AreEqual(expected, model.RecoveryDiagnostics.Select(Describe).ToArray());
    }

    private static string Describe(SemanticDiagnostic diagnostic) => $"{diagnostic.Severity}|{diagnostic.Source}|{diagnostic.Message}";

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
