using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-411: a sequence <c>OWNED BY</c> a table written without its schema is tied to the table the search path finds, the same as one written with it, and the names compare exactly.
/// </summary>
[TestClass]
public sealed class UnqualifiedOwnedSequenceDependencyTests
{
    [TestMethod]
    [DataRow("CREATE TABLE t (id int); CREATE SEQUENCE s; ALTER SEQUENCE s OWNED BY t.id;", "public.t", "public.s")]
    [DataRow("CREATE TABLE \"T\" (id int); CREATE SEQUENCE s; ALTER SEQUENCE s OWNED BY \"T\".id;", "public.T", "public.s")]
    [DataRow("CREATE TABLE \"T\" (id int); CREATE SEQUENCE s OWNED BY \"T\".id;", "public.T", "public.s")]
    [DataRow("CREATE TABLE \"T\" (id int); CREATE SEQUENCE s; ALTER SEQUENCE s OWNED BY public.\"T\".id;", "public.T", "public.s")]
    [DataRow("CREATE TABLE t (id int); CREATE SEQUENCE s; ALTER SEQUENCE s OWNED BY public.t.id;", "public.t", "public.s")]
    public void ATableDependsOnTheSequenceItOwnsAndItIsCreatedFirst(string sql, string table, string sequence)
    {
        var graph = Analyze(sql);

        CollectionAssert.Contains(graph.GetDependencies(table).Select(static node => node.NodeId).ToArray(), sequence);
        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        var first = order.IndexOf(sequence);
        Assert.IsTrue(first >= 0 && first < order.IndexOf(table), string.Join(", ", order));
    }

    [TestMethod]
    public void AnOwnerFoundOnTheSearchPathOfAnotherSchemaIsTied()
    {
        var graph = Analyze("CREATE SCHEMA app; CREATE TABLE app.\"T\" (id int); CREATE SEQUENCE app.s; ALTER SEQUENCE app.s OWNED BY \"T\".id;", ["app", "public"]);

        CollectionAssert.Contains(graph.GetDependencies("app.T").Select(static node => node.NodeId).ToArray(), "app.s");
    }

    [TestMethod]
    public void ATableOfAnotherCaseIsNotTheOwner()
    {
        var graph = Analyze("CREATE TABLE \"T\" (id int); CREATE TABLE t (id int); CREATE SEQUENCE s; ALTER SEQUENCE s OWNED BY t.id;");

        CollectionAssert.Contains(graph.GetDependencies("public.t").Select(static node => node.NodeId).ToArray(), "public.s");
        CollectionAssert.DoesNotContain(graph.GetDependencies("public.T").Select(static node => node.NodeId).ToArray(), "public.s");
    }

    private static DependencyGraph Analyze(string sql, IReadOnlyList<string>? searchPath = null)
        => new DependencyAnalyzer().Analyze(new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath));
}
