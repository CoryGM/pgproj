using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-355 against a real server: a collation name is compared as PostgreSQL resolves it. An object in the database that uses another collation named alike (one
/// differing only in case, or in schema) is found and corrected, where before <c>diff</c> reported nothing; and the forms that name one collation two ways (a
/// built-in with or without <c>pg_catalog</c>, a <c>public</c> collation the live read prints unqualified, an unqualified name the search path finds) converge.
/// </summary>
[TestClass]
public sealed class CollationNameResolutionEndToEndTests
{
    private const string Collations = """
        CREATE SCHEMA app;
        CREATE SCHEMA other;
        CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
        CREATE COLLATION app."CI" (provider = icu, locale = 'und', deterministic = true);
        CREATE COLLATION other.ci (provider = icu, locale = 'und', deterministic = true);
        CREATE COLLATION public.pci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);

        """;

    // What each object uses in the project, and the collation named alike that the database has instead.
    [TestMethod]
    [DataRow("CREATE TABLE app.t (n text); CREATE INDEX t_idx ON app.t (n COLLATE {0});", "app.ci", "app.\"CI\"")]
    [DataRow("CREATE TABLE app.t (n text); CREATE INDEX t_idx ON app.t (n COLLATE {0});", "ci", "other.ci")]
    [DataRow("CREATE TABLE app.t (n text, CONSTRAINT t_ex EXCLUDE USING btree (n COLLATE {0} WITH =));", "app.ci", "app.\"CI\"")]
    [DataRow("CREATE DOMAIN app.d AS text COLLATE {0};", "app.ci", "app.\"CI\"")]
    [DataRow("CREATE DOMAIN app.d AS text COLLATE {0};", "ci", "other.ci")]
    [DataRow("CREATE TYPE app.pair AS (n text COLLATE {0});", "app.ci", "app.\"CI\"")]
    [DataRow("CREATE TYPE app.pair AS (n text COLLATE {0});", "ci", "other.ci")]
    public async Task AnObjectUsingACollationNamedAlikeIsFoundAndCorrected(string template, string project, string database)
        => await FindAsync(template, project, database, correct: true);

    // A column whose collation alone changes is found; publish does not yet alter it, a separate gap (G-356).
    [TestMethod]
    [DataRow("CREATE TABLE app.t (n text COLLATE {0});", "app.ci", "app.\"CI\"")]
    [DataRow("CREATE TABLE app.t (n text COLLATE {0});", "ci", "other.ci")]
    public async Task AColumnUsingACollationNamedAlikeIsFound(string template, string project, string database)
        => await FindAsync(template, project, database, correct: false);

    // A partition key cannot be altered, so its change is refused, as any partition key change is, rather than published as nothing.
    [TestMethod]
    [DataRow("app.ci", "app.\"CI\"")]
    [DataRow("ci", "other.ci")]
    public async Task APartitionKeyUsingACollationNamedAlikeIsFoundAndRefused(string project, string database)
        => await FindAsync("CREATE TABLE app.t (n text) PARTITION BY LIST (n COLLATE {0});", project, database, correct: false, refused: true);

    private static async Task FindAsync(string template, string project, string database, bool correct, bool refused = false)
    {
        var databaseName = await CreateDatabaseAsync("g355");
        var projectDirectory = CreateProjectDirectory("g355", ", \"searchPath\": [\"app\", \"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Collations + string.Format(System.Globalization.CultureInfo.InvariantCulture, template, database));
            WriteSchema(projectDirectory, Collations + string.Format(System.Globalization.CultureInfo.InvariantCulture, template, project) + "\n");

            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            if (refused)
            {
                var refusal = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
                Assert.AreEqual(1, refusal.ExitCode, refusal.Output);
                StringAssert.Contains(refusal.Output, "app.t");
            }

            if (!correct)
            {
                return;
            }

            var corrected = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, corrected.ExitCode, corrected.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task OneCollationNamedTwoWaysConverges()
    {
        // Each object names its collation another way than the live read prints it.
        const string users = """
            CREATE TABLE app.t (
                a text COLLATE ci,
                b text COLLATE app."CI",
                c text COLLATE "C",
                d text COLLATE pg_catalog."POSIX",
                e text COLLATE pci,
                f text COLLATE public.pci,
                CONSTRAINT t_ex EXCLUDE USING btree (a COLLATE app."CI" WITH =, c COLLATE pg_catalog."C" WITH =));
            CREATE INDEX t_a_idx ON app.t (a COLLATE ci, e COLLATE pci);
            CREATE INDEX t_b_idx ON app.t (b COLLATE app."CI");
            CREATE DOMAIN app.d1 AS text COLLATE ci;
            CREATE DOMAIN app.d2 AS text COLLATE app."CI";
            CREATE DOMAIN app.d3 AS text COLLATE pci;
            CREATE INDEX t_c_idx ON app.t (c COLLATE public.pci);
            CREATE TABLE app.p (n text) PARTITION BY LIST (n COLLATE app."CI");
            CREATE TABLE app.q (n text) PARTITION BY LIST (n COLLATE ci);
            CREATE TABLE app.r (n text) PARTITION BY LIST (n COLLATE public.pci);
            CREATE TYPE app.pair AS (x text COLLATE app."CI", y text COLLATE "C", z text COLLATE ci, w text COLLATE pci);

            """;
        var databaseName = await CreateDatabaseAsync("g355c");
        var projectDirectory = CreateProjectDirectory("g355c", ", \"searchPath\": [\"app\", \"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Collations + users);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(
                "a:ci b:CI c:C d:POSIX e:pci f:pci",
                await ScalarTextAsync(connectionString, "SELECT string_agg(a.attname || ':' || c.collname, ' ' ORDER BY a.attname) FROM pg_attribute a JOIN pg_collation c ON c.oid = a.attcollation WHERE a.attrelid = 'app.t'::regclass AND a.attnum > 0"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
