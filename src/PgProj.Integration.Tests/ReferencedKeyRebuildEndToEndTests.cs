using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-368 against a real server: a primary key and a unique index that foreign keys reference change in a way that drops and creates them again. PostgreSQL refuses
/// to drop a key a foreign key uses (2BP01), so the foreign keys are dropped first and added again after it, with their options, comment, and the disabled state of
/// their table's internal triggers; the change converges.
/// </summary>
[TestClass]
public sealed class ReferencedKeyRebuildEndToEndTests
{
    private static string Schema(bool changed)
        => $"""
            CREATE SCHEMA app;
            CREATE TABLE app.p (id int NOT NULL, code text NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id){(changed ? " INCLUDE (x)" : string.Empty)});
            CREATE UNIQUE INDEX p_u ON app.p (code){(changed ? " INCLUDE (x)" : string.Empty)};
            CREATE TABLE app.c1 (id int, pid int,
                CONSTRAINT c1_fk FOREIGN KEY (pid) REFERENCES app.p (id) MATCH FULL ON DELETE CASCADE ON UPDATE SET NULL DEFERRABLE INITIALLY DEFERRED);
            COMMENT ON CONSTRAINT c1_fk ON app.c1 IS 'the parent';
            CREATE TABLE app.c2 (id int, pid int, CONSTRAINT c2_fk FOREIGN KEY (pid) REFERENCES app.p);
            ALTER TABLE app.c2 DISABLE TRIGGER ALL;
            CREATE TABLE app.c3 (id int, pcode text, CONSTRAINT c3_fk FOREIGN KEY (pcode) REFERENCES app.p (code) ON DELETE RESTRICT);
            """;

    private const string Query = """
        SELECT string_agg(conname || ' ' || pg_get_constraintdef(oid) || coalesce(' /' || obj_description(oid, 'pg_constraint'), ''), ' | ' ORDER BY conname)
        FROM pg_constraint WHERE connamespace = 'app'::regnamespace AND contype IN ('f', 'p');
        """;

    private const string Expected = "c1_fk FOREIGN KEY (pid) REFERENCES app.p(id) MATCH FULL ON UPDATE SET NULL ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED /the parent"
        + " | c2_fk FOREIGN KEY (pid) REFERENCES app.p(id)"
        + " | c3_fk FOREIGN KEY (pcode) REFERENCES app.p(code) ON DELETE RESTRICT";

    private const string InternalTriggers = """
        SELECT string_agg(DISTINCT c.relname || ':' || t.tgenabled::text, ',' ORDER BY c.relname || ':' || t.tgenabled::text)
        FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE t.tgisinternal AND c.relnamespace = 'app'::regnamespace;
        """;

    [TestMethod]
    public async Task ForeignKeysAreDroppedAroundTheKeyTheyReferenceAndAddedAgainAsWritten()
    {
        var databaseName = await CreateDatabaseAsync("g368");
        var projectDirectory = CreateProjectDirectory("g368");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema(changed: false));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await ExecuteAsync(connectionString, "INSERT INTO app.p VALUES (1, 'a', 0); INSERT INTO app.c1 VALUES (1, 1); INSERT INTO app.c2 VALUES (1, 1); INSERT INTO app.c3 VALUES (1, 'a');");
            Assert.AreEqual(Expected + " | p_k PRIMARY KEY (id)", await ScalarTextAsync(connectionString, Query));
            var triggersBefore = await ScalarTextAsync(connectionString, InternalTriggers);

            WriteSchema(projectDirectory, Schema(changed: true));
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual(Expected + " | p_k PRIMARY KEY (id) INCLUDE (x)", await ScalarTextAsync(connectionString, Query));
            StringAssert.Contains(await ScalarTextAsync(connectionString, "SELECT pg_get_indexdef('app.p_u'::regclass);"), "INCLUDE (x)");
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, "SELECT bool_and(convalidated)::text FROM pg_constraint WHERE connamespace = 'app'::regnamespace AND contype = 'f';"));
            Assert.AreEqual(triggersBefore, await ScalarTextAsync(connectionString, InternalTriggers));
            StringAssert.Contains(triggersBefore, "c2:D");
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM app.c1;"));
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
    public async Task AUniqueConstraintMadeNullsNotDistinctKeepsTheForeignKeyThatReferencesIt()
    {
        const string before = "CREATE SCHEMA app; CREATE TABLE app.p (id int, CONSTRAINT p_k UNIQUE (id)); CREATE TABLE app.c (pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES app.p (id) ON DELETE SET NULL);";
        var databaseName = await CreateDatabaseAsync("g368n");
        var projectDirectory = CreateProjectDirectory("g368n");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, before);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            WriteSchema(projectDirectory, before.Replace("UNIQUE (id)", "UNIQUE NULLS NOT DISTINCT (id)", StringComparison.Ordinal));
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            Assert.AreEqual(
                "c_fk FOREIGN KEY (pid) REFERENCES app.p(id) ON DELETE SET NULL | p_k UNIQUE NULLS NOT DISTINCT (id)",
                await ScalarTextAsync(connectionString, "SELECT string_agg(conname || ' ' || pg_get_constraintdef(oid), ' | ' ORDER BY conname) FROM pg_constraint WHERE connamespace = 'app'::regnamespace;"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
