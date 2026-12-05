using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-380 against a real server: two adjustments the live loader makes to a catalog definition looked for words in its text, quotes and strings included.
/// A unique constraint's <c>WITH (fillfactor=...)</c> went inside a quoted column name holding <c> DEFERRABLE</c>, and a trigger's function was qualified
/// inside a string argument holding <c>EXECUTE FUNCTION x(</c>, the real call left as it was; both were reported changed after every publish. And
/// <c>publish --concurrently</c> changed a string in the predicate of a new partition's index that held <c>CREATE INDEX </c>.
/// </summary>
[TestClass]
public sealed class LiveTextRewriteQuotingEndToEndTests
{
    private const string Sql = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (id int PRIMARY KEY, "a DEFERRABLE" int, "b INITIALLY" int,
            CONSTRAINT t_u UNIQUE ("a DEFERRABLE") WITH (fillfactor = 70),
            CONSTRAINT t_u2 UNIQUE ("b INITIALLY") WITH (fillfactor = 60) DEFERRABLE INITIALLY DEFERRED);
        CREATE FUNCTION app.audit() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER t_audit BEFORE INSERT ON app.t FOR EACH ROW EXECUTE FUNCTION app.audit('EXECUTE FUNCTION x(', 'it''s');
        """;

    [TestMethod]
    public async Task AQuotedColumnWithAKeywordAndATriggerArgumentLikeTheCallConverge()
    {
        var databaseName = await CreateDatabaseAsync("g380");
        var secondDatabase = await CreateDatabaseAsync("g380b");
        var projectDirectory = CreateProjectDirectory("g380");
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), "pgproj-g380-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("{fillfactor=70}|{fillfactor=60}", await ScalarTextAsync(connectionString, "select string_agg(c.reloptions::text, '|' order by c.relname) from pg_class c where c.relname in ('t_u', 't_u2')"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("DROP", again.Output, again.Output);

            // init reads the same definitions, and its project creates the same objects in a second database.
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--project", scaffoldProject, "--source-connection", connectionString);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);
            var secondConnection = ConnectionStringFor(secondDatabase);
            var copied = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", secondConnection, "--execute");
            Assert.AreEqual(0, copied.ExitCode, copied.Output);
            await AssertDiffIsEmptyAsync(projectFile, secondConnection);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(secondDatabase);
            TryDeleteDirectory(projectDirectory);
            TryDeleteDirectory(scaffoldDirectory);
        }
    }

    [TestMethod]
    public async Task ANewPartitionsIndexKeepsAPredicateHoldingTheStatementsWords()
    {
        var databaseName = await CreateDatabaseAsync("g380c");
        var projectDirectory = CreateProjectDirectory("g380c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string Partitioned = """
                CREATE TABLE public.p (id integer NOT NULL, v text) PARTITION BY RANGE (id);
                CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (100);

                """;
            WriteSchema(projectDirectory, Partitioned);
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);

            WriteSchema(projectDirectory, Partitioned + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);\nCREATE INDEX p_v ON public.p (v) WHERE v <> 'CREATE INDEX ';\n");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--concurrently");

            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(
                "(v <> 'CREATE INDEX '::text)",
                await ScalarTextAsync(connectionString, "select pg_get_expr(i.indpred, i.indrelid) from pg_index i where i.indrelid = 'public.p2'::regclass"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
