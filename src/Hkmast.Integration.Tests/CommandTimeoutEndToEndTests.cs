using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-455 against a real server: <c>publish --execute</c> stopped any statement after 30 seconds, Npgsql's default, with only <c>Exception while reading from
/// stream</c>. A statement now runs as long as it takes, unless the connection string gives a <c>Command Timeout</c>, which is then named.
/// </summary>
[TestClass]
public sealed class CommandTimeoutEndToEndTests
{
    [TestMethod]
    public async Task AStatementLongerThanThirtySecondsRuns()
    {
        var databaseName = await CreateDatabaseAsync("g455");
        var projectDirectory = CreateProjectDirectory("g455", """, "postdeploy": "./post.sql" """);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            WriteSchema(projectDirectory, "CREATE TABLE public.t (id int PRIMARY KEY);\n");
            File.WriteAllText(Path.Combine(projectDirectory, "post.sql"), "SELECT pg_sleep(31);\nINSERT INTO public.t VALUES (1);\n");

            var published = await RunAsync("publish", "--project", ProjectFile(projectDirectory), "--target-connection", connectionString, "--execute");

            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM public.t"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ACommandTimeoutTheConnectionStringGivesIsKeptAndNamed()
    {
        var databaseName = await CreateDatabaseAsync("g455t");
        var projectDirectory = CreateProjectDirectory("g455t", """, "postdeploy": "./post.sql" """);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            WriteSchema(projectDirectory, "CREATE TABLE public.t (id int PRIMARY KEY);\n");
            File.WriteAllText(Path.Combine(projectDirectory, "post.sql"), "SELECT pg_sleep(5);\n");

            var failed = await RunAsync("publish", "--project", ProjectFile(projectDirectory), "--target-connection", connectionString + ";Command Timeout=1", "--execute");

            Assert.AreEqual(1, failed.ExitCode, failed.Output);
            StringAssert.Contains(failed.Output, "Command Timeout");
            StringAssert.Contains(failed.Output, "Nothing was applied");
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_tables WHERE tablename = 't'"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
