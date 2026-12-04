using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-370 against a real server: routines whose parameter defaults name a function, a type, a sequence, a collation, an operator, and a text search
/// configuration, each declared before what it names, are created after those objects, and dropped before them. Before the fix the first publish
/// failed, as PostgreSQL resolves a parameter's default when the routine is created.
/// </summary>
[TestClass]
public sealed class RoutineParameterDefaultOrderEndToEndTests
{
    private const string Schema = "CREATE SCHEMA app;\n";

    private const string Users = """
        CREATE FUNCTION app.f_call(x int DEFAULT app.f1(1)) RETURNS int LANGUAGE sql AS 'SELECT x';
        CREATE FUNCTION app.f_type(x text DEFAULT ('a'::app.mood)::text) RETURNS text LANGUAGE plpgsql AS $$BEGIN RETURN x; END$$;
        CREATE FUNCTION app.f_seq(x bigint DEFAULT nextval('app.s')) RETURNS bigint LANGUAGE sql AS 'SELECT x';
        CREATE FUNCTION app.f_collation(x text DEFAULT ('a' COLLATE app.ci)) RETURNS text LANGUAGE sql AS 'SELECT x';
        CREATE FUNCTION app.f_operator(x boolean DEFAULT (1 OPERATOR(app.===) 1)) RETURNS boolean LANGUAGE sql AS 'SELECT x';
        CREATE FUNCTION app.f_config(x tsvector DEFAULT to_tsvector('app.cfg'::regconfig, 'a')) RETURNS tsvector LANGUAGE sql AS 'SELECT x';
        CREATE PROCEDURE app.p_call(x int DEFAULT app.f1(1)) LANGUAGE sql AS 'SELECT 1';

        """;

    private const string Used = """
        CREATE FUNCTION app.f1(x int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT x';
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE SEQUENCE app.s;
        CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
        CREATE FUNCTION app.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b';
        CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.same);
        CREATE TEXT SEARCH CONFIGURATION app.cfg (COPY = pg_catalog.simple);

        """;

    [TestMethod]
    public async Task RoutinesAreCreatedAfterAndDroppedBeforeWhatTheirParameterDefaultsName()
    {
        var databaseName = await CreateDatabaseAsync("g370");
        var projectDirectory = CreateProjectDirectory("g370");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema + Users + Used);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("7", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_proc WHERE proname LIKE 'f\\_%' OR proname = 'p_call'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Schema);
            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'app'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
