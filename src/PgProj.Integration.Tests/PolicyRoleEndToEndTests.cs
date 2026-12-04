using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-361 against a real server: a policy <c>TO current_user</c> (or <c>current_role</c>, <c>session_user</c>, alone or in a list) was deployed with no role,
/// which PostgreSQL takes as <c>TO PUBLIC</c>, and a policy the database had for a named role was dropped and created for every role. Now <c>build</c> fails
/// with the error on the word, and <c>diff</c> and <c>publish</c> refuse before anything runs, so the database keeps its policy as it was.
/// </summary>
[TestClass]
public sealed class PolicyRoleEndToEndTests
{
    private const string Table = "CREATE TABLE public.orders (id integer, owner_name text);\nALTER TABLE public.orders ENABLE ROW LEVEL SECURITY;\n";

    [TestMethod]
    [DataRow("current_user")]
    [DataRow("current_role")]
    [DataRow("session_user")]
    [DataRow("pg_database_owner, current_user")]
    public async Task APolicyForARoleThatDependsOnWhoRunsPublishIsRefusedAndNothingIsDeployed(string roles)
    {
        var databaseName = await CreateDatabaseAsync("g361");
        var projectDirectory = CreateProjectDirectory("g361");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);

            // The database has the policy for a named role, as it would after the user wrote one.
            await ExecuteAsync(connectionString, Table + "CREATE POLICY own_rows ON public.orders TO pg_database_owner USING (owner_name = current_user);");
            WriteSchema(projectDirectory, Table + $"CREATE POLICY own_rows ON public.orders TO {roles} USING (owner_name = current_user);");
            var keyword = roles.Split(", ")[^1];
            var column = $"CREATE POLICY own_rows ON public.orders TO {roles}".Length - keyword.Length + 1;

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(1, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, $":3:{column}-3:{column + keyword.Length}:");
            StringAssert.Contains(built.Output, $"The policy own_rows on public.orders is for {keyword}, which names whoever runs publish, not a fixed role, so pgproj refuses it; name the role instead (TO role_name).");

            var diffed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.AreEqual(1, diffed.ExitCode, diffed.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(1, published.ExitCode, published.Output);
            StringAssert.Contains(published.Output, $"is for {keyword}");
            Assert.IsFalse(published.Output.Contains("CREATE POLICY", StringComparison.Ordinal), published.Output);
            Assert.AreEqual(
                "{pg_database_owner}",
                await ScalarTextAsync(connectionString, "SELECT roles::text FROM pg_catalog.pg_policies WHERE tablename = 'orders' AND policyname = 'own_rows';"),
                "The policy keeps its role: it is not dropped and created for PUBLIC.");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
