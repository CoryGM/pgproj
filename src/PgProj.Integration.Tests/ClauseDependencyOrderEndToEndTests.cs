using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-371 against a real server: objects whose clauses use an operator, an aggregate, a cast to a project type, a collation, or a text search configuration,
/// each declared before what it uses, are created after it, and dropped before it when both are removed. Before the fix the first publish failed with
/// <c>operator does not exist</c>, <c>type "app.mood" does not exist</c> and the like.
/// </summary>
[TestClass]
public sealed class ClauseDependencyOrderEndToEndTests
{
    private const string Base = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (id int, n text);
        CREATE FUNCTION app.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$;

        """;

    private const string Users = """
        CREATE POLICY p_op ON app.t USING (id OPERATOR(app.===) 1);
        CREATE TRIGGER tr_op BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.id OPERATOR(app.===) 1) EXECUTE FUNCTION app.tf();
        CREATE PROCEDURE app.p_op() LANGUAGE sql BEGIN ATOMIC SELECT 1 OPERATOR(app.===) 1; END;
        CREATE TABLE app.g_op (id int, b boolean GENERATED ALWAYS AS (id OPERATOR(app.===) 1) STORED);
        ALTER TABLE app.t ADD CONSTRAINT t_ex_op EXCLUDE USING btree (id WITH =) WHERE (id OPERATOR(app.===) 1);
        CREATE POLICY p_ag ON app.t USING (id > (SELECT app.ag(1)));
        CREATE PROCEDURE app.p_ag() LANGUAGE sql BEGIN ATOMIC SELECT app.ag(id) FROM app.t; END;
        CREATE TABLE app.d_ty (n text DEFAULT ('a'::app.mood)::text);
        CREATE DOMAIN app.dd_check AS text CHECK (VALUE::app.mood = 'a');
        CREATE DOMAIN app.dd_default AS text DEFAULT ('a'::app.mood)::text;
        CREATE DOMAIN app.dd_ci AS text DEFAULT ('a' COLLATE app.ci);
        ALTER TABLE app.t ADD CONSTRAINT t_k CHECK (to_tsvector('app.cfg'::regconfig, n) IS NOT NULL);
        CREATE DOMAIN app.dd_cfg AS text CHECK (to_tsvector('app.cfg'::regconfig, VALUE) IS NOT NULL);
        CREATE DOMAIN app.dd_cfg_default AS tsvector DEFAULT to_tsvector('app.cfg'::regconfig, 'a');
        CREATE STATISTICS app.st_cfg ON (to_tsvector('app.cfg'::regconfig, n)), id FROM app.t;
        CREATE RULE r_cfg AS ON UPDATE TO app.t WHERE to_tsvector('app.cfg'::regconfig, NEW.n) IS NOT NULL DO ALSO SELECT 1;

        """;

    // Each of these publishes in order now, but the next diff reports it modified: a partition key written as an expression is compared by its text,
    // with its parentheses, and an exclusion constraint's WHERE with a COLLATE is printed differently by PostgreSQL. Those comparisons are not part of G-371,
    // so these are checked for the order of the publish and of the removal only.
    private const string UsersWithoutConvergence = """
        CREATE TABLE app.pk_op (id int) PARTITION BY LIST ((id OPERATOR(app.===) 1));
        ALTER TABLE app.t ADD CONSTRAINT t_ex_ci EXCLUDE USING btree (id WITH =) WHERE (n COLLATE app.ci <> '');
        CREATE TABLE app.pt_cfg (n text) PARTITION BY LIST ((to_tsvector('app.cfg'::regconfig, n)));

        """;

    private const string Used = """
        CREATE FUNCTION app.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b';
        CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.same);
        CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int);
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
        CREATE TEXT SEARCH CONFIGURATION app.cfg (COPY = pg_catalog.simple);

        """;

    [TestMethod]
    public async Task ObjectsAreCreatedAfterAndDroppedBeforeWhatTheirClausesUse()
    {
        var databaseName = await CreateDatabaseAsync("g371");
        var projectDirectory = CreateProjectDirectory("g371");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Base + Users + Used);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_policy"));
            Assert.AreEqual("5", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_type t JOIN pg_namespace n ON n.oid = t.typnamespace WHERE n.nspname = 'app' AND t.typtype = 'd'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Base);
            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_operator o JOIN pg_namespace n ON n.oid = o.oprnamespace WHERE n.nspname = 'app'"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_ts_config WHERE cfgname = 'cfg'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task PartitionKeysAndAnExclusionWhereAreCreatedAfterAndDroppedBeforeWhatTheyUse()
    {
        var databaseName = await CreateDatabaseAsync("g371b");
        var projectDirectory = CreateProjectDirectory("g371b");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Base + UsersWithoutConvergence + Used);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_partitioned_table"));
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_constraint WHERE conname = 't_ex_ci'"));

            WriteSchema(projectDirectory, Base);
            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_operator o JOIN pg_namespace n ON n.oid = o.oprnamespace WHERE n.nspname = 'app'"));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_collation WHERE collname = 'ci'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
