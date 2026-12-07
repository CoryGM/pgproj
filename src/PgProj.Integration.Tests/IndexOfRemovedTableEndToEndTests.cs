using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-431 against a real server: a project that removes a table but still has its index (a warning when <c>schemas</c> is empty), its constraint, or an index of
/// the same name on another table had the table dropped first, and its index with it, so the index's own drop failed (<c>42704</c>).
/// </summary>
[TestClass]
public sealed class IndexOfRemovedTableEndToEndTests
{
    private const string Index = "CREATE INDEX audit_log_actor_idx ON public.audit_log (actor);";
    private const string Check = "ALTER TABLE public.audit_log ADD CONSTRAINT audit_log_actor_check CHECK (actor <> '');";

    [TestMethod]
    [DataRow(Index, 0, DisplayName = "the index stays")]
    [DataRow(Check, 0, DisplayName = "the constraint stays")]
    [DataRow("CREATE TABLE public.events (actor text); CREATE INDEX audit_log_actor_idx ON public.events (actor);", 1, DisplayName = "the index name moves to another table")]
    public async Task ATableIsRemovedWhileTheProjectKeepsWhatWasOnIt(string kept, int indexes)
    {
        var databaseName = await CreateDatabaseAsync("g431");
        var projectDirectory = CreateProjectDirectory("g431");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE TABLE public.audit_log (id bigserial PRIMARY KEY, actor text); " + Index + Check);
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, first.ExitCode, "publish --execute failed.\n" + first.Output);

            WriteSchema(projectDirectory, "CREATE TABLE public.other (id int); " + kept);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, "SELECT (to_regclass('public.audit_log') IS NULL)::text"));
            Assert.AreEqual(indexes.ToString(System.Globalization.CultureInfo.InvariantCulture), await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_indexes WHERE schemaname = 'public'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
