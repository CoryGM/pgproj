using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-503: a routine named with neither a schema nor argument types is the one routine of its name on the whole <c>searchPath</c>, as in PostgreSQL, which refuses the statement when
/// two schemas of the path each have one. The first schema's was taken without a word.
/// </summary>
[TestClass]
public sealed class SearchPathRoutineWithoutArgumentsTests
{
    private const string FunctionInApp = "CREATE FUNCTION app.f(text) RETURNS int LANGUAGE sql AS 'SELECT 1';\n";
    private const string FunctionInPublic = "CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';\n";
    private const string ProcedureInApp = "CREATE PROCEDURE app.f(text) LANGUAGE sql AS 'SELECT 1';\n";
    private const string AggregateInPublic = "CREATE AGGREGATE public.f(int) (SFUNC = int4pl, STYPE = int);\n";

    [TestMethod]
    [DataRow(FunctionInApp + FunctionInPublic, "FUNCTION", "app.f(text), public.f(int4)")]
    [DataRow(FunctionInApp + AggregateInPublic, "FUNCTION", "app.f(text), public.f(int4)")]
    [DataRow(ProcedureInApp + "CREATE PROCEDURE public.f(int) LANGUAGE sql AS 'SELECT 1';", "PROCEDURE", "app.f(text), public.f(int4)")]
    public void TwoOnThePathAreRefused(string declared, string kind, string overloads)
    {
        foreach (var (statement, shown) in new[]
        {
            ($"COMMENT ON {kind} f IS 'x';", $"COMMENT ON {kind} f"),
            ($"GRANT EXECUTE ON {kind} f TO bob;", $"GRANT ... ON {kind} f"),
            ($"ALTER {kind} f OWNER TO amy;", $"ALTER {kind} f OWNER TO amy"),
        })
        {
            foreach (var defaultSchema in new[] { "public", "app" })
            {
                var model = Build(declared + statement, defaultSchema);

                var diagnostic = model.Diagnostics.Single();
                Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
                StringAssert.StartsWith(diagnostic.Message, $"{shown}: {kind.ToLowerInvariant()} name \"f\" is not unique ({overloads}), so PostgreSQL refuses it. Write the argument types", StringComparison.Ordinal);
                Assert.IsEmpty(model.Owners);
                Assert.IsEmpty(model.Grants);
                Assert.IsNull(Commented(model));
            }
        }
    }

    [TestMethod]
    [DataRow(ProcedureInApp + FunctionInPublic, "FUNCTION", "public.f(int4)", DisplayName = "one of the other kind earlier is not a second")]
    [DataRow(ProcedureInApp + FunctionInPublic, "PROCEDURE", "app.f(text)", DisplayName = "nor is one later")]
    [DataRow(FunctionInApp + "CREATE FUNCTION public.f(text) RETURNS int LANGUAGE sql AS 'SELECT 1';", "FUNCTION", "app.f(text)", DisplayName = "one with the same types is hidden")]
    [DataRow(FunctionInPublic + "CREATE FUNCTION off.f(text) RETURNS int LANGUAGE sql AS 'SELECT 1';", "FUNCTION", "public.f(int4)", DisplayName = "one off the path does not count")]
    [DataRow(AggregateInPublic, "FUNCTION", "public.f(int4)", DisplayName = "an aggregate is a function")]
    public void TheOnlyOneIsFound(string declared, string kind, string found)
    {
        foreach (var defaultSchema in new[] { "public", "app" })
        {
            var model = Build(declared + $"\nCOMMENT ON {kind} f IS 'x'; GRANT EXECUTE ON {kind} f TO bob; ALTER {kind} f OWNER TO amy;", defaultSchema);

            Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
            Assert.AreEqual(found, Commented(model));
            Assert.AreEqual(found, model.Owners.Values.Single().ObjectKey);
            var grant = model.Grants.Values.Single();
            Assert.AreEqual(found, DatabaseModel.CreateRoutineKey(grant.SchemaName, "f", string.Join(", ", grant.ObjectArgumentTypes)));
        }
    }

    [TestMethod]
    public void OnlyOneOfTheOtherKindWithTheSameTypesEarlierHidesOne()
    {
        // PostgreSQL leaves out public.f(text), whose types app's procedure has, before it asks for a function: none is left.
        var model = Build(ProcedureInApp + "CREATE FUNCTION public.f(text) RETURNS int LANGUAGE sql AS 'SELECT 1'; COMMENT ON FUNCTION f IS 'x';", "app");

        StringAssert.Contains(model.Diagnostics.Single().Message, "could not find a function named \"f\"", StringComparison.Ordinal);
    }

    [TestMethod]
    public void AWrittenSchemaIsTheOnlyOneLookedIn()
    {
        var model = Build(FunctionInApp + FunctionInPublic + "COMMENT ON FUNCTION public.f IS 'x'; GRANT EXECUTE ON FUNCTION public.f TO bob; ALTER FUNCTION public.f OWNER TO amy;", "app");

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.AreEqual("public.f(int4)", Commented(model));
        Assert.AreEqual("public.f(int4)", model.Owners.Values.Single().ObjectKey);
    }

    [TestMethod]
    public void AnOwnerOfOneOfTwoInASchemaIsRefusedAndOfOneTheProjectDoesNotDeclareIsIgnored()
    {
        var two = Build(FunctionInApp + "CREATE FUNCTION app.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1'; ALTER FUNCTION app.f OWNER TO amy;", "app").Diagnostics.Single();
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, two.Severity);
        StringAssert.Contains(two.Message, "function name \"app.f\" is not unique", StringComparison.Ordinal);

        var otherKind = Build(FunctionInApp + "ALTER PROCEDURE app.f OWNER TO amy;", "app").Diagnostics.Single();
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, otherKind.Severity);
        StringAssert.Contains(otherKind.Message, "could not find a procedure named \"app.f\"", StringComparison.Ordinal);

        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Build(FunctionInApp + "ALTER FUNCTION app.nope OWNER TO amy;", "app").Diagnostics.Single().Severity);
    }

    private static string? Commented(DatabaseModel model)
        => model.Functions.Values.Where(static routine => routine.Comment is not null).Select(static routine => routine.Key)
            .Concat(model.Procedures.Values.Where(static routine => routine.Comment is not null).Select(static routine => routine.Key))
            .Concat(model.Aggregates.Values.Where(static routine => routine.Comment is not null).Select(static routine => routine.Key))
            .SingleOrDefault();

    private static DatabaseModel Build(string sql, string defaultSchema)
        => new SemanticPipeline().Execute([new PgQueryParser(defaultSchema).Parse(sql) with { FilePath = "/a.sql" }], ["public", "app", "off"], searchPath: ["app", "public"]);
}
