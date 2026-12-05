using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-395 against a real server (the user's decision of 2026-12-04): PostgreSQL has no cast between two composite types, so a column moved from one to another
/// failed at publish. Its value is now rebuilt by field name, as a composite type's rebuild does (G-119): reordered fields keep their values (no silent swap), a
/// field the new type adds is null, a field it lacks is dropped (so the move waits for <c>--allow-destructive</c>), a nested composite field is rebuilt by name
/// too, an array moves element by element, a domain over a composite moves the same way, a null column stays null and a row of nulls stays one. The database
/// converges and a second publish changes nothing. A column moved off a composite type the same publish rebuilds goes straight to its new type.
/// </summary>
[TestClass]
public sealed class CompositeColumnMoveEndToEndTests
{
    private const string Types = """
        CREATE TYPE public.c1 AS (a int, b text);
        CREATE TYPE public.c2 AS (b text, a bigint, z int);
        CREATE TYPE public.c4 AS (a int);
        CREATE TYPE public.c5 AS (a bigint, b varchar(5));
        CREATE DOMAIN public.d_c1 AS public.c1;
        CREATE DOMAIN public.d_c2 AS public.c2;
        CREATE TYPE public.o1 AS (id int, n public.c1);
        CREATE TYPE public.o2 AS (n public.c2, id int);
        """;

    private const string ColumnTypes = """
        SELECT string_agg(attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attnum)
        FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attnum > 1 AND NOT attisdropped
        """;

    [TestMethod]
    public async Task AColumnMovedBetweenCompositesIsRebuiltByFieldNameAndConverges()
    {
        await WithProjectAsync("g395move", Types + """
            CREATE TABLE public.t (id int PRIMARY KEY, r c1 DEFAULT ROW(1, 'x')::c1, s c1, arr c1[], al c1[], d d_c1, o o1);
            """, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, """
                INSERT INTO public.t VALUES
                    (1, ROW(1, 'one'), ROW(5, 'five'), ARRAY[ROW(1, 'a')::c1, NULL, ROW(2, 'b')::c1], ARRAY[ROW(1, 'a')::c1], ROW(7, 'seven'), ROW(10, ROW(3, 'three')::c1)),
                    (2, NULL, NULL, NULL, NULL, NULL, NULL),
                    (3, ROW(NULL, NULL), ROW(NULL, NULL), '{}', '{}', ROW(NULL, NULL), ROW(NULL, ROW(NULL, NULL)::c1)),
                    (4, ROW(4, NULL), ROW(NULL, 'four'), ARRAY[NULL::c1], NULL, NULL, ROW(11, NULL));
                """);

            // Reordered, added, and widened fields (with a default); a field removed; an array that does not line up and one that does; a domain over a
            // composite to a domain over another; a nested composite field of another type.
            WriteSchema(projectDirectory, Types + """
                CREATE TABLE public.t (id int PRIMARY KEY, r c2 DEFAULT ROW('y', 2, 3)::c2, s c4, arr c2[], al c5[], d d_c2, o o2);
                """);
            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "column \"s\" type changed (c1 -> c4)", refused.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("r c2, s c4, arr c2[], al c5[], d d_c2, o o2", await ScalarTextAsync(connectionString, ColumnTypes));

            // Each field by name: c2 is (b, a, z), so (1, 'one') reads (one,1,) with z null; a null stays null and a row of nulls stays one.
            Assert.AreEqual(
                "1|(one,1,)|(5)|{\"(a,1,)\",NULL,\"(b,2,)\"}|{\"(1,a)\"}|(seven,7,)|(\"(three,3,)\",10)"
                + "#2|null|null|null|null|null|null"
                + "#3|(,,)|()|{}|{}|(,,)|(\"(,,)\",)"
                + "#4|(,4,)|()|{NULL}|null|null|(,11)",
                await ScalarTextAsync(connectionString, """
                    SELECT string_agg(concat_ws('|', id, coalesce(r::text, 'null'), coalesce(s::text, 'null'), coalesce(arr::text, 'null'), coalesce(al::text, 'null'),
                        coalesce(d::text, 'null'), coalesce(o::text, 'null')), '#' ORDER BY id)
                    FROM public.t
                    """));
            Assert.AreEqual("one:1:null", await ScalarTextAsync(connectionString, "SELECT (r).b || ':' || (r).a || ':' || coalesce((r).z::text, 'null') FROM public.t WHERE id = 1"));
            Assert.AreEqual("three:3", await ScalarTextAsync(connectionString, "SELECT ((o).n).b || ':' || ((o).n).a FROM public.t WHERE id = 1"));
            Assert.AreEqual("true:false", await ScalarTextAsync(connectionString, "SELECT (r IS NULL)::text || ':' || (r::text IS NULL)::text FROM public.t WHERE id = 3"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_proc WHERE proname LIKE '%pgproj_move'"), "the move's function was dropped");
            StringAssert.Contains(await ScalarTextAsync(connectionString, "SELECT pg_get_expr(adbin, adrelid) FROM pg_attrdef WHERE adrelid = 'public.t'::regclass"), "'y'");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("ALTER TABLE", again.Output, "a second publish changes nothing");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task AValueANewFieldCannotTakeStopsThePublishAndChangesNothing()
    {
        await WithProjectAsync("g395fit", Types + """
            CREATE TABLE public.t (id int PRIMARY KEY, c c1);
            """, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, ROW(1, 'too long'));");
            WriteSchema(projectDirectory, Types + """
                CREATE TABLE public.t (id int PRIMARY KEY, c c5);
                """);

            var failed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreNotEqual(0, failed.ExitCode, failed.Output);
            StringAssert.Contains(failed.Output, "value too long for type character varying(5)", failed.Output);
            Assert.AreEqual("c c1", await ScalarTextAsync(connectionString, ColumnTypes), "rolled back");
            Assert.AreEqual("(1,\"too long\")", await ScalarTextAsync(connectionString, "SELECT c::text FROM public.t"));
        });
    }

    [TestMethod]
    public async Task ANestedArrayWhoseFieldsDoNotLineUpIsRefusedBeforeAnythingRuns()
    {
        const string types = """
            CREATE TYPE public.c1 AS (a int, b text);
            CREATE TYPE public.c2 AS (b text, a int);
            CREATE TYPE public.oa1 AS (id int, ns public.c1[]);
            CREATE TYPE public.oa2 AS (id int, ns public.c2[]);
            """;
        await WithProjectAsync("g395nest", types + """
            CREATE TABLE public.t (id int PRIMARY KEY, c oa1, other int);
            """, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, ROW(1, ARRAY[ROW(1, 'a')::c1]), 1);");
            WriteSchema(projectDirectory, types + """
                CREATE TABLE public.t (id int PRIMARY KEY, c oa2, other bigint);
                """);

            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreNotEqual(0, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "its field \"ns\" is an array of the composite type public.c1 that becomes public.c2", refused.Output);
            Assert.AreEqual("c oa1, other integer", await ScalarTextAsync(connectionString, ColumnTypes), "nothing ran");
        });
    }

    [TestMethod]
    public async Task AColumnMovedOffACompositeTheSamePublishRebuildsGoesStraightToItsNewType()
    {
        // a narrows x and loses w, so it is rebuilt under its columns; c leaves it for b, which keeps w, and holds a value of x the narrowed a cannot take.
        const string before = """
            CREATE TYPE public.a AS (x text, y int, w int);
            CREATE TYPE public.b AS (w int, y int, x text);
            CREATE TABLE public.t (id int PRIMARY KEY, c a, e a, ca a[]);
            """;
        await WithProjectAsync("g395swap", before, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, ROW('long', 2, 9), ROW('ok', 3, 4), ARRAY[ROW('arr', 5, 6)::a, NULL]);");
            WriteSchema(projectDirectory, """
                CREATE TYPE public.a AS (x varchar(2), y int);
                CREATE TYPE public.b AS (w int, y int, x text);
                CREATE TABLE public.t (id int PRIMARY KEY, c b, e a, ca b[]);
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("c b, e a, ca b[]", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual("(9,2,long)|(ok,3)|{\"(6,5,arr)\",NULL}", await ScalarTextAsync(connectionString, "SELECT concat_ws('|', c, e, ca) FROM public.t"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_type WHERE typname IN ('a_pgproj_old', '_a_pgproj_old')"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    private static async Task WithProjectAsync(string prefix, string sql, Func<string, string, string, Task> test)
    {
        var databaseName = await CreateDatabaseAsync(prefix);
        var projectDirectory = CreateProjectDirectory(prefix);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, sql);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            await test(connectionString, projectDirectory, projectFile);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
