using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-468 against a real server (approved 2026-12-22). A child's <c>COMMENT ON COLUMN</c> on a column it only inherits was never compared or deployed: the
/// database's stayed as it was and <c>diff</c> saw nothing. Now it is read from both sides, changed, and leaves <c>diff</c> empty; the parent's stays its own.
/// </summary>
[TestClass]
public sealed class InheritedColumnCommentEndToEndTests
{
    private const string Tables = "CREATE TABLE public.p (id int, x int);\nCREATE TABLE public.k (z int) INHERITS (public.p);\nCOMMENT ON COLUMN public.p.x IS 'p';\n";

    private const string Comments = "SELECT coalesce(col_description('public.p'::regclass, 2), '-') || '|' || coalesce(col_description('public.k'::regclass, 2), '-')";

    [TestMethod]
    public async Task AChildsCommentOnAnInheritedColumnIsDeployedChangedAndCleared()
    {
        var databaseName = await CreateDatabaseAsync("g468a");
        var projectDirectory = CreateProjectDirectory("g468a");
        var connectionString = ConnectionStringFor(databaseName);
        var projectFile = ProjectFile(projectDirectory);
        try
        {
            foreach (var (comment, expected) in new[] { ("'old'", "p|old"), ("'new'", "p|new"), (null, "p|-") })
            {
                WriteSchema(projectDirectory, Tables + (comment is null ? string.Empty : $"COMMENT ON COLUMN public.k.x IS {comment};\n"));
                var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
                Assert.AreEqual(0, published.ExitCode, published.Output);
                Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Comments));
                await AssertDiffIsEmptyAsync(projectFile, connectionString);
            }
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AChildsCommentOnAnInheritedColumnInTheDatabaseIsSeen()
    {
        var databaseName = await CreateDatabaseAsync("g468b");
        var projectDirectory = CreateProjectDirectory("g468b");
        var connectionString = ConnectionStringFor(databaseName);
        var projectFile = ProjectFile(projectDirectory);
        try
        {
            WriteSchema(projectDirectory, Tables);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await ExecuteAsync(connectionString, "COMMENT ON COLUMN public.k.x IS 'set by hand';");

            var diffed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.DoesNotContain("Modified: 0", diffed.Output, StringComparison.Ordinal);
            var cleared = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, cleared.ExitCode, cleared.Output);
            Assert.AreEqual("p|-", await ScalarTextAsync(connectionString, Comments));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
