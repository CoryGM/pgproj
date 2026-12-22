using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-463 against a real server (approved 2026-12-22). An object was dropped while something in the database still used it, and PostgreSQL refused the
/// script: a view the project no longer has use a view whose columns change, an enum losing a label while its column moves to text, a table and an index
/// swapping names, and a view of a table that becomes a view. Each now publishes, keeps its data, and leaves <c>diff</c> empty.
/// </summary>
[TestClass]
public sealed class LiveDependentDropOrderEndToEndTests
{
    [TestMethod]
    public async Task AViewThatStopsUsingAReshapedViewIsDroppedBeforeIt()
        => await PublishAndCheckAsync(
            "g463a",
            "CREATE VIEW public.b AS SELECT 1 AS x;\nCREATE VIEW public.a AS SELECT x FROM public.b;\n",
            null,
            "CREATE VIEW public.a AS SELECT 1 AS x;\nCREATE VIEW public.b AS SELECT 'q'::text AS y;\n",
            "SELECT (SELECT x FROM public.a)::text || '|' || (SELECT y FROM public.b)",
            "1|q");

    [TestMethod]
    public async Task AnEnumThatLosesALabelWaitsForItsColumnToMoveToText()
        => await PublishAndCheckAsync(
            "g463b",
            "CREATE TYPE public.mood AS ENUM ('a', 'b', 'c');\nCREATE TABLE public.u (id int PRIMARY KEY, m public.mood);\n",
            "INSERT INTO public.u VALUES (1, 'a'), (2, 'c');",
            "CREATE TYPE public.mood AS ENUM ('a', 'b');\nCREATE TABLE public.u (id int PRIMARY KEY, m text);\n",
            "SELECT string_agg(m, '|' ORDER BY id) FROM public.u",
            "a|c");

    [TestMethod]
    public async Task ATableAndAnIndexThatSwapNamesArePublished()
        => await PublishAndCheckAsync(
            "g463c",
            "CREATE TABLE public.b (id int);\nCREATE INDEX x ON public.b (id);\n",
            null,
            "CREATE TABLE public.x (id int);\nCREATE INDEX b ON public.x (id);\n",
            "SELECT string_agg(c.relname || ':' || c.relkind::text, '|' ORDER BY c.relname) FROM pg_catalog.pg_class c WHERE c.relnamespace = 'public'::regnamespace",
            "b:i|x:r");

    [TestMethod]
    public async Task AViewOfATableThatBecomesAViewIsMadeAgainAroundIt()
        => await PublishAndCheckAsync(
            "g463d",
            "CREATE TABLE public.s (id int);\nCREATE TABLE public.x (id int);\nCREATE VIEW public.w AS SELECT id FROM public.x;\n",
            "INSERT INTO public.s VALUES (7);",
            "CREATE TABLE public.s (id int);\nCREATE VIEW public.x AS SELECT id FROM public.s;\nCREATE VIEW public.w AS SELECT id FROM public.x;\n",
            "SELECT string_agg(id::text, '|') FROM public.w",
            "7");

    private static async Task PublishAndCheckAsync(string name, string before, string? data, string after, string query, string expected)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, before);
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, first.ExitCode, first.Output);
            if (data is not null)
            {
                await ExecuteAsync(connectionString, data);
            }

            WriteSchema(projectDirectory, after);
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, query));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
