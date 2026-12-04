using System.CommandLine;
using Npgsql;
using PgProj.Cli;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-386 against a real server. <c>nextval('q')</c> names its sequence in a string that PostgreSQL looks up along the search path when the statement runs, so
/// a sequence in a schema that is not on the path made <c>publish --execute</c> fail ("relation "q" does not exist") after <c>build</c> passed. <c>build</c> now reports it
/// (an error when the project lists its <c>schemas</c>, a warning when it does not), and <c>publish</c> refuses before it touches the database. Written
/// qualified, or with the schema on <c>searchPath</c>, the same project builds and publishes.
/// </summary>
[TestClass]
public sealed class SequenceLiteralMissingEndToEndTests
{
    private const string Sql = """
        CREATE SCHEMA s;
        CREATE SEQUENCE s.q;
        CREATE TABLE s.a (id int DEFAULT nextval('q'));
        """;

    [TestMethod]
    public async Task ASequenceOffTheSearchPathFailsBuildAndPublishRefusesBeforeTheDatabaseIsTouched()
    {
        var databaseName = $"g386_{Guid.NewGuid():N}";
        var projectDirectory = NewProject(Sql, """{ "name": "g386", "version": "1.0", "source": "./sql", "schemas": ["s"] }""");

        await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE DATABASE {databaseName};");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(PostgresContainerFixture.ConnectionString) { Database = databaseName }.ConnectionString;
            var projectFile = Path.Combine(projectDirectory, "pgproj.json");

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(1, built.ExitCode, built.Output);
            Assert.Contains("[Error] Column 's.a.id' references missing sequence 'q'.", built.Output, StringComparison.Ordinal);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreNotEqual(0, published.ExitCode, published.Output);
            Assert.Contains("references missing sequence 'q'", published.Output, StringComparison.Ordinal);
            Assert.AreEqual("0", await ScalarAsync(connectionString, "SELECT count(*)::text FROM pg_namespace WHERE nspname = 's';"), "The refused publish touched the database.");
        }
        finally
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE);");
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ASequenceOffTheSearchPathIsOnlyAWarningWithoutSchemas()
    {
        var projectDirectory = NewProject(Sql, """{ "name": "g386", "version": "1.0", "source": "./sql" }""");
        try
        {
            var built = await RunAsync("build", "--project", Path.Combine(projectDirectory, "pgproj.json"));
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.Contains("[Warning] Column 's.a.id' references missing sequence 'q'.", built.Output, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task TheSameSequenceQualifiedOrOnTheSearchPathBuildsAndPublishes()
    {
        var databaseName = $"g386_{Guid.NewGuid():N}";
        var qualified = NewProject(Sql.Replace("nextval('q')", "nextval('s.q')", StringComparison.Ordinal), """{ "name": "g386", "version": "1.0", "source": "./sql", "schemas": ["s"] }""");
        var onPath = NewProject(Sql, """{ "name": "g386", "version": "1.0", "source": "./sql", "schemas": ["s"], "searchPath": ["s"] }""");

        await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE DATABASE {databaseName};");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(PostgresContainerFixture.ConnectionString) { Database = databaseName }.ConnectionString;

            var built = await RunAsync("build", "--project", Path.Combine(onPath, "pgproj.json"));
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.DoesNotContain("references missing", built.Output, StringComparison.Ordinal);

            var published = await RunAsync("publish", "--project", Path.Combine(qualified, "pgproj.json"), "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
        }
        finally
        {
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE);");
            TryDeleteDirectory(qualified);
            TryDeleteDirectory(onPath);
        }
    }

    private static string NewProject(string sql, string projectJson)
    {
        var directory = Path.Combine(Path.GetTempPath(), "pgproj-g386-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "sql"));
        File.WriteAllText(Path.Combine(directory, "pgproj.json"), projectJson);
        File.WriteAllText(Path.Combine(directory, "sql", "schema.sql"), sql);
        return directory;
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
