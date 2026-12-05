using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-397 against a real server: <c>CREATE COLLATION ... FROM</c> is modeled. PostgreSQL stores the source's settings (provider, locale or <c>collcollate</c> and
/// <c>collctype</c>, determinism, rules) in the copy and never the <c>FROM</c>, so a copy of a built-in collation, of an ICU one, of one of the project's, and a copy of a
/// copy deploy in order, are compared by those settings and converge, behave as their source on data, round-trip through <c>init</c>, and equal the same settings written out.
/// </summary>
[TestClass]
public sealed class CollationFromEndToEndTests
{
    private const string Settings = """
        SELECT string_agg(c.collname || ':' || CASE c.collprovider::text WHEN 'i' THEN 'icu' WHEN 'b' THEN 'builtin' ELSE 'libc' END
            || ':' || coalesce(to_jsonb(c) ->> 'colllocale', to_jsonb(c) ->> 'colliculocale', to_jsonb(c) ->> 'collcollate', '')
            || ':' || CASE c.collprovider::text WHEN 'c' THEN coalesce(to_jsonb(c) ->> 'collctype', '') ELSE '' END || ':' || c.collisdeterministic::text, '|' ORDER BY c.collname)
        FROM pg_collation c JOIN pg_namespace n ON n.oid = c.collnamespace WHERE n.nspname = 'app';
        """;

    private static string Schema(string cSource = "\"C\"")
        => $"""
            CREATE TABLE app.t (id int PRIMARY KEY, n text COLLATE app.copy2, m text COLLATE app.c);
            CREATE COLLATION app.copy2 FROM app.copy;
            CREATE COLLATION app.copy FROM app.src;
            CREATE COLLATION app.src (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            CREATE COLLATION app.c FROM {cSource};
            CREATE COLLATION app.posix FROM pg_catalog."POSIX";
            CREATE COLLATION app.en FROM "en-US-x-icu";
            CREATE SCHEMA app;
            """;

    [TestMethod]
    public async Task CopiesDeployInOrderConvergeBehaveAsTheirSourceAndRoundTripThroughInit()
    {
        var databaseName = await CreateDatabaseAsync("g397");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g397s");
        var projectDirectory = CreateProjectDirectory("g397");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema());

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "No diagnostics.");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            // The server stored the source's settings.
            var settings = await ScalarTextAsync(connectionString, Settings);
            StringAssert.Contains(settings, "c:libc:C:C:true");
            StringAssert.Contains(settings, "posix:libc:POSIX:POSIX:true");
            StringAssert.Contains(settings, "en:icu:en-US::true");
            StringAssert.Contains(settings, "copy:icu:und-u-ks-level2::false");
            StringAssert.Contains(settings, "copy2:icu:und-u-ks-level2::false");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            var second = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.IsFalse(second.Output.Contains("COLLATION", StringComparison.Ordinal), second.Output);

            // With data: the copy of the case-insensitive ICU collation finds 'B' for 'b' (a deterministic one would find none), the copy of "C" orders by byte value.
            await ExecuteAsync(connectionString, "INSERT INTO app.t (id, n, m) VALUES (1, 'a', 'b'), (2, 'B', 'A'), (3, 'C', 'a');");
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*) FROM app.t WHERE n = 'b'"));
            Assert.AreEqual("A,a,b", await ScalarTextAsync(connectionString, "SELECT string_agg(m, ',' ORDER BY m) FROM app.t"));

            // Round trip through init: the live collations are written out with their settings, and deploy the same into a second database.
            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", Path.Combine(scaffoldDirectory, "pgproj.json"));
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(Path.Combine(scaffoldDirectory, "pgproj.json"), connectionString);
            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var deployedScaffold = await RunAsync("publish", "--project", Path.Combine(scaffoldDirectory, "pgproj.json"), "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, deployedScaffold.ExitCode, deployedScaffold.Output);
            Assert.AreEqual(settings, await ScalarTextAsync(scaffoldConnectionString, Settings));
            await AssertDiffIsEmptyAsync(projectFile, scaffoldConnectionString);

            // A different source is a change; one something uses is not carried out, and says so before it runs anything.
            WriteSchema(projectDirectory, Schema("\"POSIX\""));
            var preview = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            StringAssert.Contains(preview.Output, "-- TODO: The collation app.c changed");
            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(1, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "[Collation] app.c");
            Assert.AreEqual(settings, await ScalarTextAsync(connectionString, Settings));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ACopyEqualsTheSameSettingsWrittenOutAndTheOtherWayRound()
    {
        var databaseName = await CreateDatabaseAsync("g397e");
        var projectDirectory = CreateProjectDirectory("g397e");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE SCHEMA app; CREATE COLLATION app.c (provider = libc, locale = 'C'); CREATE COLLATION app.d (provider = libc, lc_collate = 'POSIX', lc_ctype = 'POSIX');");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            // The same collations written as copies are no change: nothing is dropped or created.
            WriteSchema(projectDirectory, "CREATE SCHEMA app; CREATE COLLATION app.c FROM \"C\"; CREATE COLLATION app.d FROM \"POSIX\";");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // And a database made from copies equals the settings written out.
            var other = await CreateDatabaseAsync("g397f");
            try
            {
                var otherConnection = ConnectionStringFor(other);
                var deployed = await RunAsync("publish", "--project", projectFile, "--target-connection", otherConnection, "--execute");
                Assert.AreEqual(0, deployed.ExitCode, deployed.Output);
                WriteSchema(projectDirectory, "CREATE SCHEMA app; CREATE COLLATION app.c (provider = libc, locale = 'C'); CREATE COLLATION app.d (provider = libc, lc_collate = 'POSIX', lc_ctype = 'POSIX');");
                await AssertDiffIsEmptyAsync(projectFile, otherConnection);
            }
            finally
            {
                await DropDatabaseAsync(other);
            }
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 17)]
    public async Task ACopyOfABuiltinProviderCollationConverges()
    {
        var databaseName = await CreateDatabaseAsync("g397b");
        var projectDirectory = CreateProjectDirectory("g397b");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE SCHEMA app; CREATE COLLATION app.u FROM pg_c_utf8; CREATE COLLATION app.ucs FROM ucs_basic;");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            StringAssert.Contains(await ScalarTextAsync(connectionString, Settings), "u:builtin:C.UTF-8::true");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task TheDefaultCollationCannotBeCopiedAndBuildSaysSo()
    {
        var projectDirectory = CreateProjectDirectory("g397d");
        try
        {
            WriteSchema(projectDirectory, "CREATE SCHEMA app; CREATE COLLATION app.d FROM \"default\";");

            var built = await RunAsync("build", "--project", ProjectFile(projectDirectory));

            Assert.AreNotEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "cannot copy the collation \"default\"");
        }
        finally
        {
            TryDeleteDirectory(projectDirectory);
        }
    }
}
