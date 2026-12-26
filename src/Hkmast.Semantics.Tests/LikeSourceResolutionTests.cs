using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-474: a <c>LIKE</c> source as PostgreSQL finds it. A view or a materialized view is a source PostgreSQL accepts, so it gets only the warning that hkmast
/// cannot know its columns, not a missing table as well; and an unqualified source is the first relation or composite type along the search path, as one
/// kind, not any relation of the name ahead of a composite type in an earlier schema.
/// </summary>
[TestClass]
public sealed class LikeSourceResolutionTests
{
    private static DatabaseModel Build(string sql, IReadOnlyList<string>? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], ["public", "app", "shop"], searchPath: searchPath);

    private static string[] Messages(DatabaseModel model)
        => model.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    [DataRow("VIEW", "app.mv")]
    [DataRow("MATERIALIZED VIEW", "app.mv")]
    [DataRow("VIEW", "mv")]
    public void AViewSourceIsOnlyTheLikeWarning(string kind, string source)
    {
        var model = Build($"CREATE SCHEMA app; CREATE TABLE app.b (x int); CREATE {kind} app.mv AS SELECT x FROM app.b; CREATE TABLE app.l1 (LIKE {source});",
            searchPath: ["app", "public"]);

        var report = model.Diagnostics.Single();
        Assert.AreEqual("TableLike", report.Source, string.Join(" | ", Messages(model)));
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, report.Severity);
    }

    [TestMethod]
    public void AMissingSourceIsStillAMissingTable()
        => CollectionAssert.AreEqual(
            new[] { "Table 'app.l1' references missing table 'app.nope'." },
            Messages(Build("CREATE SCHEMA app; CREATE TABLE app.l1 (LIKE app.nope);")));

    [TestMethod]
    public void AViewAsAParentIsStillRefused()
        => CollectionAssert.Contains(
            Messages(Build("CREATE TABLE public.b (x int); CREATE VIEW public.v AS SELECT x FROM public.b; CREATE TABLE public.c (y int) INHERITS (public.v);")),
            "Table 'public.c' references missing table 'public.v'.");

    [TestMethod]
    public void AViewAsAForeignKeyTargetIsStillRefusedBesideALikeOfIt()
        => CollectionAssert.Contains(
            Messages(Build("CREATE TABLE public.b (x int); CREATE VIEW public.v AS SELECT x FROM public.b; CREATE TABLE public.c (LIKE public.v, y int REFERENCES public.v (x));")),
            "Constraint 'public.c.c_y_fkey' references missing foreign key table 'public.v'.");

    [TestMethod]
    public void ACompositeTypeEarlierOnThePathIsTheSource()
    {
        var model = Build(
            "CREATE SCHEMA shop; CREATE TYPE shop.src AS (x int); CREATE TABLE public.src (y int); CREATE TABLE public.t (LIKE src);",
            searchPath: ["shop", "public"]);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", Messages(model)));
        CollectionAssert.AreEqual(new[] { "x" }, model.Tables["public.t"].Columns.Select(static column => column.Name).ToArray());
    }

    [TestMethod]
    public void ATableEarlierOnThePathIsTheSource()
    {
        var model = Build(
            "CREATE SCHEMA shop; CREATE TABLE shop.src (y int); CREATE TYPE public.src AS (x int); CREATE TABLE public.t (LIKE src);",
            searchPath: ["shop", "public"]);

        CollectionAssert.AreEqual(new[] { "y" }, model.Tables["public.t"].Columns.Select(static column => column.Name).ToArray());
    }

    [TestMethod]
    public void AnEnumEarlierOnThePathIsNoSource()
    {
        var model = Build(
            "CREATE SCHEMA shop; CREATE TYPE shop.src AS ENUM ('a'); CREATE TABLE public.src (y int); CREATE TABLE public.t (LIKE src);",
            searchPath: ["shop", "public"]);

        CollectionAssert.AreEqual(new[] { "y" }, model.Tables["public.t"].Columns.Select(static column => column.Name).ToArray());
    }
}
