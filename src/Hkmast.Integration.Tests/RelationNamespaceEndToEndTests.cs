using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-493 against a real server: a view in app reading s without a schema reads the sequence public.s, the first s on the search path, not the table app.s; it
/// publishes after that sequence and re-diffs empty.
/// </summary>
[TestClass]
public sealed class RelationNamespaceEndToEndTests
{
    [TestMethod]
    public async Task AViewReadsTheSequenceTheSearchPathFindsFirst()
    {
        var databaseName = await CreateDatabaseAsync("g493");
        var projectDirectory = CreateProjectDirectory("g493", ", \"schemas\": [\"public\", \"app\"], \"searchPath\": [\"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE SCHEMA app;
                CREATE TABLE app.s (last_value bigint);
                CREATE VIEW app.v AS SELECT last_value FROM s;
                CREATE SEQUENCE public.s;
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("public.s", await ScalarTextAsync(connectionString, """
                SELECT string_agg(DISTINCT n.nspname || '.' || c.relname, ',') FROM pg_rewrite r JOIN pg_depend d ON d.classid = 'pg_rewrite'::regclass AND d.objid = r.oid
                JOIN pg_class c ON d.refclassid = 'pg_class'::regclass AND c.oid = d.refobjid JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE r.ev_class = 'app.v'::regclass AND c.relname = 's'
                """));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
