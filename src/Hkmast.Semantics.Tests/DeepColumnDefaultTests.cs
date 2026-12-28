// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <c>DeepColumnDefaultPass</c> reports for a column's <c>DEFAULT</c> (G-460, G-472): any column reference is refused at the column, as PostgreSQL
/// refuses it ("cannot use column reference in DEFAULT expression"), whether it names the table's own column, bare or qualified, another table's, or
/// nothing; an unqualified type is the project's; a column written twice is reported, not a crash; and a column that a second definition of its table
/// lost is reported, not passed over.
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
    public void TheTablesOwnColumnBareOrQualifiedIsRefusedAtEachColumn()
    {
        var model = Build("""
            CREATE TABLE public.t (a int,
                b int DEFAULT a,
                c int DEFAULT t.a,
                h int DEFAULT public.t.a);
            """, schemas: ["public"]);

        var reports = Reports(model);
        CollectionAssert.AreEqual(
            new[]
            {
                "Column 'public.t.b' default expression references column 'a': PostgreSQL does not allow a column reference in a DEFAULT.",
                "Column 'public.t.c' default expression references column 't.a': PostgreSQL does not allow a column reference in a DEFAULT.",
                "Column 'public.t.h' default expression references column 'public.t.a': PostgreSQL does not allow a column reference in a DEFAULT.",
            },
            reports.Select(static report => report.Message).ToArray());
        Assert.IsTrue(reports.All(static report => report.Severity == SemanticDiagnosticSeverity.Error));
        CollectionAssert.AreEqual(new int?[] { 2, 3, 4 }, reports.Select(static report => report.Location?.Line).ToArray());
        var column = model.Tables["public.t"].Columns.Single(static column => column.Name == "b");
        Assert.IsFalse(column.ReferencedColumns.Contains("public.t.a"), "a refused reference is not a dependency");
    }

    [TestMethod]
    public void AColumnQualifiedByAnotherNameIsAnErrorEvenWhenTheProjectListsNoSchemas()
    {
        var model = Build("CREATE TABLE public.t (a int, d int DEFAULT other.a);");

        var report = Reports(model).Single();
        Assert.AreEqual("Column 'public.t.d' default expression references column 'other.a': PostgreSQL does not allow a column reference in a DEFAULT.", report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity, "PostgreSQL refuses it before it looks the name up");
    }

    [TestMethod]
    public void ANameThatIsNoColumnIsRefusedOnceInsideAnExpression()
    {
        var model = Build("CREATE TABLE public.t (e int DEFAULT coalesce(nope, nope + 1));", schemas: ["public"]);

        Assert.AreEqual("Column 'public.t.e' default expression references column 'nope': PostgreSQL does not allow a column reference in a DEFAULT.", Reports(model).Single().Message);
    }

    [TestMethod]
    public void ADefaultSetByAlterTableIsRefusedTheSameWay()
    {
        var model = Build("CREATE TABLE public.t (a int, b int); ALTER TABLE public.t ALTER COLUMN b SET DEFAULT a;", schemas: ["public"]);

        StringAssert.StartsWith(Reports(model).Single().Message, "Column 'public.t.b' default expression references column 'a'");
    }

    [TestMethod]
    public void AGeneratedColumnMayStillNameAnotherColumn()
    {
        var model = Build("CREATE TABLE public.t (a int, g int GENERATED ALWAYS AS (a * 2) STORED, d int DEFAULT 1);", schemas: ["public"]);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a int, a int DEFAULT 1);")]
    [DataRow("CREATE TABLE public.t (a int DEFAULT 1, A int DEFAULT 2);")]
    public void AColumnWrittenTwiceIsOneErrorNotACrash(string sql)
    {
        var model = Build(sql, schemas: ["public"]);

        Assert.AreEqual(
            "Table 'public.t' contains duplicate column 'a'.",
            model.Diagnostics.Single(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error).Message);
    }

    [TestMethod]
    public void AQuotedCapitalIsAnotherColumnNotADuplicate()
        => Assert.IsEmpty(Build("CREATE TABLE public.t (a int DEFAULT 1, \"A\" int DEFAULT 2);", schemas: ["public"]).Diagnostics);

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
