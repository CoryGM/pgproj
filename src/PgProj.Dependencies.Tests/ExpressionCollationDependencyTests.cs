using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-353: a project collation named inside an expression is resolved when the object is created, so the object depends on it, wherever the expression is and
/// however deep the <c>COLLATE</c> sits in it. A collation the project does not declare adds nothing.
/// </summary>
[TestClass]
public sealed class ExpressionCollationDependencyTests
{
    private const string Head = "CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); CREATE TABLE app.t (id int, n text); ";

    [TestMethod]
    [DataRow("CREATE INDEX t_idx ON app.t ((n COLLATE app.ci));", "app.t_idx")]
    [DataRow("CREATE INDEX t_idx ON app.t ((lower(n COLLATE app.ci)));", "app.t_idx")]
    [DataRow("CREATE INDEX t_idx ON app.t ((lower(n) COLLATE app.ci), id);", "app.t_idx")]
    [DataRow("CREATE INDEX t_idx ON app.t (id) WHERE n COLLATE app.ci <> '';", "app.t_idx")]
    [DataRow("CREATE TABLE app.c (n text, CONSTRAINT c_k CHECK (n COLLATE app.ci <> ''));", "app.c.c_k")]
    [DataRow("CREATE TABLE app.d (n text DEFAULT ('a' COLLATE app.ci));", "app.d")]
    [DataRow("CREATE TABLE app.p (n text) PARTITION BY LIST (n COLLATE app.ci);", "app.p")]
    [DataRow("CREATE TABLE app.g (n text, m text GENERATED ALWAYS AS (lower(n COLLATE app.ci)) STORED);", "app.g")]
    [DataRow("CREATE VIEW app.v AS SELECT n COLLATE app.ci AS m FROM app.t;", "app.v")]
    [DataRow("CREATE VIEW app.v AS SELECT id FROM app.t WHERE EXISTS (SELECT 1 FROM app.t s WHERE s.n COLLATE app.ci = 'x');", "app.v")]
    [DataRow("CREATE DOMAIN app.dm AS text CHECK (VALUE COLLATE app.ci <> '');", "app.dm")]
    [DataRow("CREATE POLICY p ON app.t USING (n COLLATE app.ci <> '');", "policy:app.t.p")]
    [DataRow("CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$; CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.n COLLATE app.ci <> '') EXECUTE FUNCTION app.f();", "trigger:app.t.tr")]
    [DataRow("CREATE STATISTICS app.st ON (lower(n COLLATE app.ci)), id FROM app.t;", "statistics:app.st")]
    [DataRow("CREATE RULE r AS ON UPDATE TO app.t DO ALSO SELECT n COLLATE app.ci FROM app.t;", "rule:app.t.r")]
    [DataRow("CREATE FUNCTION app.g(x text) RETURNS boolean LANGUAGE sql BEGIN ATOMIC SELECT x COLLATE app.ci = 'a'; END;", "app.g(text)")]
    [DataRow("CREATE PUBLICATION pub FOR TABLE app.t WHERE (n COLLATE app.ci <> '');", "publication:pub")]
    public void AnObjectDependsOnACollationItsExpressionNames(string sql, string nodeId)
    {
        var graph = Analyze(Head + sql);

        Assert.IsTrue(graph.Nodes.ContainsKey(nodeId), string.Join(", ", graph.Nodes.Keys));
        Assert.IsTrue(graph.GetDependencies(nodeId).Any(static node => node.NodeId == "collation:app.ci"), string.Join(", ", graph.GetDependencies(nodeId).Select(static node => node.NodeId)));
    }

    [TestMethod]
    public void ABuiltInCollationInAnExpressionAddsNoEdge()
    {
        var graph = Analyze(Head + "CREATE INDEX t_idx ON app.t ((lower(n COLLATE \"C\")));");

        Assert.IsFalse(graph.GetDependencies("app.t_idx").Any(static node => node.NodeId.StartsWith("collation:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void TheIndexIsCreatedAfterTheCollationDeclaredAfterIt()
    {
        var graph = Analyze("CREATE SCHEMA app; CREATE TABLE app.t (id int, n text); CREATE INDEX t_idx ON app.t ((lower(n COLLATE app.ci))); "
            + "CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);");

        var order = graph.TopologicalSort().Select(static node => node.NodeId).ToList();
        Assert.IsLessThan(order.IndexOf("app.t_idx"), order.IndexOf("collation:app.ci"), string.Join(", ", order));
    }

    [TestMethod]
    public void AnUnqualifiedNameIsFoundAlongTheSearchPath()
    {
        // The default search path is public; a live database prints a collation in public unqualified however the project wrote it.
        var graph = Analyze("CREATE SCHEMA app; CREATE COLLATION public.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); "
            + "CREATE TABLE app.t (id int, n text); CREATE INDEX t_idx ON app.t ((lower(n COLLATE ci))); CREATE VIEW app.v AS SELECT n COLLATE ci AS m FROM app.t;");

        Assert.IsTrue(graph.GetDependencies("app.t_idx").Any(static node => node.NodeId == "collation:public.ci"), string.Join(", ", graph.GetDependencies("app.t_idx").Select(static node => node.NodeId)));
        Assert.IsTrue(graph.GetDependencies("app.v").Any(static node => node.NodeId == "collation:public.ci"));
    }

    [TestMethod]
    public void TheFirstSchemaOnThePathThatHasTheCollationIsTheOneUsed()
    {
        var model = new SemanticPipeline().Execute(
            [new PgQueryParser().Parse("CREATE SCHEMA app; CREATE SCHEMA lib; "
                + "CREATE COLLATION lib.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); "
                + "CREATE COLLATION public.ci (provider = icu, locale = 'und', deterministic = true); "
                + "CREATE TABLE app.t (id int, n text); CREATE INDEX t_idx ON app.t ((lower(n COLLATE ci)));")],
            searchPath: ["lib", "public"]);
        var dependencies = new DependencyAnalyzer().Analyze(model).GetDependencies("app.t_idx").Select(static node => node.NodeId).ToList();

        CollectionAssert.Contains(dependencies, "collation:lib.ci");
        CollectionAssert.DoesNotContain(dependencies, "collation:public.ci");
    }

    private static DependencyGraph Analyze(string sql)
        => new DependencyAnalyzer().Analyze(new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]));
}
