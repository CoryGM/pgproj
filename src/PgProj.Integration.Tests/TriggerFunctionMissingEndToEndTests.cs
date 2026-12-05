using System.CommandLine;
using Npgsql;
using PgProj.Cli;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-385 against a real server. A trigger whose <c>EXECUTE FUNCTION</c> names a function the project does not declare is reported by <c>build</c> (an error when
/// the project lists its <c>schemas</c>, a warning when it does not), and <c>publish --execute</c> refuses it before it touches the database, which PostgreSQL would
/// otherwise refuse only when the script reaches the trigger, rolling the publish back.
/// </summary>
[TestClass]
public sealed class TriggerFunctionMissingEndToEndTests
{
    private const string Sql = """
        CREATE SCHEMA s;
        CREATE TABLE s.t (x int);
        CREATE TRIGGER tg BEFORE INSERT ON s.t FOR EACH ROW EXECUTE FUNCTION missing_fn();
        """;

    [TestMethod]
    public async Task AMissingTriggerFunctionFailsBuildAndPublishRefusesBeforeTheDatabaseIsTouched()
    {
        var databaseName = $"g385_{Guid.NewGuid():N}";
        var projectDirectory = Path.Combine(Path.GetTempPath(), "pgproj-g385-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectDirectory, "sql"));

        await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE DATABASE {databaseName};");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(PostgresContainerFixture.ConnectionString) { Database = databaseName }.ConnectionString;
            var projectFile = Path.Combine(projectDirectory, "pgproj.json");
            await File.WriteAllTextAsync(projectFile, """{ "name": "g385", "version": "1.0", "source": "./sql", "schemas": ["s"] }""");
            await File.WriteAllTextAsync(Path.Combine(projectDirectory, "sql", "schema.sql"), Sql);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(1, built.ExitCode, built.Output);
            Assert.Contains("[Error] Trigger 's.t.tg' references missing function 'missing_fn'.", built.Output, StringComparison.Ordinal);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, published.ExitCode, published.Output);
            Assert.Contains("references missing function 'missing_fn'", published.Output, StringComparison.Ordinal);

            Assert.AreEqual("0", await ScalarAsync(connectionString, "SELECT count(*)::text FROM pg_namespace WHERE nspname = 's';"), "The refused publish touched the database.");
        }
        finally
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE);");
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task AMissingTriggerFunctionIsOnlyAWarningWhenTheProjectListsNoSchemas()
    {
        var projectDirectory = Path.Combine(Path.GetTempPath(), "pgproj-g385-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectDirectory, "sql"));
        try
        {
            var projectFile = Path.Combine(projectDirectory, "pgproj.json");
            await File.WriteAllTextAsync(projectFile, """{ "name": "g385", "version": "1.0", "source": "./sql" }""");
            await File.WriteAllTextAsync(Path.Combine(projectDirectory, "sql", "schema.sql"), Sql);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.Contains("[Warning] Trigger 's.t.tg' references missing function 'missing_fn'.", built.Output, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync() as string;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(params string[] args)
    {
        var context = PostgresContainerFixture.CreateCliContext();
        var root = new RootCommand("pgproj")
        {
            BuildCommand.Create(context),
            PublishCommand.Create(context),
        };

        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        Console.SetOut(output);
        Console.SetError(output);
        try
        {
            var exitCode = await root.Parse(args).InvokeAsync();
            return (exitCode, output.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a temp directory.
        }
    }
}
