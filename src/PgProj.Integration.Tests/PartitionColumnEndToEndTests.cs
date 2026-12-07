using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-436 against a real server: a column added to, dropped from, or renamed on a partitioned table is changed on the parent alone. PostgreSQL carries it to the
/// partitions, and refuses it there (<c>42809</c>), where <c>publish</c> made it too. What a partition states for the column otherwise is set on the partition.
/// </summary>
[TestClass]
public sealed class PartitionColumnEndToEndTests
{
    // c is PARTITION OF, m is sub-partitioned with leaf below it, and o is attached with its columns in another order.
    private const string Before = """
        CREATE TABLE public.p (id int NOT NULL, v int, n int, g int GENERATED ALWAYS AS (n * 2) STORED) PARTITION BY LIST (id);
        CREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.m PARTITION OF public.p FOR VALUES IN (2) PARTITION BY LIST (id);
        CREATE TABLE public.leaf PARTITION OF public.m FOR VALUES IN (2);
        CREATE TABLE public.o (v int, id int NOT NULL, n int, g int GENERATED ALWAYS AS (n * 2) STORED);
        ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (3);
        """;

    [TestMethod]
    public Task AColumnIsAddedWithADefault()
        => PublishOverAsync(sql => sql.Replace("v int,", "v int, w int NOT NULL DEFAULT 5,", StringComparison.Ordinal), "{\"g\": 14, \"n\": 7, \"v\": 8, \"w\": 5, \"id\": 1}");

    [TestMethod]
    public Task AnAddedColumnKeepsWhatAPartitionStatesForIt()
        => PublishOverAsync(
            sql => sql.Replace("id int NOT NULL, v int,", "id int NOT NULL, v int, w int DEFAULT 5,", StringComparison.Ordinal).Replace("(v int, id", "(w int, v int, id", StringComparison.Ordinal)
                + "ALTER TABLE ONLY public.m ALTER COLUMN w SET DEFAULT 6; COMMENT ON COLUMN public.c.w IS 'own'; COMMENT ON COLUMN public.p.w IS 'top';",
            "{\"g\": 14, \"n\": 7, \"v\": 8, \"w\": 5, \"id\": 1}");

    [TestMethod]
    public Task AColumnIsDropped()
        => PublishOverAsync(sql => sql.Replace(" v int,", string.Empty, StringComparison.Ordinal).Replace("(v int, id int NOT NULL, n int", "(n int, id int NOT NULL", StringComparison.Ordinal), "{\"g\": 14, \"n\": 7, \"id\": 1}");

    [TestMethod]
    public Task AColumnIsDroppedAndTheGeneratedColumnThatUsesItChanges()
        => PublishOverAsync(sql => sql.Replace(" n int,", string.Empty, StringComparison.Ordinal).Replace("n * 2", "v * 3", StringComparison.Ordinal), "{\"g\": 24, \"v\": 8, \"id\": 1}");

    [TestMethod]
    public Task AGeneratedColumnBecomesOrdinary()
        => PublishOverAsync(sql => sql.Replace(" GENERATED ALWAYS AS (n * 2) STORED", string.Empty, StringComparison.Ordinal), "{\"g\": 14, \"n\": 7, \"v\": 8, \"id\": 1}");

    [TestMethod]
    public Task AColumnIsRenamed()
        => PublishOverAsync(
            static sql => sql.Replace("id int NOT NULL, v int,", "id int NOT NULL,\n-- @renamed-from: v\nx int,\n", StringComparison.Ordinal).Replace("(v int, id", "(x int, id", StringComparison.Ordinal),
            "{\"g\": 14, \"n\": 7, \"x\": 8, \"id\": 1}");

    private static async Task PublishOverAsync(Func<string, string> edit, string row)
    {
        var databaseName = await CreateDatabaseAsync("g436");
        var projectDirectory = CreateProjectDirectory("g436");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Before);
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, first.ExitCode, "publish --execute failed.\n" + first.Output);
            await ExecuteAsync(connectionString, "INSERT INTO public.p (id, v, n) VALUES (1, 8, 7), (2, 8, 7), (3, 8, 7);");

            WriteSchema(projectDirectory, edit(Before));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual(row, await ScalarTextAsync(connectionString, "SELECT to_jsonb(p)::text FROM public.p WHERE id = 1"));
            Assert.AreEqual("3", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM public.p"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
