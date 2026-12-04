using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-389 against a real server: PostgreSQL has no cast from one enum type to another (nor from one range type to another), so a column moved between two of
/// them failed at publish with <c>42846: cannot cast type ... to ...</c>. The move now goes through text, for the enum itself, a domain over it, and an array of
/// it, with the column's default dropped before the move and set after; the rows come through, the database converges, and a second publish changes nothing.
/// A row holding a label the new type lacks stops the publish, and nothing is changed. A column moved off an enum that the same publish rebuilds goes straight to
/// its new type.
/// </summary>
[TestClass]
public sealed class EnumColumnRetypeEndToEndTests
{
    private const string Types = """
        CREATE TYPE public.mood AS ENUM ('happy', 'sad');
        CREATE TYPE public.feeling AS ENUM ('happy', 'sad', 'calm');
        CREATE TYPE public."Mood" AS ENUM ('happy', 'sad');
        CREATE TYPE public.small AS ENUM ('happy');
        CREATE DOMAIN public.d_mood AS public.mood;
        CREATE DOMAIN public.d_feeling AS public.feeling;
        CREATE TYPE public.r_int AS RANGE (subtype = int4);
        """;

    private const string ColumnTypes = """
        SELECT string_agg(attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attnum)
        FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attnum > 1 AND NOT attisdropped
        """;

    [TestMethod]
    public async Task AColumnMovedBetweenEnumsKeepsItsRowsAndConverges()
    {
        await WithProjectAsync("g389enum", Types + """
            CREATE TABLE public.t (id int PRIMARY KEY, a mood NOT NULL DEFAULT 'happy', b mood[], c mood, d d_mood, e "Mood", f mood);
            """, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 'sad', '{sad,happy}', 'sad', 'sad', 'sad', 'sad'), (2, 'happy', NULL, NULL, NULL, NULL, 'happy');");

            // Enum to enum (with its default), an array, enum to a domain over another enum, a domain over an enum to another enum, a quoted name to its lower case,
            // and a move that already worked (an enum to text).
            WriteSchema(projectDirectory, Types + """
                CREATE TABLE public.t (id int PRIMARY KEY, a feeling NOT NULL DEFAULT 'calm', b feeling[], c d_feeling, d feeling, e mood, f text);
                """);
            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "column \"a\" type changed (mood -> feeling)", refused.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("a feeling, b feeling[], c d_feeling, d feeling, e mood, f text", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual(
                "1:sad:{sad,happy}:sad:sad:sad:sad|2:happy::happy", // concat_ws leaves the nulls out
                await ScalarTextAsync(connectionString, "SELECT string_agg(concat_ws(':', id, a, coalesce(b::text, ''), c, d, e, f), '|' ORDER BY id) FROM public.t"));
            Assert.AreEqual("'calm'::feeling", await ScalarTextAsync(connectionString, "SELECT pg_get_expr(adbin, adrelid) FROM pg_attrdef WHERE adrelid = 'public.t'::regclass"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("ALTER TABLE", again.Output, "a second publish changes nothing");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task ARowHoldingALabelTheNewEnumLacksStopsThePublishAndChangesNothing()
    {
        await WithProjectAsync("g389miss", Types + """
            CREATE TABLE public.t (id int PRIMARY KEY, c mood DEFAULT 'happy', other int);
            """, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 'sad', 1), (2, 'happy', 2);");
            WriteSchema(projectDirectory, Types + """
                CREATE TABLE public.t (id int PRIMARY KEY, c small DEFAULT 'happy', other bigint);
                """);

            var failed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreNotEqual(0, failed.ExitCode, failed.Output);
            StringAssert.Contains(failed.Output, "invalid input value for enum small: \"sad\"", failed.Output);
            Assert.AreEqual("c mood, other integer", await ScalarTextAsync(connectionString, ColumnTypes), "rolled back");
            Assert.AreEqual("1:sad|2:happy", await ScalarTextAsync(connectionString, "SELECT string_agg(id || ':' || c, '|' ORDER BY id) FROM public.t"));
            Assert.AreEqual("'happy'::mood", await ScalarTextAsync(connectionString, "SELECT pg_get_expr(adbin, adrelid) FROM pg_attrdef WHERE adrelid = 'public.t'::regclass"));
        });
    }

    [TestMethod]
    public async Task AColumnMovedBetweenRangesKeepsItsRowsAndConverges()
    {
        await WithProjectAsync("g389range", Types + """
            CREATE TABLE public.t (id int PRIMARY KEY, a int4range, b r_int, c int4range[], d int4multirange, e int8range);
            """, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, '[1,5)', '[2,3)', '{\"[1,2)\",empty}', '{[1,3),[5,7)}', '[3,4)'), (2, 'empty', NULL, NULL, NULL, NULL);");
            WriteSchema(projectDirectory, Types + """
                CREATE TABLE public.t (id int PRIMARY KEY, a int8range, b int4range, c int8range[], d int8multirange, e r_int);
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("a int8range, b int4range, c int8range[], d int8multirange, e r_int", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual(
                "1:[1,5):[2,3):{\"[1,2)\",empty}:{[1,3),[5,7)}:[3,4)|2:empty",
                await ScalarTextAsync(connectionString, "SELECT string_agg(concat_ws(':', id, a, b, c, d, e), '|' ORDER BY id) FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("ALTER TABLE", again.Output, "a second publish changes nothing");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        });
    }

    [TestMethod]
    public async Task AColumnMovedOffAnEnumTheSamePublishRebuildsGoesStraightToItsNewType()
    {
        // mood loses 'sad' and is rebuilt under its columns; c leaves it for feeling, which keeps 'sad', and holds 'sad'.
        const string before = """
            CREATE TYPE public.mood AS ENUM ('happy', 'sad');
            CREATE TYPE public.feeling AS ENUM ('happy', 'sad');
            CREATE TABLE public.t (id int PRIMARY KEY, c mood DEFAULT 'sad', e mood);
            """;
        await WithProjectAsync("g389swap", before, async (connectionString, projectDirectory, projectFile) =>
        {
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 'sad', 'happy');");
            WriteSchema(projectDirectory, Edit(Edit(before, "ENUM ('happy', 'sad');\nCREATE TYPE public.feeling", "ENUM ('happy');\nCREATE TYPE public.feeling"), "c mood", "c feeling"));

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("c feeling, e mood", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual("1:sad:happy", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', id, c, e) FROM public.t"));
            Assert.AreEqual("happy", await ScalarTextAsync(connectionString, "SELECT string_agg(enumlabel, ',' ORDER BY enumsortorder) FROM pg_enum WHERE enumtypid = 'public.mood'::regtype"));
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
