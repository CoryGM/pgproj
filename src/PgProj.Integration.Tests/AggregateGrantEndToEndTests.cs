using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-388 against a real server: <c>GRANT ... ON ALL FUNCTIONS IN SCHEMA</c> covers the schema's aggregates as well as its functions (and not its procedures), so a
/// project that says it deploys to a database where the aggregate has the grant, reads back as the same thing (<c>0/0/0</c>), and a second publish changes nothing.
/// Each claim about PostgreSQL's own behavior is checked here, not assumed.
/// </summary>
[TestClass]
public sealed class AggregateGrantEndToEndTests
{
    private static string NewRole() => $"g388_{Guid.NewGuid():N}"[..20];

    private static string Objects(string schema) => $"""
        CREATE SCHEMA {schema};
        CREATE FUNCTION {schema}.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$;
        CREATE PROCEDURE {schema}.p() LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE AGGREGATE {schema}.ag(integer) (SFUNC = int4pl, STYPE = integer);

        """;

    private static async Task<string> RolesWithExecuteAsync(string connectionString, string role, string schema)
        => await ScalarTextAsync(connectionString, $"""
            SELECT string_agg(p.proname || '=' || (a.grantee IS NOT NULL)::text, ' ' ORDER BY p.proname)
            FROM pg_catalog.pg_proc p
            LEFT JOIN LATERAL (SELECT grantee FROM pg_catalog.aclexplode(p.proacl) WHERE grantee = '{role}'::regrole AND privilege_type = 'EXECUTE') a ON true
            WHERE p.pronamespace = '{schema}'::regnamespace
            """);

    [TestMethod]
    public async Task PostgreSqlsAllFunctionsCoversAggregatesButNotProceduresAndAllRoutinesCoversBoth()
    {
        var databaseName = await CreateDatabaseAsync("g388pg");
        var role = NewRole();
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Objects("s1") + Objects("s2") + Objects("s3") + Objects("s4"));

            await ExecuteAsync(connectionString, $"GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA s1 TO {role};");
            Assert.AreEqual("ag=true f=true p=false", await RolesWithExecuteAsync(connectionString, role, "s1"), "ALL FUNCTIONS: aggregates yes, procedures no.");

            await ExecuteAsync(connectionString, $"GRANT EXECUTE ON ALL PROCEDURES IN SCHEMA s2 TO {role};");
            Assert.AreEqual("ag=false f=false p=true", await RolesWithExecuteAsync(connectionString, role, "s2"), "ALL PROCEDURES: procedures only.");

            await ExecuteAsync(connectionString, $"GRANT EXECUTE ON ALL ROUTINES IN SCHEMA s3 TO {role};");
            Assert.AreEqual("ag=true f=true p=true", await RolesWithExecuteAsync(connectionString, role, "s3"), "ALL ROUTINES: functions, aggregates, and procedures.");

            // The rules for objects created afterwards: ON FUNCTIONS covers an aggregate, and a procedure as well (unlike ALL FUNCTIONS IN SCHEMA).
            await ExecuteAsync(connectionString, $"ALTER DEFAULT PRIVILEGES IN SCHEMA s4 GRANT EXECUTE ON FUNCTIONS TO {role};");
            await ExecuteAsync(connectionString, "CREATE AGGREGATE s4.later(integer) (SFUNC = int4pl, STYPE = integer); CREATE PROCEDURE s4.later_p() LANGUAGE sql AS $$ SELECT 1 $$;");
            var later = await ScalarTextAsync(connectionString, $"SELECT string_agg(p.proname, ' ' ORDER BY p.proname) FROM pg_catalog.pg_proc p WHERE p.pronamespace = 's4'::regnamespace AND p.proname LIKE 'later%' AND p.proacl::text LIKE '%{role}=X%'");
            Assert.AreEqual("later later_p", later, "ALTER DEFAULT PRIVILEGES ... ON FUNCTIONS: an aggregate created afterwards, and a procedure too.");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
        }
    }

    [TestMethod]
    public async Task AllFunctionsInSchemaGrantsAnAggregateConvergesAndASecondPublishChangesNothing()
    {
        var databaseName = await CreateDatabaseAsync("g388");
        var projectDirectory = CreateProjectDirectory("g388");
        var role = NewRole();
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);

            // The grant is written first, before the objects it covers, so it must be ordered after the aggregate.
            WriteSchema(projectDirectory, $"GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA app TO {role};\n" + Objects("app"));

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("ag=true f=true p=false", await RolesWithExecuteAsync(connectionString, role, "app"), published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("GRANT", again.Output, "A second publish must have nothing to grant.\n" + again.Output);
            Assert.DoesNotContain("REVOKE", again.Output, "A second publish must have nothing to revoke.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AnAggregateGrantTheProjectDoesNotStateIsRevoked()
    {
        var databaseName = await CreateDatabaseAsync("g388r");
        var projectDirectory = CreateProjectDirectory("g388r");
        var role = NewRole();
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Objects("app") + $"GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA app TO {role};");
            WriteSchema(projectDirectory, Objects("app"));

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("ag=false f=false p=false", await RolesWithExecuteAsync(connectionString, role, "app"), published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
            TryDeleteDirectory(projectDirectory);
        }
    }
}
