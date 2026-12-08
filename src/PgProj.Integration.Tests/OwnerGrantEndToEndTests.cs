using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-448 against a real server, on every version: a <c>GRANT</c> to the role that owns the object is in effect, so it is not reported by every <c>diff</c>; it still is
/// when the owner lacks the privilege, and it is made when the publish gives the object to another role.
/// </summary>
[TestClass]
public sealed class OwnerGrantEndToEndTests
{
    private static string Schema(string role) => $"""
        CREATE SCHEMA app;
        ALTER SCHEMA app OWNER TO {role};
        GRANT USAGE ON SCHEMA app TO {role};
        CREATE TYPE app.mood AS ENUM ('a');
        ALTER TYPE app.mood OWNER TO {role};
        GRANT USAGE ON TYPE app.mood TO {role};
        CREATE TABLE app.t (id serial, a integer, i integer GENERATED ALWAYS AS IDENTITY);
        ALTER TABLE app.t OWNER TO {role};
        GRANT SELECT, INSERT ON app.t TO {role};
        GRANT UPDATE (a) ON app.t TO {role};
        GRANT USAGE ON SEQUENCE app.t_id_seq TO {role};
        CREATE TABLE app.u (a integer);
        ALTER TABLE app.u OWNER TO {role};
        GRANT ALL ON app.u TO {role} WITH GRANT OPTION;
        CREATE VIEW app.v AS SELECT a FROM app.u;
        ALTER VIEW app.v OWNER TO {role};
        CREATE SEQUENCE app.s;
        ALTER SEQUENCE app.s OWNER TO {role};
        CREATE FUNCTION app.f(a integer[], b app.mood) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        ALTER FUNCTION app.f(integer[], app.mood) OWNER TO {role};
        GRANT EXECUTE ON FUNCTION app.f(integer[], app.mood) TO {role};
        CREATE PROCEDURE app.p(a integer) LANGUAGE sql AS $$ SELECT 1 $$;
        ALTER PROCEDURE app.p(integer) OWNER TO {role};
        GRANT EXECUTE ON PROCEDURE app.p(integer) TO {role};
        CREATE FOREIGN DATA WRAPPER {role}_w;
        GRANT USAGE ON FOREIGN DATA WRAPPER {role}_w TO postgres;
        CREATE SERVER srv FOREIGN DATA WRAPPER {role}_w;
        ALTER SERVER srv OWNER TO {role};
        GRANT USAGE ON FOREIGN SERVER srv TO {role};
        GRANT ALL ON ALL TABLES IN SCHEMA app TO {role};
        GRANT ALL ON ALL SEQUENCES IN SCHEMA app TO {role};
        GRANT ALL ON ALL FUNCTIONS IN SCHEMA app TO {role};
        ALTER DEFAULT PRIVILEGES FOR ROLE {role} GRANT SELECT ON TABLES TO {role};
        ALTER DEFAULT PRIVILEGES FOR ROLE {role} IN SCHEMA app GRANT SELECT ON TABLES TO {role};

        """;

    [TestMethod]
    public async Task AGrantToTheOwnerConverges()
        => await WithRolesAsync("g448", async (projectFile, write, connectionString, role, _) =>
        {
            write(Schema(role));
            await PublishAsync(projectFile, connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // The owners left out of the comparison, and an owner the project does not state (the role that deploys).
            var withoutOwners = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exclude-owners", "--exit-code");
            Assert.AreEqual(0, withoutOwners.ExitCode, withoutOwners.Output);
            write(Schema(role) + "CREATE TABLE app.mine (a integer);\nGRANT SELECT ON app.mine TO postgres;\n");
            await PublishAsync(projectFile, connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });

    [TestMethod]
    public async Task APrivilegeTakenFromTheOwnerIsGivenBack()
        => await WithRolesAsync("g448r", async (projectFile, write, connectionString, role, _) =>
        {
            write($"CREATE TABLE public.t (a integer);\nALTER TABLE public.t OWNER TO {role};\nGRANT SELECT, INSERT ON public.t TO {role};\n");
            await PublishAsync(projectFile, connectionString);
            await ExecuteAsync(connectionString, $"REVOKE INSERT ON public.t FROM {role};");

            var diff = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.Contains("+ Grant", diff.Output);
            await PublishAsync(projectFile, connectionString);
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, $"SELECT has_table_privilege('{role}', 'public.t', 'INSERT')::text"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });

    [TestMethod]
    public async Task AnOwnerThatIsReplacedGetsTheGrantInTheSamePublish()
        => await WithRolesAsync("g448c", async (projectFile, write, connectionString, role, other) =>
        {
            static string Owned(string owner, string grantee) => $"""
                CREATE TABLE public.t (id serial, a integer);
                ALTER TABLE public.t OWNER TO {owner};
                GRANT SELECT ON public.t TO {grantee};
                GRANT UPDATE (a) ON public.t TO {grantee};
                GRANT USAGE ON SEQUENCE public.t_id_seq TO {grantee};
                CREATE FUNCTION public.f(a integer[]) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
                ALTER FUNCTION public.f(integer[]) OWNER TO {owner};
                REVOKE ALL ON FUNCTION public.f(integer[]) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION public.f(integer[]) TO {grantee};

                """;
            write(Owned(role, role));
            await PublishAsync(projectFile, connectionString);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            write(Owned(other, role));
            await PublishAsync(projectFile, connectionString, "--allow-destructive");
            Assert.AreEqual(
                "true true true true false",
                await ScalarTextAsync(connectionString, $"""
                    SELECT concat_ws(' ', has_table_privilege('{role}', 'public.t', 'SELECT')::text, has_column_privilege('{role}', 'public.t', 'a', 'UPDATE')::text,
                        has_sequence_privilege('{role}', 'public.t_id_seq', 'USAGE')::text, has_function_privilege('{role}', 'public.f(integer[])', 'EXECUTE')::text,
                        has_table_privilege('{role}', 'public.t', 'DELETE')::text)
                    """));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });

    private static async Task PublishAsync(string projectFile, string connectionString, params string[] options)
    {
        var published = await RunAsync(["publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements", .. options]);
        Assert.AreEqual(0, published.ExitCode, published.Output);
    }

    private static async Task WithRolesAsync(string name, Func<string, Action<string>, string, string, string, Task> test)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        var connectionString = ConnectionStringFor(databaseName);
        var role = $"{name}_{Guid.NewGuid():N}";
        var other = $"{name}_{Guid.NewGuid():N}";
        try
        {
            await ExecuteAsync(connectionString, $"CREATE ROLE {role}; CREATE ROLE {other};");
            await test(ProjectFile(projectDirectory), sql => WriteSchema(projectDirectory, sql), connectionString, role, other);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(ConnectionStringFor("postgres"), $"DROP ROLE IF EXISTS {role}, {other};");
            TryDeleteDirectory(projectDirectory);
        }
    }
}
