using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-484 against a real server: a column default calling a function that reads the default's own table publishes, works, and re-diffs empty; a column added with one
/// fills the rows already there; and the table and function are dropped together.
/// </summary>
[TestClass]
public sealed class DeferredDefaultEndToEndTests
{
    private const string Schema = """
        CREATE TABLE public.keep (id int);
        CREATE TABLE public.t (a int DEFAULT public.f(), x int);
        CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT count(*)::int FROM public.t; END;
        """;

    [TestMethod]
    public async Task ADefaultReadingItsOwnTablePublishesConvergesAndDrops()
    {
        var databaseName = await CreateDatabaseAsync("g484");
        var projectDirectory = CreateProjectDirectory("g484");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);

            await PublishAsync(Schema);
            await ExecuteAsync(connectionString, "INSERT INTO public.t (x) VALUES (1); INSERT INTO public.t (x) VALUES (2);");
            Assert.AreEqual("0,1", await ScalarTextAsync(connectionString, "SELECT string_agg(a::text, ',' ORDER BY x) FROM public.t"));

            // The rows already there get the new column's default, as from ADD COLUMN ... DEFAULT.
            await PublishAsync(Edit(Schema, "x int);", "x int, y int DEFAULT public.g());") + "\nCREATE FUNCTION public.g() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 10 + count(*)::int FROM public.t; END;");
            Assert.AreEqual("12,12", await ScalarTextAsync(connectionString, "SELECT string_agg(y::text, ',') FROM public.t"));

            await PublishAsync("CREATE TABLE public.keep (id int);", DropFlags);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT (SELECT count(*) FROM pg_class WHERE oid = to_regclass('public.t')) + (SELECT count(*) FROM pg_proc WHERE proname IN ('f', 'g'))"));

            async Task PublishAsync(string schema, params string[] flags)
            {
                WriteSchema(projectDirectory, schema);
                var published = await RunAsync(["publish", "--project", projectFile, "--target-connection", connectionString, "--execute", .. flags]);
                Assert.AreEqual(0, published.ExitCode, published.Output);
                await AssertDiffIsEmptyAsync(projectFile, connectionString);
            }
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static readonly string[] DropFlags = ["--allow-destructive"];
}
