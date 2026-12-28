using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-500 against a real server: with the search path <c>app, public</c>, a mapping's dictionary and the source of a <c>COPY</c> written without a schema are the ones PostgreSQL
/// itself finds when it runs the same statements, whatever schema the configuration is in, and the project re-diffs empty. And the names hkmast takes for PostgreSQL's own are.
/// </summary>
[TestClass]
public sealed class SearchPathTextSearchNameEndToEndTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE TEXT SEARCH DICTIONARY public.di (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY app.di (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY app.di2 (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY public.di3 (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY app.simple (TEMPLATE = simple);
        CREATE TEXT SEARCH CONFIGURATION public.src (PARSER = default);
        ALTER TEXT SEARCH CONFIGURATION public.src ADD MAPPING FOR email WITH public.di;
        CREATE TEXT SEARCH CONFIGURATION app.src (COPY = src);
        ALTER TEXT SEARCH CONFIGURATION app.src ADD MAPPING FOR url WITH simple;
        CREATE TEXT SEARCH CONFIGURATION public.cf (PARSER = default);
        ALTER TEXT SEARCH CONFIGURATION public.cf ADD MAPPING FOR word WITH di, di2, di3, simple, english_stem;
        CREATE TEXT SEARCH CONFIGURATION public.cp (COPY = src);
        """;

    private const string Mapped = """
        SELECT string_agg(line, '|' ORDER BY line COLLATE "C") FROM (
            SELECT c.cfgnamespace::regnamespace || '.' || c.cfgname || ' ' || t.alias || '=' || string_agg(d.dictnamespace::regnamespace || '.' || d.dictname, ',' ORDER BY m.mapseqno) AS line
            FROM pg_ts_config_map m JOIN pg_ts_config c ON c.oid = m.mapcfg JOIN pg_ts_dict d ON d.oid = m.mapdict
            CROSS JOIN LATERAL ts_token_type(c.cfgparser) t
            WHERE c.oid >= 16384 AND t.tokid = m.maptokentype
            GROUP BY c.cfgnamespace, c.cfgname, t.alias) mapped;
        """;

    [TestMethod]
    public async Task EachUnqualifiedNameIsTheObjectPostgreSqlFinds()
    {
        var databaseName = await CreateDatabaseAsync("g500");
        var directDatabaseName = await CreateDatabaseAsync("g500d");
        var projectDirectory = CreateProjectDirectory("g500", ", \"searchPath\": [\"app\", \"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var directConnectionString = ConnectionStringFor(directDatabaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            await ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + Schema);
            var expected = await ScalarTextAsync(directConnectionString, Mapped);
            Assert.AreEqual(
                "app.src email=public.di|app.src url=pg_catalog.simple|public.cf word=app.di,app.di2,public.di3,pg_catalog.simple,pg_catalog.english_stem|public.cp email=public.di|public.cp url=pg_catalog.simple|public.src email=public.di",
                expected);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Mapped));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(directDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task TheBuiltInNamesAreTheServersOwn()
    {
        var connectionString = PostgresContainerFixture.ConnectionString;
        var configurations = await ScalarTextAsync(connectionString, "SELECT string_agg(cfgname, ',' ORDER BY cfgname) FROM pg_ts_config WHERE cfgnamespace = 'pg_catalog'::regnamespace AND cfgname <> 'estonian';");
        var dictionaries = await ScalarTextAsync(connectionString, "SELECT string_agg(dictname, ',' ORDER BY dictname) FROM pg_ts_dict WHERE dictnamespace = 'pg_catalog'::regnamespace AND dictname <> 'estonian_stem';");

        foreach (var (names, dictionary) in new[] { (configurations, false), (dictionaries, true) })
        {
            var shipped = names!.Split(',');
            Assert.HasCount(29, shipped, names);
            Assert.IsEmpty(shipped.Where(name => !Hkmast.Semantics.TextSearchNames.IsBuiltIn(name, dictionary)));
        }
    }
}
