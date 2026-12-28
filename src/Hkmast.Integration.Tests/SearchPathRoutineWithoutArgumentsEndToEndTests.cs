using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-503 against a real server: with the search path <c>app, public</c>, a routine named with neither a schema nor argument types is the one PostgreSQL finds, and one
/// PostgreSQL refuses because it is not unique on the path is a <c>build</c> error.
/// </summary>
[TestClass]
public sealed class SearchPathRoutineWithoutArgumentsEndToEndTests
{
    private const string Role = "g503_role";

    // f: one in each schema. h: the same types in both. k: a procedure and a function. single: one, in public.
    private const string Routines = $"""
        CREATE SCHEMA app;
        GRANT CREATE ON SCHEMA app TO {Role};
        GRANT CREATE ON SCHEMA public TO {Role};
        CREATE FUNCTION app.f(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.h(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.h(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE app.k(text) LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.k(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.single(int) RETURNS int LANGUAGE sql AS 'SELECT 1';

        """;

    private const string Found = $"""
        SELECT string_agg(pronamespace::regnamespace || '.' || proname || ' ' || coalesce(obj_description(oid, 'pg_proc'), '-')
                || CASE WHEN proowner = '{Role}'::regrole THEN ' owner' ELSE '' END
                || CASE WHEN EXISTS (SELECT FROM aclexplode(proacl) WHERE grantee = '{Role}'::regrole) THEN ' role' ELSE '' END,
            '|' ORDER BY pronamespace::regnamespace::text COLLATE "C", proname COLLATE "C")
        FROM pg_proc WHERE pronamespace IN ('app'::regnamespace, 'public'::regnamespace);
        """;

    [TestMethod]
    public async Task ItIsTheOnlyOneOnThePathOrRefused()
    {
        var statements = string.Join("\n", new[] { "FUNCTION h", "FUNCTION k", "PROCEDURE k", "FUNCTION single" }
            .Select(static routine => $"COMMENT ON {routine} IS '{routine}'; GRANT EXECUTE ON {routine} TO {Role}; ALTER {routine} OWNER TO {Role};"));
        var databaseName = await CreateDatabaseAsync("g503");
        var directDatabaseName = await CreateDatabaseAsync("g503d");
        var projectDirectory = CreateProjectDirectory("g503", ", \"searchPath\": [\"app\", \"public\"]");
        var connectionString = ConnectionStringFor(databaseName);
        var directConnectionString = ConnectionStringFor(directDatabaseName);
        try
        {
            await ExecuteAsync(connectionString, $"CREATE ROLE {Role} NOLOGIN;");
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Routines + statements);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            await ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + Routines + statements);
            var expected = await ScalarTextAsync(directConnectionString, Found);
            StringAssert.Contains(expected, "app.h FUNCTION h owner role|app.k PROCEDURE k owner role|", StringComparison.Ordinal);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Found));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            foreach (var ambiguous in new[] { "COMMENT ON FUNCTION f IS 'x';", $"GRANT EXECUTE ON FUNCTION f TO {Role};", $"ALTER FUNCTION f OWNER TO {Role};" })
            {
                var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + ambiguous));
                Assert.AreEqual("42725", refused.SqlState, refused.Message);

                WriteSchema(projectDirectory, Routines + ambiguous);
                var built = await RunAsync("build", "--project", projectFile);
                Assert.AreNotEqual(0, built.ExitCode, built.Output);
                StringAssert.Contains(built.Output, "function name \"f\" is not unique (app.f(text), public.f(int4))", StringComparison.Ordinal);
            }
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
