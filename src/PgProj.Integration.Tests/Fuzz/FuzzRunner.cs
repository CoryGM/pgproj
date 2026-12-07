using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests.Fuzz;

/// <summary>What one edited project gave: <c>clean</c>, <c>discarded</c> (PostgreSQL refuses the edited SQL itself), or a failure, a candidate gap.</summary>
internal sealed record FuzzOutcome(string Category, string Detail = "")
{
    /// <summary>The script the publish over the original wrote, when it got that far.</summary>
    public string? OverScript { get; init; }

    public const string Clean = "clean";
    public const string Discarded = "discarded";

    public bool IsFailure => Category is not (Clean or Discarded);
}

/// <summary>
/// Runs the fuzzer's cases (G-419) on the test server. The original project is published once into a base database; each case then publishes the edited
/// project into an empty database and over a copy of the base (<c>CREATE DATABASE ... TEMPLATE</c>), each with <c>--allow-destructive</c> (a project may state the
/// <c>public</c> schema's owner, which even a new database has), and checks, in order:
/// the fresh publish succeeds (when it fails and PostgreSQL also refuses the edited SQL, run in file order with <c>psql</c>, the case is discarded), a fresh
/// <c>diff --exit-code</c> is 0, the publish over the original succeeds, its <c>diff --exit-code</c> is 0, and the two databases' <c>pg_dump --schema-only</c>
/// match, with each table's columns in sorted order, since pgproj does not compare column order.
/// </summary>
internal sealed class FuzzRunner : IAsyncDisposable
{
    private readonly string _projectDirectory;
    private readonly string _baseDatabase;

    private FuzzRunner(string projectDirectory, FuzzProject original, string baseDatabase)
    {
        _projectDirectory = projectDirectory;
        Original = original;
        _baseDatabase = baseDatabase;
    }

    public FuzzProject Original { get; }

    /// <summary>Publishes the project in <paramref name="projectDirectory"/> into a base database, and checks that it converges there.</summary>
    public static async Task<FuzzRunner> StartAsync(string projectDirectory)
    {
        var original = FuzzProject.Read(projectDirectory);
        var baseDatabase = await CreateDatabaseAsync("fzbase");
        var runner = new FuzzRunner(projectDirectory, original, baseDatabase);
        var (published, diffed) = await runner.PublishAndDiffAsync(original, baseDatabase);
        Assert.AreEqual(0, published.ExitCode, "The original project does not publish into an empty database:\n" + published.Output);
        Assert.AreEqual(0, diffed.ExitCode, "The original project does not converge:\n" + diffed.Output);
        return runner;
    }

    public async Task<FuzzOutcome> RunAsync(FuzzProject edited)
    {
        var fresh = await CreateDatabaseAsync("fzfresh");
        string? over = null;
        try
        {
            var (freshPublish, freshDiff) = await PublishAndDiffAsync(edited, fresh);
            if (freshPublish.ExitCode != 0)
            {
                return await PostgreSqlAcceptsAsync(edited)
                    ? new FuzzOutcome("fresh publish fails, though PostgreSQL runs the SQL", Tail(freshPublish.Output))
                    : new FuzzOutcome(FuzzOutcome.Discarded, Reason(freshPublish.Output));
            }

            if (freshDiff.ExitCode != 0)
            {
                return new FuzzOutcome("diff after a fresh publish is not empty", Tail(freshDiff.Output));
            }

            over = $"fzover_{Guid.NewGuid():N}";
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(PostgresContainerFixture.ConnectionString, $"CREATE DATABASE {over} TEMPLATE {_baseDatabase};");
            var (overPublish, overDiff) = await PublishAndDiffAsync(edited, over);
            if (overPublish.ExitCode != 0)
            {
                // A change pgproj says it cannot make is a limit it states: a run reports it apart from a failure nothing announced.
                var category = overPublish.Output.Contains("could only emit a TODO/unsupported placeholder", StringComparison.Ordinal)
                    ? "publish over the original is refused as unsupported"
                    : "publish over the original fails";
                return new FuzzOutcome(category, Tail(overPublish.Output)) { OverScript = overPublish.Script };
            }

            if (overDiff.ExitCode != 0)
            {
                return new FuzzOutcome("diff after publishing over the original is not empty", Tail(overDiff.Output)) { OverScript = overPublish.Script };
            }

            var freshDump = FuzzDump.Normalize(await PostgresContainerFixture.PgDumpSchemaAsync(fresh));
            var overDump = FuzzDump.Normalize(await PostgresContainerFixture.PgDumpSchemaAsync(over));
            var onlyOver = overDump.Except(freshDump).ToArray();
            var onlyFresh = freshDump.Except(overDump).ToArray();
            return onlyOver.Length + onlyFresh.Length == 0
                ? new FuzzOutcome(FuzzOutcome.Clean)
                : new FuzzOutcome(
                    "pg_dump after publishing over the original differs from a fresh publish",
                    string.Join("\n", onlyOver.Select(static line => "over:  " + line).Concat(onlyFresh.Select(static line => "fresh: " + line))))
                {
                    OverScript = overPublish.Script,
                };
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDatabaseAsync(fresh);
            if (over is not null)
            {
                await DropDatabaseAsync(over);
            }
        }
    }

    /// <summary>Copies the project with <paramref name="project"/>'s files into <paramref name="directory"/>: the project file and anything else it has, then the SQL.</summary>
    public void WriteProject(FuzzProject project, string directory)
    {
        foreach (var file in Directory.EnumerateFiles(_projectDirectory, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(directory, Path.GetRelativePath(_projectDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        project.Write(directory);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await DropDatabaseAsync(_baseDatabase);
    }

    private async Task<((int ExitCode, string Output, string? Script) Publish, (int ExitCode, string Output) Diff)> PublishAndDiffAsync(FuzzProject project, string database)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"pgproj-fuzz-{Guid.NewGuid():N}");
        try
        {
            WriteProject(project, directory);
            var projectFile = ProjectFile(directory);
            var connection = ConnectionStringFor(database);
            var script = Path.Combine(directory, "publish.sql");
            string[] publish = ["publish", "--project", projectFile, "--target-connection", connection, "--execute", "--allow-destructive", "--output", script];
            var published = await EndToEndSupport.RunAsync(publish);
            var diffed = published.ExitCode == 0
                ? await EndToEndSupport.RunAsync("diff", "--project", projectFile, "--target-connection", connection, "--exit-code")
                : (ExitCode: -1, Output: string.Empty);
            return ((published.ExitCode, published.Output, File.Exists(script) ? File.ReadAllText(script) : null), diffed);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    /// <summary>Whether PostgreSQL runs the edited project's SQL, its files in path order, in an empty database.</summary>
    private static async Task<bool> PostgreSqlAcceptsAsync(FuzzProject project)
    {
        var database = await CreateDatabaseAsync("fzpsql");
        try
        {
            var (exitCode, _) = await PostgresContainerFixture.RunPsqlFileAsync(database, project.Joined(), "-v", "ON_ERROR_STOP=1");
            return exitCode == 0;
        }
        finally
        {
            await DropDatabaseAsync(database);
        }
    }

    /// <summary>Why a publish failed, in one line: the failure or the first error <c>build</c> reported.</summary>
    private static string Reason(string output)
    {
        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return (lines.FirstOrDefault(static line => line.Contains("Publish failed:", StringComparison.Ordinal))
            ?? lines.FirstOrDefault(static line => line.Contains("[Error]", StringComparison.Ordinal))
            ?? lines.LastOrDefault(static line => line.Trim().Length > 0)
            ?? string.Empty).Trim();
    }

    private static string Tail(string output, int lines = 40)
    {
        var all = output.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd().Split('\n');
        return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)));
    }
}

/// <summary>
/// <c>pg_dump --schema-only</c> output made comparable (the differential harness's <c>norm.py</c>, in C#): one statement per entry, dollar-quoted bodies kept
/// whole, white space collapsed, <c>SET</c>, <c>set_config</c>, and <c>psql</c> meta-commands left out, each <c>CREATE TABLE</c>'s lines in sorted order
/// (pgproj does not compare column order), as a sorted set.
/// </summary>
internal static partial class FuzzDump
{
    public static SortedSet<string> Normalize(string dump)
    {
        var kept = new SortedSet<string>(StringComparer.Ordinal);
        var buffer = new List<string>();
        string? dollar = null;
        foreach (var line in dump.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (buffer.Count == 0 && (line.StartsWith("--", StringComparison.Ordinal) || line.StartsWith('\\') || line.Trim().Length == 0))
            {
                continue;
            }

            buffer.Add(line);
            foreach (Match tag in DollarTag().Matches(line))
            {
                dollar = dollar is null ? tag.Value : dollar == tag.Value ? null : dollar;
            }

            if (dollar is null && line.TrimEnd().EndsWith(';'))
            {
                var statement = Statement(buffer);
                buffer.Clear();
                if (!statement.StartsWith("SET ", StringComparison.Ordinal) && !statement.StartsWith("SELECT pg_catalog.set_config", StringComparison.Ordinal))
                {
                    kept.Add(statement);
                }
            }
        }

        return kept;
    }

    private static string Statement(List<string> lines)
    {
        var parts = lines.Select(static line => line.Trim()).ToList();
        if (parts.Count > 2 && parts[0].StartsWith("CREATE ", StringComparison.Ordinal) && parts[0].Contains(" TABLE ", StringComparison.Ordinal) && parts[0].EndsWith('('))
        {
            var close = parts.FindIndex(1, static part => part.StartsWith(')'));
            if (close > 1)
            {
                var columns = parts.GetRange(1, close - 1).Select(static part => part.TrimEnd(',')).Order(StringComparer.Ordinal).ToList();
                parts = [parts[0], string.Join(", ", columns), .. parts.Skip(close)];
            }
        }

        return Whitespace().Replace(string.Join(" ", parts), " ");
    }

    [GeneratedRegex(@"\$(?:[A-Za-z_][A-Za-z_0-9]*)?\$")]
    private static partial Regex DollarTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
