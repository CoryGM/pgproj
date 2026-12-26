using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-491 against a real server: partitions attached with a copy of their parent's CHECK, by its name, its generated name, or LIKE, and one whose parent gets the CHECK by
/// ALTER TABLE, build, publish, and re-diff empty, each partition with the constraint.
/// </summary>
[TestClass]
public sealed class PartitionCheckConstraintEndToEndTests
{
    [TestMethod]
    public async Task AttachedPartitionsWithTheirParentsCheckPublishAndConverge()
    {
        var databaseName = await CreateDatabaseAsync("g491");
        var projectDirectory = CreateProjectDirectory("g491", string.Empty);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (c > 0), d int CHECK (d > 0)) PARTITION BY LIST (a);
                CREATE TABLE public.p1 (a int, c int CONSTRAINT k CHECK (((c) > (0))), d int CONSTRAINT p_d_check CHECK (d > 0));
                CREATE TABLE public.p2 (LIKE public.p INCLUDING ALL);
                CREATE TABLE public.p4 (a int, c int CONSTRAINT k CHECK (c > 0), d int CONSTRAINT p_d_check CHECK (d > 0));
                ALTER TABLE public.p ATTACH PARTITION public.p1 FOR VALUES IN (1);
                ALTER TABLE public.p ATTACH PARTITION public.p2 FOR VALUES IN (2);
                ALTER TABLE public.p ATTACH PARTITION public.p4 FOR VALUES IN (4);
                ALTER TABLE public.p ADD CONSTRAINT later CHECK (c < 100);
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("12", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_constraint WHERE contype = 'c' AND conrelid::regclass::text LIKE 'p%'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
