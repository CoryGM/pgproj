using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-426 against a real server, on every version: <c>GRANT</c> and <c>REVOKE</c> naming a function (or procedure) without an argument list mean the schema's one
/// routine of that name, as PostgreSQL resolves them (Supabase's slack-clone example writes <c>grant execute on function public.custom_access_token_hook to
/// supabase_auth_admin</c> and <c>revoke execute on function public.custom_access_token_hook from ... public</c>). Before, both were applied to the routine with
/// no arguments: <c>publish</c> failed with 42883, or refused a revoke of a privilege the function never had.
/// </summary>
[TestClass]
public sealed class RoutineGrantWithoutArgumentsEndToEndTests
{
    private static string NewRole() => $"g426_{Guid.NewGuid():N}"[..20];

    private static string Schema(string role) => $"""
        GRANT EXECUTE ON FUNCTION public.hook TO {role};
        CREATE FUNCTION public.hook(event jsonb) RETURNS jsonb LANGUAGE sql STABLE AS $$ SELECT event $$;
        REVOKE EXECUTE ON FUNCTION public.hook FROM PUBLIC;
        CREATE PROCEDURE public.tidy(a integer) LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE FUNCTION public.tidy(a text) RETURNS text LANGUAGE sql AS $$ SELECT a $$;
        GRANT EXECUTE ON PROCEDURE tidy TO {role};

        """;

    private static string Acl(string routine)
        => $"SELECT coalesce(array_to_string(proacl, ','), '') FROM pg_catalog.pg_proc WHERE oid = '{routine}'::regprocedure";

    [TestMethod]
    public async Task ARoutineNamedWithoutArgumentsIsGrantedConvergesAndPublishesAgain()
    {
        var databaseName = await CreateDatabaseAsync("g426");
        var projectDirectory = CreateProjectDirectory("g426");
        var role = NewRole();
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema(role));

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            // The grant is on hook(jsonb), PUBLIC's default EXECUTE is gone, and the procedure has its grant.
            var hook = await ScalarTextAsync(connectionString, Acl("public.hook(jsonb)"));
            StringAssert.Contains(hook, $"{role}=X/");
            Assert.DoesNotContain(",=X/", "," + hook, "PUBLIC's EXECUTE was revoked");
            // A function and a procedure of one name are not ambiguous to ON PROCEDURE, as PostgreSQL narrows by kind first (G-427's correction).
            StringAssert.Contains(await ScalarTextAsync(connectionString, Acl("public.tidy(integer)")), $"{role}=X/");
            Assert.DoesNotContain(role, await ScalarTextAsync(connectionString, Acl("public.tidy(text)")));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("GRANT", again.Output);
            Assert.DoesNotContain("REVOKE", again.Output);

            // Written with the argument types, it is the same project.
            WriteSchema(projectDirectory, Schema(role).Replace("ON FUNCTION public.hook ", "ON FUNCTION public.hook(jsonb) ", StringComparison.Ordinal));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
        }
    }
}
