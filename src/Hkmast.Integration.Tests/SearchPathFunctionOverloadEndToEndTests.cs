using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-502 against a real server: with the search path <c>app, public</c>, the unqualified function of a cast, an operator, an aggregate, a trigger, and an event trigger is the one
/// PostgreSQL itself finds when it runs the same statements, also when <c>app</c> has a function of the name for other types, and the project re-diffs empty.
/// </summary>
[TestClass]
public sealed class SearchPathFunctionOverloadEndToEndTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE TYPE public.c AS (a int);
        CREATE TYPE app.mood AS ENUM ('sad');
        CREATE TABLE public.t (a int);
        CREATE FUNCTION app.conv(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.conv(public.c) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.eq(text, text) RETURNS boolean LANGUAGE sql AS 'SELECT true';
        CREATE FUNCTION public.eq(boolean, boolean) RETURNS boolean LANGUAGE sql AS 'SELECT true';
        CREATE FUNCTION public.eq(int, app.mood) RETURNS boolean LANGUAGE sql AS 'SELECT true';
        CREATE FUNCTION app.step(text, text) RETURNS text LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION public.step(bigint, int) RETURNS bigint LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION app.fin(text) RETURNS text LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION public.fin(bigint) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.fin(bigint, int) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.comb(text, text) RETURNS text LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION public.comb(bigint, bigint) RETURNS bigint LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION app.pick(text, text) RETURNS text LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION public.pick(anyelement, anyelement) RETURNS anyelement LANGUAGE sql AS 'SELECT $1';
        CREATE FUNCTION app.trg(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.trg() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END';
        CREATE FUNCTION app.evt(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.evt() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN END';
        CREATE CAST (public.c AS int) WITH FUNCTION conv(c);
        CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = mood, FUNCTION = eq);
        CREATE AGGREGATE public.total(int) (SFUNC = step, STYPE = bigint, FINALFUNC = fin, COMBINEFUNC = comb);
        CREATE AGGREGATE public.total_extra(int) (SFUNC = step, STYPE = bigint, FINALFUNC = fin, FINALFUNC_EXTRA);
        CREATE AGGREGATE public.first(int) (SFUNC = pick, STYPE = int);
        CREATE AGGREGATE public.ordered(int ORDER BY int) (SFUNC = step, STYPE = bigint, FINALFUNC = fin);
        CREATE TRIGGER g BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION trg('x');
        CREATE EVENT TRIGGER g502_evt ON ddl_command_end WHEN TAG IN ('CREATE SEQUENCE') EXECUTE FUNCTION evt();
        """;

    // regprocedure writes a name's schema unless the path finds it, so the path is empty but for pg_catalog.
    private const string Found = """
        SET search_path = pg_catalog;
        SELECT string_agg(line, '|' ORDER BY line COLLATE "C") FROM (
            SELECT 'cast ' || castfunc::regprocedure AS line FROM pg_cast WHERE castfunc >= 16384
            UNION ALL SELECT 'operator ' || oprcode::oid::regprocedure FROM pg_operator WHERE oid >= 16384
            UNION ALL SELECT 'aggregate ' || aggfnoid::regprocedure || ' ' || aggtransfn::oid::regprocedure || ' ' || aggfinalfn::oid::regprocedure || ' ' || aggcombinefn::oid::regprocedure
                FROM pg_aggregate WHERE aggfnoid >= 16384
            UNION ALL SELECT 'trigger ' || tgfoid::regprocedure FROM pg_trigger WHERE NOT tgisinternal
            UNION ALL SELECT 'event trigger ' || evtfoid::regprocedure FROM pg_event_trigger) found;
        """;

    [TestMethod]
    public async Task EachFunctionIsTheOnePostgreSqlFinds()
    {
        var databaseName = await CreateDatabaseAsync("g502");
        var directDatabaseName = await CreateDatabaseAsync("g502d");
        var projectDirectory = CreateProjectDirectory("g502", ", \"searchPath\": [\"app\", \"public\"]");
        var connectionString = ConnectionStringFor(databaseName);
        var directConnectionString = ConnectionStringFor(directDatabaseName);
        try
        {
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            await ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + Schema);
            var expected = await ScalarTextAsync(directConnectionString, Found);
            StringAssert.Contains(expected, "operator public.eq(integer,app.mood)", StringComparison.Ordinal);
            StringAssert.Contains(expected, "trigger public.trg()", StringComparison.Ordinal);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Found));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(directDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
