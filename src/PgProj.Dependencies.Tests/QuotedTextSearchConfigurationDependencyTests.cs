using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-410: a text search configuration named in a string literal is read as PostgreSQL reads a <c>regconfig</c>, a possibly qualified identifier (an unquoted part folds to lower
/// case, a quoted part keeps its case), and matched exactly; a name without a schema is found along the search path.
/// </summary>
[TestClass]
public sealed class QuotedTextSearchConfigurationDependencyTests
{
    private const string Upper = "tsconfiguration:public.Cfg";
    private const string Lower = "tsconfiguration:public.cfg";

    private const string Setup =
        "CREATE TABLE public.t (body text); ";

    private const string Configurations =
        "CREATE TEXT SEARCH CONFIGURATION public.\"Cfg\" (COPY = pg_catalog.simple); "
        + "CREATE TEXT SEARCH CONFIGURATION public.cfg (COPY = pg_catalog.simple); ";

    [TestMethod]
    [DataRow("to_tsvector('public.\"Cfg\"', 'a')")]
    [DataRow("to_tsvector('public.\"Cfg\"'::regconfig, 'a')")]
    [DataRow("to_tsvector('\"public\".\"Cfg\"', 'a')")]
    public void AColumnDefaultNamingAQuotedConfigurationDependsOnIt(string expression)
    {
        var graph = Analyze(Configurations + "CREATE TABLE public.u (body text, doc tsvector DEFAULT " + expression + ");");

        var dependencies = DependenciesOf(graph, "public.u");
        CollectionAssert.Contains(dependencies, Upper);
        CollectionAssert.DoesNotContain(dependencies, Lower);
    }

    [TestMethod]
    [DataRow("to_tsvector('public.Cfg', 'a')")]
    [DataRow("to_tsvector('public.cfg'::regconfig, 'a')")]
    [DataRow("to_tsvector('PUBLIC.CFG', 'a')")]
    public void AnUnquotedMixedCaseNameFoldsToLowerCase(string expression)
    {
        var graph = Analyze(Configurations + "CREATE TABLE public.u (body text, doc tsvector DEFAULT " + expression + ");");

        var dependencies = DependenciesOf(graph, "public.u");
        CollectionAssert.Contains(dependencies, Lower);
        CollectionAssert.DoesNotContain(dependencies, Upper);
    }

    [TestMethod]
    public void AnUnquotedNameDoesNotMatchTheConfigurationThatDiffersOnlyInCase()
    {
        var graph = Analyze("CREATE TEXT SEARCH CONFIGURATION public.\"Cfg\" (COPY = pg_catalog.simple); CREATE TABLE public.u (doc tsvector DEFAULT to_tsvector('public.Cfg', 'a'));");

        CollectionAssert.DoesNotContain(DependenciesOf(graph, "public.u"), Upper);
    }

    [TestMethod]
    public void AnUnqualifiedNameIsFoundOnTheSearchPath()
    {
        var graph = Analyze(Configurations + "CREATE TABLE public.u (a tsvector DEFAULT to_tsvector('cfg', 'a'), b tsvector DEFAULT to_tsvector('\"Cfg\"'::regconfig, 'a'));");

        var dependencies = DependenciesOf(graph, "public.u");
        CollectionAssert.Contains(dependencies, Lower);
        CollectionAssert.Contains(dependencies, Upper);
    }

    [TestMethod]
    public void AnUnqualifiedNameIsFoundAlongTheSearchPathOfAnotherSchema()
    {
        var graph = Analyze(
            "CREATE SCHEMA app; "
            + "CREATE TEXT SEARCH CONFIGURATION app.\"Cfg\" (COPY = pg_catalog.simple); "
            + "CREATE TABLE public.u (doc tsvector DEFAULT to_tsvector('\"Cfg\"', 'a'));",
            ["app", "public"]);

        CollectionAssert.Contains(DependenciesOf(graph, "public.u"), "tsconfiguration:app.Cfg");
    }

    [TestMethod]
    public void AnIndexExpressionNamingAQuotedConfigurationDependsOnIt()
    {
        var graph = Analyze(Setup + Configurations + "CREATE INDEX t_fts ON public.t USING gin (to_tsvector('public.\"Cfg\"'::regconfig, body));");

        var dependencies = DependenciesOf(graph, "public.t_fts");
        CollectionAssert.Contains(dependencies, Upper);
        CollectionAssert.DoesNotContain(dependencies, Lower);
    }

    [TestMethod]
    public void AGeneratedColumnNamingAQuotedConfigurationDependsOnIt()
    {
        var graph = Analyze(Configurations + "CREATE TABLE public.u (body text, doc tsvector GENERATED ALWAYS AS (to_tsvector('public.\"Cfg\"', body)) STORED);");

        CollectionAssert.Contains(DependenciesOf(graph, "public.u"), Upper);
    }

    [TestMethod]
    public void AViewNamingAQuotedConfigurationDependsOnIt()
    {
        var graph = Analyze(Setup + Configurations + "CREATE VIEW public.v AS SELECT to_tsvector('public.\"Cfg\"', body) AS d FROM public.t;");

        var dependencies = DependenciesOf(graph, "public.v");
        CollectionAssert.Contains(dependencies, Upper);
        CollectionAssert.DoesNotContain(dependencies, Lower);
    }

    [TestMethod]
    public void TheConfigurationIsCreatedBeforeItsUserWhateverTheFileOrder()
    {
        var graph = Analyze(
            "CREATE TABLE public.u (doc tsvector DEFAULT to_tsvector('public.\"Cfg\"', 'a')); "
            + "CREATE TEXT SEARCH CONFIGURATION public.\"Cfg\" (COPY = pg_catalog.simple);");

        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        var configuration = order.IndexOf(Upper);
        Assert.IsTrue(configuration >= 0 && configuration < order.IndexOf("public.u"), string.Join(", ", order));
    }

    [TestMethod]
    public void ABuiltInConfigurationNamedInAQuotedLiteralAddsNoEdge()
    {
        var graph = Analyze(Configurations + "CREATE TABLE public.u (doc tsvector DEFAULT to_tsvector('pg_catalog.\"english\"', 'a'));");

        var dependencies = DependenciesOf(graph, "public.u");
        CollectionAssert.DoesNotContain(dependencies, Upper);
        CollectionAssert.DoesNotContain(dependencies, Lower);
    }

    private static string[] DependenciesOf(DependencyGraph graph, string nodeId)
        => graph.GetDependencies(nodeId).Select(static node => node.NodeId).ToArray();

    private static DependencyGraph Analyze(string sql, IReadOnlyList<string>? searchPath = null)
        => new DependencyAnalyzer().Analyze(new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath));
}
