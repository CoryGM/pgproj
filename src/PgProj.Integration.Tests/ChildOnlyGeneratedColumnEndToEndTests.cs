using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-406 against a real server, on PostgreSQL 14 and 15, which allow a child's column to be generated while the parent's column it merges with is plain (16 and later refuse it).
/// The live read took every generated column with an inherited parent for one that only repeats its parent's expression, so the child's own expression was never read back:
/// <c>init</c> wrote a plain column and a project that stated it showed a change on every <c>diff</c>.
/// </summary>
[TestClass]
public sealed class ChildOnlyGeneratedColumnEndToEndTests
{
    private const string Schema = """
        CREATE TABLE public.gtest_normal (a int, b int);
        CREATE TABLE public.gtest_normal_child (a int, b int GENERATED ALWAYS AS (a * 2) STORED) INHERITS (public.gtest_normal);
        """;

    private const string Query = """
        SELECT string_agg(c.relname || '.' || a.attname || ':' || a.attgenerated::text, '|' ORDER BY c.relname, a.attname)
        FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
        WHERE c.relname IN ('gtest_normal', 'gtest_normal_child') AND c.relnamespace = 'public'::regnamespace;
        """;

    [TestMethod]
    [PostgreSqlVersion(Maximum = 15)]
    public async Task AChildsOwnGeneratedColumnOverAPlainParentColumnPublishesConvergesAndRoundTripsThroughInit()
    {
        var databaseName = await CreateDatabaseAsync("g406");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g406s");
        var projectDirectory = CreateProjectDirectory("g406");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            var generated = await ScalarTextAsync(connectionString, Query);
            StringAssert.Contains(generated, "gtest_normal_child.b:s");
            StringAssert.Contains(generated, "gtest_normal.b:|", "the parent's column stays plain");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.AreEqual(generated, await ScalarTextAsync(connectionString, Query));

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            var childFile = Directory.EnumerateFiles(scaffoldDirectory, "*.sql", SearchOption.AllDirectories)
                .Single(file => File.ReadAllText(file).Contains("CREATE TABLE public.gtest_normal_child", StringComparison.Ordinal));
            StringAssert.Contains(File.ReadAllText(childFile), "GENERATED ALWAYS AS", "init scaffolds the child's expression");
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);

            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var deployedScaffold = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, deployedScaffold.ExitCode, "the scaffold did not publish.\n" + deployedScaffold.Output);
            Assert.AreEqual(generated, await ScalarTextAsync(scaffoldConnectionString, Query));
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
