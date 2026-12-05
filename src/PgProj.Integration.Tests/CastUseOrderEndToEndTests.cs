using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-372 against a real server: objects that cast to a type a project cast converts to, declared before the cast, are created after it, and dropped before it
/// when both are removed. Before the fix the first publish failed with <c>cannot cast type integer to app.mood</c>.
/// </summary>
[TestClass]
public sealed class CastUseOrderEndToEndTests
{
    private const string Base = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (id int, n text);
        CREATE FUNCTION app.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$;
        CREATE TYPE app.mood AS ENUM ('a');

        """;

    private const string Users = """
        CREATE VIEW app.v AS SELECT id::app.mood AS m FROM app.t;
        ALTER TABLE app.t ADD CONSTRAINT t_k CHECK (id::app.mood IS NOT NULL);
        CREATE INDEX ix ON app.t ((id::app.mood));
        CREATE TABLE app.d (id int, m app.mood DEFAULT 1::app.mood);
        CREATE FUNCTION app.f(i int) RETURNS app.mood LANGUAGE sql RETURN i::app.mood;
        CREATE POLICY p ON app.t USING (id::app.mood IS NOT NULL);
        CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.id::app.mood IS NOT NULL) EXECUTE FUNCTION app.tf();
        CREATE DOMAIN app.dd AS int CHECK (VALUE::app.mood IS NOT NULL);
        CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT 1::app.mood; END;

        """;

    private const string Cast = """
        CREATE FUNCTION app.mood_of(i int) RETURNS app.mood LANGUAGE sql IMMUTABLE AS $$SELECT 'a'::app.mood$$;
        CREATE CAST (int AS app.mood) WITH FUNCTION app.mood_of(int);

        """;

    [TestMethod]
    public async Task ObjectsThatCastAreCreatedAfterAndDroppedBeforeTheCast()
    {
        var databaseName = await CreateDatabaseAsync("g372");
        var projectDirectory = CreateProjectDirectory("g372");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Base + Users + Cast);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_cast WHERE casttarget = 'app.mood'::regtype"));
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_views WHERE schemaname = 'app' AND viewname = 'v'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Base);
            var dropped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, dropped.ExitCode, dropped.Output);
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_cast WHERE casttarget = 'app.mood'::regtype"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}
