using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-396 against a real server: a partition key column with capital letters is published quoted, so the table is partitioned by that column (before, publish failed with
/// "column code does not exist", or partitioned by another column of the lower-case name), the rows reach the right partition, and the project converges and scaffolds.
/// </summary>
[TestClass]
public sealed class PartitionKeyColumnQuotingEndToEndTests
{
    [TestMethod]
    public async Task AKeyColumnWithCapitalsIsPublishedQuotedAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g396");
        var projectDirectory = CreateProjectDirectory("g396");
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), "pgproj-g396-init-" + Guid.NewGuid().ToString("N"));
        var secondDatabase = await CreateDatabaseAsync("g396b");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            // "code" (lower case) is a second column, so a key that names the wrong one is not an error but a wrong partitioning.
            WriteSchema(projectDirectory, """
                CREATE TABLE public.p ("Code" int, code int, "Sub Code" int, "order" int) PARTITION BY LIST ("Code");
                CREATE TABLE public.p_1 PARTITION OF public.p FOR VALUES IN (1);
                CREATE TABLE public.p_2 PARTITION OF public.p FOR VALUES IN (2) PARTITION BY RANGE ("Sub Code", "order");
                CREATE TABLE public.p_2_low PARTITION OF public.p_2 FOR VALUES FROM (0, 0) TO (10, 10);
                CREATE TABLE public.q ("Code" text, "Region" text) PARTITION BY LIST ("Code" COLLATE "C" text_pattern_ops);
                CREATE TABLE public.q_a PARTITION OF public.q FOR VALUES IN ('a');
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            await ExecuteAsync(connectionString, "INSERT INTO public.p (\"Code\", code, \"Sub Code\", \"order\") VALUES (1, 2, 0, 0), (2, 1, 5, 5);");
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT \"Code\" FROM public.p_1"));
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, "SELECT \"Code\" FROM public.p_2_low"));

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--project", scaffoldProject, "--source-connection", connectionString);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            var secondConnection = ConnectionStringFor(secondDatabase);
            var republished = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", secondConnection, "--execute");
            Assert.AreEqual(0, republished.ExitCode, "publishing the scaffold failed.\n" + republished.Output);
            const string keys = "SELECT pg_get_partkeydef('public.p'::regclass) || '|' || pg_get_partkeydef('public.p_2'::regclass) || '|' || pg_get_partkeydef('public.q'::regclass)";
            Assert.AreEqual(await ScalarTextAsync(connectionString, keys), await ScalarTextAsync(secondConnection, keys));
            await AssertDiffIsEmptyAsync(scaffoldProject, secondConnection);
        }
        finally
        {
            await DropDatabaseAsync(secondDatabase);
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
            TryDeleteDirectory(scaffoldDirectory);
        }
    }
}
