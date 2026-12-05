using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-400 against a real server: an aggregate's privileges are read back in full, as a function's are. A <c>REVOKE ... FROM PUBLIC</c> and a grant to a role on an aggregate
/// are read from the database (before, the revoke was not, so <c>diff</c> reported it on every run and <c>publish</c> wrote it, needing <c>--allow-destructive</c>, every
/// time), the default is handled as a routine's is (given back with a warning, taken away only with <c>--allow-destructive</c>), and <c>init</c> writes them beside the
/// aggregate.
/// </summary>
[TestClass]
public sealed class AggregatePrivilegeEndToEndTests
{
    private static string NewRole() => $"g400_{Guid.NewGuid():N}"[..20];

    private const string Aggregates = """
        CREATE SCHEMA app;
        CREATE AGGREGATE app.locked(integer) (SFUNC = int4pl, STYPE = integer);
        CREATE AGGREGATE app.open(integer) (SFUNC = int4pl, STYPE = integer);

        """;

    // "role can execute / PUBLIC can execute", for app.locked then app.open (the role runs open through PUBLIC).
    private static async Task<string> CanExecuteAsync(string connectionString, string role)
        => await ScalarTextAsync(connectionString, $"""
            SELECT string_agg(has_function_privilege('{role}', r, 'EXECUTE')::text || '/' || has_function_privilege('public', r, 'EXECUTE')::text, ' ' ORDER BY ord)
            FROM unnest(ARRAY['app.locked(integer)', 'app.open(integer)']) WITH ORDINALITY AS u(r, ord)
            """);

    [TestMethod]
    public async Task ARevokeAndAGrantOnAnAggregateConvergeAndASecondPublishChangesNothing()
    {
        var role = NewRole();
        var databaseName = await CreateDatabaseAsync("g400");
        var projectDirectory = CreateProjectDirectory("g400");
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Aggregates + $"REVOKE ALL ON FUNCTION app.locked(integer) FROM PUBLIC;\nGRANT EXECUTE ON FUNCTION app.locked(integer) TO {role};\n");

            // On aggregates the script creates, the revoke takes nothing away and needs no --allow-destructive.
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("true/false true/true", await CanExecuteAsync(connectionString, role), "locked: the role only; open keeps PostgreSQL's default, PUBLIC's.");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("REVOKE", again.Output, "Before G-400 the revoke was written on every publish.\n" + again.Output);
            Assert.DoesNotContain("GRANT", again.Output, again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // The same revoke written another way is no change.
            WriteSchema(projectDirectory, Aggregates + $"REVOKE EXECUTE ON FUNCTION app.locked(int4) FROM public;\nGRANT EXECUTE ON FUNCTION app.locked(int) TO {role};\n");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task TheDefaultIsGivenBackWithAWarningAndTakenAwayOnlyWithAllowDestructive()
    {
        var role = NewRole();
        var databaseName = await CreateDatabaseAsync("g400w");
        var projectDirectory = CreateProjectDirectory("g400w");
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Aggregates + "REVOKE ALL ON FUNCTION app.locked(integer) FROM PUBLIC;");
            Assert.AreEqual("false/false true/true", await CanExecuteAsync(connectionString, role));

            // The database has the revoke, the project does not state it: one change, which gives PUBLIC its privilege back, after a warning, as for a routine.
            WriteSchema(projectDirectory, Aggregates);
            var diff = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            StringAssert.Contains(diff.Output, "Removed: 1", diff.Output);
            var dryRun = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, dryRun.ExitCode, dryRun.Output);
            StringAssert.Contains(dryRun.Output, "WARNING: this publish gives PUBLIC privileges it does not have now.");
            StringAssert.Contains(dryRun.Output, "function app.locked(int4): every role can execute it.");
            Assert.DoesNotContain("SECURITY DEFINER", dryRun.Output, "An aggregate has no SECURITY DEFINER of its own.\n" + dryRun.Output);
            StringAssert.Contains(dryRun.Output, "REVOKE ALL PRIVILEGES ON FUNCTION \"app\".\"locked\"(pg_catalog.int4) FROM PUBLIC;");

            var given = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, given.ExitCode, "Giving the default back takes nothing away.\n" + given.Output);
            Assert.AreEqual("true/true true/true", await CanExecuteAsync(connectionString, role));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // The project now revokes it from an aggregate that exists: one change, a revoke, refused without --allow-destructive.
            WriteSchema(projectDirectory, Aggregates + "REVOKE ALL ON FUNCTION app.locked(integer) FROM PUBLIC;\n");
            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "grant revoked: REVOKE ALL PRIVILEGES ON FUNCTION \"app\".\"locked\"(pg_catalog.int4) FROM PUBLIC");
            Assert.AreEqual("true/true true/true", await CanExecuteAsync(connectionString, role), "Nothing ran.");

            var allowed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, allowed.ExitCode, allowed.Output);
            Assert.AreEqual("false/false true/true", await CanExecuteAsync(connectionString, role));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task InitWritesAnAggregatesRevokeAndGrantBesideItAndTheScaffoldBuildsTheSameInAnotherDatabase()
    {
        var role = NewRole();
        var databaseName = await CreateDatabaseAsync("g400i");
        var secondDatabase = await CreateDatabaseAsync("g400j");
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), "pgproj-g400-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE ROLE {role} NOLOGIN;");
            var connectionString = ConnectionStringFor(databaseName);
            // An aggregate with a named argument, which a function's identity arguments spell with the name.
            await ExecuteAsync(connectionString, $"""
                {Aggregates}
                CREATE AGGREGATE app.named(x integer) (SFUNC = int4pl, STYPE = integer);
                REVOKE ALL ON FUNCTION app.locked(integer) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION app.locked(integer) TO {role};
                REVOKE ALL ON FUNCTION app.named(integer) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION app.named(integer) TO {role};
                """);

            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--project", scaffoldProject, "--source-connection", connectionString);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);

            var lockedFile = File.ReadAllText(Directory.GetFiles(scaffoldDirectory, "locked.sql", SearchOption.AllDirectories).Single());
            StringAssert.Contains(lockedFile, "CREATE AGGREGATE");
            StringAssert.Contains(lockedFile, "REVOKE ALL ON FUNCTION app.locked(integer) FROM PUBLIC;");
            StringAssert.Contains(lockedFile, $"ON FUNCTION app.locked(integer) TO {role};");
            var namedFile = File.ReadAllText(Directory.GetFiles(scaffoldDirectory, "named.sql", SearchOption.AllDirectories).Single());
            StringAssert.Contains(namedFile, "REVOKE ALL ON FUNCTION", "An aggregate with a named argument has its privileges beside it too.\n" + namedFile);
            StringAssert.Contains(namedFile, $" TO {role};", namedFile);
            var openFile = File.ReadAllText(Directory.GetFiles(scaffoldDirectory, "open.sql", SearchOption.AllDirectories).Single());
            Assert.DoesNotContain("PUBLIC", openFile, "An aggregate with the default has nothing written.\n" + openFile);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);

            var secondConnection = ConnectionStringFor(secondDatabase);
            var copied = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", secondConnection, "--execute");
            Assert.AreEqual(0, copied.ExitCode, copied.Output);
            Assert.AreEqual("true/false true/true", await CanExecuteAsync(secondConnection, role));
            await AssertDiffIsEmptyAsync(scaffoldProject, secondConnection);
        }
        finally
        {
            await DropDatabaseAsync(secondDatabase);
            await DropDatabaseAsync(databaseName);
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP ROLE IF EXISTS {role};");
            TryDeleteDirectory(scaffoldDirectory);
        }
    }
}
