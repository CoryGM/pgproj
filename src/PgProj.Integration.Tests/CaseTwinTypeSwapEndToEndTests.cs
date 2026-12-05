using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-408 against a real server. <c>mood</c> and <c>"Mood"</c> (and <c>addr</c> and <c>"Addr"</c>) are two types each. When one publish rebuilds both types of a
/// pair under their columns, the planned swaps shared one entry: the first type was renamed twice, the second was created while it still existed, and the
/// publish failed and rolled back.
/// </summary>
[TestClass]
public sealed class CaseTwinTypeSwapEndToEndTests
{
    private const string Sql = """
        CREATE TYPE public.mood AS ENUM ('sad', 'ok', 'happy');
        CREATE TYPE public."Mood" AS ENUM ('a', 'b');
        CREATE TYPE public.addr AS (zip varchar(5), n int);
        CREATE TYPE public."Addr" AS (zip varchar(5), n int);
        CREATE TABLE public.m (id int PRIMARY KEY, cur public.mood);
        CREATE TABLE public.n (id int PRIMARY KEY, cur public."Mood");
        CREATE TABLE public.t1 (id int PRIMARY KEY, a public.addr);
        CREATE TABLE public.t2 (id int PRIMARY KEY, a public."Addr");
        """;

    [TestMethod]
    public async Task TwoEnumTypesAndTwoCompositeTypesDifferingOnlyInCaseAreRebuiltInOnePublishAndConverge()
    {
        var databaseName = await CreateDatabaseAsync("g408");
        var projectDirectory = CreateProjectDirectory("g408");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);
            var created = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, created.ExitCode, "publish --execute failed.\n" + created.Output);
            await ExecuteAsync(
                connectionString,
                "INSERT INTO public.m VALUES (1, 'sad'), (2, 'happy'); INSERT INTO public.n VALUES (1, 'a'), (2, 'b');"
                + " INSERT INTO public.t1 VALUES (1, ROW('12345', 1)::public.addr); INSERT INTO public.t2 VALUES (1, ROW('67890', 2)::public.\"Addr\");");

            // mood loses 'ok' (destructive), "Mood" is reordered, and both composite types widen a field.
            WriteSchema(projectDirectory, Sql
                .Replace("('sad', 'ok', 'happy')", "('sad', 'happy')", StringComparison.Ordinal)
                .Replace("('a', 'b')", "('b', 'a')", StringComparison.Ordinal)
                .Replace("zip varchar(5)", "zip varchar(10)", StringComparison.Ordinal));

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("sad,happy", await ScalarTextAsync(connectionString, "SELECT string_agg(enumlabel, ',' ORDER BY enumsortorder) FROM pg_enum WHERE enumtypid = 'public.mood'::regtype"));
            Assert.AreEqual("b,a", await ScalarTextAsync(connectionString, "SELECT string_agg(enumlabel, ',' ORDER BY enumsortorder) FROM pg_enum WHERE enumtypid = 'public.\"Mood\"'::regtype"));
            Assert.AreEqual("1:sad|2:happy", await ScalarTextAsync(connectionString, "SELECT string_agg(id || ':' || cur, '|' ORDER BY id) FROM public.m"));
            Assert.AreEqual("1:a|2:b", await ScalarTextAsync(connectionString, "SELECT string_agg(id || ':' || cur, '|' ORDER BY id) FROM public.n"));
            Assert.AreEqual("(12345,1)", await ScalarTextAsync(connectionString, "SELECT a::text FROM public.t1"));
            Assert.AreEqual("(67890,2)", await ScalarTextAsync(connectionString, "SELECT a::text FROM public.t2"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_type WHERE typname LIKE '%pgproj_old'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.DoesNotContain("pgproj_old", again.Output, "a second publish has nothing to rebuild");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
