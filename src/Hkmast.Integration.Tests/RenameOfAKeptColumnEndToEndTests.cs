using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-458 against a real server (approved 2026-12-19). A column marked <c>-- @renamed-from: a</c> in a table that still has <c>a</c> was shown by <c>diff</c>
/// as a rename of <c>a</c>, while <c>publish</c> added the column and kept <c>a</c>. <c>diff</c> now shows what <c>publish</c> does, and <c>build</c> warns.
/// </summary>
[TestClass]
public sealed class RenameOfAKeptColumnEndToEndTests
{
    [TestMethod]
    public async Task DiffShowsTheAddedColumnPublishAddsAndBuildWarns()
    {
        var databaseName = await CreateDatabaseAsync("g458");
        var projectDirectory = CreateProjectDirectory("g458");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE TABLE public.t (id int PRIMARY KEY, a int);\n");
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 7);");

            WriteSchema(projectDirectory, """
                CREATE TABLE public.t (id int PRIMARY KEY,
                    a int,
                    -- @renamed-from: a
                    b int);

                """);
            var built = await RunAsync("build", "--project", projectFile);
            var diffed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            var script = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString);
            const string Warning = "schema.sql:4:7-4:10: [Warning] The column public.t.b is marked -- @renamed-from: a, but the table still has a column a, so it is not renamed";
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.Contains(Warning, built.Output, StringComparison.Ordinal);
            Assert.Contains("+ Column public.t.b", diffed.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Name:", diffed.Output, StringComparison.Ordinal, "diff showed a rename publish does not make.\n" + diffed.Output);
            Assert.Contains("ADD COLUMN \"b\" int;", script.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("RENAME", script.Output, StringComparison.Ordinal);

            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            Assert.AreEqual("7|", await ScalarTextAsync(connectionString, "SELECT a || '|' || coalesce(b::text, '') FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
