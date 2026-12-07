using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-430 against a real server: PostgreSQL 15 and later refuse to drop a column a generated column uses (<c>2BP01</c>), and PostgreSQL 14 drops both. A publish
/// that drops the column and also drops the generated column, gives it another expression, or makes it ordinary does the generated column first.
/// </summary>
[TestClass]
public sealed class GeneratedColumnDropOrderEndToEndTests
{
    [TestMethod]
    [DataRow("id int PRIMARY KEY, m int, g int GENERATED ALWAYS AS (m * 3) STORED", "{\"g\": null, \"m\": null, \"id\": 1}", DisplayName = "another expression")]
    [DataRow("id int PRIMARY KEY", "{\"id\": 1}", DisplayName = "dropped too")]
    [DataRow("id int PRIMARY KEY, g int", "{\"g\": 10, \"id\": 1}", DisplayName = "made ordinary, keeping its values")]
    [DataRow("id int PRIMARY KEY, g bigint", "{\"g\": 10, \"id\": 1}", DisplayName = "made ordinary and retyped")]
    public Task AColumnIsDroppedWithTheGeneratedColumnThatUsesItChanged(string columns, string row)
        => PublishOverAsync($"CREATE TABLE public.t ({columns});", row);

    [TestMethod]
    public Task AColumnIsRetypedWhenTheGeneratedColumnThatUsesItBecomesOrdinary()
        => PublishOverAsync("CREATE TABLE public.t (id int PRIMARY KEY, n bigint, g int);", "{\"g\": 10, \"n\": 5, \"id\": 1}");

    private static async Task PublishOverAsync(string after, string row)
    {
        var databaseName = await CreateDatabaseAsync("g430");
        var projectDirectory = CreateProjectDirectory("g430");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE TABLE public.t (id int PRIMARY KEY, n int, g int GENERATED ALWAYS AS (n * 2) STORED);");
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, first.ExitCode, "publish --execute failed.\n" + first.Output);
            await ExecuteAsync(connectionString, "INSERT INTO public.t (id, n) VALUES (1, 5);");

            WriteSchema(projectDirectory, after);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual(row, await ScalarTextAsync(connectionString, "SELECT to_jsonb(t)::text FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
