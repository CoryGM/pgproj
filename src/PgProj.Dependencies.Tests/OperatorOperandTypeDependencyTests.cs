using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-407: an operator is a dependency of what uses it only when the use can be that operator: matched by the operands' types where they are known, by its
/// name where they are not. And an operator's own functions (<c>PROCEDURE</c>, <c>RESTRICT</c>, <c>JOIN</c>) never depend on it, whatever their bodies use:
/// the operator needs them first. Before, a SQL function an operator ran, comparing values of another type with the operator's symbol, made a cycle, and
/// <c>publish</c> and <c>diff</c> failed.
/// </summary>
[TestClass]
public sealed class OperatorOperandTypeDependencyTests
{
    // The G-407 report, from PostgreSQL's own regression tests.
    private const string Report = """
        CREATE DOMAIN int8alias1 AS int8;
        CREATE FUNCTION f(int8alias1, int8alias1) RETURNS bool LANGUAGE sql IMMUTABLE AS 'select $1::int8 < $2::int8';
        CREATE OPERATOR public.< (PROCEDURE = f, LEFTARG = int8alias1, RIGHTARG = int8alias1);
        """;

    private const string Overloads = "CREATE SCHEMA app; "
        + "CREATE FUNCTION app.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b'; "
        + "CREATE FUNCTION app.same_text(a text, b text) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b'; "
        + "CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.same); "
        + "CREATE OPERATOR app.=== (LEFTARG = text, RIGHTARG = text, FUNCTION = app.same_text); ";

    private static readonly string IntEquals = OperatorNames.CreateKey("app", "===", "int", "int");
    private static readonly string TextEquals = OperatorNames.CreateKey("app", "===", "text", "text");

    [TestMethod]
    public void TheReportedFunctionAndOperatorAreOrderedWithoutACycle()
    {
        var graph = Analyze(Report);

        var function = graph.Nodes.Keys.Single(static key => key.StartsWith("public.f(", StringComparison.Ordinal));
        var less = OperatorNames.CreateKey("public", "<", "int8alias1", "int8alias1");
        CollectionAssert.Contains(Dependencies(graph, less), function);
        CollectionAssert.DoesNotContain(Dependencies(graph, function), less);
        Assert.IsEmpty(graph.DetectCycles());
    }

    [TestMethod]
    public void AnOperatorsOwnFunctionsNeverDependOnItEvenWhenTheirBodiesUseItsName()
    {
        // abs(...) has no known type, so the bodies' === is matched by its name, and is the operator itself: before, a cycle.
        var graph = Analyze("CREATE FUNCTION public.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT abs(a) === abs(b)'; "
            + "CREATE FUNCTION public.sel(internal, oid, internal, integer) RETURNS float8 LANGUAGE sql STABLE AS 'SELECT CASE WHEN abs(1) === abs(1) THEN 0.5 END'; "
            + "CREATE FUNCTION public.joinsel(internal, oid, internal, smallint, internal) RETURNS float8 LANGUAGE sql STABLE AS 'SELECT CASE WHEN abs(1) === abs(1) THEN 0.5 END'; "
            + "CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.same, RESTRICT = public.sel, JOIN = public.joinsel); "
            + "CREATE FUNCTION public.user_of(a int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT abs(a) === 1';");
        var equals = OperatorNames.CreateKey("public", "===", "int", "int");

        foreach (var name in new[] { "public.same(", "public.sel(", "public.joinsel(" })
        {
            var function = graph.Nodes.Keys.Single(key => key.StartsWith(name, StringComparison.Ordinal));
            CollectionAssert.Contains(Dependencies(graph, equals), function);
            CollectionAssert.DoesNotContain(Dependencies(graph, function), equals, function);
        }

        // A function that is not the operator's own still depends on it.
        var user = graph.Nodes.Keys.Single(static key => key.StartsWith("public.user_of(", StringComparison.Ordinal));
        CollectionAssert.Contains(Dependencies(graph, user), equals);
    }

    [TestMethod]
    public void AClauseDependsOnlyOnTheOperatorItsOperandsTypesReach()
    {
        var graph = Analyze(Overloads + "CREATE TABLE app.t (n int, s text); "
            + "ALTER TABLE app.t ADD CONSTRAINT t_n CHECK (n OPERATOR(app.===) 1); "
            + "CREATE POLICY p ON app.t USING (s OPERATOR(app.===) 'a'); "
            + "CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.n OPERATOR(app.===) OLD.n) EXECUTE FUNCTION app.tf(); "
            + "CREATE FUNCTION app.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$;");

        AssertOperators(graph, "app.t.t_n", IntEquals);
        AssertOperators(graph, "policy:app.t.p", TextEquals);
        AssertOperators(graph, "trigger:app.t.tr", IntEquals);
    }

    [TestMethod]
    public void AClauseWhoseOperandTypesAreNotKnownDependsOnEveryOperatorOfTheName()
    {
        var graph = Analyze(Overloads + "CREATE TABLE app.t (n int, CONSTRAINT t_n CHECK (abs(n) OPERATOR(app.===) abs(n)));");

        AssertOperators(graph, "app.t.t_n", IntEquals, TextEquals);
    }

    private static void AssertOperators(DependencyGraph graph, string nodeId, params string[] expected)
    {
        var operators = Dependencies(graph, nodeId).Where(static id => id.StartsWith("app.===(", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(expected.Order(StringComparer.Ordinal).ToArray(), operators, $"{nodeId}: {string.Join(", ", Dependencies(graph, nodeId))}");
    }

    private static List<string> Dependencies(DependencyGraph graph, string nodeId) => graph.GetDependencies(nodeId).Select(static node => node.NodeId).ToList();

    private static DependencyGraph Analyze(string sql) => new DependencyAnalyzer().Analyze(new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]));
}
