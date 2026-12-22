using System.Text;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-465 against a real server (approved 2026-12-22). A range type whose subtype changes under a column was dropped (2BP01) and is now refused before anything
/// runs; a column over sixteen domains moved to an enum was cast directly (42846) and now goes through text; a dropped trigger's state was written again after
/// <c>ENABLE TRIGGER ALL</c> on a table with a foreign key (42704) and is now left out.
/// </summary>
[TestClass]
public sealed class RangeDomainChainTriggerStateEndToEndTests
{
    [TestMethod]
    public async Task ARangeTypeWhoseSubtypeChangesUnderAColumnIsRefusedBeforeAnythingRuns()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(
            "g465a",
            "CREATE TYPE public.r AS RANGE (subtype = int4);\nCREATE TABLE public.t (id int PRIMARY KEY, v public.r);\n",
            "INSERT INTO public.t VALUES (1, '[1,5)');");
        try
        {
            WriteSchema(projectDirectory, "CREATE TYPE public.r AS RANGE (subtype = int8);\nCREATE TABLE public.t (id int PRIMARY KEY, v public.r);\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreNotEqual(0, changed.ExitCode, changed.Output);
            Assert.Contains("The range type public.r changes its subtype or another option", changed.Output, StringComparison.Ordinal);
            Assert.AreEqual("[1,5)", await ScalarTextAsync(connectionString, "SELECT v::text FROM public.t"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AColumnOverSixteenDomainsMovesToAnEnumThroughText()
    {
        var types = new StringBuilder("CREATE TYPE public.e1 AS ENUM ('a', 'b');\nCREATE TYPE public.e2 AS ENUM ('a', 'b');\nCREATE DOMAIN public.d1 AS public.e1;\n");
        for (var k = 2; k <= 16; k++)
        {
            types.Append($"CREATE DOMAIN public.d{k} AS public.d{k - 1};\n");
        }

        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(
            "g465b",
            $"{types}CREATE TABLE public.t (id int PRIMARY KEY, c public.d16);\n",
            "INSERT INTO public.t VALUES (1, 'b');");
        try
        {
            WriteSchema(projectDirectory, $"{types}CREATE TABLE public.t (id int PRIMARY KEY, c public.e2);\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual("b|e2", await ScalarTextAsync(connectionString, "SELECT c::text || '|' || pg_typeof(c)::text FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ADroppedTriggersStateIsNotWrittenAfterEnableTriggerAll()
    {
        const string Tables = "CREATE TABLE public.p (id int PRIMARY KEY);\nCREATE TABLE public.t (id int, pid int REFERENCES public.p);\n"
            + "CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END';\n";
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(
            "g465c",
            Tables + "CREATE TRIGGER x BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf();\nALTER TABLE public.t DISABLE TRIGGER ALL;\n",
            "SELECT 1;",
            superuser: true);
        try
        {
            // TRIGGER ALL is a superuser's statement; the suite connects as one.
            WriteSchema(projectDirectory, Tables + "ALTER TABLE public.t ENABLE TRIGGER ALL;\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive", "--allow-superuser-statements");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual("0|O", await ScalarTextAsync(
                connectionString,
                "SELECT (SELECT count(*) FROM pg_trigger WHERE tgrelid = 'public.t'::regclass AND NOT tgisinternal)::text || '|' || "
                + "(SELECT string_agg(DISTINCT tgenabled::text, ',') FROM pg_trigger WHERE tgrelid = 'public.t'::regclass AND tgisinternal)"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static async Task<(string DatabaseName, string ProjectDirectory, string ConnectionString, string ProjectFile)> StartAsync(string name, string schema, string data, bool superuser = false)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        var connectionString = ConnectionStringFor(databaseName);
        var projectFile = ProjectFile(projectDirectory);
        WriteSchema(projectDirectory, schema);
        var first = superuser
            ? await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements")
            : await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
        Assert.AreEqual(0, first.ExitCode, first.Output);
        await ExecuteAsync(connectionString, data);
        return (databaseName, projectDirectory, connectionString, projectFile);
    }
}
