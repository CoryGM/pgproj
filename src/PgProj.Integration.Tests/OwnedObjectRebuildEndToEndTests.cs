using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-378 against a real server: a collation, a text search dictionary, and a text search configuration with a stated owner (and a comment) change in a way PostgreSQL cannot
/// alter. Their own <c>OWNER TO</c> is not something that uses them, so each is dropped and created again, then given its owner and comment back; the change converges.
/// Roles are cluster-wide, so the test names its own and drops it last.
/// </summary>
[TestClass]
public sealed class OwnedObjectRebuildEndToEndTests
{
    private static string Schema(string owner, bool changed)
        => $"""
            CREATE SCHEMA app;
            CREATE COLLATION app.co (provider = icu, locale = 'und'{(changed ? ", deterministic = false" : string.Empty)});
            COMMENT ON COLLATION app.co IS 'a collation';
            ALTER COLLATION app.co OWNER TO {owner};
            CREATE TEXT SEARCH DICTIONARY app.d ({(changed ? "TEMPLATE = snowball, Language = english" : "TEMPLATE = simple")});
            COMMENT ON TEXT SEARCH DICTIONARY app.d IS 'a dictionary';
            ALTER TEXT SEARCH DICTIONARY app.d OWNER TO {owner};
            CREATE TEXT SEARCH CONFIGURATION app.c (PARSER = {(changed ? "public.p" : "pg_catalog.\"default\"")});
            COMMENT ON TEXT SEARCH CONFIGURATION app.c IS 'a configuration';
            ALTER TEXT SEARCH CONFIGURATION app.c OWNER TO {owner};
            """;

    private const string Query = """
        SELECT concat_ws('|',
            (SELECT pg_get_userbyid(collowner) || ':' || coalesce(obj_description(oid, 'pg_collation'), '-') || ':' || collisdeterministic FROM pg_collation WHERE collname = 'co'),
            (SELECT pg_get_userbyid(dictowner) || ':' || coalesce(obj_description(oid, 'pg_ts_dict'), '-') || ':' || (SELECT tmplname FROM pg_ts_template WHERE oid = dicttemplate) FROM pg_ts_dict WHERE dictname = 'd'),
            (SELECT pg_get_userbyid(cfgowner) || ':' || coalesce(obj_description(oid, 'pg_ts_config'), '-') || ':' || (SELECT prsname FROM pg_ts_parser WHERE oid = cfgparser) FROM pg_ts_config WHERE cfgname = 'c'));
        """;

    [TestMethod]
    public async Task AnObjectWithAStatedOwnerIsRebuiltAndKeepsItsOwnerAndComment()
    {
        var owner = $"g378_{Guid.NewGuid():N}"[..24];
        var databaseName = await CreateDatabaseAsync("g378");
        var projectDirectory = CreateProjectDirectory("g378");
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {owner} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);

            // pgproj does not model a text search parser; the configuration's new one is the database's own.
            await ExecuteAsync(connectionString, "CREATE TEXT SEARCH PARSER public.p (START = prsd_start, GETTOKEN = prsd_nexttoken, END = prsd_end, LEXTYPES = prsd_lextype);");
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema(owner, changed: false));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual($"{owner}:a collation:true|{owner}:a dictionary:simple|{owner}:a configuration:default", await ScalarTextAsync(connectionString, Query));

            WriteSchema(projectDirectory, Schema(owner, changed: true));
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.IsFalse(changed.Output.Contains("-- TODO", StringComparison.Ordinal), changed.Output);
            Assert.AreEqual($"{owner}:a collation:false|{owner}:a dictionary:snowball|{owner}:a configuration:p", await ScalarTextAsync(connectionString, Query));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {owner};");
            TryDeleteDirectory(projectDirectory);
        }
    }
}
