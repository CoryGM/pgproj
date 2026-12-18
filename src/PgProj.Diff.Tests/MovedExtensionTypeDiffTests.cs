using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-218: a column whose type belongs to an extension the project moves to another schema is the same column; only its spelling changes. It was reported
/// as a retype, which <c>publish --execute</c> refuses without <c>--allow-destructive</c>.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MovedExtensionTypeDiffTests
{
    private const string Live = "CREATE EXTENSION citext SCHEMA public; CREATE TABLE public.t (a citext, b citext[], c public.citext);";

    [TestMethod]
    public void AColumnOfAMovedExtensionsTypeIsNoChange()
    {
        var changes = new DiffEngine().Diff(Build(Live), Build("CREATE SCHEMA other; CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a other.citext, b other.citext[], c other.citext);"));

        Assert.IsFalse(changes.Modified.Any(static change => change.NodeId.StartsWith("public.t", StringComparison.Ordinal)), Describe(changes));
        Assert.AreEqual("extension:citext", changes.Modified.Single().NodeId);
    }

    [TestMethod]
    [DataRow("CREATE EXTENSION citext SCHEMA public; CREATE TABLE public.t (a other.citext, b citext[], c public.citext);")]
    [DataRow("CREATE SCHEMA other; CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a text, b other.citext[], c other.citext);")]
    public void AnythingElseIsStillAChange(string project)
    {
        // The extension stays where it is, or the column really is retyped.
        var changes = new DiffEngine().Diff(Build(Live), Build(project));

        Assert.IsTrue(changes.Modified.Any(static change => change.NodeId == "public.t.a"), Describe(changes));
    }

    [TestMethod]
    public void AProjectTypeOfTheSameNameIsNotTakenForTheExtensions()
    {
        var changes = new DiffEngine().Diff(
            Build(Live),
            Build("CREATE SCHEMA other; CREATE TYPE other.citext AS (x int); CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a other.citext, b other.citext[], c other.citext);"));

        Assert.IsTrue(changes.Modified.Any(static change => change.NodeId == "public.t.a"), Describe(changes));
    }

    [TestMethod]
    [DataRow("CREATE SCHEMA other; CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a other.citext[], b other.citext[], c other.citext);")]
    [DataRow("CREATE SCHEMA other; CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a other.citext(5), b other.citext[], c other.citext);")]
    [DataRow("CREATE SCHEMA other; CREATE EXTENSION citext SCHEMA other; CREATE TYPE public.mood AS ENUM ('x'); CREATE TABLE public.t (a other.mood, b other.citext[], c other.citext);")]
    [DataRow("CREATE SCHEMA other; CREATE SCHEMA third; CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a third.citext, b other.citext[], c other.citext);")]
    public void AColumnThatIsNotJustRespelledIsStillAChange(string project)
    {
        // G-421: another number of array dimensions, other type modifiers, another type in the new schema, or another schema than the extension's.
        var changes = new DiffEngine().Diff(Build(Live), Build(project));

        Assert.IsTrue(changes.Modified.Any(static change => change.NodeId == "public.t.a"), Describe(changes));
    }

    [TestMethod]
    public void AnExtensionWhoseSchemaTheProjectDoesNotStateDoesNotMove()
    {
        // G-421: so a column written in another schema than the database's is a change.
        var changes = new DiffEngine().Diff(
            Build("CREATE SCHEMA other; CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a other.citext);"),
            Build("CREATE EXTENSION citext; CREATE TABLE public.t (a public.citext);"));

        Assert.IsTrue(changes.Modified.Any(static change => change.NodeId == "public.t.a"), Describe(changes));
    }

    [TestMethod]
    public void EachColumnFollowsItsOwnExtension()
    {
        // G-421: two extensions moved to two schemas.
        var changes = new DiffEngine().Diff(
            Build("CREATE EXTENSION citext SCHEMA public; CREATE EXTENSION hstore SCHEMA public; CREATE TABLE public.t (a citext, b hstore, c integer);"),
            Build("CREATE SCHEMA one; CREATE SCHEMA two; CREATE EXTENSION citext SCHEMA one; CREATE EXTENSION hstore SCHEMA two; CREATE TABLE public.t (a one.citext, b two.hstore, c integer);"));

        Assert.IsFalse(changes.Modified.Any(static change => change.NodeId.StartsWith("public.t", StringComparison.Ordinal)), Describe(changes));
    }

    [TestMethod]
    public void ATableOnlyTheDatabaseHasIsStillRemoved()
    {
        var changes = new DiffEngine().Diff(
            Build(Live + " CREATE TABLE public.u (a citext);"),
            Build("CREATE SCHEMA other; CREATE EXTENSION citext SCHEMA other; CREATE TABLE public.t (a other.citext, b other.citext[], c other.citext);"));

        Assert.IsTrue(changes.Removed.Any(static change => change.NodeId == "public.u"), Describe(changes));
        Assert.IsFalse(changes.Modified.Any(static change => change.NodeId.StartsWith("public.t", StringComparison.Ordinal)), Describe(changes));
    }

    [TestMethod]
    [DataRow("\"Other\"")]
    [DataRow("\"my.schema\"")]
    [DataRow("\"we\"\"ird\"")]
    public void ASchemaWrittenInQuotesIsTheExtensionsSchema(string schema)
    {
        // G-421: the type's schema is unquoted, and split from its name at the last dot outside the quotes.
        var changes = new DiffEngine().Diff(
            Build(Live),
            Build($"CREATE SCHEMA {schema}; CREATE EXTENSION citext SCHEMA {schema}; CREATE TABLE public.t (a {schema}.citext, b {schema}.citext[], c {schema}.citext);"));

        Assert.IsFalse(changes.Modified.Any(static change => change.NodeId.StartsWith("public.t", StringComparison.Ordinal)), Describe(changes));
    }

    private static string Describe(ChangeSet changes)
        => string.Join("; ", changes.Modified.Select(static change => change.NodeId + " [" + string.Join(", ", change.Details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")) + "]"));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
