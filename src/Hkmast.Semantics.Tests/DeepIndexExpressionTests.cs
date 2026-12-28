// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: what <c>DeepIndexExpressionPass</c> binds and reports for an index: a column qualified by a name that is not the index's table is refused on a
/// table (PostgreSQL: missing FROM-clause entry) and passed over on a materialized view, whose columns are not modeled; a table that is not there is
/// reported, an error inside the project's schemas and a warning outside them; each index's findings are its own; and only a type the project defines is
/// a dependency.
/// </summary>
[TestClass]
public sealed class DeepIndexExpressionTests
{
    private const string File = "/project/sql/indexes.sql";

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }], schemas);

    private static SemanticDiagnostic[] Reports(DatabaseModel model)
        => model.Diagnostics.Where(static diagnostic => diagnostic.Source == nameof(DeepIndexExpressionPass)).ToArray();

    private static string Describe(DatabaseModel model) => string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => $"{diagnostic.Severity} {diagnostic.Source}: {diagnostic.Message}"));

    [TestMethod]
    public void AColumnQualifiedByAnotherNameIsRefusedAtTheIndex()
    {
        var model = Build("""
            CREATE TABLE public.t (a int);
            CREATE INDEX i ON public.t ((other.a));
            """, schemas: ["public"]);

        var report = Reports(model).Single();
        Assert.AreEqual("Index 'public.i' references missing column 'other.a'.", report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity);
        Assert.AreEqual(model.Indexes["public.i"].Location, report.Location);
        CollectionAssert.Contains(model.Indexes["public.i"].ReferencedColumns.ToArray(), "other.a", string.Join(", ", model.Indexes["public.i"].ReferencedColumns));
        CollectionAssert.AreEqual(new[] { "public.t" }, model.Indexes["public.i"].ReferencedTables.ToArray(), "its table, by its key");
    }

    [TestMethod]
    public void AQualifiedColumnOnATableThatIsNotThereIsRefusedToo()
    {
        var model = Build("CREATE INDEX i ON public.nope ((other.a));", schemas: ["public"]);

        CollectionAssert.AreEquivalent(
            new[] { "Index 'public.i' references missing table 'public.nope'.", "Index 'public.i' references missing column 'other.a'." },
            Reports(model).Select(static report => report.Message).ToArray());
    }

    [TestMethod]
    public void AColumnQualifiedByItsTableIsThatTablesColumn()
    {
        var model = Build("""
            CREATE TABLE public.t (a int);
            CREATE INDEX i1 ON public.t ((t.a + 1));
            CREATE INDEX i2 ON public.t ((public.t.a + 1));
            """, schemas: ["public"]);

        Assert.IsEmpty(Reports(model), Describe(model));
        CollectionAssert.Contains(model.Indexes["public.i1"].ReferencedColumns.ToArray(), "public.t.a");
        CollectionAssert.Contains(model.Indexes["public.i2"].ReferencedColumns.ToArray(), "public.t.a");
    }

    [TestMethod]
    public void AQualifiedColumnOnAMaterializedViewIsNotChecked()
    {
        var model = Build("""
            CREATE MATERIALIZED VIEW public.mv AS SELECT 1 AS a;
            CREATE INDEX i ON public.mv ((other.a));
            """, schemas: ["public"]);

        Assert.IsEmpty(Reports(model), Describe(model));
    }

    [TestMethod]
    public void EachIndexReportsOnlyItsOwnColumns()
    {
        var model = Build("""
            CREATE TABLE public.t (a int);
            CREATE INDEX i1 ON public.t ((other.a));
            CREATE INDEX i2 ON public.t (a);
            """, schemas: ["public"]);

        CollectionAssert.AreEqual(new[] { "Index 'public.i1' references missing column 'other.a'." }, Reports(model).Select(static report => report.Message).ToArray());
    }

    [TestMethod]
    public void EachIndexKeepsOnlyItsOwnOperators()
    {
        var model = Build("""
            CREATE FUNCTION public.same(x int, y int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT x = y $$;
            CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.same);
            CREATE TABLE public.t (a int, b int);
            CREATE INDEX i1 ON public.t ((a OPERATOR(public.===) b));
            CREATE INDEX i2 ON public.t ((a + b));
            """);

        Assert.IsNotEmpty(model.Indexes["public.i1"].ReferencedOperators);
        Assert.IsFalse(
            model.Indexes["public.i2"].ReferencedOperators.Any(static reference => reference.Contains("===", StringComparison.Ordinal)),
            string.Join(", ", model.Indexes["public.i2"].ReferencedOperators));
    }

    [TestMethod]
    public void AnIndexOnATableThatIsNotThereIsAnErrorInTheProjectsSchemas()
    {
        var model = Build("""
            CREATE TABLE public.t (a int);
            CREATE INDEX i ON public.nope (a);
            """, schemas: ["public"]);

        var report = Reports(model).Single();
        Assert.AreEqual("Index 'public.i' references missing table 'public.nope'.", report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity);
        Assert.IsNotNull(report.Location);
        Assert.AreEqual(model.Indexes["public.i"].Location, report.Location);
    }

    [TestMethod]
    public void AnIndexOnATableThatIsNotThereIsAWarningWhenTheProjectListsNoSchemas()
    {
        var model = Build("CREATE INDEX i ON public.nope (a);");

        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Reports(model).Single().Severity);
    }

    [TestMethod]
    public void AnIndexOnACatalogTableIsNotReportedMissing()
    {
        var model = Build("CREATE INDEX i ON pg_catalog.pg_class (relname);", schemas: ["public"]);

        Assert.IsEmpty(Reports(model), Describe(model));
    }

    [TestMethod]
    public void OnlyACastToAProjectTypeIsADependency()
    {
        var model = Build("""
            CREATE TYPE public.mood AS ENUM ('a');
            CREATE TABLE public.t (a text);
            CREATE INDEX i1 ON public.t ((a::public.mood));
            CREATE INDEX i2 ON public.t ((a::varchar));
            """);

        CollectionAssert.Contains(model.Indexes["public.i1"].ReferencedTypes.ToArray(), "public.mood");
        Assert.IsEmpty(model.Indexes["public.i2"].ReferencedTypes, string.Join(", ", model.Indexes["public.i2"].ReferencedTypes));
    }

    [TestMethod]
    public void AnUnqualifiedTypeAnIndexCastsToIsTheProjectsOwn()
    {
        var model = Build("""
            CREATE TYPE public.mood AS ENUM ('a');
            CREATE TABLE public.t (s text);
            CREATE INDEX i ON public.t ((s::mood));
            """);

        CollectionAssert.AreEqual(new[] { "public.mood" }, model.Indexes["public.i"].ReferencedTypes.ToArray());
    }
}
