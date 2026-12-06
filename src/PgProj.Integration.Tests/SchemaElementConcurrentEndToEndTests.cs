using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-416 against a real server, the two cases G-415 left. PostgreSQL creates each element of <c>CREATE SCHEMA s ...</c> with <c>s</c> first on the search path, so a
/// name the element writes without a schema is found in <c>s</c> before <c>public</c>. Here a function <c>f</c> and a collation <c>c</c> are in both schemas.
/// <list type="bullet">
/// <item><c>publish --concurrently</c> builds an element's index after the commit, on a table the database already has: it must bind <c>f</c> to <c>s.f</c>, as the
/// transaction's statements do, not to <c>public.f</c> that the session's path reaches.</item>
/// <item>An element column's <c>COLLATE c</c> is <c>s.c</c>: the column is created with it, and the comparison reads the deployed column as the project's, not as a change.</item>
/// </list>
/// </summary>
[TestClass]
public sealed class SchemaElementConcurrentEndToEndTests
{
    private const string Objects = """
        CREATE COLLATION public.c (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
        CREATE COLLATION s.c (provider = icu, locale = 'und', deterministic = true);
        CREATE FUNCTION public.f(text) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT $1';
        CREATE FUNCTION s.f(text) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT lower($1)';
        """;

    private const string Table = """
        CREATE SCHEMA s
            CREATE TABLE t (id int PRIMARY KEY, v text COLLATE c)
        """;

    private const string Index = """

            CREATE INDEX t_f ON t (f(v)) WHERE f(v) <> ''
        """;

    private const string IndexBinding = "SELECT string_agg(DISTINCT refobjid::regprocedure::text, ',') FROM pg_depend WHERE objid = 's.t_f'::regclass AND refclassid = 'pg_proc'::regclass";

    private const string ColumnCollationSchema = """
        SELECT n.nspname FROM pg_attribute a JOIN pg_collation c ON c.oid = a.attcollation JOIN pg_namespace n ON n.oid = c.collnamespace
        WHERE a.attrelid = 's.t'::regclass AND a.attname = 'v'
        """;

    [TestMethod]
    public async Task ConcurrentlyBuiltIndexOfAnElement_IsBoundToTheSchemasFunction_AndTheColumnUsesTheSchemasCollation()
    {
        var databaseName = await CreateDatabaseAsync("g416");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g416_init");
        var projectDirectory = CreateProjectDirectory("g416");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);

            // The table first, with rows in it, so the index is one for a table the database already has: --concurrently builds it after the commit.
            WriteSchema(projectDirectory, Objects + Table + ";");
            var created = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--concurrently");
            Assert.AreEqual(0, created.ExitCode, "the first publish failed.\n" + created.Output);
            Assert.AreEqual("s", await ScalarTextAsync(connectionString, ColumnCollationSchema), "COLLATE c written in CREATE SCHEMA s is s.c");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await ExecuteAsync(connectionString, "INSERT INTO s.t SELECT g, 'Val' || g FROM generate_series(1, 500) g;");

            WriteSchema(projectDirectory, Objects + Table + Index + ";");
            var dryRun = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--concurrently", "--dry-run");
            Assert.AreEqual(0, dryRun.ExitCode, dryRun.Output);
            var marker = dryRun.Output.IndexOf(PgProj.Deploy.ConcurrentPublishPlan.Marker, StringComparison.Ordinal);
            var enter = dryRun.Output.IndexOf("SET search_path TO s, public;", marker, StringComparison.Ordinal);
            var build = dryRun.Output.IndexOf("CREATE INDEX CONCURRENTLY \"t_f\"", StringComparison.Ordinal);
            var leave = dryRun.Output.IndexOf("RESET search_path;", build, StringComparison.Ordinal);
            Assert.IsTrue(marker > 0 && enter > marker && build > enter && leave > build, dryRun.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--concurrently");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            StringAssert.Contains(published.Output, "build index s.t_f concurrently");

            // Read with the default search path: a function in s prints with its schema, one in public without.
            Assert.AreEqual("s.f(text)", await ScalarTextAsync(connectionString, IndexBinding), "the index is bound to s.f, not to public.f");
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_index WHERE NOT indisvalid"));
            Assert.AreEqual("s", await ScalarTextAsync(connectionString, ColumnCollationSchema));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // The session's path was put back: a second run has nothing to deploy.
            var scriptPath = Path.Combine(projectDirectory, "second.sql");
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--concurrently", "--output", scriptPath);
            Assert.AreEqual(0, again.ExitCode, again.Output);
            var secondScript = File.Exists(scriptPath) ? await File.ReadAllTextAsync(scriptPath) : string.Empty;
            Assert.DoesNotContain("CREATE", secondScript, StringComparison.Ordinal);
            Assert.DoesNotContain("ALTER", secondScript, StringComparison.Ordinal);

            // The same objects written as statements of their own, each name qualified, are the same database.
            WriteSchema(projectDirectory, Objects + """
                CREATE SCHEMA s;
                CREATE TABLE s.t (id int PRIMARY KEY, v text COLLATE s.c);
                CREATE INDEX t_f ON s.t (s.f(v)) WHERE s.f(v) <> '';
                """);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A round trip through init into a second database.
            WriteSchema(projectDirectory, Objects + Table + Index + ";");
            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);
            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var deployed = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, deployed.ExitCode, deployed.Output);
            Assert.AreEqual("s.f(text)", await ScalarTextAsync(scaffoldConnectionString, IndexBinding));
            Assert.AreEqual("s", await ScalarTextAsync(scaffoldConnectionString, ColumnCollationSchema));
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AProjectsSearchPathIsPutBackAfterTheConcurrentIndex()
    {
        // With a searchPath of app, public, the element's index is built on s, app, public and the session goes back to app, public: the next statement of the run
        // (and a second run) resolves as before. app has an f too, which comes before public's.
        var databaseName = await CreateDatabaseAsync("g416p");
        var projectDirectory = CreateProjectDirectory("g416p", ", \"searchPath\": [\"app\", \"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string app = "CREATE SCHEMA app; CREATE FUNCTION app.f(text) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT upper($1)';\n";
            WriteSchema(projectDirectory, app + Objects + Table + ";");
            var created = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--concurrently");
            Assert.AreEqual(0, created.ExitCode, created.Output);
            await ExecuteAsync(connectionString, "INSERT INTO s.t SELECT g, 'Val' || g FROM generate_series(1, 100) g;");

            WriteSchema(projectDirectory, app + Objects + Table + Index + ";");
            var dryRun = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--concurrently", "--dry-run");
            var marker = dryRun.Output.IndexOf(PgProj.Deploy.ConcurrentPublishPlan.Marker, StringComparison.Ordinal);
            Assert.IsGreaterThan(0, marker, dryRun.Output);
            var afterMarker = dryRun.Output[marker..];
            StringAssert.Contains(afterMarker, "SET search_path TO s, app, public;");
            StringAssert.Contains(afterMarker, "SET search_path TO app, public;");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--concurrently");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("s.f(text)", await ScalarTextAsync(connectionString, IndexBinding), "the index is bound to s.f, not to app.f or public.f");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
