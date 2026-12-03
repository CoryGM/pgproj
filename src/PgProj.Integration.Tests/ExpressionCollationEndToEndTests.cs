using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-353 against a real server: objects whose expressions name a project collation, declared before it, are created after it, and when they and the collation
/// are removed together they are dropped first. Before the fix the first publish failed with <c>collation "app.ci" for encoding "UTF8" does not exist</c>.
/// </summary>
[TestClass]
public sealed class ExpressionCollationEndToEndTests
{
    private const string Table = "CREATE SCHEMA app;\nCREATE TABLE app.t (id int, n text);\n";

    private const string Users = """
        CREATE INDEX t_parens_idx ON app.t ((n COLLATE app.ci));
        CREATE INDEX t_deep_idx ON app.t ((lower(n COLLATE app.ci)));
        CREATE INDEX t_partial_idx ON app.t (id) WHERE n COLLATE app.ci <> '';
        CREATE TABLE app.c (n text, CONSTRAINT c_k CHECK (n COLLATE app.ci <> ''));
        CREATE TABLE app.d (n text DEFAULT ('a' COLLATE app.ci));
        CREATE VIEW app.v AS SELECT n COLLATE app.ci AS m FROM app.t;
        CREATE TABLE app.g (n text, m text GENERATED ALWAYS AS (lower(n COLLATE app.ci)) STORED);
        CREATE TABLE app.p (n text) PARTITION BY LIST (n COLLATE app.ci);
        CREATE DOMAIN app.dm AS text CHECK (VALUE COLLATE app.ci <> '');
        CREATE POLICY t_policy ON app.t USING (n COLLATE app.ci <> '');
        CREATE FUNCTION app.touch() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$;
        CREATE TRIGGER t_touch BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.n COLLATE app.ci <> '') EXECUTE FUNCTION app.touch();
        CREATE STATISTICS app.t_stats ON (lower(n COLLATE app.ci)), id FROM app.t;
        CREATE FUNCTION app.same(x text) RETURNS boolean LANGUAGE sql RETURN x COLLATE app.ci = 'a';

        """;

    private const string Collation = "CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);\n";

    [TestMethod]
    public async Task ObjectsAreCreatedAfterAndDroppedBeforeACollationTheirExpressionsName()
    {
        var databaseName = await CreateDatabaseAsync("g353");
        var projectDirectory = CreateProjectDirectory("g353");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Table + Users + Collation);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Table);
            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_collation WHERE collname = 'ci'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ObjectsInTheDatabaseAreDroppedBeforeACollationTheirExpressionsName()
    {
        // The database is set up with plain SQL, so only the drop is pgproj's.
        var databaseName = await CreateDatabaseAsync("g353drop");
        var projectDirectory = CreateProjectDirectory("g353drop");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Table + Collation + Users);
            WriteSchema(projectDirectory, Table);

            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_collation WHERE collname = 'ci'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ACollationInPublicUsedFromAnotherSchemaIsOrderedBothWays()
    {
        // A live database is read with the search path pinned to public, so the index and view come back naming the collation unqualified.
        const string users = "CREATE INDEX t_deep_idx ON app.t ((lower(n COLLATE public.ci)));\nCREATE VIEW app.v AS SELECT n COLLATE public.ci AS m FROM app.t;\n";
        const string collation = "CREATE COLLATION public.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);\n";
        var databaseName = await CreateDatabaseAsync("g353pub");
        var projectDirectory = CreateProjectDirectory("g353pub");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Table + users + collation);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Table);
            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_collation WHERE collname = 'ci'"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
