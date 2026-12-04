using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-379 against a real server: <c>publish --execute</c> runs the script one statement at a time, and three valid deploy scripts were cut in the wrong place,
/// so a fragment reached the server and the publish rolled back although <c>build</c> accepted the files: a block comment holding another (PostgreSQL nests
/// them), a dollar-quoted body tagged <c>$é$</c>, and a script (or an included file) whose last statement has no <c>;</c>, which ran into the next statement.
/// </summary>
[TestClass]
public sealed class DeployScriptStatementBoundaryEndToEndTests
{
    [TestMethod]
    public async Task NestedCommentsNonAsciiDollarTagsAndScriptsWithoutAFinalSemicolonAllRun()
    {
        var databaseName = await CreateDatabaseAsync("g379");
        var directory = CreateProjectDirectory("g379", """, "predeploy": "./pre.sql", "postdeploy": "./post.sql" """);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(directory);
            WriteSchema(directory, "CREATE TABLE public.log (step text);\n");
            File.WriteAllText(Path.Combine(directory, "pre.sql"), """
                /*
                DELETE FROM log; /* old cleanup */
                DELETE FROM log;
                -- */
                DO $é$ BEGIN PERFORM 1; PERFORM 2; END $é$;
                SELECT set_config('pgproj_test.step', 'pre; ran', true)
                """);
            File.WriteAllText(Path.Combine(directory, "post.sql"), """
                :r seed.sql
                INSERT INTO public.log VALUES (current_setting('pgproj_test.step'));
                INSERT INTO public.log VALUES ('post') -- the last one
                """);
            File.WriteAllText(Path.Combine(directory, "seed.sql"), "DO $é$ BEGIN INSERT INTO public.log VALUES ('é; body'); END $é$\n");

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");

            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("é; body|pre; ran|post", await ScalarTextAsync(connectionString, "select string_agg(step, '|' order by ctid) from public.log"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A second publish runs the scripts again, with no operation between them.
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.AreEqual("6", await ScalarTextAsync(connectionString, "select count(*)::text from public.log"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task ACommentsOnlyPublishSetsACommentHoldingTheDoBlocksTag()
    {
        var databaseName = await CreateDatabaseAsync("g379c");
        var directory = CreateProjectDirectory("g379c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(directory);
            await ExecuteAsync(connectionString, "CREATE TABLE public.t (id int);");
            WriteSchema(directory, "CREATE TABLE public.t (id int);\nCOMMENT ON TABLE public.t IS 'ends $pgproj_comments_only$ here';\n");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--comments-only");

            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("ends $pgproj_comments_only$ here", await ScalarTextAsync(connectionString, "select obj_description('public.t'::regclass, 'pg_class')"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(directory);
        }
    }
}
