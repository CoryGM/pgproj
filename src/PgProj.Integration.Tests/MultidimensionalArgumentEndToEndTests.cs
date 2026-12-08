using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-447 against a real server, on every version: PostgreSQL has one array type whatever the dimensions written, so a <c>GRANT</c>, <c>REVOKE</c> or
/// <c>OWNER TO</c> on <c>f(integer[][])</c> is one on <c>f(integer[])</c>.
/// </summary>
[TestClass]
public sealed class MultidimensionalArgumentEndToEndTests
{
    [TestMethod]
    public async Task APrivilegeOrOwnerOfARoutineWithAMultidimensionalArgumentReachesIt()
    {
        var databaseName = await CreateDatabaseAsync("g447");
        var projectDirectory = CreateProjectDirectory("g447");
        var role = "g447_" + Guid.NewGuid().ToString("N")[..8];
        var connectionString = ConnectionStringFor(databaseName);
        try
        {
            await ExecuteAsync(connectionString, $"CREATE ROLE {role};");
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, $"""
                CREATE FUNCTION public.f(a integer[][]) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
                CREATE FUNCTION public.g(a integer[], b text[][][]) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
                CREATE PROCEDURE public.p(a integer[][]) LANGUAGE sql AS $$ SELECT 1 $$;
                REVOKE ALL ON FUNCTION public.f(integer[][]) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION public.g(integer[][], text[]) TO pg_monitor;
                GRANT EXECUTE ON PROCEDURE public.p(integer[][]) TO pg_monitor;
                ALTER FUNCTION public.f(integer[][]) OWNER TO {role};
                ALTER PROCEDURE public.p(integer[][]) OWNER TO {role};

                """);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            Assert.AreEqual(
                $"f:{role}:false:false, g:postgres:true:true, p:{role}:true:true",
                await ScalarTextAsync(connectionString, """
                    SELECT string_agg(format('%s:%s:%s:%s', proname, CASE WHEN rolsuper THEN 'postgres' ELSE rolname END,
                        EXISTS (SELECT FROM aclexplode(proacl) WHERE grantee = 0)::text,
                        EXISTS (SELECT FROM aclexplode(proacl) WHERE grantee = 'pg_monitor'::regrole)::text), ', ' ORDER BY proname)
                    FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_roles r ON r.oid = p.proowner WHERE pronamespace = 'public'::regnamespace
                    """));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(ConnectionStringFor("postgres"), $"DROP ROLE IF EXISTS {role};");
            TryDeleteDirectory(projectDirectory);
        }
    }

    /// <summary>The same for what is declared with one: an operator, an aggregate and a cast were dropped and created by every publish.</summary>
    [TestMethod]
    public async Task AnOperatorAggregateOrCastDeclaredWithAMultidimensionalTypeConverges()
    {
        var databaseName = await CreateDatabaseAsync("g447o");
        var projectDirectory = CreateProjectDirectory("g447o");
        var connectionString = ConnectionStringFor(databaseName);
        try
        {
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE TYPE public.box2 AS (a integer);
                CREATE FUNCTION public.f(a integer[][], b integer[][]) RETURNS integer[] LANGUAGE sql AS $$ SELECT a $$;
                CREATE FUNCTION public.to_box2(a integer[][]) RETURNS public.box2 LANGUAGE sql AS $$ SELECT ROW(1)::public.box2 $$;
                CREATE OPERATOR public.### (FUNCTION = public.f, LEFTARG = integer[][], RIGHTARG = integer[][]);
                ALTER OPERATOR public.### (integer[], integer[][]) OWNER TO postgres;
                CREATE AGGREGATE public.ag(integer[][]) (SFUNC = public.f, STYPE = integer[][]);
                ALTER AGGREGATE public.ag(integer[]) OWNER TO postgres;
                COMMENT ON AGGREGATE public.ag(integer[][]) IS 'the ag';
                REVOKE ALL ON FUNCTION public.ag(integer[][]) FROM PUBLIC;
                CREATE CAST (integer[][] AS public.box2) WITH FUNCTION public.to_box2(integer[][]);

                """);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            Assert.AreEqual("the ag", await ScalarTextAsync(connectionString, "SELECT obj_description('public.ag(integer[])'::regprocedure, 'pg_proc')"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
