using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-473: a built-in type is pg_catalog's. A name qualified by another schema (<c>public.int4</c>, <c>app.text</c>) is that schema's type or none, as in
/// PostgreSQL ("type public.int4 does not exist"), never the built-in of the same name; a bare or <c>pg_catalog.</c> name is the built-in, ahead of a project
/// type of the same name, since PostgreSQL searches pg_catalog first.
/// </summary>
[TestClass]
public sealed class QualifiedBuiltInTypeTests
{
    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], schemas ?? ["public", "app"]);

    private static string[] Messages(DatabaseModel model)
        => model.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a public.int4);", "Column 'public.t.a' references missing type 'public.int4'.")]
    [DataRow("CREATE SCHEMA app; CREATE TABLE app.t (a app.text[]);", "Column 'app.t.a' references missing type 'app.text'.")]
    [DataRow("CREATE SCHEMA app; CREATE TABLE app.t (b app.varchar(10));", "Column 'app.t.b' references missing type 'app.varchar'.")]
    [DataRow("CREATE TABLE public.t (r public.int4range);", "Column 'public.t.r' references missing type 'public.int4range'.")]
    [DataRow("CREATE TABLE public.t (a int DEFAULT 1::public.int4);", "Column 'public.t.a' references missing type 'public.int4'.")]
    [DataRow("CREATE DOMAIN public.d AS public.text;", "Type 'public.d' references missing type 'public.text'.")]
    [DataRow("CREATE TYPE public.c AS (x public.int4);", "Type 'public.c' references missing type 'public.int4'.")]
    [DataRow("CREATE TABLE public.t (a int); CREATE VIEW public.v AS SELECT a::public.int4 FROM public.t;", "View 'public.v' references missing type 'public.int4'.")]
    public void ABuiltInNameInAnotherSchemaIsAMissingType(string sql, string expected)
    {
        var model = Build(sql);

        var report = model.Diagnostics.Single();
        Assert.AreEqual(expected, report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity);
    }

    [TestMethod]
    public void BothTypesOfARoutineAreReported()
        => CollectionAssert.AreEquivalent(
            new[] { "Function 'public.f(int4)' references missing type 'public.int4'.", "Function 'public.f(int4)' references missing type 'public.text'." },
            Messages(Build("CREATE FUNCTION public.f(x public.int4) RETURNS public.text LANGUAGE sql AS 'SELECT 1::text';")));

    [TestMethod]
    public void ASchemaOutsideTheProjectIsAWarning()
        => Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Build("CREATE TABLE public.t (a other.int4);").Diagnostics.Single().Severity);

    [TestMethod]
    public void BareAndPgCatalogNamesAreBuiltIns()
    {
        var model = Build("""
            CREATE TABLE public.t (a pg_catalog.int4, b int4, c text[], d varchar(3), e timestamp with time zone,
                r int4range, m tstzmultirange, q daterange[], v varbit(3));
            """);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", Messages(model)));
        CollectionAssert.AreEquivalent(
            new[] { "int4", "text", "varchar", "timestamptz", "int4range", "tstzmultirange", "daterange", "varbit" },
            model.Tables["public.t"].ReferencedTypes.ToArray(),
            "a bare built-in is not scoped to the table's schema");
    }

    [TestMethod]
    public void AProjectTypeWithABuiltInsNameIsFoundWhenQualified()
    {
        var model = Build("CREATE TYPE public.int4 AS (x int); CREATE TABLE public.t (a public.int4);");

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", Messages(model)));
        CollectionAssert.Contains(model.Tables["public.t"].ReferencedTypes.ToArray(), "public.int4");
    }

    [TestMethod]
    public void ABareBuiltInNameIsTheBuiltInEvenWhenTheProjectHasATypeOfThatName()
    {
        var model = Build("CREATE SCHEMA app; CREATE TYPE app.int4range AS (x int); CREATE TABLE app.t (r int4range);");

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", Messages(model)));
        CollectionAssert.AreEqual(new[] { "int4range" }, model.Tables["app.t"].ReferencedTypes.ToArray());
    }
}
