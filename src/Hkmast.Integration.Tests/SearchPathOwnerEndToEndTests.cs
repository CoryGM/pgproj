using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-499 against a real server: with the search path <c>app, public</c>, an <c>OWNER TO</c> whose object is written without a schema sets the owner of the one PostgreSQL itself
/// finds when it runs the same statements, for the kinds that were looked for in the path's first schema alone, and the project re-diffs empty.
/// </summary>
[TestClass]
public sealed class SearchPathOwnerEndToEndTests
{
    private const string Role = "g499_owner";

    private const string Schema = $"""
        CREATE SCHEMA app;
        GRANT CREATE ON SCHEMA app TO {Role};
        GRANT CREATE ON SCHEMA public TO {Role};
        CREATE TABLE public.t (id int PRIMARY KEY, a int, b int);
        CREATE TYPE public.mood AS ENUM ('sad', 'ok');
        CREATE FUNCTION public.eq(int, int) RETURNS boolean LANGUAGE sql AS 'SELECT $1 = $2';
        CREATE FUNCTION public.eqt(text, text) RETURNS boolean LANGUAGE sql AS 'SELECT $1 = $2';
        CREATE FUNCTION public.eqm(public.mood, public.mood) RETURNS boolean LANGUAGE sql AS 'SELECT $1 = $2';
        CREATE COLLATION public.co (LOCALE = 'C');
        CREATE COLLATION app.co (LOCALE = 'C');
        CREATE COLLATION public.co2 (LOCALE = 'C');
        CREATE STATISTICS public.st ON a, b FROM public.t;
        CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.eq);
        CREATE OPERATOR app.=== (LEFTARG = text, RIGHTARG = text, FUNCTION = public.eqt);
        CREATE OPERATOR public.==== (LEFTARG = public.mood, RIGHTARG = public.mood, FUNCTION = public.eqm);
        CREATE TEXT SEARCH DICTIONARY public.di (TEMPLATE = simple);
        CREATE TEXT SEARCH CONFIGURATION public.cf (PARSER = default);
        ALTER COLLATION co OWNER TO {Role};
        ALTER COLLATION co2 OWNER TO {Role};
        ALTER STATISTICS st OWNER TO {Role};
        ALTER OPERATOR === (int, int) OWNER TO {Role};
        ALTER OPERATOR ==== (mood, mood) OWNER TO {Role};
        ALTER TEXT SEARCH DICTIONARY di OWNER TO {Role};
        ALTER TEXT SEARCH CONFIGURATION cf OWNER TO {Role};
        """;

    private const string Owned = $"""
        SELECT string_agg(line, '|' ORDER BY line COLLATE "C") FROM (
            SELECT 'collation ' || collnamespace::regnamespace || '.' || collname AS line, collowner AS owner FROM pg_collation
            UNION ALL SELECT 'statistics ' || stxnamespace::regnamespace || '.' || stxname, stxowner FROM pg_statistic_ext
            UNION ALL SELECT 'operator ' || oprnamespace::regnamespace || '.' || oprname, oprowner FROM pg_operator
            UNION ALL SELECT 'dictionary ' || dictnamespace::regnamespace || '.' || dictname, dictowner FROM pg_ts_dict
            UNION ALL SELECT 'configuration ' || cfgnamespace::regnamespace || '.' || cfgname, cfgowner FROM pg_ts_config) owned
        WHERE owner = '{Role}'::regrole;
        """;

    [TestMethod]
    public async Task EachUnqualifiedOwnerIsSetOnTheObjectPostgreSqlFinds()
    {
        var databaseName = await CreateDatabaseAsync("g499");
        var directDatabaseName = await CreateDatabaseAsync("g499d");
        var projectDirectory = CreateProjectDirectory("g499", ", \"searchPath\": [\"app\", \"public\"]");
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
            var expected = await ScalarTextAsync(directConnectionString, Owned);
            Assert.AreEqual(
                "collation app.co|collation public.co2|configuration public.cf|dictionary public.di|operator public.===|operator public.====|statistics public.st",
                expected);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Owned));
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
