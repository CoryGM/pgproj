using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-437 against a real server: a partition written as a table of its own and attached has its generated column read back generated, so it converges, and
/// <c>init</c> writes the expression. It was left out as an <c>INHERITS</c> child's is, which takes it from its parent.
/// </summary>
[TestClass]
public sealed class AttachedPartitionGeneratedColumnEndToEndTests
{
    [TestMethod]
    public async Task AnAttachedPartitionWithAGeneratedColumnConvergesAndRoundTripsThroughInit()
    {
        var source = await CreateDatabaseAsync("g437");
        var target = await CreateDatabaseAsync("g437b");
        var projectDirectory = CreateProjectDirectory("g437");
        var scaffoldDirectory = CreateProjectDirectory("g437init");
        try
        {
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE TABLE public.p (id int NOT NULL, n int, g int GENERATED ALWAYS AS (n * 2) STORED) PARTITION BY LIST (id);
                CREATE TABLE public.o (n int, id int NOT NULL, g int GENERATED ALWAYS AS (n * 2) STORED);
                ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (3);
                """);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", ConnectionStringFor(source), "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, ConnectionStringFor(source));

            var scaffoldProject = ProjectFile(scaffoldDirectory);
            var scaffolded = await RunAsync("init", "--force", "--project", scaffoldProject, "--source-connection", ConnectionStringFor(source));
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, ConnectionStringFor(source));

            var again = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", ConnectionStringFor(target), "--execute");
            Assert.AreEqual(0, again.ExitCode, "publishing the scaffold failed.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, ConnectionStringFor(target));
        }
        finally
        {
            await DropDatabaseAsync(source);
            await DropDatabaseAsync(target);
            TryDeleteDirectory(projectDirectory);
            TryDeleteDirectory(scaffoldDirectory);
        }
    }
}
