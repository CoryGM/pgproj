using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-505: the function a cast, an operator or an aggregate names is checked like the function a trigger or a view calls (G-385), with the same severity rules. One nobody declares
/// passed <c>build</c> without a word.
/// </summary>
[TestClass]
public sealed class CastOperatorAggregateFunctionReferenceTests
{
    private const string Type = "CREATE TYPE public.c AS (a int);\n";

    [TestMethod]
    [DataRow("CREATE CAST (public.c AS int) WITH FUNCTION public.nope(public.c);", "Cast '", DisplayName = "cast")]
    [DataRow("CREATE CAST (public.c AS int) WITH FUNCTION public.nope;", "Cast '", DisplayName = "cast without argument types")]
    [DataRow("CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.nope);", "Operator '", DisplayName = "operator")]
    [DataRow("CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = int4eq, RESTRICT = public.nope);", "Operator '", DisplayName = "operator's RESTRICT")]
    [DataRow("CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = int4eq, JOIN = public.nope);", "Operator '", DisplayName = "operator's JOIN")]
    [DataRow("CREATE AGGREGATE public.ag(int) (SFUNC = public.nope, STYPE = int);", "Aggregate '", DisplayName = "aggregate")]
    [DataRow("CREATE AGGREGATE public.ag(int) (SFUNC = int4pl, STYPE = int, FINALFUNC = public.nope);", "Aggregate '", DisplayName = "aggregate's FINALFUNC")]
    public void AMissingFunctionIsReportedAsEverywhere(string statement, string owner)
    {
        // An error when the project lists its schemas, a warning when it doesn't, or when it declares an extension, whose function it may be.
        AssertMissing(Build(Type + statement, ["public"]), SemanticDiagnosticSeverity.Error, owner);
        AssertMissing(Build(Type + statement), SemanticDiagnosticSeverity.Warning, owner);
        AssertMissing(Build("CREATE EXTENSION x;\n" + Type + statement, ["public"]), SemanticDiagnosticSeverity.Warning, owner);
    }

    [TestMethod]
    [DataRow("CREATE FUNCTION public.f(public.c) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE CAST (public.c AS int) WITH FUNCTION public.f(public.c);", DisplayName = "cast")]
    [DataRow("CREATE FUNCTION app.f(public.c) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE CAST (public.c AS int) WITH FUNCTION f;", DisplayName = "cast, along the path")]
    [DataRow("CREATE CAST (public.c AS text) WITH INOUT;", DisplayName = "cast with no function")]
    [DataRow("CREATE FUNCTION app.f(int, int) RETURNS boolean LANGUAGE sql AS 'SELECT true'; CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = f, RESTRICT = eqsel, JOIN = eqjoinsel);", DisplayName = "operator")]
    [DataRow("CREATE FUNCTION public.f(int, int) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE AGGREGATE public.ag(int) (SFUNC = public.f, STYPE = int, COMBINEFUNC = pg_catalog.int4pl);", DisplayName = "aggregate")]
    public void AFunctionOfTheProjectOrOfPostgreSqlIsNot(string statements)
        => Assert.IsEmpty(Build(Type + statements, ["public", "app"]).Diagnostics.Select(static diagnostic => diagnostic.Message));

    [TestMethod]
    public void ACastNamingAProcedureIsReportedOnce()
    {
        var model = Build(Type + "CREATE PROCEDURE public.p(int) LANGUAGE sql AS 'SELECT 1'; CREATE CAST (public.c AS int) WITH FUNCTION public.p;", ["public"]);

        StringAssert.Contains(model.Diagnostics.Single().Message, "could not find a function named \"public.p\"", StringComparison.Ordinal);
    }

    private static void AssertMissing(DatabaseModel model, SemanticDiagnosticSeverity severity, string owner)
    {
        var diagnostic = model.Diagnostics.Single();
        Assert.AreEqual(severity, diagnostic.Severity, diagnostic.Message);
        StringAssert.StartsWith(diagnostic.Message, owner, StringComparison.Ordinal);
        StringAssert.EndsWith(diagnostic.Message, "references missing function 'public.nope'.", StringComparison.Ordinal);
        Assert.AreEqual("/a.sql", diagnostic.Location?.FilePath);
    }

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser("app").Parse(sql) with { FilePath = "/a.sql" }], schemas, searchPath: ["app", "public"]);
}
