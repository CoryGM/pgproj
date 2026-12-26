using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Dependencies.Tests;

/// <summary>
/// G-476: PostgreSQL names an identity's sequence when its table is created, stepping past each relation of the schema that has the name then. A table whose
/// identity's sequence is <c>t_a_seq1</c> because the project has a relation called <c>t_a_seq</c> is created after that relation, so the server picks the same
/// name; it was created first, the server named the sequence <c>t_a_seq</c>, and the project's own <c>t_a_seq</c> then failed as a duplicate.
/// </summary>
[TestClass]
public sealed class IdentitySequenceNameDependencyTests
{
    private static List<string> Order(string sql)
        => new DependencyAnalyzer().Analyze(new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], ["public"]))
            .TopologicalSort().Select(static node => node.NodeId).ToList();

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY); CREATE SEQUENCE public.t_a_seq;", "public.t_a_seq")]
    [DataRow("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY); CREATE TABLE public.t_a_seq (x int);", "public.t_a_seq")]
    [DataRow("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY); CREATE TABLE public.b (x int); CREATE VIEW public.t_a_seq AS SELECT x FROM public.b;", "public.t_a_seq")]
    [DataRow("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY); CREATE TABLE public.b (x int); CREATE INDEX t_a_seq ON public.b (x);", "public.t_a_seq")]
    [DataRow("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY); CREATE TABLE public.b (x int, CONSTRAINT t_a_seq PRIMARY KEY (x));", "public.b.t_a_seq")]
    public void TheRelationWithTheFirstNameComesBeforeTheTable(string sql, string relation)
    {
        var order = Order(sql);

        Assert.IsGreaterThanOrEqualTo(0, order.IndexOf(relation), string.Join(", ", order));
        Assert.IsLessThan(order.IndexOf("public.t"), order.IndexOf(relation), string.Join(", ", order));
    }

    [TestMethod]
    public void EveryNameSteppedPastComesFirst()
    {
        var order = Order("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY); CREATE SEQUENCE public.t_a_seq; CREATE SEQUENCE public.t_a_seq1;");

        Assert.IsLessThan(order.IndexOf("public.t"), order.IndexOf("public.t_a_seq"), string.Join(", ", order));
        Assert.IsLessThan(order.IndexOf("public.t"), order.IndexOf("public.t_a_seq1"), string.Join(", ", order));
    }

    [TestMethod]
    public void TheTablesOwnIndexWithTheNameAddsNoCycle()
    {
        var order = Order("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY); CREATE INDEX t_a_seq ON public.t (a);");

        Assert.IsLessThan(order.IndexOf("public.t_a_seq"), order.IndexOf("public.t"), "the index needs its table: PostgreSQL refuses this project in any order");
    }
}
