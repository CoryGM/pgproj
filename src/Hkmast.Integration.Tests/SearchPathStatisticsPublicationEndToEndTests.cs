using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-498 against a real server: with the search path <c>app, public</c>, the table of extended statistics and of a publication, and the object of an <c>ALTER TEXT SEARCH</c>,
/// written without a schema are the ones PostgreSQL itself finds when it runs the same statements, and the project re-diffs empty.
/// </summary>
[TestClass]
public sealed class SearchPathStatisticsPublicationEndToEndTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE TABLE public.t (id int PRIMARY KEY, a int, b int);
        CREATE TABLE app.t (id int PRIMARY KEY, a int, b int);
        CREATE TABLE public.u (id int PRIMARY KEY, a int, b int);
        CREATE TABLE public.v (id int PRIMARY KEY);
        CREATE TABLE public.w (id int PRIMARY KEY);
        CREATE STATISTICS st ON a, b FROM t;
        CREATE STATISTICS st2 ON a, b FROM u;
        CREATE PUBLICATION {0} FOR TABLE t, u, w;
        ALTER PUBLICATION {0} ADD TABLE v;
        ALTER PUBLICATION {0} DROP TABLE w;
        CREATE TEXT SEARCH DICTIONARY public.di (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY app.di (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY public.di2 (TEMPLATE = simple);
        ALTER TEXT SEARCH DICTIONARY di (accept = false);
        ALTER TEXT SEARCH DICTIONARY di2 (accept = false);
        CREATE TEXT SEARCH CONFIGURATION public.cf (PARSER = default);
        CREATE TEXT SEARCH CONFIGURATION app.cf (PARSER = default);
        CREATE TEXT SEARCH CONFIGURATION public.cf2 (PARSER = default);
        ALTER TEXT SEARCH CONFIGURATION cf ADD MAPPING FOR word WITH simple;
        ALTER TEXT SEARCH CONFIGURATION cf2 ADD MAPPING FOR word WITH simple;
        """;

    private const string Found = """
        SELECT string_agg(line, '|' ORDER BY line COLLATE "C") FROM (
            SELECT 'statistics ' || stxnamespace::regnamespace || '.' || stxname || ' on ' || n.nspname || '.' || c.relname AS line
            FROM pg_statistic_ext s JOIN pg_class c ON c.oid = s.stxrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            UNION ALL SELECT 'published ' || schemaname || '.' || tablename FROM pg_publication_tables
            UNION ALL SELECT 'dictionary ' || dictnamespace::regnamespace || '.' || dictname FROM pg_ts_dict WHERE oid >= 16384 AND dictinitoption LIKE '%accept%'
            UNION ALL SELECT 'configuration ' || cfgnamespace::regnamespace || '.' || cfgname FROM pg_ts_config WHERE oid >= 16384 AND oid IN (SELECT mapcfg FROM pg_ts_config_map)) found;
        """;

    [TestMethod]
    public async Task EachUnqualifiedNameIsTheObjectPostgreSqlFinds()
    {
        var databaseName = await CreateDatabaseAsync("g498");
        var directDatabaseName = await CreateDatabaseAsync("g498d");
        var projectDirectory = CreateProjectDirectory("g498", ", \"searchPath\": [\"app\", \"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var directConnectionString = ConnectionStringFor(directDatabaseName);
            var projectFile = ProjectFile(projectDirectory);
            var schema = Schema.Replace("{0}", "g498_pub", StringComparison.Ordinal);
            WriteSchema(projectDirectory, schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            await ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + schema);
            var expected = await ScalarTextAsync(directConnectionString, Found);
            Assert.AreEqual(
                "configuration app.cf|configuration public.cf2|dictionary app.di|dictionary public.di2|published app.t|published public.u|published public.v|statistics app.st on app.t|statistics app.st2 on public.u",
                expected);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Found));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(directDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
