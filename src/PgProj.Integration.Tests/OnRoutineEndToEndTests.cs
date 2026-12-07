using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-429 against a real server, on every version: <c>GRANT</c>, <c>REVOKE ... FROM PUBLIC</c>, and <c>COMMENT ON ROUTINE</c> apply to the function, aggregate, or
/// procedure they name, and <c>GRANT ... ON ALL PROCEDURES|ROUTINES IN SCHEMA</c> to what PostgreSQL covers with each; all converge. Before, each was warned about and
/// ignored, so the grants were not deployed and the comments were lost.
/// </summary>
[TestClass]
public sealed class OnRoutineEndToEndTests
{
    private static string NewRole(string tag) => $"g429{tag}_{Guid.NewGuid():N}"[..20];

    private static string Schema(string r1, string r2, string r3) => $"""
        CREATE SCHEMA app;
        CREATE FUNCTION app.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$;
        CREATE PROCEDURE app.pr(a integer) LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE AGGREGATE app.ag(integer) (SFUNC = int4pl, STYPE = integer);
        CREATE FUNCTION app.h(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$;
        CREATE PROCEDURE app.h(a text) LANGUAGE sql AS $$ SELECT 1 $$;
        GRANT EXECUTE ON ROUTINE app.f TO {r1};
        GRANT EXECUTE ON ROUTINE app.pr(integer), app.ag(integer) TO {r1};
        REVOKE EXECUTE ON ROUTINE app.pr FROM PUBLIC;
        COMMENT ON ROUTINE app.h(text) IS 'the procedure h';
        COMMENT ON ROUTINE app.ag(integer) IS 'the aggregate';
        COMMENT ON ROUTINE app.f IS 'the function';

        CREATE SCHEMA s2;
        CREATE FUNCTION s2.fa() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE PROCEDURE s2.pa() LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE AGGREGATE s2.aa(integer) (SFUNC = int4pl, STYPE = integer);
        GRANT EXECUTE ON ALL PROCEDURES IN SCHEMA s2 TO {r2};
        GRANT EXECUTE ON ALL ROUTINES IN SCHEMA s2 TO {r3};

        """;

    private static string State(string r1, string r2, string r3) => $"""
        SELECT string_agg(p.oid::regprocedure::text || ' ' || p.prokind::text
                   || ' ' || (CASE WHEN p.proacl IS NULL OR array_to_string(p.proacl, ',') ~ '(^|,)=X/' THEN 'public' ELSE 'nopublic' END)
                   || (CASE WHEN array_to_string(p.proacl, ',') LIKE '%{r1}=X/%' THEN ' r1' ELSE '' END)
                   || (CASE WHEN array_to_string(p.proacl, ',') LIKE '%{r2}=X/%' THEN ' r2' ELSE '' END)
                   || (CASE WHEN array_to_string(p.proacl, ',') LIKE '%{r3}=X/%' THEN ' r3' ELSE '' END)
                   || ' ' || coalesce(obj_description(p.oid, 'pg_proc'), '-'), '; ' ORDER BY p.oid::regprocedure::text)
        FROM pg_catalog.pg_proc p WHERE p.pronamespace IN ('app'::regnamespace, 's2'::regnamespace)
        """;

    [TestMethod]
    public async Task OnRoutineAndAllProceduresAndRoutinesAreDeployedAndConverge()
    {
        var databaseName = await CreateDatabaseAsync("g429");
        var projectDirectory = CreateProjectDirectory("g429");
        var (r1, r2, r3) = (NewRole("a"), NewRole("b"), NewRole("c"));
        try
        {
            foreach (var role in new[] { r1, r2, r3 })
            {
                await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            }

            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema(r1, r2, r3));

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.DoesNotContain("not modeled", built.Output);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            Assert.AreEqual(
                "app.ag(integer) a public r1 the aggregate; app.f(integer) f public r1 the function; app.h(integer) f public -; app.h(text) p public the procedure h; "
                    + "app.pr(integer) p nopublic r1 -; "
                    + "s2.aa(integer) a public r3 -; s2.fa() f public r3 -; s2.pa() p public r2 r3 -",
                await ScalarTextAsync(connectionString, State(r1, r2, r3)));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("GRANT", again.Output);
            Assert.DoesNotContain("REVOKE", again.Output);
            Assert.DoesNotContain("COMMENT ON", again.Output);

            // A name a function and a procedure share is not unique to ON ROUTINE, as PostgreSQL refuses it.
            WriteSchema(projectDirectory, Schema(r1, r2, r3) + $"GRANT EXECUTE ON ROUTINE app.h TO {r1};\n");
            var refused = await RunAsync("build", "--project", projectFile);
            Assert.AreNotEqual(0, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "routine name \"app.h\" is not unique");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
            foreach (var role in new[] { r1, r2, r3 })
            {
                await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
            }
        }
    }
}
