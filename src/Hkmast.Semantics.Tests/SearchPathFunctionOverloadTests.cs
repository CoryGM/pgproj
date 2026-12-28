using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-502: the function of a cast, an operator, an aggregate, a trigger, or an event trigger, written without a schema, is the first the project's <c>searchPath</c> finds with that
/// name and the argument types PostgreSQL looks for. It was the first of that name, whatever its types.
/// </summary>
[TestClass]
public sealed class SearchPathFunctionOverloadTests
{
    // The path is app, public: app's function of the name takes other types, and must not hide the one in public (or later, in the path's third schema).
    private const string Types = """
        CREATE TYPE app.mood AS ENUM ('sad');
        CREATE TYPE public.c AS (a int);
        CREATE TABLE public.t (a int);

        """;

    [TestMethod]
    [DataRow("(int, int)", "LEFTARG = int, RIGHTARG = int", DisplayName = "both operands")]
    [DataRow("(int)", "RIGHTARG = int", DisplayName = "a prefix operator")]
    [DataRow("(app.mood, int[])", "LEFTARG = mood, RIGHTARG = int[]", DisplayName = "types found along the path")]
    public void AnOperatorsFunctionIsFoundByItsOperandTypes(string parameters, string operands)
        => AssertFound(parameters, "boolean", $"CREATE OPERATOR public.=== ({operands}, FUNCTION = f);", static model => model.Operators.Values.Single().FunctionName);

    [TestMethod]
    public void AnOperatorsEstimatorsAreFoundByTheirFixedTypes()
    {
        const string sql = "CREATE FUNCTION public.b(int, int) RETURNS boolean LANGUAGE sql AS 'SELECT true'; CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = b, ";

        AssertFound("(internal, oid, internal, integer)", "float8", sql + "RESTRICT = f);", static model => model.Operators.Values.Single().RestrictFunction);
        AssertFound("(internal, oid, internal, smallint, internal)", "float8", sql + "JOIN = f);", static model => model.Operators.Values.Single().JoinFunction);
        AssertFound("(internal, oid, internal, smallint)", "float8", sql + "JOIN = f);", static model => model.Operators.Values.Single().JoinFunction);
    }

    [TestMethod]
    [DataRow("(public.c)", "f(c)")]
    [DataRow("(public.c, int, boolean)", "f(c, int, boolean)")]
    public void ACastsFunctionIsFoundByItsWrittenArgumentTypes(string parameters, string written)
        => AssertFound(parameters, "int", $"CREATE CAST (public.c AS int) WITH FUNCTION {written};", static model => model.Casts.Values.Single().FunctionName);

    [TestMethod]
    public void ATriggersAndAnEventTriggersFunctionTakesNoArguments()
    {
        AssertFound("()", "trigger", "CREATE TRIGGER g BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION f();", static model => model.Triggers.Values.Single().FunctionName);
        // A trigger's own arguments are strings it reads, not its function's parameters.
        AssertFound("()", "trigger", "CREATE TRIGGER g BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION f('x');", static model => model.Triggers.Values.Single().FunctionName);
        AssertFound("()", "event_trigger", "CREATE EVENT TRIGGER e ON ddl_command_end EXECUTE FUNCTION f();", static model => model.EventTriggers.Values.Single().FunctionName);
    }

    [TestMethod]
    [DataRow("sfunc", "(bigint, int, app.mood)", "public.ag(int, mood)", "")]
    [DataRow("sfunc", "(bigint, int[])", "public.ag(VARIADIC int[])", "")]
    [DataRow("sfunc", "(bigint)", "public.ag(*)", "")]
    [DataRow("sfunc", "(bigint, text)", "public.ag(int ORDER BY text)", "")]
    [DataRow("finalfunc", "(bigint)", "public.ag(int)", "")]
    [DataRow("finalfunc", "(bigint, int)", "public.ag(int)", ", FINALFUNC_EXTRA")]
    [DataRow("finalfunc", "(bigint)", "public.ag(int)", ", FINALFUNC_EXTRA = false")]
    [DataRow("finalfunc", "(bigint, int)", "public.ag(int ORDER BY text)", "")]
    [DataRow("combinefunc", "(bigint, bigint)", "public.ag(int)", "")]
    [DataRow("serialfunc", "(internal)", "public.ag(int)", "")]
    [DataRow("deserialfunc", "(bytea, internal)", "public.ag(int)", "")]
    [DataRow("msfunc", "(numeric, int)", "public.ag(int)", ", MSTYPE = numeric")]
    [DataRow("minvfunc", "(numeric, int)", "public.ag(int)", ", MSTYPE = numeric")]
    [DataRow("mfinalfunc", "(numeric)", "public.ag(int)", ", MSTYPE = numeric")]
    [DataRow("mfinalfunc", "(numeric, int)", "public.ag(int)", ", MSTYPE = numeric, MFINALFUNC_EXTRA")]
    public void AnAggregatesFunctionIsFoundByTheTypesItIsCalledWith(string option, string parameters, string aggregate, string more)
        => AssertFound(
            parameters,
            "bigint",
            $"CREATE AGGREGATE {aggregate} ({(option == "sfunc" ? string.Empty : "SFUNC = pg_catalog.int8inc, ")}{option} = f, STYPE = bigint{more});",
            model => model.Aggregates.Values.Single().Options[option]);

    [TestMethod]
    [DataRow("(anyelement, anyelement)", "public.ag(bigint)", "bigint")]
    [DataRow("(anyarray, anyelement)", "public.ag(int)", "int[]")]
    [DataRow("(text, text)", "public.ag(varchar)", "text")]
    public void AnAggregatesFunctionMayAcceptTheTypesItIsCalledWith(string parameters, string aggregate, string state)
        => AssertFound(parameters, "text", $"CREATE AGGREGATE {aggregate} (SFUNC = f, STYPE = {state});", static model => model.Aggregates.Values.Single().Options["sfunc"]);

    [TestMethod]
    public void WhenNoneHasTheTypesTheNameDecidesUnlessItIsPostgreSqlsOwn()
    {
        const string declared = "CREATE FUNCTION app.f(boolean) RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE FUNCTION app.int4pl(text) RETURNS int LANGUAGE sql AS 'SELECT 1';\n";

        Assert.AreEqual("app.f", Build(declared + "CREATE AGGREGATE public.ag(int) (SFUNC = f, STYPE = int);").Aggregates.Values.Single().Options["sfunc"]);
        Assert.AreEqual("int4pl", Build(declared + "CREATE AGGREGATE public.ag(int) (SFUNC = int4pl, STYPE = int);").Aggregates.Values.Single().Options["sfunc"]);
    }

    /// <summary>With the function in public behind another of the name, in a later schema, and in the path's first; and that a dependency goes on the one found.</summary>
    private static void AssertFound(string parameters, string returns, string statement, Func<DatabaseModel, string?> functionOf)
    {
        static string Function(string schema, string parameters, string returns)
            => $"CREATE FUNCTION {schema}.f{parameters} RETURNS {returns} LANGUAGE {(returns.EndsWith("trigger", StringComparison.Ordinal) ? "plpgsql AS 'BEGIN END'" : "internal AS 'x'")};\n";

        var other = Function("app", "(point)", "int");
        foreach (var (declared, found) in new[]
        {
            (other + Function("public", parameters, returns), "public.f"),
            (other + Function("later", parameters, returns), "later.f"),
            (Function("public", parameters, returns), "f"),
            (Function("app", parameters, returns) + Function("public", parameters, returns), "app.f"),
        })
        {
            var model = Build(Types + declared + statement);

            Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
            Assert.AreEqual(found, functionOf(model), declared);
        }
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser("app").Parse(sql) with { FilePath = "/a.sql" }], ["public", "app", "later"], searchPath: ["app", "public", "later"]);
}
