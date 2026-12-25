// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: what <c>DeepColumnDefaultPass</c> reports for a column's <c>DEFAULT</c>: a column qualified by another name, or one its table does not have, is
/// refused at the column, an error inside the project's schemas and a warning outside them; an unqualified type is the project's; and a column that a
/// second definition of its table lost is reported, not passed over.
/// </summary>
[TestClass]
public sealed class DeepColumnDefaultTests
{
    private const string File = "/project/sql/defaults.sql";

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }], schemas);

    private static SemanticDiagnostic[] Reports(DatabaseModel model)
        => model.Diagnostics.Where(static diagnostic => diagnostic.Source == nameof(DeepColumnDefaultPass)).ToArray();

    [TestMethod]
    public void AColumnQualifiedByAnotherNameIsAnErrorAtTheColumn()
    {
        var model = Build("""
            CREATE TABLE public.t (a int,
                d int DEFAULT other.a);
            """, schemas: ["public"]);

        var report = Reports(model).Single();
        Assert.AreEqual("Column 'public.t.d' default expression references missing column 'other.a'.", report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity);
        Assert.AreEqual(2, report.Location?.Line);
        var column = model.Tables["public.t"].Columns.Single(static column => column.Name == "d");
        CollectionAssert.Contains(column.ReferencedColumns.ToArray(), "other.a");
        CollectionAssert.AreEqual(new[] { "public.t" }, column.ReferencedTables.ToArray(), "its own table, by its key");
    }

    [TestMethod]
    public void AColumnQualifiedByAnotherNameIsAWarningWhenTheProjectListsNoSchemas()
    {
        var model = Build("CREATE TABLE public.t (a int, d int DEFAULT other.a);");

        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Reports(model).Single().Severity);
    }

    [TestMethod]
    public void AColumnItsTableDoesNotHaveIsRefused()
    {
        var model = Build("CREATE TABLE public.t (a int, e int DEFAULT t.nope);", schemas: ["public"]);

        Assert.AreEqual("Column 'public.t.e' default expression references missing column 't.nope'.", Reports(model).Single().Message);
    }

    [TestMethod]
    public void AnUnqualifiedTypeADefaultCastsToIsTheProjectsOwn()
    {
        var model = Build("""
            CREATE TYPE public.mood AS ENUM ('a');
            CREATE TABLE public.t (m public.mood DEFAULT 'a'::mood);
            """);

        var column = model.Tables["public.t"].Columns.Single();
        CollectionAssert.Contains(column.ReferencedTypes.ToArray(), "public.mood");
        Assert.IsFalse(column.ReferencedTypes.Contains("mood"), string.Join(", ", column.ReferencedTypes));
    }

    [TestMethod]
    public void AColumnASecondDefinitionOfItsTableLostIsReportedAtTheColumn()
    {
        var model = Build("""
            CREATE TABLE public.t (
                a int DEFAULT 1);
            CREATE TABLE public.t (b int DEFAULT 1);
            """);

        var report = Reports(model).Single();
        Assert.AreEqual("Deep column default mapping could not find semantic column 'public.t.a'.", report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity);
        Assert.AreEqual(2, report.Location?.Line);
    }
}
