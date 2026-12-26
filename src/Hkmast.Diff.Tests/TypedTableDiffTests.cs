using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-136: a typed table is compared like any table (its columns come from its type), plus the type it is of; the same typed table written another way is not a change.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TypedTableDiffTests
{
    private const string Types = "CREATE TYPE public.r AS (k integer, v text); CREATE TYPE public.r2 AS (k integer, v text); ";

    [TestMethod]
    public void ATypedTableDiffedWithItselfIsEmpty()
    {
        var model = Build(Types + "CREATE TABLE public.t OF public.r (v WITH OPTIONS DEFAULT 'x');");

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(model, model)));
    }

    [TestMethod]
    public void TheSameTypedTableWrittenAnotherWayReportsNothing()
    {
        var first = Build(Types + "CREATE TABLE public.t OF public.r (v WITH OPTIONS NOT NULL DEFAULT 'x');");
        var second = Build(Types + "CREATE TABLE t OF r (v WITH OPTIONS DEFAULT 'x' NOT NULL);");

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(first, second)));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(second, first)));
    }

    [TestMethod]
    public void ADifferentTypeIsReported()
    {
        var diff = new DiffEngine().Diff(Build(Types + "CREATE TABLE public.t OF public.r;"), Build(Types + "CREATE TABLE public.t OF public.r2;"));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Table);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == nameof(TableDefinition.OfTypeKey)));
    }

    [TestMethod]
    public void ATableThatBecomesTypedIsReported()
    {
        var diff = new DiffEngine().Diff(Build(Types + "CREATE TABLE public.t (k integer, v text);"), Build(Types + "CREATE TABLE public.t OF public.r;"));

        Assert.IsTrue(diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Table).Details.Any(static detail => detail.PropertyName == nameof(TableDefinition.OfTypeKey)));
    }

    [TestMethod]
    public void AFieldAddedToTheTypeIsAChangeToTheTypeAndToTheTable()
    {
        var diff = new DiffEngine().Diff(
            Build(Types + "CREATE TABLE public.t OF public.r;"),
            Build("CREATE TYPE public.r AS (k integer, v text, extra text); CREATE TYPE public.r2 AS (k integer, v text); CREATE TABLE public.t OF public.r;"));

        Assert.AreEqual(1, diff.Modified.Count(static change => change.NodeKind == ChangeNodeKind.Type));
        Assert.AreEqual(1, diff.Modified.Count(static change => change.NodeKind == ChangeNodeKind.Table));
    }

    /// <summary>
    /// G-480: PostgreSQL ignores a <c>COLLATE</c> in a typed table's <c>WITH OPTIONS</c> without a word, and the column keeps its type field's collation. The
    /// model took the written one, so it never agreed with the database. Here the live side is what the server reads back: the field's collation.
    /// </summary>
    [TestMethod]
    [DataRow("CREATE TYPE public.pair AS (x integer, y text COLLATE \"C\");", "C")]
    [DataRow("CREATE TYPE public.pair AS (x integer, y text);", null)]
    public void ACollateInWithOptionsIsIgnoredAsPostgreSqlIgnoresIt(string type, string? collation)
    {
        var project = Build(type + " CREATE TABLE public.t OF public.pair (y WITH OPTIONS COLLATE \"POSIX\" NOT NULL);");
        var live = Build(type + " CREATE TABLE public.t OF public.pair (y WITH OPTIONS NOT NULL);");

        Assert.AreEqual(collation, project.Tables["public.t"].Columns.Single(static column => column.Name == "y").CollationName?.Trim('"'));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(live, project)));
    }

    private static bool IsEmpty(ChangeSet diff)
        => diff.Added.Count + diff.Removed.Count + diff.Modified.Count == 0;

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
