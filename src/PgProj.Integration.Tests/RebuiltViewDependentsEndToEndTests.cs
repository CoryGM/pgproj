using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-367 against a real server: PostgreSQL drops a view's triggers and rules, and a materialized view's indexes and extended statistics, with the view. A view
/// publish drops and creates again, around a column change (G-103) or because its own columns change (G-104), gets each of them back, with its comment and
/// owner (PostgreSQL refuses to disable a trigger on a view, so there is no state to keep); the change converges.
/// </summary>
[TestClass]
public sealed class RebuiltViewDependentsEndToEndTests
{
    private static string Schema(string owner, string columnType, bool reshaped)
        => $"""
            CREATE SCHEMA s;
            CREATE TABLE s.t (id int, n {columnType});
            CREATE FUNCTION s.ins() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN INSERT INTO s.t (id) VALUES (NEW.id); RETURN NEW; END $$;
            CREATE VIEW s.v AS SELECT t.id{(reshaped ? string.Empty : ", t.n")} FROM s.t t;
            CREATE TRIGGER vt INSTEAD OF INSERT ON s.v FOR EACH ROW EXECUTE FUNCTION s.ins();
            COMMENT ON TRIGGER vt ON s.v IS 'writes';
            CREATE RULE vr AS ON DELETE TO s.v DO INSTEAD NOTHING;
            CREATE MATERIALIZED VIEW s.m AS SELECT t.id, t.n{(reshaped ? ", 1 AS one" : string.Empty)} FROM s.t t;
            CREATE UNIQUE INDEX mi ON s.m (id);
            COMMENT ON INDEX s.mi IS 'the key';
            CREATE STATISTICS s.mst ON id, n FROM s.m;
            COMMENT ON STATISTICS s.mst IS 'stats';
            ALTER STATISTICS s.mst OWNER TO {owner};
            """;

    private const string Query = """
        SELECT concat_ws(' | ',
            (SELECT string_agg(tgname || ':' || tgenabled::text || ':' || coalesce(obj_description(oid, 'pg_trigger'), '-'), ',' ORDER BY tgname) FROM pg_trigger WHERE tgrelid = 's.v'::regclass),
            (SELECT string_agg(rulename, ',') FROM pg_rules WHERE schemaname = 's' AND tablename = 'v'),
            (SELECT indexrelid::regclass::text || ':' || coalesce(obj_description(indexrelid, 'pg_class'), '-') FROM pg_index WHERE indrelid = 's.m'::regclass),
            (SELECT stxname || ':' || coalesce(obj_description(oid, 'pg_statistic_ext'), '-') || ':' || pg_get_userbyid(stxowner) FROM pg_statistic_ext WHERE stxrelid = 's.m'::regclass));
        """;

    private static string Expected(string owner) => $"vt:O:writes | vr | s.mi:the key | mst:stats:{owner}";

    [TestMethod]
    [DataRow(false, DisplayName = "around a column change")]
    [DataRow(true, DisplayName = "because their columns change")]
    public async Task ARebuiltViewGetsBackItsTriggersRulesIndexesAndStatistics(bool reshaped)
    {
        var owner = $"g367_{Guid.NewGuid():N}"[..24];
        var databaseName = await CreateDatabaseAsync("g367");
        var projectDirectory = CreateProjectDirectory("g367");
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {owner} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema(owner, "int", reshaped: false));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(Expected(owner), await ScalarTextAsync(connectionString, Query));
            const string Oids = "SELECT 's.v'::regclass::oid::text || ',' || 's.m'::regclass::oid::text;";
            var oidsBefore = await ScalarTextAsync(connectionString, Oids);

            WriteSchema(projectDirectory, Schema(owner, reshaped ? "int" : "bigint", reshaped));
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, changed.ExitCode, changed.Output);
            var oidsAfter = (await ScalarTextAsync(connectionString, Oids)).Split(',');
            Assert.IsFalse(oidsBefore.Split(',').Zip(oidsAfter).Any(static pair => pair.First == pair.Second), "Both views were dropped and created again.");
            Assert.AreEqual(Expected(owner), await ScalarTextAsync(connectionString, Query));

            // The trigger writes through the view, the rule still blocks deletes, and the unique index lets the view refresh concurrently.
            await ExecuteAsync(connectionString, "INSERT INTO s.v (id) VALUES (7); DELETE FROM s.v; REFRESH MATERIALIZED VIEW s.m; REFRESH MATERIALIZED VIEW CONCURRENTLY s.m;");
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM s.t;"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {owner};");
            TryDeleteDirectory(projectDirectory);
        }
    }
}
