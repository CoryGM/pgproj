using Npgsql;
using PgProj.Parser;
using PgProj.Semantics;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-398 against a real server: what PostgreSQL 15 to 18 accept in a publication's row filter (they agree), and that <c>build</c> reports exactly what the server
/// refuses and nothing it accepts. A user-defined type (an enum, a domain, a composite, an extension's type, a cast to one), function, operator, or collation, a
/// system column, a function that is not immutable, a subquery, an aggregate, and a window function are refused; built-in types, operators, collations, and
/// immutable functions are accepted. The end-to-end test shows build and publish both refusing, and publish before it touches the database.
/// </summary>
[TestClass]
public sealed class PublicationRowFilterServerRulesTests
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TYPE app.state AS ENUM ('on', 'off');
        CREATE DOMAIN app.pos AS int CHECK (VALUE > 0);
        CREATE TYPE app.pair AS (a int, b int);
        CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
        CREATE FUNCTION app.f(int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT $1';
        CREATE FUNCTION app.sf(int) RETURNS int LANGUAGE sql STABLE AS 'SELECT $1';
        CREATE FUNCTION app.eq(int, int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT $1 = $2';
        CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.eq);
        CREATE TABLE app.t (
            id int PRIMARY KEY, n int, txt text, ts timestamptz,
            st app.state, sts app.state[], d app.pos, c app.pair, ci text COLLATE app.ci);
        """;

    /// <summary>A filter, and whether the server accepts it. The build must report an error exactly when the server refuses.</summary>
    private static IEnumerable<(string Filter, bool Accepted)> Cases()
    {
        // Refused: user-defined types.
        yield return ("st = 'on'", false);
        yield return ("st IS NOT NULL", false);
        yield return ("sts IS NOT NULL", false);
        yield return ("d > 0", false);
        yield return ("(c).a > 0", false);
        yield return ("n::app.pos > 0", false);
        yield return ("txt::app.state = 'on'", false);

        // Refused: user-defined functions (an immutable one too), operators, and collations (one named, one on the column).
        yield return ("app.f(n) > 0", false);
        yield return ("app.sf(n) > 0", false);
        yield return ("n OPERATOR(app.===) 1", false);
        yield return ("txt COLLATE app.ci = 'a'", false);
        yield return ("ci = 'a'", false);

        // Refused: system columns.
        yield return ("ctid IS NOT NULL", false);
        yield return ("xmin::text = '1'", false);

        // Refused: functions that are not immutable.
        yield return ("ts < now()", false);
        yield return ("n > random()", false);
        yield return ("ts::date < current_date", false);
        yield return ("ts < CURRENT_TIMESTAMP", false);

        // Refused: subqueries, aggregates, and window functions.
        yield return ("n IN (SELECT 1)", false);
        yield return ("n > (SELECT count(*) FROM app.t)", false);
        yield return ("EXISTS (SELECT 1)", false);
        yield return ("n > 0 AND count(*) > 1", false);
        yield return ("n > sum(n) OVER ()", false);

        // Accepted: the same shapes with built-in types, functions, operators, and collations.
        yield return ("n > 0", true);
        yield return ("abs(n) > 0", true);
        yield return ("lower(txt) = 'a'", true);
        yield return ("txt COLLATE \"C\" = 'a'", true);
        yield return ("n::bigint > 0", true);
        yield return ("n = ANY (ARRAY[1, 2]) AND txt IS NOT NULL", true);
        yield return ("ts < '2020-01-01'", true);
        yield return ("ts AT TIME ZONE 'UTC' < '2020-01-01'", true);
        yield return ("CASE WHEN n > 0 THEN true ELSE false END", true);
        yield return ("coalesce(n, 0) > 0", true);
        yield return ("txt ~ 'a'", true);
        yield return ("txt::varchar = 'a'", true);
        yield return ("(n, id) = (1, 2)", true);
        yield return ("n IS DISTINCT FROM 1", true);
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task TheServerRefusesWhatTheBuildReportsAndAcceptsWhatItDoesNot()
    {
        var databaseName = await CreateDatabaseAsync("g398");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Objects);

            var mismatches = new List<string>();
            foreach (var (filter, accepted) in Cases())
            {
                var publication = $"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({filter});";
                var server = await TryAsync(connectionString, publication + " DROP PUBLICATION pub_t;");
                if ((server is null) != accepted)
                {
                    mismatches.Add($"server, {filter}: {(accepted ? "refused: " + server : "accepted")}");
                }

                var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(Objects + publication)]);
                var reported = model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error);
                if (reported == accepted)
                {
                    mismatches.Add($"build, {filter}: {(accepted ? "reported " + string.Join("; ", model.Diagnostics.Select(static d => d.Message)) : "reported nothing")}");
                }

                if (server is not null && !server.StartsWith("0A000 invalid publication WHERE expression", StringComparison.Ordinal))
                {
                    // An aggregate or a window function is refused earlier, by the parser's own checks.
                    Assert.IsTrue(server.StartsWith("42803 ", StringComparison.Ordinal) || server.StartsWith("42P20 ", StringComparison.Ordinal), $"{filter}: {server}");
                }
            }

            Assert.AreEqual(0, mismatches.Count, string.Join(Environment.NewLine, mismatches));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task TheServerRefusesAnExtensionsTypeAndFunctionAndTheBuildWarnsWhenTheProjectDeclaresTheExtension()
    {
        var databaseName = await CreateDatabaseAsync("g398x");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, "CREATE EXTENSION citext; CREATE TABLE public.e (id int PRIMARY KEY, name citext, n int);");

            foreach (var filter in new[] { "name = 'a'", "n::text::citext = 'a'" })
            {
                var server = await TryAsync(connectionString, "CREATE PUBLICATION pub_e FOR TABLE public.e WHERE (" + filter + "); DROP PUBLICATION pub_e;");
                StringAssert.Contains(server, "invalid publication WHERE expression", filter);
            }

            var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(
                "CREATE EXTENSION citext; CREATE TABLE public.e (id int PRIMARY KEY, name citext); CREATE PUBLICATION pub_e FOR TABLE public.e WHERE (name = 'a');")]);
            Assert.IsTrue(
                model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Warning && d.Message.Contains("The publication pub_e, table public.e:", StringComparison.Ordinal)),
                string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task ARowFilterTheCheckDoesNotCoverIsStillRefusedByTheServer()
    {
        // The documented limits of the build check: a cast that is a conversion through text, and a stable built-in function outside the list of known ones.
        var databaseName = await CreateDatabaseAsync("g398l");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Objects);

            foreach (var filter in new[] { "n::text = '1'", "to_char(ts, 'YYYY') = '2020'", "ts::date = '2020-01-01'" })
            {
                var server = await TryAsync(connectionString, $"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({filter}); DROP PUBLICATION pub_t;");
                StringAssert.Contains(server, "invalid publication WHERE expression", filter);
            }
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task EveryFunctionTheCheckCallsNonImmutableOrAnAggregateIsOneInPgProc()
    {
        var databaseName = await CreateDatabaseAsync("g398f");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            foreach (var name in PublicationRowFilterCheckPass.NonImmutableFunctions)
            {
                var overloads = await ScalarTextAsync(connectionString, $"SELECT count(*) FILTER (WHERE provolatile <> 'i')::text || '/' || count(*)::text FROM pg_proc WHERE pronamespace = 'pg_catalog'::regnamespace AND proname = '{name}'");
                var parts = overloads.Split('/');
                Assert.IsTrue(parts[1] != "0" && parts[0] == parts[1], $"{name}: {overloads} overloads are not immutable");
            }

            foreach (var name in PublicationRowFilterCheckPass.AggregateFunctions)
            {
                var aggregates = await ScalarTextAsync(connectionString, $"SELECT count(*) FROM pg_proc WHERE pronamespace = 'pg_catalog'::regnamespace AND proname = '{name}' AND prokind = 'a'");
                Assert.AreNotEqual("0", aggregates, name);
            }
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task BuildAndPublishBothRefuseAFilterThePublishWouldFailOnAndPublishDoesNotTouchTheDatabase()
    {
        var databaseName = await CreateDatabaseAsync("g398e");
        var projectDirectory = CreateProjectDirectory("g398e");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, "CREATE TABLE public.untouched (id int PRIMARY KEY);");
            WriteSchema(projectDirectory, """
                CREATE TABLE public.untouched (id int PRIMARY KEY);
                CREATE SCHEMA app;
                CREATE TYPE app.state AS ENUM ('on', 'off');
                CREATE TABLE app.t (id int PRIMARY KEY, st app.state);
                CREATE PUBLICATION pub_t FOR TABLE app.t WHERE (st = 'on');
                """);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(1, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "The publication pub_t, table app.t: its row filter uses the column st, whose type app.state is user-defined.");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(1, published.ExitCode, published.Output);
            StringAssert.Contains(published.Output, "The publication pub_t, table app.t:");
            Assert.IsFalse(published.Output.Contains("0A000", StringComparison.Ordinal), "publish must refuse before the server does.\n" + published.Output);
            Assert.AreEqual("public.untouched", await ScalarTextAsync(connectionString, "SELECT string_agg(schemaname || '.' || tablename, ',') FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_publication"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_namespace WHERE nspname = 'app'"));

            // The same project with a filter of a built-in type builds clean and publishes.
            WriteSchema(projectDirectory, """
                CREATE TABLE public.untouched (id int PRIMARY KEY);
                CREATE SCHEMA app;
                CREATE TYPE app.state AS ENUM ('on', 'off');
                CREATE TABLE app.t (id int PRIMARY KEY, st app.state);
                CREATE PUBLICATION pub_t FOR TABLE app.t WHERE (id > 0);
                """);
            var fixedBuild = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, fixedBuild.ExitCode, fixedBuild.Output);
            var fixedPublish = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, fixedPublish.ExitCode, fixedPublish.Output);
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_publication_rel"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    /// <summary>The server's message when the statements fail; null when they all run.</summary>
    private static async Task<string?> TryAsync(string connectionString, string sql)
    {
        try
        {
            await ExecuteAsync(connectionString, sql);
            return null;
        }
        catch (PostgresException exception)
        {
            return $"{exception.SqlState} {exception.MessageText}";
        }
    }
}
