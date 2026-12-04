using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-401 against a real server: PostgreSQL cannot change the type of a column a generated column uses (<c>0A000</c>). When only the column changed type,
/// <c>publish</c> refused before running anything; when the generated column changed type too, it was taken for one the alter drops or regenerates, and the
/// publish failed on the server. It is now refused the same way, nothing run. A generated column whose expression changes, or that the publish drops, is out
/// of the way, and the column it uses is retyped.
/// </summary>
[TestClass]
public sealed class GeneratedColumnRetypeEndToEndTests
{
    private const string Before = """
        CREATE TABLE public.t (id int PRIMARY KEY, n integer DEFAULT 1, g integer GENERATED ALWAYS AS (n * 2) STORED);
        """;

    private const string Refusal = "The generated column public.t.g is in the way because it uses column public.t.n, which this publish changes";

    private const string ColumnTypes = """
        SELECT string_agg(attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attnum)
        FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attnum > 0 AND NOT attisdropped
        """;

    [TestMethod]
    public async Task AColumnRetypedWithTheGeneratedColumnThatUsesItIsRefusedBeforeAnythingRuns()
    {
        await WithProjectAsync("g401both", async (connectionString, projectDirectory, projectFile) =>
        {
            // The generated column keeps its type: refused, as before.
            WriteSchema(projectDirectory, """
                CREATE TABLE public.t (id int PRIMARY KEY, n bigint DEFAULT 1, g integer GENERATED ALWAYS AS (n * 2) STORED);
                """);
            var keepsItsType = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreNotEqual(0, keepsItsType.ExitCode, keepsItsType.Output);
            StringAssert.Contains(keepsItsType.Output, Refusal, keepsItsType.Output);

            // The generated column changes type too: refused the same way, before anything runs.
            WriteSchema(projectDirectory, """
                CREATE TABLE public.t (id int PRIMARY KEY, n bigint DEFAULT 1, g bigint GENERATED ALWAYS AS (n * 2) STORED);
                """);
            var both = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreNotEqual(0, both.ExitCode, both.Output);
            StringAssert.Contains(both.Output, Refusal, both.Output);
            Assert.DoesNotContain("0A000", both.Output, "refused by pgproj, not failed on the server");
            Assert.AreEqual("id integer, n integer, g integer", await ScalarTextAsync(connectionString, ColumnTypes), "nothing ran");
            Assert.AreEqual("1:5:10", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', id, n, g) FROM public.t"));
        });
    }

    [TestMethod]
    public async Task AColumnUsedByAGeneratedColumnWhoseExpressionChangesIsRetyped()
    {
        await WithProjectAsync("g401expr", async (connectionString, projectDirectory, projectFile) =>
        {
            WriteSchema(projectDirectory, """
                CREATE TABLE public.t (id int PRIMARY KEY, n bigint DEFAULT 1, g bigint GENERATED ALWAYS AS (n * 3) STORED);
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("id integer, n bigint, g bigint", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual("1:5:15", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', id, n, g) FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("ALTER TABLE", again.Output, "a second publish changes nothing");
        });
    }

    [TestMethod]
    public async Task AColumnUsedByAGeneratedColumnThePublishDropsIsRetyped()
    {
        await WithProjectAsync("g401drop", async (connectionString, projectDirectory, projectFile) =>
        {
            WriteSchema(projectDirectory, """
                CREATE TABLE public.t (id int PRIMARY KEY, n bigint DEFAULT 1);
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("id integer, n bigint", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual("1:5", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', id, n) FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    private static async Task WithProjectAsync(string prefix, Func<string, string, string, Task> test)
    {
        var databaseName = await CreateDatabaseAsync(prefix);
        var projectDirectory = CreateProjectDirectory(prefix);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Before);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await ExecuteAsync(connectionString, "INSERT INTO public.t (id, n) VALUES (1, 5);");
            await test(connectionString, projectDirectory, projectFile);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
