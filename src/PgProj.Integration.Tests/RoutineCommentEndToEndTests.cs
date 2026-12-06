using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-427 against a real server, on every version: <c>COMMENT ON FUNCTION</c> and <c>COMMENT ON PROCEDURE</c> reach the routine PostgreSQL picks: written without
/// an argument list, the schema's one routine of that kind and name (a function and a procedure of one name each get their own); written in a file before the
/// routine, still that routine. Before, such a comment could land on another overload, or be lost.
/// </summary>
[TestClass]
public sealed class RoutineCommentEndToEndTests
{
    private const string Comments = """
        COMMENT ON FUNCTION public.g IS 'the g';
        COMMENT ON FUNCTION public.h IS 'the function h';
        COMMENT ON PROCEDURE public.h IS 'the procedure h';
        COMMENT ON FUNCTION public.f(text) IS 'the text f';

        """;

    private const string Routines = """
        CREATE FUNCTION public.g(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$;
        CREATE FUNCTION public.h(a text) RETURNS text LANGUAGE sql AS $$ SELECT a $$;
        CREATE PROCEDURE public.h(a integer) LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE FUNCTION public.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$;
        CREATE FUNCTION public.f(a text) RETURNS text LANGUAGE sql AS $$ SELECT a $$;

        """;

    private const string CommentsQuery = """
        SELECT string_agg(p.oid::regprocedure::text || '=' || coalesce(obj_description(p.oid, 'pg_proc'), '-'), ', ' ORDER BY p.oid::regprocedure::text)
        FROM pg_catalog.pg_proc p WHERE p.pronamespace = 'public'::regnamespace
        """;

    [TestMethod]
    public async Task ARoutineCommentReachesTheRoutinePostgreSqlPicksAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g427");
        var projectDirectory = CreateProjectDirectory("g427");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            // The comments are in a file read before the routines' file.
            File.WriteAllText(Path.Combine(projectDirectory, "sql", "a_comments.sql"), Comments);
            File.WriteAllText(Path.Combine(projectDirectory, "sql", "b_routines.sql"), Routines);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(
                "f(integer)=-, f(text)=the text f, g(integer)=the g, h(integer)=the procedure h, h(text)=the function h",
                await ScalarTextAsync(connectionString, CommentsQuery));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("COMMENT ON", again.Output);

            // A name that is not unique is refused by build, as PostgreSQL refuses it.
            File.WriteAllText(Path.Combine(projectDirectory, "sql", "a_comments.sql"), Comments + "COMMENT ON FUNCTION public.f IS 'which?';\n");
            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreNotEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "function name \"public.f\" is not unique");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
