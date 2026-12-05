using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-376 against a real server. PostgreSQL allows a dot, a double quote, or a space at either end in a quoted name; pgproj joined names with dots and trimmed
/// them, so <c>"a.b".c</c> and <c>a."b.c"</c>, or <c>" t"</c> and <c>t</c>, were one object, and a dotted table name was a missing table. A project of such
/// names (tables, a constraint, an index, a foreign key between them, a view, a sequence owned by a column, a trigger, a policy, a comment, a grant) now
/// deploys, converges, publishes nothing the second time, and goes through <c>init</c> into another database unchanged.
/// </summary>
[TestClass]
public sealed class OddNamesEndToEndTests
{
    private const string Sql = """
        CREATE SCHEMA "a.b";
        CREATE SCHEMA a;
        CREATE TABLE "a.b".c (id int CONSTRAINT "c.pk" PRIMARY KEY, " note" text);
        CREATE TABLE a."b.c" (id int PRIMARY KEY, c_id int CONSTRAINT "fk.c" REFERENCES "a.b".c (id), qty int CONSTRAINT "qty.positive" CHECK (qty > 0));
        CREATE TABLE public." t" (x int);
        CREATE TABLE public.t (y text);
        CREATE TABLE public."t " (z date);
        CREATE INDEX "b.c_qty_idx" ON a."b.c" (qty);
        CREATE INDEX t_note_idx ON "a.b".c (" note");
        CREATE VIEW a."v.w" AS SELECT id, qty FROM a."b.c";
        CREATE SEQUENCE a."seq.n" OWNED BY a."b.c".qty;
        CREATE FUNCTION a."touch.fn"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER "tr.1" BEFORE INSERT ON a."b.c" FOR EACH ROW EXECUTE FUNCTION a."touch.fn"();
        ALTER TABLE a."b.c" ENABLE ROW LEVEL SECURITY;
        CREATE POLICY "p.1" ON a."b.c" USING (qty > 0);
        COMMENT ON TABLE "a.b".c IS 'in the dotted schema';
        COMMENT ON CONSTRAINT "qty.positive" ON a."b.c" IS 'a positive quantity';
        COMMENT ON COLUMN public." t".x IS 'leading space';
        GRANT SELECT ON a."v.w" TO PUBLIC;
        """;

    [TestMethod]
    public async Task ObjectsWithDotsAndSpacesInTheirNamesDeployConvergeAndGoThroughInit()
    {
        var databaseName = await CreateDatabaseAsync("g376");
        var projectDirectory = CreateProjectDirectory("g376");
        var scaffoldDatabase = await CreateDatabaseAsync("g376init");
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), "pgproj-g376-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, "build failed.\n" + built.Output);
            Assert.DoesNotContain("missing", built.Output, StringComparison.OrdinalIgnoreCase);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("3", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind = 'r' AND relname IN (' t', 't', 't ');"));
            Assert.AreEqual("c", await ScalarTextAsync(connectionString, "SELECT relname FROM pg_class WHERE relnamespace = '\"a.b\"'::regnamespace AND relkind = 'r';"));
            Assert.AreEqual("fk.c:c", await ScalarTextAsync(connectionString, "SELECT conname || ':' || (SELECT relname FROM pg_class WHERE oid = confrelid) FROM pg_constraint WHERE conrelid = 'a.\"b.c\"'::regclass AND contype = 'f';"));
            Assert.AreEqual("a positive quantity", await ScalarTextAsync(connectionString, "SELECT obj_description(oid, 'pg_constraint') FROM pg_constraint WHERE conname = 'qty.positive';"));
            Assert.AreEqual("leading space", await ScalarTextAsync(connectionString, "SELECT col_description('public.\" t\"'::regclass, 1);"));
            Assert.AreEqual("qty", await ScalarTextAsync(connectionString, "SELECT a.attname FROM pg_depend d JOIN pg_attribute a ON a.attrelid = d.refobjid AND a.attnum = d.refobjsubid WHERE d.objid = 'a.\"seq.n\"'::regclass AND d.deptype = 'a';"));
            Assert.AreEqual("tr.1", await ScalarTextAsync(connectionString, "SELECT tgname FROM pg_trigger WHERE tgrelid = 'a.\"b.c\"'::regclass AND NOT tgisinternal;"));
            Assert.AreEqual("p.1", await ScalarTextAsync(connectionString, "SELECT polname FROM pg_policy WHERE polrelid = 'a.\"b.c\"'::regclass;"));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, "SELECT has_table_privilege('public', 'a.\"v.w\"', 'SELECT')::text;"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, "the second publish failed.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // init reads them back into a project that deploys the same objects to another database.
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--project", scaffoldProject, "--source-connection", connectionString);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);
            var scaffoldConnection = ConnectionStringFor(scaffoldDatabase);
            var republished = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnection, "--execute");
            Assert.AreEqual(0, republished.ExitCode, "publish of the scaffolded project failed.\n" + republished.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnection);
            await AssertDiffIsEmptyAsync(projectFile, scaffoldConnection);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabase);
            TryDeleteDirectory(projectDirectory);
            TryDeleteDirectory(scaffoldDirectory);
        }
    }

    [TestMethod]
    public async Task ATableRenamedFromANameWithATrailingSpaceIsAChange()
    {
        var databaseName = await CreateDatabaseAsync("g376rename");
        var projectDirectory = CreateProjectDirectory("g376rename");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, "CREATE TABLE public.\"t \" (x int);");
            WriteSchema(projectDirectory, "CREATE TABLE public.t (x int);");

            var diff = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.AreEqual(0, diff.ExitCode, diff.Output);
            StringAssert.Contains(diff.Output, "public.t");
            StringAssert.Contains(diff.Output, "public.\"t \"");

            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, refused.ExitCode, "dropping \"t \" must need --allow-destructive.\n" + refused.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("t", await ScalarTextAsync(connectionString, "SELECT string_agg(relname, ',') FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind = 'r';"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
