using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-373 against a real server: objects that name another in a literal PostgreSQL resolves at <c>CREATE</c>, an unqualified <c>nextval('s')</c> of a sequence in
/// <c>public</c>, and <c>::regclass</c>, <c>::regtype</c>, <c>::regproc</c> and <c>::regprocedure</c> literals, each declared before what it names, are created
/// after it and dropped before it. Before the fix the first publish failed with <c>relation "s" does not exist</c> and the like.
/// </summary>
[TestClass]
public sealed class NamedByLiteralOrderEndToEndTests
{
    private const string Schema = "CREATE SCHEMA app;\n";

    private const string Users = """
        CREATE VIEW app.v_seq AS SELECT nextval('s') AS n;
        CREATE TABLE app.t_seq (n bigint DEFAULT nextval('s'));
        CREATE TABLE app.t_class (r regclass DEFAULT 'app.t2'::regclass);
        CREATE VIEW app.v_type AS SELECT 'app.mood'::regtype AS t;
        CREATE VIEW app.v_proc AS SELECT 'app.f1'::regproc AS p;
        CREATE TABLE app.t_procedure (p regprocedure DEFAULT 'app.f1(int)'::regprocedure);
        CREATE TABLE app.t_generated (id int, o oid GENERATED ALWAYS AS (('app.s2'::regclass)::oid) STORED);

        """;

    private const string Used = """
        CREATE SEQUENCE s;
        CREATE TABLE app.t2 (id int);
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE FUNCTION app.f1(x int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT x';
        CREATE SEQUENCE app.s2;

        """;

    [TestMethod]
    public async Task ObjectsAreCreatedAfterAndDroppedBeforeWhatTheirLiteralsName()
    {
        var databaseName = await CreateDatabaseAsync("g373");
        var projectDirectory = CreateProjectDirectory("g373");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema + Users + Used);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("7", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'app' AND (c.relname LIKE 'v\\_%' OR c.relname LIKE 't\\_%')"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Schema);
            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname IN ('app', 'public') AND c.relkind IN ('r', 'v', 'S')"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
