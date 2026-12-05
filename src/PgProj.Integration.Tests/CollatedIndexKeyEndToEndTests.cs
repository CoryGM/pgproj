using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-351 against a real server: a key written as an expression with a top-level <c>COLLATE</c> converges. PostgreSQL strips that <c>COLLATE</c> into the key's
/// collation, so <c>(name COLLATE "und-x-icu")</c> is stored as the column <c>name</c> with that collation and <c>(lower(name) COLLATE "C")</c> as the
/// expression <c>lower(name)</c> with the collation <c>C</c>; a changed collation is still found and deployed.
/// </summary>
[TestClass]
public sealed class CollatedIndexKeyEndToEndTests
{
    private const string Sql = """
        CREATE TABLE public.team (id uuid PRIMARY KEY, name text NOT NULL, code text COLLATE "C", archived_utc timestamptz NULL);
        CREATE INDEX team_name_icu_idx ON public.team ((name COLLATE "und-x-icu"), id) WHERE archived_utc IS NULL;
        CREATE INDEX team_lower_c_idx ON public.team ((lower(name) COLLATE "C"));
        CREATE INDEX team_mixed_idx ON public.team ((name COLLATE "C"), lower(code));
        CREATE INDEX team_code_idx ON public.team ((code COLLATE "C"));

        """;

    [TestMethod]
    public async Task AKeyWithATopLevelCollateConvergesAndAChangedCollationIsStillFound()
    {
        var databaseName = await CreateDatabaseAsync("g351");
        var projectDirectory = CreateProjectDirectory("g351");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            var plan = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.IsFalse(plan.Output.Contains("CREATE INDEX", StringComparison.Ordinal), "A second publish proposes nothing.\n" + plan.Output);

            // Another collation on the column key is another key: found, and deployed.
            WriteSchema(projectDirectory, Edit(Sql, "(name COLLATE \"und-x-icu\")", "(name COLLATE \"C\")"));
            var changedColumn = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, changedColumn.ExitCode, changedColumn.Output);
            var appliedColumn = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, appliedColumn.ExitCode, appliedColumn.Output);
            Assert.AreEqual(
                "CREATE INDEX team_name_icu_idx ON public.team USING btree (name COLLATE \"C\", id) WHERE (archived_utc IS NULL)",
                await ScalarTextAsync(connectionString, "SELECT pg_get_indexdef('public.team_name_icu_idx'::regclass)"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // And on the expression key.
            var bothChanged = Edit(Edit(Sql, "(name COLLATE \"und-x-icu\")", "(name COLLATE \"C\")"), "(lower(name) COLLATE \"C\")", "(lower(name) COLLATE \"POSIX\")");
            WriteSchema(projectDirectory, bothChanged);
            var changedExpression = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, changedExpression.ExitCode, changedExpression.Output);
            var appliedExpression = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, appliedExpression.ExitCode, appliedExpression.Output);
            Assert.AreEqual(
                "CREATE INDEX team_lower_c_idx ON public.team USING btree (lower(name) COLLATE \"POSIX\")",
                await ScalarTextAsync(connectionString, "SELECT pg_get_indexdef('public.team_lower_c_idx'::regclass)"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
