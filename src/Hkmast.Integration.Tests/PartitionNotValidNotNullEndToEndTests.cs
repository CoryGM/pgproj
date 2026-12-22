using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-467 against a real server (approved 2026-12-22). A partition's <c>NOT NULL ... NOT VALID</c> was left out of the script and of the database's model: the
/// attached form never converged, and the <c>PARTITION OF</c> form was dropped with a warning and passed on 14 to 17. Now each is deployed on 18, read back,
/// and leaves <c>diff</c> empty; older servers refuse the project before anything runs.
/// </summary>
[TestClass]
public sealed class PartitionNotValidNotNullEndToEndTests
{
    private const string Parent = "CREATE TABLE public.p (id int, k int) PARTITION BY RANGE (k);\n";

    private const string Attached = Parent + "CREATE TABLE public.a2 (id int, k int);\nALTER TABLE public.p ATTACH PARTITION public.a2 FOR VALUES FROM (0) TO (10);\n"
        + "ALTER TABLE public.a2 ADD CONSTRAINT a2_nn NOT NULL id NOT VALID;\n";

    private const string PartitionOf = Parent + "CREATE TABLE public.a2 PARTITION OF public.p FOR VALUES FROM (0) TO (10);\n"
        + "ALTER TABLE public.a2 ADD CONSTRAINT a2_nn NOT NULL id NOT VALID;\n";

    [TestMethod]
    [PostgreSqlVersion(Minimum = 18)]
    [DataRow("g467a", Attached)]
    [DataRow("g467b", PartitionOf)]
    public async Task APartitionsNotValidNotNullIsDeployedAndReadBack(string name, string schema)
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(name);
        try
        {
            WriteSchema(projectDirectory, schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("a2_nn|false", await ScalarTextAsync(connectionString, "SELECT conname || '|' || convalidated::text FROM pg_constraint WHERE conrelid = 'public.a2'::regclass AND contype = 'n'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // Read back from the database too: a project without it sees it to drop.
            WriteSchema(projectDirectory, schema.Replace("ALTER TABLE public.a2 ADD CONSTRAINT a2_nn NOT NULL id NOT VALID;\n", string.Empty, StringComparison.Ordinal));
            var diffed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.DoesNotContain("Modified: 0", diffed.Output, StringComparison.Ordinal);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Maximum = 17)]
    [DataRow("g467c", Attached)]
    [DataRow("g467d", PartitionOf)]
    public async Task APartitionsNotValidNotNullIsRefusedBefore18(string name, string schema)
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(name);
        try
        {
            WriteSchema(projectDirectory, schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, published.ExitCode, published.Output);
            Assert.Contains("NOT VALID NOT NULL on column 'public.a2.id' (needs PostgreSQL 18)", published.Output, StringComparison.Ordinal);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_class WHERE relname IN ('p', 'a2')"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static async Task<(string DatabaseName, string ProjectDirectory, string ConnectionString, string ProjectFile)> StartAsync(string name)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        return (databaseName, projectDirectory, ConnectionStringFor(databaseName), ProjectFile(projectDirectory));
    }
}
