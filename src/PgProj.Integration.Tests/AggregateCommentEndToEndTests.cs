using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-428 against a real server, on every version: a comment on an aggregate, written <c>COMMENT ON AGGREGATE</c> or <c>COMMENT ON FUNCTION</c> and in a file before
/// the aggregate, is deployed, read back, changed in place without dropping the aggregate, kept when the aggregate is dropped and created again, and scaffolded by
/// <c>init</c>. Before, both statements were warned about and ignored, and an aggregate's comment was never read.
/// </summary>
[TestClass]
public sealed class AggregateCommentEndToEndTests
{
    private const string Comments = """
        COMMENT ON AGGREGATE public.total(integer) IS 'the total';
        COMMENT ON FUNCTION public.counted() IS 'it''s a count';
        COMMENT ON AGGREGATE public.pick(float8, float8) IS 'ordered';

        """;

    private const string Aggregates = """
        CREATE FUNCTION public.step(s integer, x integer) RETURNS integer LANGUAGE sql AS $$ SELECT s + x $$;
        CREATE AGGREGATE public.total(integer) (SFUNC = public.step, STYPE = integer, INITCOND = '0');
        CREATE AGGREGATE public.counted(*) (SFUNC = int8inc, STYPE = int8, INITCOND = '0');
        CREATE AGGREGATE public.pick(float8 ORDER BY float8) (SFUNC = ordered_set_transition, STYPE = internal, FINALFUNC = percentile_disc_final, FINALFUNC_EXTRA);

        """;

    private const string CommentsQuery = """
        SELECT string_agg(p.oid::regprocedure::text || '=' || coalesce(obj_description(p.oid, 'pg_proc'), '-'), ', ' ORDER BY p.oid::regprocedure::text)
        FROM pg_catalog.pg_proc p WHERE p.pronamespace = 'public'::regnamespace AND p.prokind = 'a'
        """;

    private const string Expected = "counted()=it's a count, pick(double precision,double precision)=ordered, total(integer)=the total";

    [TestMethod]
    public async Task AnAggregatesCommentIsDeployedChangedInPlaceScaffoldedAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g428");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g428s");
        var projectDirectory = CreateProjectDirectory("g428");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            var commentsFile = Path.Combine(projectDirectory, "sql", "a_comments.sql");
            var aggregatesFile = Path.Combine(projectDirectory, "sql", "b_aggregates.sql");
            File.WriteAllText(commentsFile, Comments);
            File.WriteAllText(aggregatesFile, Aggregates);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.DoesNotContain("not modeled", built.Output);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(Expected, await ScalarTextAsync(connectionString, CommentsQuery));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("COMMENT ON", again.Output);

            // A changed comment and a removed one are made in place: the aggregate is not dropped.
            File.WriteAllText(commentsFile, Comments.Replace("'the total'", "'the new total'", StringComparison.Ordinal).Replace("COMMENT ON AGGREGATE public.pick(float8, float8) IS 'ordered';", string.Empty, StringComparison.Ordinal));
            var changedPlan = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, changedPlan.ExitCode, changedPlan.Output);
            StringAssert.Contains(changedPlan.Output, "COMMENT ON AGGREGATE \"public\".\"total\" (integer) IS 'the new total';");
            StringAssert.Contains(changedPlan.Output, "COMMENT ON AGGREGATE \"public\".\"pick\" (float8 ORDER BY float8) IS NULL;");
            Assert.DoesNotContain("DROP AGGREGATE", changedPlan.Output);
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual("counted()=it's a count, pick(double precision,double precision)=-, total(integer)=the new total", await ScalarTextAsync(connectionString, CommentsQuery));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // An aggregate dropped and created again for another change keeps its comment.
            File.WriteAllText(aggregatesFile, Aggregates.Replace("STYPE = integer, INITCOND = '0'", "STYPE = integer, INITCOND = '1'", StringComparison.Ordinal));
            var recreatedPlan = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run", "--allow-destructive");
            Assert.AreEqual(0, recreatedPlan.ExitCode, recreatedPlan.Output);
            StringAssert.Contains(recreatedPlan.Output, "DROP AGGREGATE");
            var recreated = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, recreated.ExitCode, recreated.Output);
            StringAssert.Contains(await ScalarTextAsync(connectionString, CommentsQuery), "total(integer)=the new total");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // init scaffolds the comments, and the scaffold deploys the same comments elsewhere.
            File.WriteAllText(commentsFile, Comments);
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);
            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var deployedScaffold = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, deployedScaffold.ExitCode, deployedScaffold.Output);
            Assert.AreEqual(Expected, await ScalarTextAsync(scaffoldConnectionString, CommentsQuery));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
