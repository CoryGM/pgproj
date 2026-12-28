using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-493: tables, views, and sequences share one namespace in PostgreSQL, so an unqualified relation in a view or a SQL function is the first of any of them along the
/// search path. A sequence was looked for in the object's own schema first, and after every table and view.
/// </summary>
[TestClass]
public sealed class RelationNamespaceTests
{
    private const string Readers = "CREATE VIEW app.v AS SELECT last_value FROM s; CREATE FUNCTION app.f() RETURNS bigint LANGUAGE sql AS $$ SELECT last_value FROM s $$;";

    [TestMethod]
    [DataRow("CREATE SEQUENCE app.s; CREATE SEQUENCE public.s;", "public", "public.s", DisplayName = "two sequences")]
    [DataRow("CREATE SEQUENCE app.s; CREATE SEQUENCE public.s;", "app,public", "app.s", DisplayName = "two sequences, app first")]
    [DataRow("CREATE TABLE app.s (last_value bigint); CREATE SEQUENCE public.s;", "public", "public.s", DisplayName = "a table off the path")]
    [DataRow("CREATE TABLE app.s (last_value bigint); CREATE SEQUENCE public.s;", "public,app", "public.s", DisplayName = "a table later on the path")]
    [DataRow("CREATE VIEW app.s AS SELECT 1::bigint AS last_value; CREATE TABLE public.s (last_value bigint);", "app,public", "app.s", DisplayName = "a view before a table")]
    [DataRow("CREATE SEQUENCE app.s; CREATE TABLE public.s (last_value bigint);", "app,public", "app.s", DisplayName = "a sequence before a table")]
    public void TheFirstRelationOnThePathIsRead(string relations, string path, string expected)
    {
        var model = Build(relations + Readers, path);

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        CollectionAssert.AreEqual(new[] { expected }, ReadBy(model.Views["app.v"].ReferencedTables, model.Views["app.v"].ReferencedViews));
        CollectionAssert.AreEqual(new[] { expected }, ReadBy(model.Functions["app.f()"].ReferencedTables, model.Functions["app.f()"].ReferencedViews));
    }

    [TestMethod]
    public void ASequenceOffThePathIsRefusedAsATableIs()
    {
        var model = Build("CREATE SEQUENCE app.s;" + Readers, "public");

        var errors = model.Diagnostics.Where(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error).Select(static diagnostic => diagnostic.Message).ToArray();
        Assert.HasCount(2, errors);
        Assert.AreEqual(
            "View 'app.v' references the relation 's' without a schema, and it is not on the search path (public): it is in schema 'app'. "
            + "PostgreSQL will not find it. Write it as app.s, or add app to \"searchPath\" in hkmast.json.",
            errors[0]);
    }

    private static string[] ReadBy(IReadOnlyList<string> tables, IReadOnlyList<string> views) => [.. tables, .. views];

    private static DatabaseModel Build(string sql, string path)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE SCHEMA app;" + sql)], ["public", "app"], searchPath: path.Split(','));
}
