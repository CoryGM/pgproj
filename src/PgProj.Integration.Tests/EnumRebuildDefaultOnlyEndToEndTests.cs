using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-392 against a real server: an enum type that loses a label is rebuilt under the columns of its type (G-191), and a column of another type whose default
/// only names the enum (<c>text DEFAULT 'happy'::mood</c>) was taken for one of them. It is now left on its own type, and only its default is taken off before
/// the rebuild and set again after, so the old type can be dropped. The rows come through, the database converges, and a second publish changes nothing.
/// </summary>
[TestClass]
public sealed class EnumRebuildDefaultOnlyEndToEndTests
{
    private const string Sql = """
        CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');
        CREATE TABLE public.t (id int PRIMARY KEY, c text DEFAULT 'happy'::mood, m mood DEFAULT 'sad');
        CREATE TABLE public.u (id int PRIMARY KEY, note text NOT NULL DEFAULT 'sad'::mood);
        CREATE INDEX t_c ON public.t (c);
        CREATE VIEW public.v AS SELECT id, c, m FROM public.t;
        """;

    private const string Labels = "SELECT string_agg(enumlabel, ',' ORDER BY enumsortorder) FROM pg_enum WHERE enumtypid = 'public.mood'::regtype";

    private const string ColumnTypes = """
        SELECT string_agg(attrelid::regclass || '.' || attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attrelid::regclass::text, attnum)
        FROM pg_attribute WHERE attrelid IN ('public.t'::regclass, 'public.u'::regclass) AND attnum > 1 AND NOT attisdropped
        """;

    private const string Defaults = """
        SELECT string_agg(adrelid::regclass || '.' || attname || '=' || pg_get_expr(adbin, adrelid), ', ' ORDER BY adrelid::regclass::text, attnum)
        FROM pg_attrdef JOIN pg_attribute ON attrelid = adrelid AND attnum = adnum WHERE adrelid IN ('public.t'::regclass, 'public.u'::regclass)
        """;

    [TestMethod]
    public async Task AColumnWhoseDefaultOnlyNamesARebuiltEnumKeepsItsTypeAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g392");
        var projectDirectory = CreateProjectDirectory("g392");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);
            var created = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, created.ExitCode, "publish --execute failed.\n" + created.Output);
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 'free text', 'happy'); INSERT INTO public.u VALUES (1, 'not a label');");

            // mood loses 'meh' and is rebuilt under m; c and note are text, and only their defaults name mood.
            WriteSchema(projectDirectory, Edit(Sql, "('happy', 'sad', 'meh')", "('happy', 'sad')"));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            Assert.AreEqual("happy,sad", await ScalarTextAsync(connectionString, Labels));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_type WHERE typname = 'mood_pgproj_old'"));
            Assert.AreEqual("t.c text, t.m mood, u.note text", await ScalarTextAsync(connectionString, ColumnTypes));
            Assert.AreEqual(
                "t.c='happy'::mood, t.m='sad'::mood, u.note='sad'::mood",
                await ScalarTextAsync(connectionString, Defaults));
            Assert.AreEqual("1:free text:happy", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', id, c, m) FROM public.v"));
            Assert.AreEqual("1:not a label", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', id, note) FROM public.u"));
            await ExecuteAsync(connectionString, "INSERT INTO public.t (id) VALUES (2); INSERT INTO public.u (id) VALUES (2);");
            Assert.AreEqual("2:happy:sad:sad", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', t.id, c, m, note) FROM public.t JOIN public.u USING (id) WHERE id = 2"));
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

    [TestMethod]
    [DataRow("a addr, ")]
    [DataRow("")]
    public async Task ACompositeColumnWhoseDefaultOnlyNamesTheTypeKeepsItsTypeAndConverges(string addressColumn)
    {
        // The type is rebuilt (G-119), with or without a column of it: in place, the default would keep the old field's type.
        var sql = $"""
            CREATE TYPE public.addr AS (street text, zip varchar(5));
            CREATE TABLE public.t (id int PRIMARY KEY, {addressColumn}s text DEFAULT (ROW('x', 'y')::addr)::text);
            """;
        var databaseName = await CreateDatabaseAsync("g392comp");
        var projectDirectory = CreateProjectDirectory("g392comp");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE TYPE public.addr AS (street text, zip varchar(5));");
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            WriteSchema(projectDirectory, sql);
            var created = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, created.ExitCode, "publish --execute failed.\n" + created.Output);
            await ExecuteAsync(connectionString, "INSERT INTO public.t (id, s) VALUES (1, 'kept');");

            WriteSchema(projectDirectory, Edit(sql, "zip varchar(5)", "zip varchar(10)"));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            Assert.AreEqual(
                addressColumn.Length > 0 ? "a addr, s text" : "s text",
                await ScalarTextAsync(connectionString, "SELECT string_agg(attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attnum) FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attnum > 1 AND NOT attisdropped"));
            Assert.AreEqual("character varying(10)", await ScalarTextAsync(connectionString, "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'public.addr'::regclass AND attname = 'zip'"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_type WHERE typname = 'addr_pgproj_old'"));
            Assert.AreEqual("kept", await ScalarTextAsync(connectionString, "SELECT s FROM public.t WHERE id = 1"));
            await ExecuteAsync(connectionString, "INSERT INTO public.t (id) VALUES (2);");
            Assert.AreEqual("(x,y)", await ScalarTextAsync(connectionString, "SELECT s FROM public.t WHERE id = 2"));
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

    [TestMethod]
    public async Task AnEnumOnlyADefaultNamesIsRebuiltAndConverges()
    {
        const string only = """
            CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');
            CREATE TABLE public.u (id int PRIMARY KEY, note text NOT NULL DEFAULT 'sad'::mood);
            """;
        var databaseName = await CreateDatabaseAsync("g392only");
        var projectDirectory = CreateProjectDirectory("g392only");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            // The type first: a table whose default is all that names the type is not ordered after it (a separate defect).
            WriteSchema(projectDirectory, "CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');");
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            WriteSchema(projectDirectory, only);
            var created = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, created.ExitCode, "publish --execute failed.\n" + created.Output);
            await ExecuteAsync(connectionString, "INSERT INTO public.u VALUES (1, 'meh');");

            WriteSchema(projectDirectory, Edit(only, "('happy', 'sad', 'meh')", "('happy', 'sad')"));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            Assert.AreEqual("happy,sad", await ScalarTextAsync(connectionString, Labels));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_type WHERE typname = 'mood_pgproj_old'"));
            Assert.AreEqual("u.note text", await ScalarTextAsync(connectionString, ColumnTypes.Replace("('public.t'::regclass, 'public.u'::regclass)", "('public.u'::regclass)", StringComparison.Ordinal)));
            Assert.AreEqual("u.note='sad'::mood", await ScalarTextAsync(connectionString, Defaults.Replace("('public.t'::regclass, 'public.u'::regclass)", "('public.u'::regclass)", StringComparison.Ordinal)));
            Assert.AreEqual("1:meh", await ScalarTextAsync(connectionString, "SELECT concat_ws(':', id, note) FROM public.u"), "a text column keeps a value the enum no longer has");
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
