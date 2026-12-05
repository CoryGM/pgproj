using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-359 against a real server: a <c>-- @renamed-from:</c> annotation in a table that is not the first thing in its file (here after a header comment, a function,
/// and another table) was ignored, so <c>diff</c> showed a dropped and an added column and <c>publish</c> refused without <c>--allow-destructive</c>, or lost the
/// column's data with it. It is now one <c>RENAME COLUMN</c>, runs without the option, keeps the data, and converges.
/// </summary>
[TestClass]
public sealed class RenameAnnotationAfterOtherStatementsEndToEndTests
{
    private const string Before = """
        -- The orders schema.
        CREATE FUNCTION public.touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;

        CREATE TABLE public.customer (id int PRIMARY KEY);

        """;

    [TestMethod]
    public async Task ARenameInATableAfterOtherStatementsIsARenameAndKeepsTheData()
    {
        var databaseName = await CreateDatabaseAsync("g359");
        var projectDirectory = CreateProjectDirectory("g359");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Before + "CREATE TABLE public.orders (id int PRIMARY KEY, legacy_name text);\n");
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            await ExecuteAsync(connectionString, "INSERT INTO public.orders VALUES (1, 'kept');");

            WriteSchema(projectDirectory, Before + """
                CREATE TABLE public.orders (
                    id int PRIMARY KEY,
                    -- @renamed-from: legacy_name
                    display_name text
                );

                """);
            var diffed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.Contains("Removed: 0", diffed.Output, StringComparison.Ordinal);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "the rename needed --allow-destructive.\n" + published.Output);
            Assert.AreEqual("kept", await ScalarTextAsync(connectionString, "SELECT display_name FROM public.orders WHERE id = 1"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
