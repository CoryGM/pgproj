using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-393 against a real server: an enum type that loses a label is rebuilt under its columns (G-191), and a column of it that the same publish drops was moved
/// onto the rebuilt type first, so a row holding the removed label stopped the publish although the column was going away. Such a column is now dropped
/// before the old type is, and not moved; an index on it goes with it, a view on another column of the table is rebuilt, a renamed column is still moved,
/// the rows of the columns kept come through, the database converges, and a second publish changes nothing.
/// </summary>
[TestClass]
public sealed class EnumRebuildDroppedColumnEndToEndTests
{
    private const string Sql = """
        CREATE TYPE public.mood AS ENUM ('happy', 'sad');
        CREATE TABLE public.t (id int PRIMARY KEY, keep mood, gone mood DEFAULT 'sad', also_gone mood[], old_name mood);
        CREATE INDEX t_gone ON public.t (gone);
        CREATE VIEW public.v AS SELECT id, keep FROM public.t;
        """;

    private const string After = """
        CREATE TYPE public.mood AS ENUM ('happy');
        CREATE TABLE public.t (
            id int PRIMARY KEY,
            keep mood,
            -- @renamed-from: old_name
            new_name mood
        );
        CREATE VIEW public.v AS SELECT id, keep FROM public.t;
        """;

    private const string ColumnTypes = """
        SELECT string_agg(attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attnum)
        FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attnum > 1 AND NOT attisdropped
        """;

    [TestMethod]
    public async Task AColumnTheSamePublishDropsIsNotMovedOntoTheRebuiltEnum()
    {
        var databaseName = await CreateDatabaseAsync("g393");
        var projectDirectory = CreateProjectDirectory("g393");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);
            var created = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, created.ExitCode, "publish --execute failed.\n" + created.Output);
            // The dropped columns hold the label the type loses; the kept and renamed ones do not.
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 'happy', 'sad', '{sad,happy}', 'happy'), (2, NULL, 'sad', NULL, NULL);");

            WriteSchema(projectDirectory, After);
            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "gone", "dropping a column needs consent");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            Assert.AreEqual("happy", await ScalarTextAsync(connectionString, "SELECT string_agg(enumlabel, ',' ORDER BY enumsortorder) FROM pg_enum WHERE enumtypid = 'public.mood'::regtype"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_type WHERE typname = 'mood_pgproj_old'"));
            Assert.AreEqual("keep mood, new_name mood", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual("1:happy:happy|2", await ScalarTextAsync(connectionString, "SELECT string_agg(concat_ws(':', id, keep, new_name), '|' ORDER BY id) FROM public.t"));
            Assert.AreEqual("1:happy|2", await ScalarTextAsync(connectionString, "SELECT string_agg(concat_ws(':', id, keep), '|' ORDER BY id) FROM public.v"));
            Assert.AreEqual("t_pkey", await ScalarTextAsync(connectionString, "SELECT string_agg(indexrelid::regclass::text, ',' ORDER BY 1) FROM pg_index WHERE indrelid = 'public.t'::regclass"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("ALTER TABLE", again.Output, "a second publish changes nothing");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
