using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-477 against a real server. A partition made first and attached must have its parent's columns. One with a column the parent lacks built without a word and
/// failed on the server; one with a missing column, another type or no NOT NULL was deployed with its parent's columns instead. They now fail <c>build</c>, and
/// a partition that matches publishes, re-diffs empty and publishes again with no change, with a column the parent gets by <c>ALTER TABLE ... ADD COLUMN</c>,
/// which PostgreSQL adds to the partition too: <c>r2</c>, created with its columns for its own NOT NULL name, was created without it, so the attach failed, and
/// <c>r1</c>, in a column order of its own, was created with its parent's order.
/// </summary>
[TestClass]
public sealed class AttachedPartitionColumnEndToEndTests
{
    private const string Schema = """
        CREATE TABLE public.r (a int NOT NULL, b text COLLATE "C", c varchar(5)) PARTITION BY LIST (a);
        CREATE TABLE public.r1 (c character varying(5), b text COLLATE pg_catalog."C", a int4 NOT NULL);
        ALTER TABLE public.r ATTACH PARTITION public.r1 FOR VALUES IN (1);
        CREATE TABLE public.r2 (a int CONSTRAINT r2_a_nn NOT NULL, b text COLLATE "C", c varchar(5));
        ALTER TABLE public.r ATTACH PARTITION public.r2 FOR VALUES IN (2);
        ALTER TABLE public.r ADD COLUMN d int;
        ALTER TABLE public.r ADD CONSTRAINT r_b_nn NOT NULL b;
        """;

    [TestMethod]
    public async Task APartitionWithItsParentsColumnsPublishesAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g477");
        var projectDirectory = CreateProjectDirectory("g477");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual(
                "r1:c,b,a,d|r2:a,b,c,d",
                await ScalarTextAsync(connectionString, "SELECT string_agg(t || ':' || cols, '|' ORDER BY t) FROM (SELECT c.relname::text AS t, string_agg(a.attname::text, ',' ORDER BY a.attnum) AS cols FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid WHERE c.relname IN ('r1', 'r2') AND c.relnamespace = 'public'::regnamespace AND a.attnum > 0 AND NOT a.attisdropped GROUP BY c.relname) s;"));
            Assert.AreEqual("true|true", await ScalarTextAsync(connectionString, "SELECT string_agg(a.attnotnull::text, '|' ORDER BY c.relname) FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid WHERE c.relname IN ('r1', 'r2') AND a.attname = 'b';"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, "the second publish failed.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.p1 (a int, z int CONSTRAINT zn NOT NULL);", "column z is not a column of public.p")]
    [DataRow("CREATE TABLE public.p1 (b text);", "it lacks column a of public.p")]
    [DataRow("CREATE TABLE public.p1 (a bigint);", "column a has a different type from public.p's")]
    public async Task APartitionUnlikeItsParentFailsBuild(string partition, string message)
    {
        var projectDirectory = CreateProjectDirectory("g477b");
        try
        {
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, $"CREATE TABLE public.p (a int) PARTITION BY LIST (a);\n{partition}\nALTER TABLE public.p ATTACH PARTITION public.p1 FOR VALUES IN (1);\n");

            var built = await RunAsync("build", "--project", projectFile);

            Assert.AreNotEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, message);
        }
        finally
        {
            TryDeleteDirectory(projectDirectory);
        }
    }
}
