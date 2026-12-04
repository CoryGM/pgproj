using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-394 against a real server. <c>mood</c> and <c>"Mood"</c> are two types. A column of <c>mood</c> whose default names <c>"Mood"</c> lost its dependency
/// on <c>"Mood"</c>, so a fresh <c>publish</c> could create the table before that type and fail.
/// </summary>
[TestClass]
public sealed class CaseDistinctDefaultTypeEndToEndTests
{
    [TestMethod]
    public async Task ADefaultThatNamesATypeDifferingOnlyInCaseIsCreatedAfterThatType()
    {
        var databaseName = await CreateDatabaseAsync("g394");
        var projectDirectory = CreateProjectDirectory("g394");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE TABLE public.a_t (m mood DEFAULT 'a'::"Mood"::text::mood);
                CREATE TYPE public.mood AS ENUM ('a');
                CREATE TYPE public."Mood" AS ENUM ('a');
                """);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
