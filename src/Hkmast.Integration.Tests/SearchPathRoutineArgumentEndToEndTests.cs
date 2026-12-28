using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-501 against a real server: with the search path <c>app, public</c>, an <c>OWNER TO</c>, a <c>COMMENT ON</c>, a <c>GRANT</c>, and a <c>REVOKE</c> that name a routine without a
/// schema, but with its argument types, are about the routine PostgreSQL itself finds when it runs the same statements, and the project re-diffs empty.
/// </summary>
[TestClass]
public sealed class SearchPathRoutineArgumentEndToEndTests
{
    private const string Role = "g501_role";

    private const string Schema = $"""
        CREATE SCHEMA app;
        GRANT CREATE ON SCHEMA app TO {Role};
        GRANT CREATE ON SCHEMA public TO {Role};
        CREATE TYPE app.mood AS ENUM ('sad');
        CREATE TYPE app."Mood" AS ENUM ('sad');
        CREATE FUNCTION app.f(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(int[]) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.g(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.g(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.m(app."Mood") RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.m(app.mood) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE app.p(text) LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE public.p(int, app.mood) LANGUAGE sql AS 'SELECT 1';
        CREATE AGGREGATE app.ag(text) (SFUNC = pg_catalog.textcat, STYPE = text);
        CREATE AGGREGATE public.ag(int) (SFUNC = pg_catalog.int4pl, STYPE = int);
        COMMENT ON FUNCTION f(int) IS 'f(int)';
        COMMENT ON FUNCTION f() IS 'f()';
        COMMENT ON ROUTINE f(int[]) IS 'f(int[])';
        COMMENT ON FUNCTION g(int) IS 'g(int)';
        COMMENT ON FUNCTION m(mood) IS 'm(mood)';
        COMMENT ON PROCEDURE p(int, mood) IS 'p(int, mood)';
        COMMENT ON AGGREGATE ag(int) IS 'ag(int)';
        REVOKE EXECUTE ON FUNCTION f(int) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION f(int) TO {Role};
        GRANT EXECUTE ON FUNCTION f() TO {Role};
        GRANT EXECUTE ON ROUTINE f(int[]) TO {Role};
        GRANT EXECUTE ON FUNCTION g(int) TO {Role};
        GRANT EXECUTE ON FUNCTION m(mood) TO {Role};
        GRANT EXECUTE ON PROCEDURE p(int, mood) TO {Role};
        GRANT EXECUTE ON FUNCTION ag(int) TO {Role};
        ALTER FUNCTION f(int[]) OWNER TO {Role};
        ALTER FUNCTION g(int) OWNER TO {Role};
        ALTER FUNCTION m(mood) OWNER TO {Role};
        ALTER PROCEDURE p(int, mood) OWNER TO {Role};
        ALTER AGGREGATE ag(int) OWNER TO {Role};
        """;

    // Read with an empty path, so every name is written with its schema.
    private const string Found = $"""
        SELECT string_agg(
            pronamespace::regnamespace || '.' || proname || '(' || pg_get_function_identity_arguments(oid) || ')'
                || ' ' || coalesce(obj_description(oid, 'pg_proc'), '-')
                || CASE WHEN proowner = '{Role}'::regrole THEN ' owner' ELSE '' END
                || CASE WHEN EXISTS (SELECT FROM aclexplode(proacl) WHERE grantee = '{Role}'::regrole) THEN ' role' ELSE '' END
                || CASE WHEN has_function_privilege('public', oid, 'EXECUTE') THEN ' public' ELSE '' END,
            '|' ORDER BY pronamespace::regnamespace::text COLLATE "C", proname COLLATE "C", pg_get_function_identity_arguments(oid) COLLATE "C")
        FROM pg_proc WHERE pronamespace IN ('app'::regnamespace, 'public'::regnamespace);
        """;

    [TestMethod]
    public async Task EachRoutineNamedWithItsTypesIsTheOnePostgreSqlFinds()
    {
        var databaseName = await CreateDatabaseAsync("g501");
        var directDatabaseName = await CreateDatabaseAsync("g501d");
        var projectDirectory = CreateProjectDirectory("g501", ", \"searchPath\": [\"app\", \"public\"]");
        var connectionString = ConnectionStringFor(databaseName);
        var directConnectionString = ConnectionStringFor(directDatabaseName);
        try
        {
            await ExecuteAsync(connectionString, $"CREATE ROLE {Role} NOLOGIN;");
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            await ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + Schema);
            var expected = await ScalarTextAsync(directConnectionString, Found);
            StringAssert.Contains(expected, "app.f(text) - public|", StringComparison.Ordinal);
            StringAssert.Contains(expected, "public.f(integer) f(int) role|", StringComparison.Ordinal);
            StringAssert.Contains(expected, "app.m(app.mood) m(mood) owner role", StringComparison.Ordinal);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Found));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(directDatabaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {Role};");
            TryDeleteDirectory(projectDirectory);
        }
    }
}
