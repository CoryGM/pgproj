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

    /// <summary>G-434: the generated column is a child's own, and the column it uses its parent's (or its parent's parent's), which is altered first.</summary>
    [TestMethod]
    [DataRow("id int", "g int GENERATED ALWAYS AS (id * 3) STORED", "{\"g\": 3, \"id\": 1}", DisplayName = "another expression")]
    [DataRow("id int", "", "{\"id\": 1}", DisplayName = "dropped too")]
    [DataRow("id int", "g bigint", "{\"g\": 10, \"id\": 1}", DisplayName = "made ordinary and retyped")]
    [DataRow("id int, n bigint", "g int GENERATED ALWAYS AS (n * 3) STORED", "{\"g\": 15, \"n\": 5, \"id\": 1}", DisplayName = "another expression, the parent's column retyped")]
    public async Task AParentsColumnChangesWithTheChildsGeneratedColumnThatUsesIt(string parent, string child, string row)
    {
        foreach (var middle in new[] { string.Empty, "CREATE TABLE public.m () INHERITS (public.p);\n" })
        {
            var inherits = $"INHERITS (public.{(middle.Length == 0 ? "p" : "m")})";
            await PublishOverAsync(
                $"CREATE TABLE public.p ({parent});\n{middle}CREATE TABLE public.t ({child}) {inherits};",
                row,
                $"CREATE TABLE public.p (id int, n int);\n{middle}CREATE TABLE public.t (g int GENERATED ALWAYS AS (n * 2) STORED) {inherits};");
        }
    }

    private static async Task PublishOverAsync(string after, string row, string before = "CREATE TABLE public.t (id int PRIMARY KEY, n int, g int GENERATED ALWAYS AS (n * 2) STORED);")
    {
        var databaseName = await CreateDatabaseAsync("g430");
        var projectDirectory = CreateProjectDirectory("g430");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, before);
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
