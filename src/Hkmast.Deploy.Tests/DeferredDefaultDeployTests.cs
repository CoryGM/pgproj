using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-484: a column default that calls a function which reads the default's own table. It was refused as a dependency cycle; PostgreSQL takes the table without the
/// default, then the function, then the default.
/// </summary>
[TestClass]
public sealed class DeferredDefaultDeployTests
{
    private const string Reader = "CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT count(*)::int FROM public.t; END;";
    private const string SetDefault = "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"a\" SET DEFAULT public.f();";

    [TestMethod]
    [DataRow(Reader, DisplayName = "BEGIN ATOMIC")]
    [DataRow("CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT count(*)::int FROM public.t';", DisplayName = "a quoted body")]
    [DataRow("CREATE VIEW public.v AS SELECT count(*)::int AS n FROM public.t; CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT n FROM public.v; END;", DisplayName = "through a view")]
    [DataRow("CREATE FUNCTION public.g() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT count(*)::int FROM public.t; END; CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT public.g(); END;", DisplayName = "through another function")]
    public void ANewTableIsCreatedThenTheFunctionThenTheDefaultIsSet(string reader)
    {
        var project = Build("CREATE TABLE public.t (a int DEFAULT public.f(), b int DEFAULT 7);" + reader);

        var script = Script(DatabaseModel.Empty, project);

        Assert.IsFalse(project.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error));
        InOrder(script, "CREATE TABLE \"public\".\"t\"", "FUNCTION \"public\".\"f\"", SetDefault);
        StringAssert.Contains(script, "DEFAULT 7");
        Assert.AreEqual(1, Count(script, "DEFAULT public.f()"));
    }

    [TestMethod]
    public void ADefaultWhoseFunctionDoesNotReadTheTableStaysInCreateTable()
    {
        var script = Script(DatabaseModel.Empty, Build("CREATE TABLE public.t (a int DEFAULT public.f()); CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1';"));

        InOrder(script, "FUNCTION \"public\".\"f\"", "CREATE TABLE \"public\".\"t\"");
        Assert.IsFalse(script.Contains("SET DEFAULT", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TheTablesOwnCycleIsStillRefusedWhenAGeneratedColumnCallsTheFunction()
    {
        var project = Build("CREATE TABLE public.t (a int DEFAULT public.f(), b int GENERATED ALWAYS AS (public.f()) STORED);" + Reader);

        Assert.IsTrue(project.Diagnostics.Any(static diagnostic => diagnostic.Source == "SemanticCyclePass"));
        Assert.ThrowsExactly<GraphCycleException>(() => new DependencyAnalyzer().Analyze(DatabaseModel.Empty, project));
    }

    [TestMethod]
    public void AnExistingColumnsNewDefaultIsSetAfterTheFunction()
    {
        var script = Script(Build("CREATE TABLE public.t (a int);"), Build("CREATE TABLE public.t (a int DEFAULT public.f());" + Reader));

        InOrder(script, "FUNCTION \"public\".\"f\"", SetDefault);
        Assert.AreEqual(1, Count(script, "SET DEFAULT"));
    }

    [TestMethod]
    public void AColumnAddedToAnExistingTableKeepsItsDefaultWithTheFunctionFirst()
    {
        // The default fills the rows the table has, which one set later would leave NULL.
        var script = Script(Build("CREATE TABLE public.t (x int);"), Build("CREATE TABLE public.t (x int, a int DEFAULT public.f());" + Reader));

        InOrder(script, "FUNCTION \"public\".\"f\"", "ADD COLUMN \"a\" int DEFAULT public.f()");
        Assert.AreEqual(0, Count(script, "SET DEFAULT"));
    }

    [TestMethod]
    public void AColumnTheFunctionReadsIsAddedFirstAndItsDefaultSetLast()
    {
        var script = Script(
            Build("CREATE TABLE public.t (x int);"),
            Build("CREATE TABLE public.t (x int, a int DEFAULT public.f()); CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT max(a) + 1 FROM public.t; END;"));

        InOrder(script, "ADD COLUMN \"a\" int;", "FUNCTION \"public\".\"f\"", SetDefault);
    }

    [TestMethod]
    public void NothingIsWrittenWhenNothingChanged()
    {
        const string sql = "CREATE TABLE public.t (a int DEFAULT public.f());" + Reader;

        Assert.AreEqual(string.Empty, Script(Build(sql), Build(sql)));
    }

    [TestMethod]
    public void BothDroppedTakesTheDefaultOffFirst()
    {
        var script = Script(Build("CREATE TABLE public.t (a int DEFAULT public.f());" + Reader), DatabaseModel.Empty);

        InOrder(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"a\" DROP DEFAULT;", "DROP FUNCTION", "DROP TABLE");
    }

    [TestMethod]
    public void AChildWithItsOwnDefaultGetsItBack()
    {
        var script = Script(DatabaseModel.Empty, Build(
            "CREATE TABLE public.t (a int DEFAULT public.f()) PARTITION BY LIST (a); CREATE TABLE public.p PARTITION OF public.t (a DEFAULT 5) FOR VALUES IN (5); "
            + "CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT count(*)::int FROM public.p; END;"));

        InOrder(script, "CREATE TABLE \"public\".\"p\"", "FUNCTION \"public\".\"f\"", SetDefault, "ALTER TABLE ONLY \"public\".\"p\" ALTER COLUMN \"a\" SET DEFAULT 5;");
    }

    private static void InOrder(string script, params string[] parts)
    {
        var from = 0;
        foreach (var part in parts)
        {
            var at = script.IndexOf(part, from, StringComparison.Ordinal);
            Assert.IsGreaterThanOrEqualTo(0, at, $"'{part}' is not where it should be in:\n{script}");
            from = at + part.Length;
        }
    }

    private static int Count(string script, string part) => script.Split(part).Length - 1;

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static string Script(DatabaseModel live, DatabaseModel project)
    {
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
        return string.Join("\n", batch.Operations.Where(static operation => operation is not SchemaCreateOperation).Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal))).Trim();
    }
}
