using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-352 against a real server: a trigger's <c>WHEN</c> condition is compared on PostgreSQL's rendering of both sides, so a row comparison, which PostgreSQL stores one
/// column at a time, converges after <c>publish</c>, where before every <c>diff</c> reported the trigger changed and every <c>publish</c> dropped and created it again.
/// </summary>
[TestClass]
public sealed class TriggerWhenConditionEndToEndTests
{
    private const string Table = """
        CREATE TABLE public.meet (id int PRIMARY KEY, name text NOT NULL, status text NOT NULL, is_deleted boolean NOT NULL DEFAULT false, venue_id uuid, local_start_time time);
        CREATE FUNCTION public.on_meet_change() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$;

        """;

    [TestMethod]
    [DataRow("(OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)")]
    [DataRow("ROW(OLD.name, OLD.status) IS DISTINCT FROM ROW(NEW.name, NEW.status)")]
    [DataRow("(OLD.name, OLD.status) IS NOT DISTINCT FROM (NEW.name, NEW.status)")]
    [DataRow("(OLD.name, OLD.status) = (NEW.name, NEW.status)")]
    [DataRow("(OLD.name, OLD.status) <> (NEW.name, NEW.status)")]
    [DataRow("(OLD.name, OLD.status) < (NEW.name, NEW.status)")]
    [DataRow("(OLD.venue_id, OLD.local_start_time) IS DISTINCT FROM (NEW.venue_id, NEW.local_start_time)")]
    // The issue's condition, which the canonical form already matched: still no change.
    [DataRow("OLD.is_deleted IS DISTINCT FROM NEW.is_deleted AND (OLD.status <> 'Draft' OR NEW.status <> 'Draft')")]
    public async Task ARowComparisonConverges(string condition)
    {
        await AssertConvergesAsync($"""
            CREATE TRIGGER meet_change_trg AFTER UPDATE ON public.meet FOR EACH ROW
                WHEN ({condition})
                EXECUTE FUNCTION public.on_meet_change();
            COMMENT ON TRIGGER meet_change_trg ON public.meet IS 'Watches the meet.';

            """);
    }

    [TestMethod]
    public async Task TheReportersTriggerConverges()
    {
        // The trigger from the report (event-call-board's meet_organization_version_update_trg), on the columns it names.
        await AssertConvergesAsync("""
            CREATE TABLE public.team_meet (id int PRIMARY KEY, calling_team_id uuid NOT NULL, name text NOT NULL, local_date date NOT NULL, local_start_time time,
                time_zone text NOT NULL, start_utc timestamptz NOT NULL, venue_id uuid, location_name text NOT NULL, location_city text, location_state_code text,
                status text NOT NULL DEFAULT 'Draft', is_deleted boolean NOT NULL DEFAULT false);
            CREATE TRIGGER meet_organization_version_update_trg
                AFTER UPDATE OF calling_team_id, name, local_date, local_start_time, time_zone, start_utc, venue_id, location_name,
                    location_city, location_state_code, status, is_deleted
                ON public.team_meet
                FOR EACH ROW
                WHEN ((OLD.is_deleted IS DISTINCT FROM NEW.is_deleted AND (OLD.status <> 'Draft' OR NEW.status <> 'Draft'))
                    OR (NOT (OLD.is_deleted AND NEW.is_deleted)
                        AND ((OLD.status = 'Draft') IS DISTINCT FROM (NEW.status = 'Draft')
                            OR (OLD.status IN ('Completed', 'Canceled')) IS DISTINCT FROM (NEW.status IN ('Completed', 'Canceled'))
                            OR (OLD.status IN ('InProgress', 'Paused')) IS DISTINCT FROM (NEW.status IN ('InProgress', 'Paused'))))
                    OR ((OLD.status <> 'Draft' OR NEW.status <> 'Draft') AND NOT (OLD.is_deleted AND NEW.is_deleted)
                        AND (OLD.calling_team_id, OLD.name, OLD.local_date, OLD.local_start_time, OLD.time_zone, OLD.start_utc,
                             OLD.venue_id, OLD.location_name, OLD.location_city, OLD.location_state_code)
                            IS DISTINCT FROM
                            (NEW.calling_team_id, NEW.name, NEW.local_date, NEW.local_start_time, NEW.time_zone, NEW.start_utc,
                             NEW.venue_id, NEW.location_name, NEW.location_city, NEW.location_state_code)))
                EXECUTE FUNCTION public.on_meet_change();
            COMMENT ON TRIGGER meet_organization_version_update_trg ON public.team_meet IS 'Raises the version.';

            """);
    }

    [TestMethod]
    public async Task AChangedConditionIsStillAChange()
    {
        var databaseName = await CreateDatabaseAsync("g352c");
        var projectDirectory = CreateProjectDirectory("g352c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string trigger = "CREATE TRIGGER meet_change_trg AFTER UPDATE ON public.meet FOR EACH ROW WHEN ({0}) EXECUTE FUNCTION public.on_meet_change();\n";
            await ExecuteAsync(connectionString, Table + string.Format(System.Globalization.CultureInfo.InvariantCulture, trigger, "(OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)"));
            WriteSchema(projectDirectory, Table + string.Format(System.Globalization.CultureInfo.InvariantCulture, trigger, "(OLD.name, OLD.is_deleted) IS DISTINCT FROM (NEW.name, NEW.is_deleted)"));

            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            StringAssert.Contains(found.Output, "meet_change_trg");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            StringAssert.Contains(await ScalarTextAsync(connectionString, "SELECT pg_get_triggerdef(oid) FROM pg_trigger WHERE tgname = 'meet_change_trg'"), "old.is_deleted IS DISTINCT FROM new.is_deleted");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ATriggerOnAFunctionYetToBeCreatedIsComparedAsBeforeAndPublished()
    {
        // The server cannot create the project's trigger before publish creates its function, so it is left without a rendering and compared by its canonical form.
        var databaseName = await CreateDatabaseAsync("g352f");
        var projectDirectory = CreateProjectDirectory("g352f");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string condition = "WHEN (OLD.name IS DISTINCT FROM NEW.name OR OLD.status IS DISTINCT FROM NEW.status)";
            await ExecuteAsync(connectionString, Table + $"CREATE TRIGGER meet_change_trg AFTER UPDATE ON public.meet FOR EACH ROW {condition} EXECUTE FUNCTION public.on_meet_change();\n");
            WriteSchema(projectDirectory, Table + "CREATE FUNCTION public.on_meet_change2() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$;\n"
                + $"CREATE TRIGGER meet_change_trg AFTER UPDATE ON public.meet FOR EACH ROW {condition} EXECUTE FUNCTION public.on_meet_change2();\n");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            StringAssert.Contains(await ScalarTextAsync(connectionString, "SELECT pg_get_triggerdef(oid) FROM pg_trigger WHERE tgname = 'meet_change_trg'"), "on_meet_change2");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    // A constraint trigger.
    [DataRow("CREATE CONSTRAINT TRIGGER meet_change_trg AFTER UPDATE ON public.meet DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN ((OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)) EXECUTE FUNCTION public.on_meet_change();\n", "")]
    // CREATE OR REPLACE TRIGGER.
    [DataRow("CREATE OR REPLACE TRIGGER meet_change_trg AFTER UPDATE ON public.meet FOR EACH ROW WHEN ((OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)) EXECUTE FUNCTION public.on_meet_change();\n", "")]
    // A row trigger on a partitioned table, which PostgreSQL clones onto each partition.
    [DataRow("CREATE TABLE public.p (id int, name text, status text) PARTITION BY RANGE (id); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);\nCREATE TRIGGER p_change_trg AFTER UPDATE ON public.p FOR EACH ROW WHEN ((OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)) EXECUTE FUNCTION public.on_meet_change();\n", "")]
    // A table outside public, named unqualified under the project's searchPath.
    [DataRow("CREATE SCHEMA app; CREATE TABLE app.t (name text, status text);\nCREATE TRIGGER t_change_trg AFTER UPDATE ON t FOR EACH ROW WHEN ((OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)) EXECUTE FUNCTION public.on_meet_change();\n", ", \"searchPath\": [\"app\", \"public\"]")]
    public async Task EachKindOfTriggerConverges(string trigger, string extraProjectJson)
    {
        await AssertConvergesAsync(trigger, extraProjectJson);
    }

    [TestMethod]
    public async Task ATriggerThatCannotBeRenderedLeavesTheNextOneRendered()
    {
        // a_trg moves to a function the publish creates, so the server cannot render it; b_trg, rendered after it, must still match.
        var databaseName = await CreateDatabaseAsync("g352n");
        var projectDirectory = CreateProjectDirectory("g352n");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string triggers = """
                CREATE TRIGGER a_trg AFTER UPDATE ON public.meet FOR EACH ROW WHEN ((OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)) EXECUTE FUNCTION public.{0}();
                CREATE TRIGGER b_trg AFTER UPDATE ON public.meet FOR EACH ROW WHEN ((OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)) EXECUTE FUNCTION public.on_meet_change();

                """;
            await ExecuteAsync(connectionString, Table + triggers.Replace("{0}", "on_meet_change", StringComparison.Ordinal));
            WriteSchema(projectDirectory, Table + "CREATE FUNCTION public.on_meet_change2() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$;\n"
                + triggers.Replace("{0}", "on_meet_change2", StringComparison.Ordinal));

            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            StringAssert.Contains(found.Output, "a_trg");
            Assert.IsFalse(found.Output.Contains("b_trg", StringComparison.Ordinal), found.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ABusyTableIsNotWaitedForAndTheTriggerIsComparedAsBefore()
    {
        // Another session reads the table in an open transaction, so dropping its trigger would wait; diff gives up on the rendering after the lock timeout.
        var databaseName = await CreateDatabaseAsync("g352l");
        var projectDirectory = CreateProjectDirectory("g352l");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Table + "CREATE TRIGGER meet_change_trg AFTER UPDATE ON public.meet FOR EACH ROW WHEN ((OLD.name, OLD.status) IS DISTINCT FROM (NEW.name, NEW.status)) EXECUTE FUNCTION public.on_meet_change();\n");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            await using var other = new Npgsql.NpgsqlConnection(connectionString);
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();
            await using (var lockCommand = new Npgsql.NpgsqlCommand("LOCK TABLE public.meet IN ACCESS SHARE MODE;", other, transaction))
            {
                await lockCommand.ExecuteNonQueryAsync();
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            watch.Stop();

            // Without the rendering the row comparison reads as changed, as it did before G-352; what matters is that diff finished.
            Assert.AreEqual(2, found.ExitCode, found.Output);
            Assert.IsLessThan(60, watch.Elapsed.TotalSeconds, found.Output);
            await transaction.RollbackAsync();
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static async Task AssertConvergesAsync(string trigger, string extraProjectJson = "")
    {
        var databaseName = await CreateDatabaseAsync("g352");
        var projectDirectory = CreateProjectDirectory("g352", extraProjectJson);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Table + trigger);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A second publish has nothing to do.
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.IsFalse(again.Output.Contains("DROP TRIGGER", StringComparison.Ordinal), again.Output);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
