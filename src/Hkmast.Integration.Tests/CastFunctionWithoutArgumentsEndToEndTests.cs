using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-504 against a real server: a cast whose function is written without an argument list runs the function PostgreSQL finds, whether the project or an extension declares it, and
/// one PostgreSQL refuses because the name is not unique is a <c>build</c> error.
/// </summary>
[TestClass]
public sealed class CastFunctionWithoutArgumentsEndToEndTests
{
    private const string Declared = """
        CREATE EXTENSION pg_trgm SCHEMA public;
        CREATE SCHEMA app;
        CREATE SCHEMA "My S";
        CREATE TYPE public.c AS (a int);
        CREATE TYPE app.d AS (a int);
        CREATE TYPE "My S"."My T" AS (a int);
        CREATE FUNCTION public.f(public.c) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.g(app.d, integer, boolean) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION "My S"."My.F"("My S"."My T") RETURNS varchar(10) LANGUAGE sql AS $$ SELECT 'x'::varchar $$;
        CREATE FUNCTION public.arr(varchar(10)[]) RETURNS public.c LANGUAGE sql AS 'SELECT ROW(1)::public.c';
        CREATE FUNCTION app.two(app.d) RETURNS text LANGUAGE sql AS $$ SELECT 'x' $$;
        CREATE FUNCTION public.two(public.c) RETURNS text LANGUAGE sql AS $$ SELECT 'x' $$;

        """;

    private const string Casts = """
        CREATE CAST (public.c AS int) WITH FUNCTION public.f;
        CREATE CAST (app.d AS int) WITH FUNCTION g AS ASSIGNMENT;
        CREATE CAST ("My S"."My T" AS varchar) WITH FUNCTION "My S"."My.F";
        CREATE CAST (varchar[] AS public.c) WITH FUNCTION arr;
        CREATE CAST (text AS text[]) WITH FUNCTION public.show_trgm;
        """;

    private const string Found = """
        SELECT string_agg(castsource::regtype || ' > ' || casttarget::regtype || ' ' || castfunc::regprocedure || ' ' || castcontext::text, '|' ORDER BY castsource::regtype::text COLLATE "C", casttarget::regtype::text COLLATE "C")
        FROM pg_cast WHERE oid >= 16384;
        """;

    [TestMethod]
    public async Task ItIsTheFunctionPostgreSqlFindsOrRefused()
    {
        var databaseName = await CreateDatabaseAsync("g504");
        var directDatabaseName = await CreateDatabaseAsync("g504d");
        var projectDirectory = CreateProjectDirectory("g504", ", \"searchPath\": [\"app\", \"public\"]");
        var connectionString = ConnectionStringFor(databaseName);
        var directConnectionString = ConnectionStringFor(directDatabaseName);
        try
        {
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Declared + Casts);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            await ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + Declared + Casts);
            var expected = await ScalarTextAsync(directConnectionString, Found);
            StringAssert.Contains(expected, "c > integer f(c) e", StringComparison.Ordinal);
            StringAssert.Contains(expected, "text > text[] show_trgm(text) e", StringComparison.Ordinal);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Found));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            const string ambiguous = "CREATE CAST (public.c AS text) WITH FUNCTION two;";
            var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + ambiguous));
            Assert.AreEqual("42725", refused.SqlState, refused.Message);

            WriteSchema(projectDirectory, Declared + ambiguous);
            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreNotEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "function name \"two\" is not unique", StringComparison.Ordinal);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(directDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
