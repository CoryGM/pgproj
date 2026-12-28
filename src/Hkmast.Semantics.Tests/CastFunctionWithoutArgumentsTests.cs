using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-504: the function of a cast written without an argument list is the one function of that name, as in PostgreSQL, and not the one with no arguments, which it was taken for.
/// </summary>
[TestClass]
public sealed class CastFunctionWithoutArgumentsTests
{
    private const string Type = "CREATE TYPE public.c AS (a int);\n";
    private const string FunctionInApp = "CREATE FUNCTION app.f(public.c) RETURNS int LANGUAGE sql AS 'SELECT 1';\n";
    private const string FunctionInPublic = "CREATE FUNCTION public.f(public.c, int) RETURNS int LANGUAGE sql AS 'SELECT 1';\n";
    private const string ProcedureInApp = "CREATE PROCEDURE app.f(text) LANGUAGE sql AS 'SELECT 1';\n";

    [TestMethod]
    [DataRow(FunctionInPublic, "public.f", "public.f", "c, int4", DisplayName = "with its schema")]
    [DataRow(FunctionInPublic, "f", "public.f", "c, int4", DisplayName = "without one, later on the path")]
    [DataRow(FunctionInApp, "f", "app.f", "c", DisplayName = "without one, first on the path")]
    [DataRow(FunctionInApp + FunctionInPublic, "public.f", "public.f", "c, int4", DisplayName = "a written schema is the only one looked in")]
    [DataRow(ProcedureInApp + FunctionInPublic, "f", "public.f", "c, int4", DisplayName = "a procedure is not a second")]
    [DataRow("CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1';\n", "f", "public.f", "", DisplayName = "one with no arguments")]
    public void ItIsTheOnlyFunctionOfThatName(string declared, string written, string function, string arguments)
    {
        // The function after the cast: the order of the statements does not matter.
        var model = Build(Type + $"CREATE CAST (public.c AS int) WITH FUNCTION {written};\n" + declared);

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        var cast = model.Casts.Values.Single();
        Assert.AreEqual(function, cast.FunctionName);
        Assert.AreEqual(arguments, string.Join(", ", cast.NormalizedFunctionArguments));
        Assert.AreEqual(function, cast.ReferencedFunctions.Single());
        Assert.IsFalse(cast.FunctionArgumentsUnspecified);
    }

    [TestMethod]
    [DataRow(FunctionInApp + FunctionInPublic, "f", "function name \"f\" is not unique (app.f(c), public.f(c,int4))")]
    [DataRow(FunctionInApp + "CREATE FUNCTION app.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';", "app.f", "function name \"app.f\" is not unique")]
    [DataRow(ProcedureInApp, "app.f", "could not find a function named \"app.f\"")]
    public void OneThatIsNotUniqueOrNotAFunctionIsRefused(string declared, string written, string problem)
    {
        var model = Build(Type + declared + $"CREATE CAST (public.c AS int) WITH FUNCTION {written};");

        var error = model.Diagnostics.Single(static diagnostic => diagnostic.Source == nameof(CastFunctionDeclarations));
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        Assert.AreEqual($"CREATE CAST (public.c AS pg_catalog.int4) WITH FUNCTION {written}: {problem}, so PostgreSQL refuses it. Write the function's argument types.", error.Message);
        Assert.AreEqual("/a.sql", error.Location?.FilePath);
    }

    [TestMethod]
    public void EmptyParenthesesAreStillTheOneWithNoArguments()
    {
        var cast = Build(Type + FunctionInPublic + "CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE CAST (public.c AS int) WITH FUNCTION public.f();").Casts.Values.Single();

        Assert.IsEmpty(cast.FunctionArguments);
        Assert.IsFalse(cast.FunctionArgumentsUnspecified);
    }

    [TestMethod]
    public void OneTheProjectDoesNotDeclareKeepsItsArgumentTypesUnknown()
    {
        var model = Build(Type + "CREATE EXTENSION x; CREATE CAST (public.c AS int) WITH FUNCTION public.ext_f;");

        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, model.Diagnostics.Single().Severity);
        var cast = model.Casts.Values.Single();
        Assert.IsTrue(cast.FunctionArgumentsUnspecified);
        Assert.AreEqual("public.ext_f", cast.FunctionName);
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser("app").Parse(sql) with { FilePath = "/a.sql" }], ["public", "app"], searchPath: ["app", "public"]);
}
