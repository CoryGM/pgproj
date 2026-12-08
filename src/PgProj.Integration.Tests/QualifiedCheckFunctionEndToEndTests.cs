using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-443 against a real server, on every version: a constraint that names a <c>public</c> function or type with its schema is not dropped and added by the next
/// publish. The table's schema, a partition, an <c>INHERITS</c> child, an exclusion constraint, and a routine's body that names one are covered.
/// </summary>
[TestClass]
public sealed class QualifiedCheckFunctionEndToEndTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE DOMAIN public.small AS integer;
        CREATE FUNCTION public.is_ok(p integer) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT p > 0 $$;
        CREATE FUNCTION public.all_ok(p integer[], q boolean) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT q OR p[1] > 0 $$;
        CREATE FUNCTION public.twice(p integer) RETURNS integer LANGUAGE sql IMMUTABLE AS $$ SELECT p * 2 $$;
        CREATE FUNCTION app.is_ok(p integer) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT p > 1 $$;
        CREATE FUNCTION public.calls(p integer) RETURNS boolean LANGUAGE sql AS $$ SELECT public.is_ok(p) $$;
        CREATE FUNCTION public.calls_atomic(p integer) RETURNS boolean LANGUAGE sql BEGIN ATOMIC SELECT public.is_ok(p); END;
        CREATE PROCEDURE public.runs(p integer) LANGUAGE sql AS $$ SELECT public.is_ok(p) $$;
        CREATE TABLE public.t (
            a integer NOT NULL,
            b integer[] NOT NULL,
            CONSTRAINT t_a_check CHECK (public.is_ok(a)),
            CONSTRAINT t_b_check CHECK (cardinality(b) BETWEEN 1 AND 8 AND public.all_ok(b, true)),
            CONSTRAINT t_small_check CHECK (a::public.small < 100),
            CONSTRAINT t_app_check CHECK (app.is_ok(a)));
        COMMENT ON CONSTRAINT t_a_check ON public.t IS 'kept';
        CREATE TABLE app.t (a integer NOT NULL, CONSTRAINT t_a_check CHECK (public.is_ok(a)), CONSTRAINT t_app_check CHECK (app.is_ok(a)));
        CREATE TABLE public.parted (a integer NOT NULL, CONSTRAINT parted_a_check CHECK (public.is_ok(a))) PARTITION BY RANGE (a);
        CREATE TABLE public.parted_1 PARTITION OF public.parted FOR VALUES FROM (1) TO (10);
        CREATE TABLE public.parent (a integer NOT NULL, CONSTRAINT parent_a_check CHECK (public.is_ok(a)));
        CREATE TABLE public.child (CONSTRAINT child_a_check CHECK (public.is_ok(a))) INHERITS (public.parent);
        CREATE TABLE public.ex (a integer, CONSTRAINT ex_excl EXCLUDE USING btree ((public.twice(a)) WITH =) WHERE (public.is_ok(a)));

        """;

    private const string ConstraintsQuery = "SELECT string_agg(oid::text || conname, ',' ORDER BY oid) FROM pg_catalog.pg_constraint WHERE contype IN ('c', 'x') AND oid >= 16384";

    [TestMethod]
    public async Task AConstraintThatNamesAPublicFunctionWithItsSchemaConverges()
    {
        var databaseName = await CreateDatabaseAsync("g443");
        var projectDirectory = CreateProjectDirectory("g443");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var before = await ScalarTextAsync(connectionString, ConstraintsQuery);
            published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(before, await ScalarTextAsync(connectionString, ConstraintsQuery), "The constraints are the same ones after a second publish.");

            // Written without the schema it is the same function; app's is another.
            WriteSchema(projectDirectory, Edit(Schema, "CONSTRAINT t_a_check CHECK (public.is_ok(a)),\n    CONSTRAINT t_b_check", "CONSTRAINT t_a_check CHECK (is_ok(a)),\n    CONSTRAINT t_b_check"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Edit(Schema, "CREATE TABLE app.t (a integer NOT NULL, CONSTRAINT t_a_check CHECK (public.is_ok(a))", "CREATE TABLE app.t (a integer NOT NULL, CONSTRAINT t_a_check CHECK (app.is_ok(a))"));
            published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(
                "CHECK (app.is_ok(a))",
                await ScalarTextAsync(connectionString, "SELECT pg_get_constraintdef(oid) FROM pg_catalog.pg_constraint WHERE conrelid = 'app.t'::regclass AND conname = 't_a_check'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
