// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="TypeResolutionPass"/> takes as a type and what it reports: PostgreSQL's built-in range, multirange and text search types are known; a table's or a
/// view's name is its row type (G-50), found with its schema or in the owner's; a <c>pg_catalog</c> name that is no built-in is missing; and a missing type is
/// reported once, for the object that names it.
/// </summary>
[TestClass]
public sealed class TypeResolutionPassTests
{
    [TestMethod]
    public void TheBuiltInRangeMultirangeAndTextSearchTypesAreKnown()
    {
        var model = Build(
            "CREATE TABLE public.t (a daterange, b int4range, c int8range, d numrange, e tsrange, f tstzrange, g tsmultirange, h tstzmultirange, i tsquery);",
            schemas: ["public"]);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
        CollectionAssert.AreEqual(
            new[] { "daterange", "int4range", "int8range", "numrange", "tsrange", "tstzrange", "tsmultirange", "tstzmultirange", "tsquery" },
            model.Tables["public.t"].Columns.Select(static column => column.ReferencedTypes.Single()).ToArray());
    }

    [TestMethod]
    public void AMissingTypeIsReportedOnceForTheColumnThatNamesIt()
    {
        var model = Build("CREATE TABLE public.t (a public.nosuch);", schemas: ["public"]);

        var diagnostic = model.Diagnostics.Single(static d => d.Message.Contains("nosuch", StringComparison.Ordinal));
        Assert.AreEqual("TypeResolutionPass", diagnostic.Source);
        Assert.AreEqual("Column 'public.t.a' references missing type 'public.nosuch'.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void ACatalogTypeThatIsNoBuiltInIsMissing()
    {
        var model = Build("CREATE TABLE public.t (a pg_catalog.nosuch);", schemas: ["public"]);

        var diagnostic = model.Diagnostics.Single(static d => d.Source == "TypeResolutionPass");
        Assert.AreEqual("Column 'public.t.a' references missing type 'nosuch'.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void ATablesOrAViewsRowTypeIsAType()
    {
        var model = Build(
            "CREATE TABLE public.a (x int); CREATE VIEW public.v AS SELECT 1 AS one; CREATE TABLE public.b (r public.a, s public.v);",
            schemas: ["public"]);

        Assert.IsFalse(model.Diagnostics.Any(static d => d.Source == "TypeResolutionPass"), string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void AnUnqualifiedRowTypeInTheOwnersSchemaIsLeftToTheSearchPathCheck()
    {
        var model = Build(
            "CREATE SCHEMA app; CREATE TABLE app.t (x int); CREATE VIEW app.w AS SELECT 1 AS one; CREATE VIEW app.v AS SELECT NULL::t AS r, NULL::w AS s;",
            schemas: ["public", "app"]);

        Assert.IsFalse(model.Diagnostics.Any(static d => d.Source == "TypeResolutionPass"), string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
        Assert.IsTrue(model.Diagnostics.Any(static d => d.Source == "SearchPathValidationPass" && d.Message.Contains("the type 't' without a schema", StringComparison.Ordinal)));
    }

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null, IReadOnlyList<string>? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], schemas, searchPath: searchPath);
}
