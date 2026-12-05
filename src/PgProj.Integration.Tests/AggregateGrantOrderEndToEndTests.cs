using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-369 against a real server: an aggregate's grants and revokes, declared before it, are written after <c>CREATE AGGREGATE</c>, and when the aggregate is
/// dropped and created again (a changed <c>INITCOND</c>) they are written again, so <c>REVOKE ... FROM PUBLIC</c> still holds. Before the fix the first publish
/// failed (the function did not exist yet), and a recreated aggregate could be run by every role again.
/// </summary>
[TestClass]
public sealed class AggregateGrantOrderEndToEndTests
{
    private const string Grants = """
        CREATE SCHEMA app;
        REVOKE ALL ON FUNCTION app.ag(int) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION app.ag(int) TO g369_reader;

        """;

    private const string Aggregate = "CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int);\n";
    private const string Changed = "CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int, INITCOND = '0');\n";

    private const string PublicCanRun = "SELECT has_function_privilege('public', 'app.ag(int)', 'EXECUTE')::text";
    private const string ReaderCanRun = "SELECT has_function_privilege('g369_reader', 'app.ag(int)', 'EXECUTE')::text";

    [TestMethod]
    public async Task AnAggregatesGrantsComeAfterItAndAreWrittenAgainWhenItIsRecreated()
    {
        await ExecuteAsync(PostgresContainerFixture.ConnectionString, "DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'g369_reader') THEN CREATE ROLE g369_reader; END IF; END $$;");
        var databaseName = await CreateDatabaseAsync("g369");
        var projectDirectory = CreateProjectDirectory("g369");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Grants + Aggregate);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("false", await ScalarTextAsync(connectionString, PublicCanRun));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ReaderCanRun));

            WriteSchema(projectDirectory, Grants + Changed);
            // The aggregate is dropped and created again, so its revoke from PUBLIC is put back, which takes nothing away: no --allow-destructive (G-400 reads the
            // database's revoke, so it is not written as new on an aggregate that exists).
            var recreated = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, recreated.ExitCode, recreated.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT agginitval FROM pg_aggregate WHERE aggfnoid = 'app.ag(int)'::regprocedure"));
            Assert.AreEqual("false", await ScalarTextAsync(connectionString, PublicCanRun));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, ReaderCanRun));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
