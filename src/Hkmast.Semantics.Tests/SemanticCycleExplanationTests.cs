// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: the text of <c>SemanticCycleExplanationPass</c>'s diagnostic: the cycle by kind and name, then one line for each edge saying what makes it, from
/// the object's resolved or written references, or else the graph edge alone.
/// </summary>
[TestClass]
public sealed class SemanticCycleExplanationTests
{
    private const string File = "/project/sql/cycle.sql";
    private const string Prefix = "Dependency cycle explanation: ";

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }]);

    private static SemanticDiagnostic[] Explanations(DatabaseModel model)
        => model.Diagnostics.Where(static diagnostic => diagnostic.Message.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();

    private static string Text(params string[] lines) => string.Join(Environment.NewLine, lines);

    [TestMethod]
    public void AFunctionCycleIsExplainedEdgeByEdge()
    {
        var model = Build("""
            CREATE FUNCTION public.a(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN public.b(n - 1) ELSE 0 END $$;
            CREATE FUNCTION public.b(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN public.a(n - 1) ELSE 1 END $$;
            """);

        var explanation = Explanations(model).Single();
        Assert.AreEqual(
            Text(
                "Dependency cycle explanation: Function public.a -> Function public.b -> Function public.a.",
                "Cycle edges:",
                "- Function public.a resolves function dependency on Function public.b.",
                "- Function public.b resolves function dependency on Function public.a."),
            explanation.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, explanation.Severity);
        Assert.AreEqual(nameof(SemanticCycleExplanationPass), explanation.Source);
        Assert.AreEqual(1, explanation.Location?.Line);
    }

    [TestMethod]
    public void ATableAndAViewAreExplainedByTheRowTypeAndTheTableRead()
    {
        var model = Build("""
            CREATE TABLE public.t (id int, x public.v);
            CREATE VIEW public.v AS SELECT id FROM public.t;
            """);

        Assert.AreEqual(
            Text(
                "Dependency cycle explanation: Table public.t -> View public.v -> Table public.t.",
                "Cycle edges:",
                "- Table public.t references type View public.v.",
                "- View public.v resolves table dependency on Table public.t."),
            Explanations(model).Single().Message);
    }

    [TestMethod]
    public void ATableAndACompositeTypeAreExplainedByTheResolvedTypeAndTheFieldsType()
    {
        var model = Build("""
            CREATE TYPE public.ct AS (a public.t3);
            CREATE TABLE public.t3 (id int, x public.ct);
            """);

        var explanation = Explanations(model).Single();
        Assert.AreEqual(
            Text(
                "Dependency cycle explanation: Table public.t3 -> Type public.ct -> Table public.t3.",
                "Cycle edges:",
                "- Table public.t3 resolves type dependency on Type public.ct.",
                "- Type public.ct references type Table public.t3."),
            explanation.Message);
        Assert.AreEqual(2, explanation.Location?.Line);
    }

    [TestMethod]
    public void ADependencyThatLeadsNowhereIsLeftOutOfThePath()
    {
        // The table's composite column is followed first; the cycle found from the table is the view alone.
        var model = Build("""
            CREATE TYPE public.ct2 AS (n int);
            CREATE TABLE public.t5 (id int, a public.ct2, w public.v3);
            CREATE VIEW public.v3 AS SELECT id FROM public.t5;
            """);

        Assert.AreEqual(
            Text(
                "Dependency cycle explanation: Table public.t5 -> View public.v3 -> Table public.t5.",
                "Cycle edges:",
                "- Table public.t5 references type View public.v3.",
                "- View public.v3 resolves table dependency on Table public.t5."),
            Explanations(model).Single().Message);
    }

    [TestMethod]
    public void ACycleReachedThroughAnObjectOutsideItIsExplained()
    {
        var model = Build("""
            CREATE TABLE public.a0 (id int, x public.v);
            CREATE TABLE public.t (id int, x public.v);
            CREATE VIEW public.v AS SELECT id FROM public.t;
            """);

        var explanation = Explanations(model).Single();
        StringAssert.StartsWith(explanation.Message, "Dependency cycle explanation: View public.v -> Table public.t -> View public.v.", StringComparison.Ordinal);
        Assert.AreEqual(3, explanation.Location?.Line);
    }

    [TestMethod]
    public void TwoCyclesThroughOneFunctionAreTwoExplanations()
    {
        var model = Build("""
            CREATE FUNCTION public.f(n int) RETURNS int LANGUAGE sql AS $$ SELECT public.g(n) + public.h(n) $$;
            CREATE FUNCTION public.g(n int) RETURNS int LANGUAGE sql AS $$ SELECT public.f(n) $$;
            CREATE FUNCTION public.h(n int) RETURNS int LANGUAGE sql AS $$ SELECT public.f(n) $$;
            """);

        var explanations = Explanations(model);
        Assert.HasCount(2, explanations, string.Join(Environment.NewLine, explanations.Select(static diagnostic => diagnostic.Message)));
        Assert.IsTrue(explanations.All(static diagnostic => diagnostic.Message.StartsWith("Dependency cycle explanation: Function public.f -> ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void AnEdgeFromAWrittenTableOrNoListIsExplainedSoAndANameWithoutSchemaStandsAlone()
    {
        // A publication names its table only as written, and has no schema. Nothing makes a table depend on a publication, so that edge is the graph's alone.
        var model = Build("""
            CREATE TABLE public.t (id int PRIMARY KEY);
            CREATE PUBLICATION pub FOR TABLE public.t;
            """);
        var table = model.Tables["public.t"];
        var publication = model.Publications["publication:pub"];

        var explanation = Explain(model, (table, [publication.Key]), (publication, [table.Key]));

        Assert.AreEqual(
            Text(
                "Dependency cycle explanation: Table public.t -> Publication pub -> Table public.t.",
                "Cycle edges:",
                "- Table public.t depends on Publication pub through a semantic graph edge from Table to Publication.",
                "- Publication pub references table Table public.t."),
            explanation.Message);
        Assert.AreEqual(1, explanation.Location?.Line);
    }

    [TestMethod]
    public void AnEdgeFromAWrittenFunctionIsExplainedSo()
    {
        var model = Build("""
            CREATE FUNCTION public.a(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN public.b(n - 1) ELSE 0 END $$;
            CREATE FUNCTION public.b(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN public.a(n - 1) ELSE 1 END $$;
            """);
        var a = model.Functions["public.a(int4)"] with { ResolvedFunctions = [], ReferencedFunctions = ["public.b(int4)"] };
        var b = model.Functions["public.b(int4)"];

        var explanation = Explain(model, (a, [b.Key]), (b, [a.Key]));

        StringAssert.Contains(explanation.Message, "- Function public.a references function Function public.b.", StringComparison.Ordinal);
    }

    [TestMethod]
    public void ANodeMetAgainWhileLookingForThePathIsNotFollowedTwice()
    {
        // b -> c -> b and a -> b -> a: looking for a's path, c leads back to b, which is already on it.
        var model = Build("""
            CREATE TABLE public.a (id int);
            CREATE TABLE public.b (id int);
            CREATE TABLE public.c (id int);
            """);
        var a = model.Tables["public.a"];
        var b = model.Tables["public.b"];
        var c = model.Tables["public.c"];

        var explanations = ExplainAll(model, (a, [b.Key]), (b, [c.Key, a.Key]), (c, [b.Key]));

        CollectionAssert.AreEqual(
            new[] { "Table public.b -> Table public.c -> Table public.b.", "Table public.a -> Table public.b -> Table public.a." },
            explanations.Select(static diagnostic => diagnostic.Message.Split(Environment.NewLine)[0][Prefix.Length..]).ToArray());
    }

    [TestMethod]
    public void TwoCyclesThatShareAPartAreEachExplained()
    {
        // d -> b -> d, then c -> d -> b -> c: the second shares the first's two nodes.
        var model = Build("""
            CREATE TABLE public.a (id int);
            CREATE TABLE public.b (id int);
            CREATE TABLE public.c (id int);
            CREATE TABLE public.d (id int);
            """);
        var a = model.Tables["public.a"];
        var b = model.Tables["public.b"];
        var c = model.Tables["public.c"];
        var d = model.Tables["public.d"];

        var explanations = ExplainAll(model, (a, [c.Key]), (b, [d.Key, c.Key]), (c, [d.Key]), (d, [b.Key]));

        CollectionAssert.AreEqual(
            new[] { "Table public.d -> Table public.b -> Table public.d.", "Table public.c -> Table public.d -> Table public.b -> Table public.c." },
            explanations.Select(static diagnostic => diagnostic.Message.Split(Environment.NewLine)[0][Prefix.Length..]).ToArray());
    }

    private static SemanticDiagnostic Explain(DatabaseModel model, params (ISemanticNode Node, string[] Edges)[] graph) => ExplainAll(model, graph).Single();

    /// <summary>Explains the cycles of a semantic graph written by hand, of the model's own objects, in the order given.</summary>
    private static SemanticDiagnostic[] ExplainAll(DatabaseModel model, params (ISemanticNode Node, string[] Edges)[] graph)
    {
        model.SemanticGraph = new SemanticGraph();
        foreach (var (node, edges) in graph)
        {
            model.SemanticGraph.Nodes[node.Key] = new SemanticNode { Key = node.Key, Kind = node.Kind, Source = node };
            model.SemanticGraph.Edges[node.Key] = [.. edges];
        }

        model.Diagnostics = new List<SemanticDiagnostic>();
        new SemanticCycleExplanationPass().Execute(model);
        return Explanations(model);
    }
}
