using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-457 against a real server: a column an expression of a table's own names with the table (<c>t.s</c>) or with its schema and the table (<c>public.t.s</c>) is
/// stored by PostgreSQL without them. Each such expression converged only through the tree, and an enum literal, which only PostgreSQL's rendering types, never did:
/// <c>diff</c> reported it after every publish and <c>publish</c> dropped and made it again (a generated column dropped and added). Each now converges, a second
/// publish changes nothing, the same object written without the table is no change, and a real change is still seen.
/// </summary>
[TestClass]
public sealed class OwnTableQualifierEndToEndTests
{
    private const string Qualified = """
        CREATE TYPE public.st AS ENUM ('x', 'y');
        CREATE TABLE public.t (
            id int PRIMARY KEY,
            s public.st,
            b text,
            r int4range,
            g boolean GENERATED ALWAYS AS (t.s = 'x') STORED,
            CONSTRAINT k CHECK (t.s IN ('x', 'y') AND public.t.b <> ''),
            CONSTRAINT x EXCLUDE USING gist (r WITH &&) WHERE (t.s = 'x')
        );
        CREATE INDEX i_where ON public.t (s) WHERE t.s = 'x';
        CREATE INDEX i_key ON public.t ((t.s = 'x'), lower(public.t.b));
        ALTER TABLE public.t ENABLE ROW LEVEL SECURITY;
        CREATE POLICY p ON public.t USING (t.s = 'x') WITH CHECK (public.t.b <> '');
        CREATE STATISTICS st ON (t.s = 'x'), b FROM public.t;
        CREATE TABLE public.pt (s public.st) PARTITION BY LIST ((pt.s = 'x'));
        CREATE TABLE public.pt_x PARTITION OF public.pt FOR VALUES IN (true);

        """;

    [TestMethod]
    public async Task EachExpressionNamingItsTableConvergesAndAChangeIsSeen()
    {
        var databaseName = await CreateDatabaseAsync("g457");
        var projectDirectory = CreateProjectDirectory("g457");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Qualified);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("CHECK (((s = ANY (ARRAY['x'::st, 'y'::st])) AND (b <> ''::text)))", await ScalarTextAsync(connectionString, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'k'"), "PostgreSQL stores it without the table.");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("DROP ", again.Output, "A second publish changes nothing.\n" + again.Output);
            Assert.DoesNotContain("CREATE INDEX", again.Output, again.Output);

            // The same objects written without the table.
            WriteSchema(projectDirectory, Qualified.Replace("public.t.", string.Empty, StringComparison.Ordinal).Replace("pt.s", "s", StringComparison.Ordinal).Replace("t.s", "s", StringComparison.Ordinal));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A real change, written with the table, is seen.
            WriteSchema(projectDirectory, Qualified.Replace("CREATE INDEX i_where ON public.t (s) WHERE t.s = 'x';", "CREATE INDEX i_where ON public.t (s) WHERE t.s = 'y';", StringComparison.Ordinal));
            var changed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            StringAssert.Contains(changed.Output, "~ Index public.i_where", changed.Output);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AQuotedTableOrAnotherSchemasTableConverges()
    {
        // A quoted table's name in its CHECK failed the build ("references unresolved identifier").
        var databaseName = await CreateDatabaseAsync("g457q");
        var projectDirectory = CreateProjectDirectory("g457q");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE SCHEMA s;
                CREATE TYPE s.st AS ENUM ('x', 'y');
                CREATE TABLE s."Orders" (id int PRIMARY KEY, st s.st, CONSTRAINT k CHECK ("Orders".st = 'x' OR s."Orders".st = 'y'));
                CREATE TABLE s.t (id int PRIMARY KEY, a int CHECK (t.a > 0));

                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("t_a_check", await ScalarTextAsync(connectionString, "SELECT conname FROM pg_constraint WHERE conrelid = 's.t'::regclass AND contype = 'c'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ARenamedColumnNamedWithItsTableConverges()
    {
        // The finding: after the rename, diff reported the check changed after every publish.
        var databaseName = await CreateDatabaseAsync("g457r");
        var projectDirectory = CreateProjectDirectory("g457r");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE TABLE public.t (id int PRIMARY KEY, code text, CONSTRAINT c CHECK (t.code <> ''));\n");
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            await ExecuteAsync(connectionString, "INSERT INTO public.t VALUES (1, 'kept');");

            WriteSchema(projectDirectory, "CREATE TABLE public.t (id int PRIMARY KEY,\n    -- @renamed-from: code\n    sku text, CONSTRAINT c CHECK (t.sku <> ''));\n");
            var renamed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, renamed.ExitCode, renamed.Output);
            Assert.AreEqual("kept", await ScalarTextAsync(connectionString, "SELECT sku FROM public.t"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task APublicationRowFilterNamingItsTableConverges()
    {
        var databaseName = await CreateDatabaseAsync("g457p");
        var projectDirectory = CreateProjectDirectory("g457p");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, "CREATE TABLE public.t (id int PRIMARY KEY, v varchar(10));\nCREATE PUBLICATION g457_pub FOR TABLE public.t WHERE (t.id > 0 AND public.t.v <> 'x') WITH (publish = 'insert');\n");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await ExecuteAsync(ConnectionStringFor(databaseName), "DROP PUBLICATION IF EXISTS g457_pub;");
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
