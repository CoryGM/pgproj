using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-479 against a real server. A partition's index keyed <c>((b COLLATE "C"))</c> attached to a parent index on <c>(b COLLATE "C")</c>: PostgreSQL stores both as
/// the column <c>b</c> with collation <c>C</c> and accepts the attach, while <c>build</c> said the keys differed. It now builds, publishes with the attach, re-diffs
/// empty, and publishes again with no change; <c>(b)</c> against <c>((b COLLATE "C"))</c>, which PostgreSQL refuses, fails <c>build</c>.
/// </summary>
[TestClass]
public sealed class CollatedPartitionIndexKeyEndToEndTests
{
    private const string Tables = """
        CREATE TABLE public.p (a integer, b text) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);

        """;

    [TestMethod]
    public async Task AColumnUnderATopLevelCollateAttachesToTheCollatedColumnAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g479");
        var projectDirectory = CreateProjectDirectory("g479");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Tables + """
                CREATE INDEX x1 ON ONLY public.p (b COLLATE "C");
                CREATE INDEX x2 ON public.p1 ((b COLLATE "C"));
                ALTER INDEX public.x1 ATTACH PARTITION public.x2;
                """);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "No diagnostics.");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("x2:x1:true", await ScalarTextAsync(connectionString, "SELECT c.relname || ':' || p.relname || ':' || (SELECT i.indisvalid FROM pg_index i WHERE i.indexrelid = p.oid)::text FROM pg_inherits h JOIN pg_class c ON c.oid = h.inhrelid JOIN pg_class p ON p.oid = h.inhparent WHERE c.relname = 'x2';"), "x2 is attached to x1, which is valid");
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
    public async Task AColumnUnderATopLevelCollateDoesNotAttachToThePlainColumn()
    {
        var projectDirectory = CreateProjectDirectory("g479b");
        try
        {
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Tables + """
                CREATE INDEX z1 ON ONLY public.p (b);
                CREATE INDEX z2 ON public.p1 ((b COLLATE "C"));
                ALTER INDEX public.z1 ATTACH PARTITION public.z2;
                """);

            var built = await RunAsync("build", "--project", projectFile);

            Assert.AreNotEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "collation C of key 1, not the column's");
        }
        finally
        {
            TryDeleteDirectory(projectDirectory);
        }
    }
}
