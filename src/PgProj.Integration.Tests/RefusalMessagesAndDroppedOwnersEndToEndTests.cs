using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-469 against a real server (approved 2026-12-22). A default on a table the project drops was refused though the script runs; a refusal for a default named
/// it a view and a rule's showed its model key; and <c>build</c> accepted a text search dictionary without TEMPLATE that publish wrote as invalid SQL.
/// </summary>
[TestClass]
public sealed class RefusalMessagesAndDroppedOwnersEndToEndTests
{
    [TestMethod]
    public async Task ADefaultOnATableTheProjectDropsGoesWithTheTable()
    {
        var databaseName = await CreateDatabaseAsync("g469a");
        var projectDirectory = CreateProjectDirectory("g469a");
        var connectionString = ConnectionStringFor(databaseName);
        var projectFile = ProjectFile(projectDirectory);
        try
        {
            WriteSchema(projectDirectory, "CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1';\nCREATE TABLE public.t (id int DEFAULT public.f());\n");
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);

            WriteSchema(projectDirectory, "CREATE FUNCTION public.f() RETURNS bigint LANGUAGE sql AS 'SELECT 1::bigint';\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual("0|bigint", await ScalarTextAsync(connectionString, "SELECT (SELECT count(*) FROM pg_class WHERE relname = 't')::text || '|' || pg_get_function_result('public.f'::regproc)"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ARefusedDefaultOutsideTheProjectIsListedAsTheTablesAndARulesByItsName()
    {
        var databaseName = await CreateDatabaseAsync("g469b");
        var projectDirectory = CreateProjectDirectory("g469b", ",\n  \"schemas\": [\"public\"]");
        var connectionString = ConnectionStringFor(databaseName);
        var projectFile = ProjectFile(projectDirectory);
        try
        {
            await ExecuteAsync(connectionString, "CREATE SCHEMA other; CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE TABLE other.t (id int DEFAULT public.f()); "
                + "CREATE TABLE public.u (id int PRIMARY KEY, v int); CREATE TABLE other.x (id int); CREATE RULE r AS ON INSERT TO other.x DO ALSO SELECT v FROM public.u;");
            WriteSchema(projectDirectory, "CREATE FUNCTION public.f() RETURNS bigint LANGUAGE sql AS 'SELECT 1::bigint';\nCREATE TABLE public.u (id int PRIMARY KEY, v text);\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreNotEqual(0, changed.ExitCode, changed.Output);
            Assert.Contains("[Table] other.t.id: The default other.t.id must be dropped", changed.Output, StringComparison.Ordinal);
            Assert.Contains("[Rule] other.x.r: The rule other.x.r must be dropped", changed.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("rule:", changed.Output, StringComparison.Ordinal);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ATextSearchDictionaryWithoutATemplateIsRefusedByBuild()
    {
        var projectDirectory = CreateProjectDirectory("g469c");
        try
        {
            WriteSchema(projectDirectory, "CREATE TEXT SEARCH DICTIONARY public.d (stopwords = english);\n");
            var built = await RunAsync("build", "--project", ProjectFile(projectDirectory));
            Assert.AreNotEqual(0, built.ExitCode, built.Output);
            Assert.Contains("Text search dictionary public.d has no TEMPLATE; PostgreSQL requires one.", built.Output, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(projectDirectory);
        }
    }
}
