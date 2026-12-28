using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-501: a routine named without a schema but with its argument types, in <c>OWNER TO</c>, <c>COMMENT ON</c>, <c>GRANT</c>, or <c>REVOKE</c>, is the first the project's
/// <c>searchPath</c> finds with that name and those types, each type found along the path too. It was the first of that name, whatever its types.
/// </summary>
[TestClass]
public sealed class SearchPathRoutineArgumentTests
{
    // Each name has another overload in app, the path's first schema, which must not hide the one in public.
    private const string Overloads = """
        CREATE TYPE app.mood AS ENUM ('sad');
        CREATE TYPE public.color AS ENUM ('red');
        CREATE TYPE app."Mood" AS ENUM ('sad');
        CREATE FUNCTION app.f(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(int[], VARIADIC text[]) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(app.mood) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(app.mood[], public.color) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(app."Mood") RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE app.p(text) LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE public.p(int, app.mood) LANGUAGE sql AS 'SELECT 1';
        CREATE AGGREGATE app.ag(text) (SFUNC = textcat, STYPE = text);
        CREATE AGGREGATE public.ag(int) (SFUNC = int4pl, STYPE = int);
        CREATE AGGREGATE public.ag(*) (SFUNC = int8inc, STYPE = bigint, INITCOND = '0');

        """;

    [TestMethod]
    [DataRow("FUNCTION", "f(int)", "public.f(int4)")]
    [DataRow("FUNCTION", "f()", "public.f()")]
    [DataRow("FUNCTION", "f(text)", "app.f(text)")]
    [DataRow("FUNCTION", "f(integer[], text[])", "public.f(int4[],text[])")]
    [DataRow("FUNCTION", "f(mood)", "public.f(app.mood)")]
    [DataRow("FUNCTION", "f(mood[], color)", "public.f(app.mood[],color)")]
    [DataRow("FUNCTION", "f(\"Mood\")", "public.f(app.Mood)")]
    [DataRow("PROCEDURE", "p(int, mood)", "public.p(int4,app.mood)")]
    [DataRow("AGGREGATE", "ag(int)", "public.ag(int4)")]
    [DataRow("AGGREGATE", "ag(*)", "public.ag()")]
    public void ARoutineIsFoundByItsNameAndArgumentTypesTogether(string kind, string written, string found)
    {
        // As the project loader does with the default searchPath rule, a name without a schema is read as public's or the path's first.
        foreach (var defaultSchema in new[] { "public", "app" })
        {
            // A grant names an aggregate as a function, and has no (*).
            var granted = written.Replace("*", string.Empty, StringComparison.Ordinal);
            var grantKind = kind == "PROCEDURE" ? "PROCEDURE" : "FUNCTION";
            var statements = new List<string>
            {
                $"ALTER {kind} {written} OWNER TO amy; COMMENT ON {kind} {written} IS 'x'; GRANT EXECUTE ON {grantKind} {granted} TO bob;",
                $"ALTER {kind} {written} OWNER TO amy; COMMENT ON ROUTINE {granted} IS 'x'; GRANT EXECUTE ON ROUTINE {granted} TO bob;",
            };
            foreach (var sql in statements)
            {
                var model = Build(Overloads + sql, defaultSchema);

                Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
                Assert.AreEqual(found, model.Owners.Values.Single().ObjectKey);
                Assert.AreEqual(found, Commented(model));
                Assert.IsTrue(
                    model.Grants.Values.SelectMany(grant => GrantExpansion.Expand(grant, model)).Any(atom => atom.Grantee == "bob" && atom.Target.Replace("\"", string.Empty, StringComparison.Ordinal).EndsWith(":" + found, StringComparison.Ordinal)),
                    string.Join("\n", model.Grants.Values.SelectMany(grant => GrantExpansion.Expand(grant, model)).Select(static atom => atom.Target)));
            }
        }
    }

    [TestMethod]
    public void TheFirstOfTwoWithTheSameTypesIsFoundAndAWrittenSchemaIsKept()
    {
        const string both = """
            CREATE FUNCTION app.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
            CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';

            """;

        Assert.AreEqual("app.f(int4)", Commented(Build(both + "COMMENT ON FUNCTION f(int) IS 'x';", "public")));
        Assert.AreEqual("public.f(int4)", Commented(Build(both + "COMMENT ON FUNCTION public.f(int) IS 'x';", "app")));
        Assert.AreEqual("app.f(int4)", Build(both + "ALTER FUNCTION f(int) OWNER TO amy;", "public").Owners.Values.Single().ObjectKey);
        Assert.AreEqual("public.f(int4)", Build(both + "ALTER FUNCTION public.f(int) OWNER TO amy;", "app").Owners.Values.Single().ObjectKey);
    }

    [TestMethod]
    public void AnArgumentTypeIsFoundAlongThePathWhenTheRoutinesSchemaIsWritten()
    {
        var model = Build(
            Overloads + "ALTER FUNCTION public.f(mood) OWNER TO amy; COMMENT ON FUNCTION public.f(mood) IS 'x'; GRANT EXECUTE ON FUNCTION public.f(mood) TO bob;",
            "app");

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.AreEqual("public.f(app.mood)", model.Owners.Values.Single().ObjectKey);
        Assert.AreEqual("public.f(app.mood)", Commented(model));
        Assert.AreEqual("app.mood", model.Grants.Values.Single().ObjectArgumentTypes.Single());
    }

    /// <summary>PostgreSQL finds the routine first and then refuses it for its kind ("app.h(integer) is not a function"); it does not go on to the next schema.</summary>
    [TestMethod]
    public void ARoutineOfAnotherKindEarlierOnThePathIsTheOneFound()
    {
        var model = Build(
            """
            CREATE PROCEDURE app.h(int) LANGUAGE sql AS 'SELECT 1';
            CREATE FUNCTION public.h(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
            COMMENT ON FUNCTION h(int) IS 'x';
            """,
            "app");

        StringAssert.Contains(model.Diagnostics.Single().Message, "is not a function, so PostgreSQL refuses it", StringComparison.Ordinal);
        Assert.IsNull(model.Functions.Values.Single().Comment);
    }

    [TestMethod]
    public void TypesNoRoutineOnThePathHasAreReportedAsBefore()
    {
        var model = Build(Overloads + "ALTER FUNCTION f(boolean) OWNER TO amy; COMMENT ON FUNCTION f(boolean) IS 'x';", "public");

        Assert.IsEmpty(model.Owners);
        Assert.IsNull(Commented(model));
        Assert.HasCount(2, model.Diagnostics);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Message.Contains("only as app.f(text)", StringComparison.Ordinal)));
    }

    private static string? Commented(DatabaseModel model)
        => model.Functions.Values.Where(static routine => routine.Comment is not null).Select(static routine => routine.Key)
            .Concat(model.Procedures.Values.Where(static routine => routine.Comment is not null).Select(static routine => routine.Key))
            .Concat(model.Aggregates.Values.Where(static routine => routine.Comment is not null).Select(static routine => routine.Key))
            .SingleOrDefault();

    private static DatabaseModel Build(string sql, string defaultSchema)
        => new SemanticPipeline().Execute([new PgQueryParser(defaultSchema).Parse(sql) with { FilePath = "/a.sql" }], ["public", "app"], searchPath: ["app", "public"]);
}
