using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-362 against a real server: a column moved between two types that only case or quoting sets apart (domains <c>"Mood"</c> and <c>mood</c>, an enum <c>"Text"</c> and
/// the built-in <c>text</c>, a domain <c>"D"</c> and <c>d</c>, arrays of them) was never retyped. It is now, and the database converges; ordinary types, enums,
/// domains, arrays, and the built-in spellings (<c>integer</c>, <c>INT4</c>, <c>character varying</c>, <c>timestamptz</c>) written another way are still no change.
/// </summary>
[TestClass]
public sealed class ColumnTypeCaseEndToEndTests
{
    private const string Types = """
        CREATE TYPE public."Mood" AS ENUM ('a', 'b');
        CREATE TYPE public.mood AS ENUM ('a', 'b');
        CREATE TYPE public."Text" AS ENUM ('a', 'b');
        CREATE DOMAIN public."D" AS text;
        CREATE DOMAIN public.d AS text;
        CREATE SCHEMA "S";
        CREATE SCHEMA s;
        CREATE DOMAIN "S".m AS text;
        CREATE DOMAIN s.m AS text;
        """;

    // Domains: when this was written a move between two enums failed whatever their names, since PostgreSQL has no cast from one enum to another. G-389
    // moves it through text; EnumColumnRetypeEndToEndTests covers "Mood" to mood.
    private const string RetypeTypes = """
        CREATE DOMAIN public."Mood" AS text;
        CREATE DOMAIN public.mood AS text;
        CREATE TYPE public."Text" AS ENUM ('a', 'b');
        CREATE DOMAIN public."D" AS text;
        CREATE DOMAIN public.d AS text;
        CREATE SCHEMA "S";
        CREATE SCHEMA s;
        CREATE DOMAIN "S".m AS text;
        CREATE DOMAIN s.m AS text;
        """;

    private const string ColumnTypes = """
        SELECT string_agg(attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attnum)
        FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attnum > 1 AND NOT attisdropped
        """;

    [TestMethod]
    public async Task AColumnMovedToATypeThatOnlyCaseOrQuotingSetsApartIsRetypedAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g362");
        var projectDirectory = CreateProjectDirectory("g362");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, RetypeTypes + """
                CREATE TABLE public.t (id int PRIMARY KEY, a "Mood", b "Mood"[], c "Text", e "D", f "S".m);
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 'a', '{b}', 'a', 'x', 'y');");
            Assert.AreEqual("a \"Mood\", b \"Mood\"[], c \"Text\", e \"D\", f \"S\".m", await ScalarTextAsync(connectionString, ColumnTypes));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // Each column moves to the type of the same name in lower case; a with NOT NULL added at the same time.
            WriteSchema(projectDirectory, RetypeTypes + """
                CREATE TABLE public.t (id int PRIMARY KEY, a mood NOT NULL, b mood[], c text, e d, f s.m);
                """);
            // A move to another type is a cast that may fail or lose values, so it waits for --allow-destructive like any other; the reason keeps the quotes.
            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "column \"a\" type changed (\"Mood\" -> mood)", refused.Output);
            StringAssert.Contains(refused.Output, "column \"f\" type changed (\"S\".m -> s.m)", refused.Output);
            var retyped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, retyped.ExitCode, "publish --execute failed.\n" + retyped.Output);
            Assert.AreEqual("a mood, b mood[], c text, e d, f s.m", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual("a|{b}|a|x|y", await ScalarTextAsync(connectionString, "SELECT a::text || '|' || b::text || '|' || c || '|' || e || '|' || f FROM public.t;"));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, "SELECT attnotnull::text FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attname = 'a';"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task OrdinaryTypesEnumsDomainsArraysAndBuiltInSpellingsConvergeWrittenEitherWay()
    {
        var databaseName = await CreateDatabaseAsync("g362p");
        var projectDirectory = CreateProjectDirectory("g362p");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string first = """
                CREATE TABLE public.t (
                    id integer PRIMARY KEY, n int4, big bigint, s varchar(20), cs character varying(10)[], ts timestamptz, tz timestamp(3) with time zone,
                    num numeric(10,2), flag boolean, txt text, js jsonb, u uuid, m mood, ma mood[], qm "Mood", qma "Mood"[], dd d, qd "D", sm s.m, qsm "S".m, mm public.mood);
                """;
            const string second = """
                CREATE TABLE public.t (
                    id INT4 PRIMARY KEY, n INTEGER, big INT8, s CHARACTER VARYING(20), cs VARCHAR(10)[], ts TIMESTAMP WITH TIME ZONE, tz TIMESTAMPTZ(3),
                    num DECIMAL(10,2), flag BOOL, txt "text", js JSONB, u UUID, m MOOD, ma public.MOOD[], qm public."Mood", qma public."Mood"[], dd D, qd public."D", sm S.M, qsm "S".M, mm mood);
                """;
            WriteSchema(projectDirectory, Types + first);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Types + second);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
