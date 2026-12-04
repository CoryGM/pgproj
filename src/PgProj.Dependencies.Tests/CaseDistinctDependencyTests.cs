using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-394: <c>mood</c> and <c>"Mood"</c> (and <c>t</c> and <c>"T"</c>) are two objects in PostgreSQL. What an object depends on is the object of the exact
/// name it writes, not one whose name differs only in case.
/// </summary>
[TestClass]
public sealed class CaseDistinctDependencyTests
{
    private const string Types = "CREATE TYPE mood AS ENUM ('a'); CREATE TYPE \"Mood\" AS ENUM ('a'); ";

    [TestMethod]
    public void AColumnOfOneTypeWhoseDefaultNamesTheOtherIsCreatedAfterBoth()
    {
        var graph = Analyze(Types + "CREATE TABLE t (m mood DEFAULT 'a'::\"Mood\"::text::mood);");

        var dependencies = graph.GetDependencies("public.t").Select(static node => node.NodeId).ToList();

        CollectionAssert.Contains(dependencies, "public.mood");
        CollectionAssert.Contains(dependencies, "public.Mood");
    }

    [TestMethod]
    public void ASequenceOwnedByOneTableIsNotTakenForTheOwnerOfTheTableThatDiffersOnlyInCase()
    {
        var graph = Analyze("CREATE TABLE t (id int); CREATE TABLE \"T\" (id int); CREATE SEQUENCE s OWNED BY public.\"T\".id;");

        var lower = graph.GetDependencies("public.t").Select(static node => node.NodeId).ToList();
        var upper = graph.GetDependencies("public.T").Select(static node => node.NodeId).ToList();

        CollectionAssert.DoesNotContain(lower, "public.s");
        CollectionAssert.Contains(upper, "public.s");
    }

    [TestMethod]
    public void AGrantOnOneTableDependsOnlyOnThatTable()
    {
        var model = Build("CREATE TABLE t (id int); CREATE TABLE \"T\" (id int); GRANT SELECT ON \"T\" TO r;");
        var graph = new DependencyAnalyzer().Analyze(model);

        var dependencies = graph.GetDependencies(model.Grants.Values.Single().Key).Select(static node => node.NodeId).ToList();

        CollectionAssert.AreEqual(new[] { "public.T" }, dependencies);
    }

    private static DependencyGraph Analyze(string sql) => new DependencyAnalyzer().Analyze(Build(sql));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
