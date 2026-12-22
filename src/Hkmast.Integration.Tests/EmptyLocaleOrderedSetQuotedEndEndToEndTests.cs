using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-466 against a real server (approved 2026-12-22). A libc collation with an empty locale failed to deploy (42P17); an ordered-set aggregate with no direct
/// arguments was deployed as a plain aggregate, and a live one was read as one; <c>"x"END</c> in a routine body glued the next statement to it (42601). Each
/// now deploys as written and leaves <c>diff</c> empty.
/// </summary>
[TestClass]
public sealed class EmptyLocaleOrderedSetQuotedEndEndToEndTests
{
    [TestMethod]
    public async Task ALibcCollationWithAnEmptyLocaleIsDeployed()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync("g466a", "CREATE COLLATION public.c3 (provider = libc, locale = '');\n");
        try
        {
            Assert.AreEqual("|", await ScalarTextAsync(connectionString, "SELECT collcollate || '|' || collctype FROM pg_collation WHERE collname = 'c3'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AnOrderedSetAggregateWithNoDirectArgumentsIsDeployedAsOne()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync("g466b", Function + OrderedSet);
        try
        {
            Assert.AreEqual("o|0", await ScalarTextAsync(connectionString, "SELECT aggkind::text || '|' || aggnumdirectargs FROM pg_aggregate WHERE aggfnoid = 'public.os2'::regproc"));
            Assert.AreEqual("{3}", await ScalarTextAsync(connectionString, "SELECT public.os2() WITHIN GROUP (ORDER BY v, 'a')::text FROM (VALUES (3)) AS s (v)"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A plain aggregate of the same arguments is another object, not the same one.
            WriteSchema(projectDirectory, Function + "CREATE AGGREGATE public.os2 (z int, w text) (SFUNC = public.f, STYPE = int[]);\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual("n|0", await ScalarTextAsync(connectionString, "SELECT aggkind::text || '|' || aggnumdirectargs FROM pg_aggregate WHERE aggfnoid = 'public.os2'::regproc"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task EndRightAfterAQuotedIdentifierEndsTheRoutineBody()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(
            "g466c",
            "CREATE TABLE public.t (x int);\nCREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT CASE WHEN true THEN \"x\"END FROM public.t; END;\n"
            + "CREATE TABLE public.u (id int);\nCOMMENT ON FUNCTION public.f() IS 'c';\n");
        try
        {
            Assert.AreEqual("c", await ScalarTextAsync(connectionString, "SELECT obj_description('public.f'::regproc, 'pg_proc')"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private const string Function = "CREATE FUNCTION public.f(int[], int, text) RETURNS int[] LANGUAGE sql AS 'SELECT $1 || $2';\n";

    private const string OrderedSet = "CREATE AGGREGATE public.os2 (ORDER BY z int, w text) (SFUNC = public.f, STYPE = int[]);\n";

    private static async Task<(string DatabaseName, string ProjectDirectory, string ConnectionString, string ProjectFile)> StartAsync(string name, string schema)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        var connectionString = ConnectionStringFor(databaseName);
        var projectFile = ProjectFile(projectDirectory);
        WriteSchema(projectDirectory, schema);
        var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
        Assert.AreEqual(0, first.ExitCode, first.Output);
        return (databaseName, projectDirectory, connectionString, projectFile);
    }
}
