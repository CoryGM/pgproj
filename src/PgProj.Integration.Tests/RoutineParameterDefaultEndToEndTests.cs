using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-387 against a real server: a routine parameter's <c>DEFAULT</c> that PostgreSQL prints its own way (<c>to_tsvector('app.cfg', 'a')</c> as
/// <c>to_tsvector('app.cfg'::regconfig, 'a'::text)</c>) is compared as the server renders it, the project's on a temporary function with the same arguments in
/// a transaction that is always rolled back, so it converges after <c>publish</c>, where before every <c>diff</c> reported the routine changed. Another default
/// is still a change, both ways.
/// </summary>
[TestClass]
public sealed class RoutineParameterDefaultEndToEndTests
{
    private const string Prelude = """
        CREATE SCHEMA app;
        CREATE TEXT SEARCH CONFIGURATION app.cfg (COPY = pg_catalog.simple);
        CREATE TYPE app.st AS ENUM ('on', 'off');

        """;

    [TestMethod]
    [DataRow("FUNCTION app.f(v tsvector DEFAULT to_tsvector('app.cfg', 'a')) RETURNS int LANGUAGE sql AS 'SELECT 1'")]
    [DataRow("FUNCTION app.f(q tsquery DEFAULT plainto_tsquery('app.cfg', 'a b')) RETURNS int LANGUAGE sql AS 'SELECT 1'")]
    [DataRow("FUNCTION app.f(a int, d date DEFAULT date_trunc('month', now())::date) RETURNS int LANGUAGE sql AS 'SELECT 1'")]
    [DataRow("FUNCTION app.f(s app.st DEFAULT 'on', n text DEFAULT lower('X' || 'Y')) RETURNS int LANGUAGE sql AS 'SELECT 1'")]
    [DataRow("FUNCTION app.f(a int[] DEFAULT ARRAY[1, 2], OUT r int) LANGUAGE sql AS 'SELECT 1'")]
    [DataRow("FUNCTION app.f(b numeric DEFAULT -1.5) RETURNS TABLE (x int) LANGUAGE sql AS 'SELECT 1'")]
    [DataRow("PROCEDURE app.p(INOUT v tsvector DEFAULT to_tsvector('app.cfg', 'a')) LANGUAGE sql AS 'SELECT v'")]
    public async Task AParameterDefaultConverges(string routine)
    {
        var databaseName = await CreateDatabaseAsync("g387");
        var projectDirectory = CreateProjectDirectory("g387");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            // The prelude is made first: a routine whose default uses a text search configuration is not yet ordered after it (a defect of its own).
            await ExecuteAsync(connectionString, Prelude);
            WriteSchema(projectDirectory, Prelude + $"CREATE {routine};\n");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.IsFalse(again.Output.Contains("CREATE OR REPLACE", StringComparison.Ordinal) || again.Output.Contains("DROP ", StringComparison.Ordinal), again.Output);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [DataRow("to_tsvector('app.cfg', 'a')", "to_tsvector('app.cfg', 'b')")]
    [DataRow("to_tsvector('app.cfg', 'a')", "to_tsvector('simple', 'a')")]
    [DataRow("to_tsvector('app.cfg', 'a')", null)]
    public async Task AnotherDefaultIsStillAChangeBothWays(string first, string? second)
    {
        await AssertChangedAsync(first, second);
        await AssertChangedAsync(second, first);
    }

    private static string Function(string? defaultExpression)
        => $"CREATE FUNCTION app.f(v tsvector{(defaultExpression is null ? string.Empty : " DEFAULT " + defaultExpression)}) RETURNS int LANGUAGE sql AS 'SELECT 1';\n";

    private static async Task AssertChangedAsync(string? live, string? project)
    {
        var databaseName = await CreateDatabaseAsync("g387c");
        var projectDirectory = CreateProjectDirectory("g387c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Prelude + Function(live));
            WriteSchema(projectDirectory, Prelude + Function(project));

            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            StringAssert.Contains(found.Output, "app.f");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
