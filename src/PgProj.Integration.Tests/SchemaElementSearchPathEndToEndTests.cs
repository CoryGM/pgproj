using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-415 against a real server. PostgreSQL creates each element of <c>CREATE SCHEMA s ...</c> with <c>s</c> first on the search path, so a name the element
/// writes without a schema is found in <c>s</c> before <c>public</c>. Every name here is in both schemas. pgproj resolved them along the project's path
/// (<c>public</c>), deployed the elements on it, and so bound them to <c>public</c>'s objects; a name only <c>s</c> had was a build error. Now the elements are
/// created with <c>s</c> first, bound to <c>s</c>'s objects as PostgreSQL binds them, and converge.
/// </summary>
[TestClass]
public sealed class SchemaElementSearchPathEndToEndTests
{
    private const string PublicObjects = """
        CREATE TABLE public.a (id int PRIMARY KEY, pub text);
        CREATE SEQUENCE public.q;
        CREATE TYPE public.mood AS ENUM ('public');
        CREATE FUNCTION public.f() RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1';
        CREATE FUNCTION public.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        """;

    // A type and a function cannot be elements; the project declares them in s on their own, and PostgreSQL finds them in s first all the same.
    private const string SchemaObjects = """
        CREATE TYPE s.mood AS ENUM ('s');
        CREATE FUNCTION s.f() RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 2';
        CREATE FUNCTION s.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        """;

    private const string Elements = """
        CREATE SCHEMA s
            CREATE SEQUENCE q
            CREATE TABLE a (id int PRIMARY KEY, n bigint DEFAULT nextval('q'), m int DEFAULT f(), k mood)
            CREATE TABLE c (id int, a_id int REFERENCES a, n bigint DEFAULT nextval('q'::regclass) CHECK (n > f()))
            CREATE INDEX ic ON c ((f() + id)) WHERE id > f()
            CREATE VIEW v AS SELECT id, n FROM a
            CREATE TRIGGER t BEFORE INSERT ON c FOR EACH ROW WHEN (NEW.id > f()) EXECUTE FUNCTION trg()
            GRANT SELECT ON a TO PUBLIC;
        """;

    [TestMethod]
    public async Task ElementsAreBoundToTheSchemasObjects_AndConverge()
    {
        var databaseName = await CreateDatabaseAsync("g415");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g415_init");
        var projectDirectory = CreateProjectDirectory("g415");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, PublicObjects + Elements + SchemaObjects);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.DoesNotContain("warning", built.Output, StringComparison.OrdinalIgnoreCase);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            // Read with the default search path ("$user", public): a name in s prints with its schema, one in public without.
            Assert.AreEqual(Bound, await ScalarTextAsync(connectionString, BoundQuery));
            Assert.AreEqual("true false", await ScalarTextAsync(connectionString, "SELECT has_table_privilege('public', 's.a', 'SELECT')::text || ' ' || has_table_privilege('public', 'public.a', 'SELECT')::text;"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // Nothing left to deploy.
            var scriptPath = Path.Combine(projectDirectory, "second.sql");
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--output", scriptPath);
            Assert.AreEqual(0, again.ExitCode, "the second publish failed.\n" + again.Output);
            var secondScript = File.Exists(scriptPath) ? await File.ReadAllTextAsync(scriptPath) : string.Empty;
            Assert.DoesNotContain("CREATE", secondScript, StringComparison.Ordinal);
            Assert.DoesNotContain("ALTER", secondScript, StringComparison.Ordinal);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // The same objects written as statements of their own, each name qualified, are the same database.
            WriteSchema(projectDirectory, PublicObjects + SchemaObjects + """
                CREATE SCHEMA s;
                CREATE SEQUENCE s.q;
                CREATE TABLE s.a (id int PRIMARY KEY, n bigint DEFAULT nextval('s.q'), m int DEFAULT s.f(), k s.mood);
                CREATE TABLE s.c (id int, a_id int REFERENCES s.a, n bigint DEFAULT nextval('s.q'::regclass) CHECK (n > s.f()));
                CREATE INDEX ic ON s.c ((s.f() + id)) WHERE id > s.f();
                CREATE VIEW s.v AS SELECT id, n FROM s.a;
                CREATE TRIGGER t BEFORE INSERT ON s.c FOR EACH ROW WHEN (NEW.id > s.f()) EXECUTE FUNCTION s.trg();
                GRANT SELECT ON s.a TO PUBLIC;
                """);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A round trip through init into a second database.
            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);

            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var deployedScaffold = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, deployedScaffold.ExitCode, deployedScaffold.Output);
            Assert.AreEqual(Bound, await ScalarTextAsync(scaffoldConnectionString, BoundQuery));
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ADatabaseThePostgreSqlRanTheStatementIn_IsTheProject()
    {
        // The elements run by PostgreSQL itself, not by publish: what it bound them to is what the project means, so diff finds nothing. (Only relations and
        // sequences can be in s while the statement runs.)
        const string sql = """
            CREATE TABLE public.a (id int PRIMARY KEY, pub text);
            CREATE SEQUENCE public.q;
            CREATE SCHEMA s
                CREATE SEQUENCE q
                CREATE TABLE a (id int PRIMARY KEY, n bigint DEFAULT nextval('q'))
                CREATE TABLE c (id int, a_id int REFERENCES a, n bigint DEFAULT nextval('q'::regclass) CHECK (n < currval('q')))
                CREATE VIEW v AS SELECT id, n FROM a
                CREATE VIEW w AS SELECT id, nextval('q') AS m FROM v
                GRANT SELECT ON a TO PUBLIC;
            """;
        var databaseName = await CreateDatabaseAsync("g415_psql");
        var projectDirectory = CreateProjectDirectory("g415_psql");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, sql);
            WriteSchema(projectDirectory, sql);

            Assert.AreEqual(
                "nextval('s.q'::regclass)|nextval('s.q'::regclass)|s.a|s.a|s.v",
                await ScalarTextAsync(connectionString, """
                    SELECT pg_get_expr(da.adbin, da.adrelid) || '|' || pg_get_expr(dc.adbin, dc.adrelid) || '|' || (SELECT confrelid::regclass::text FROM pg_constraint WHERE contype = 'f')
                        || '|' || (SELECT string_agg(DISTINCT d.refobjid::regclass::text, ',') FROM pg_depend d JOIN pg_rewrite r ON r.oid = d.objid WHERE r.ev_class = 's.v'::regclass AND d.refobjid <> 's.v'::regclass AND d.refclassid = 'pg_class'::regclass)
                        || '|' || (SELECT string_agg(DISTINCT d.refobjid::regclass::text, ',') FROM pg_depend d JOIN pg_rewrite r ON r.oid = d.objid WHERE r.ev_class = 's.w'::regclass AND d.refobjid NOT IN ('s.w'::regclass, 's.q'::regclass) AND d.refclassid = 'pg_class'::regclass)
                    FROM pg_attrdef da, pg_attrdef dc
                    WHERE da.adrelid = 's.a'::regclass AND dc.adrelid = 's.c'::regclass;
                    """));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private const string Bound =
        "s.a.m=s.f()|s.a.n=nextval('s.q'::regclass)|s.c.n=nextval('s.q'::regclass)|k=s.mood|fk=s.a|check=(n > s.f())|index=s.f()|view=s.a|trigger=s.trg()|when=s.f()";

    private const string BoundQuery = """
        SELECT
            (SELECT string_agg(d.adrelid::regclass::text || '.' || a.attname || '=' || pg_get_expr(d.adbin, d.adrelid), '|' ORDER BY d.adrelid::regclass::text COLLATE "C", a.attname COLLATE "C")
             FROM pg_attrdef d JOIN pg_attribute a ON a.attrelid = d.adrelid AND a.attnum = d.adnum WHERE d.adrelid IN ('s.a'::regclass, 's.c'::regclass))
            || '|k=' || (SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 's.a'::regclass AND attname = 'k')
            || '|fk=' || (SELECT confrelid::regclass::text FROM pg_constraint WHERE contype = 'f' AND conrelid = 's.c'::regclass)
            || '|check=' || (SELECT pg_get_expr(conbin, conrelid) FROM pg_constraint WHERE contype = 'c' AND conrelid = 's.c'::regclass)
            || '|index=' || (SELECT string_agg(DISTINCT refobjid::regprocedure::text, ',') FROM pg_depend WHERE objid = 's.ic'::regclass AND refclassid = 'pg_proc'::regclass)
            || '|view=' || (SELECT string_agg(DISTINCT d.refobjid::regclass::text, ',') FROM pg_depend d JOIN pg_rewrite r ON r.oid = d.objid WHERE r.ev_class = 's.v'::regclass AND d.refobjid <> 's.v'::regclass AND d.refclassid = 'pg_class'::regclass)
            || '|trigger=' || (SELECT tgfoid::regprocedure::text FROM pg_trigger WHERE tgname = 't')
            || '|when=' || (SELECT string_agg(DISTINCT d.refobjid::regprocedure::text, ',') FROM pg_trigger t JOIN pg_depend d ON d.objid = t.oid AND d.classid = 'pg_trigger'::regclass AND d.refclassid = 'pg_proc'::regclass AND d.refobjid <> t.tgfoid WHERE t.tgname = 't');
        """;
}
