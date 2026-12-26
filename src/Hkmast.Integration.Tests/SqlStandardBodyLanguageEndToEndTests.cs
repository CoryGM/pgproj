using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-478 against a real server. A SQL-standard body (<c>RETURN</c>, <c>BEGIN ATOMIC</c>) without <c>LANGUAGE</c> is <c>LANGUAGE sql</c>, as PostgreSQL makes it;
/// <c>build</c> refused it twice over. It now builds, publishes, re-diffs empty against what the server reads back, and publishes again with no change.
/// </summary>
[TestClass]
public sealed class SqlStandardBodyLanguageEndToEndTests
{
    [TestMethod]
    public async Task ASqlStandardBodyWithoutLanguagePublishesAsLanguageSqlAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g478");
        var projectDirectory = CreateProjectDirectory("g478");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE FUNCTION public.f() RETURNS int RETURN 1;
                CREATE FUNCTION public.g(a int) RETURNS int IMMUTABLE BEGIN ATOMIC SELECT a + 1; END;
                CREATE PROCEDURE public.pr() BEGIN ATOMIC SELECT 1; END;
                """);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "No diagnostics.");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("f:sql,g:sql,pr:sql", await ScalarTextAsync(connectionString, "SELECT string_agg(p.proname || ':' || l.lanname, ',' ORDER BY p.proname) FROM pg_proc p JOIN pg_language l ON l.oid = p.prolang WHERE p.pronamespace = 'public'::regnamespace;"));
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, "SELECT public.g(1)::text;"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, "the second publish failed.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
