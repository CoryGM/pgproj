using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-375: <c>tab</c> and <c>"Tab"</c> are two objects in PostgreSQL, but the cycle, graph and explanation passes keyed their state without regard to case,
/// so one that used the other was reported as a dependency cycle, and the semantic graph merged the two into one node. They are told apart now, and a real
/// cycle among such names is still reported, each on its own.
/// </summary>
[TestClass]
public sealed class CaseDistinctNameCycleTests
{
    [TestMethod]
    [DataRow("""
        CREATE TABLE tab (x int);
        CREATE TABLE "Tab" (y tab);
        """, DisplayName = "a table whose column has the other table's row type")]
    [DataRow("""
        CREATE FUNCTION f() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE FUNCTION "F"() RETURNS int LANGUAGE sql AS $$ SELECT f() $$;
        """, DisplayName = "a function that calls the other")]
    [DataRow("""
        CREATE TABLE t (x int);
        CREATE VIEW "T" AS SELECT x FROM t;
        """, DisplayName = "a view that reads the table")]
    public void NamesThatDifferOnlyInCaseAreNotACycle(string sql)
    {
        var model = Build(sql);

        Assert.IsFalse(model.HasErrors, string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    public void TheSemanticGraphKeepsBothObjects()
    {
        var model = Build("""
            CREATE TABLE tab (x int);
            CREATE TABLE "Tab" (y tab);
            """);

        CollectionAssert.IsSubsetOf(new[] { "public.tab", "public.Tab" }, model.SemanticGraph.Nodes.Keys.ToArray());
        CollectionAssert.AreEqual(new[] { "public.tab" }, model.SemanticGraph.Edges["public.Tab"].ToArray());
        Assert.AreEqual(0, model.SemanticGraph.Edges["public.tab"].Count);
        var order = model.SemanticGraph.TopologicalOrder;
        Assert.IsTrue(order.IndexOf("public.tab") >= 0 && order.IndexOf("public.tab") < order.IndexOf("public.Tab"), string.Join(", ", order));
    }

    [TestMethod]
    public void TwoCyclesWhoseNamesDifferOnlyInCaseAreEachReported()
    {
        var model = Build("""
            CREATE FUNCTION a(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN b(n - 1) ELSE 0 END $$;
            CREATE FUNCTION b(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN a(n - 1) ELSE 1 END $$;
            CREATE FUNCTION "A"(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN "B"(n - 1) ELSE 0 END $$;
            CREATE FUNCTION "B"(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN "A"(n - 1) ELSE 1 END $$;
            """);

        foreach (var prefix in new[] { "Semantic dependency cycle detected:", "Dependency cycle detected in semantic graph:", "Dependency cycle explanation:" })
        {
            var messages = model.Diagnostics.Where(diagnostic => diagnostic.Message.StartsWith(prefix, StringComparison.Ordinal)).Select(static diagnostic => diagnostic.Message).ToArray();
            Assert.AreEqual(2, messages.Length, prefix + Environment.NewLine + string.Join(Environment.NewLine, messages));
            Assert.IsTrue(messages.Any(static message => message.Contains("public.a", StringComparison.Ordinal)), string.Join(Environment.NewLine, messages));
            Assert.IsTrue(messages.Any(static message => message.Contains("public.A", StringComparison.Ordinal)), string.Join(Environment.NewLine, messages));
        }
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
