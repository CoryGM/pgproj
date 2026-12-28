using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-471: a quoted name keeps its case and its spaces wherever it is compared, as in PostgreSQL. An expression's names were lower-cased and trimmed, so a
/// <c>CHECK</c> or an index predicate on <c>"Amount"</c> or <c>" x"</c> named a missing column; a qualifier <c>"T"</c> in a <c>CHECK</c> matched the table <c>t</c>;
/// columns <c>a</c> and <c>" a"</c> were reported as duplicates; and a schema made of spaces was treated as no schema.
/// </summary>
[TestClass]
public sealed class QuotedNameExactnessTests
{
    [TestMethod]
    public void ACheckAndAPredicateOnAQuotedMixedCaseColumnBuild()
    {
        var model = Build("""
            CREATE TABLE public.t ("Amount" integer, CONSTRAINT k CHECK ("Amount" > 0));
            CREATE INDEX ix ON public.t ("Amount") WHERE "Amount" > 0;
            """);

        Assert.IsEmpty(model.Diagnostics, Describe(model));
        CollectionAssert.AreEqual(new[] { "public.t.Amount" }, model.Constraints["public.t.k"].ResolvedColumns.Select(static column => column.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "public.t.Amount" }, model.Indexes["public.ix"].ResolvedColumns.Select(static column => column.Key).ToArray());
    }

    [TestMethod]
    public void AColumnWithSpacesAtItsEndsIsThatColumn()
    {
        var model = Build("""
            CREATE TABLE public.t (" x" integer, a integer, " a" integer, CONSTRAINT k CHECK (" x" > 0));
            CREATE INDEX ix ON public.t (a) WHERE " x" > 0;
            """);

        Assert.IsEmpty(model.Diagnostics, Describe(model));
        CollectionAssert.AreEqual(new[] { "public.t.\" x\"" }, model.Constraints["public.t.k"].ResolvedColumns.Select(static column => column.Key).ToArray());
    }

    [TestMethod]
    public void ACheckQualifierMustNameItsTableWithTheSameCase()
    {
        var model = Build("CREATE TABLE public.t (a int, CONSTRAINT k CHECK (\"T\".a > 0));");

        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("'T.a'", StringComparison.Ordinal)), Describe(model));
        Assert.IsEmpty(model.Constraints["public.t.k"].ResolvedColumns);
    }

    [TestMethod]
    public void AMissingQuotedColumnIsReportedAsWritten()
    {
        var model = Build("CREATE TABLE public.t (amount int, CONSTRAINT k CHECK (\"Amount\" > 0));");

        Assert.AreEqual("Constraint 'public.t.k' references missing column 'Amount'.", model.Diagnostics.Single().Message);
    }

    [TestMethod]
    public void ATypeInASchemaMadeOfSpacesIsOutsideTheProject()
    {
        var model = Build("CREATE TABLE public.t (a \" \".nosuch);");

        var report = model.Diagnostics.Single(static diagnostic => diagnostic.Message.Contains("nosuch", StringComparison.Ordinal));
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, report.Severity, report.Message);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], schemas: ["public"]);

    private static string Describe(DatabaseModel model) => string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => $"{diagnostic.Severity} {diagnostic.Source}: {diagnostic.Message}"));
}
