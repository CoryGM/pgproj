using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-464 against a real server (approved 2026-12-22). An <c>INHERITS</c> child's own generated column around a change to its parent: one renamed and made
/// ordinary, one re-pointed at a column the child adds, and one whose expression differs from the parent's new one. Each failed (2BP01, 42703 on 14) or never
/// converged; each now publishes, keeps its values, and leaves <c>diff</c> empty, or, where the server cannot change an expression in place (16), is refused
/// before anything runs with a message saying so.
/// </summary>
[TestClass]
public sealed class ChildGeneratedColumnParentChangeEndToEndTests
{
    [TestMethod]
    public async Task AChildColumnRenamedAndMadeOrdinaryKeepsItsValues()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(
            "g464a",
            "CREATE TABLE public.p (id int, n int);\nCREATE TABLE public.t (z int, g int GENERATED ALWAYS AS (n * 2) STORED) INHERITS (public.p);\n",
            "INSERT INTO public.t (id, n, z) VALUES (1, 21, 0);");
        try
        {
            WriteSchema(projectDirectory, "CREATE TABLE public.p (id int);\nCREATE TABLE public.t (z int,\n-- @renamed-from: g\nh int) INHERITS (public.p);\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual("42", await ScalarTextAsync(connectionString, "SELECT h::text FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 17)]
    public async Task AChildColumnRePointedAtAColumnTheChildAddsIsChangedBeforeTheParentDropsTheOldOne()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync("g464b", RePointedBefore, "INSERT INTO public.k (id, a) VALUES (3, 1);");
        try
        {
            WriteSchema(projectDirectory, RePointedAfter);
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual("12", await ScalarTextAsync(connectionString, "SELECT x::text FROM public.k"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 16, Maximum = 16)]
    public async Task AChildColumnRePointedAtAColumnTheChildAddsIsRefusedOn16BeforeAnythingRuns()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync("g464c", RePointedBefore, "INSERT INTO public.k (id, a) VALUES (3, 1);");
        try
        {
            WriteSchema(projectDirectory, RePointedAfter);
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreNotEqual(0, changed.ExitCode, changed.Output);
            Assert.Contains("only PostgreSQL 17 and later can change it", changed.Output, StringComparison.Ordinal);
            Assert.AreEqual("5", await ScalarTextAsync(connectionString, "SELECT x::text FROM public.k"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 16)]
    public async Task AChildsOwnExpressionIsKeptWhenTheParentsChanges()
    {
        var (databaseName, projectDirectory, connectionString, projectFile) = await StartAsync(
            "g464d",
            "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED);\nCREATE TABLE public.k (z int) INHERITS (public.p);\n",
            "INSERT INTO public.k (id) VALUES (5);");
        try
        {
            WriteSchema(projectDirectory, "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED);\nCREATE TABLE public.k (z int, x int GENERATED ALWAYS AS (id * 2) STORED) INHERITS (public.p);\n");
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            await ExecuteAsync(connectionString, "INSERT INTO public.p (id) VALUES (5);");
            Assert.AreEqual("10|15", await ScalarTextAsync(connectionString, "SELECT (SELECT x FROM public.k)::text || '|' || (SELECT x FROM ONLY public.p)::text"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private const string RePointedBefore =
        "CREATE TABLE public.p (id int, a int, x int GENERATED ALWAYS AS (id * 2) STORED);\nCREATE TABLE public.k (x int GENERATED ALWAYS AS (a * 5) STORED) INHERITS (public.p);\n";

    private const string RePointedAfter =
        "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED);\nCREATE TABLE public.k (m int DEFAULT 4, x int GENERATED ALWAYS AS (id * m) STORED) INHERITS (public.p);\n";

    private static async Task<(string DatabaseName, string ProjectDirectory, string ConnectionString, string ProjectFile)> StartAsync(string name, string schema, string data)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        var connectionString = ConnectionStringFor(databaseName);
        var projectFile = ProjectFile(projectDirectory);
        WriteSchema(projectDirectory, schema);
        var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
        Assert.AreEqual(0, first.ExitCode, first.Output);
        await ExecuteAsync(connectionString, data);
        return (databaseName, projectDirectory, connectionString, projectFile);
    }
}
