using System.Globalization;
using System.Text;
using PgProj.Integration.Tests.Fuzz;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-419: the schema mutation fuzzer. Each case makes random edits to a project (the bundled corpus in <c>Fuzz/Corpus</c>, or <c>PGPROJ_FUZZ_PROJECT</c>) and
/// checks that publishing the edited project over a database made from the original gives what a fresh publish of it gives, and that both converge
/// (<see cref="FuzzRunner"/>). A case is reproducible from the seed and its number; a failing case is shrunk to the fewest of its edits that still fail the same
/// way, and written to the report with the edited project. An edit PostgreSQL itself refuses is discarded, not reported.
/// </summary>
/// <remarks>
/// The settings, from the environment: <c>PGPROJ_FUZZ_SEED</c> (a number, or <c>random</c>; 419 by default, so the suite runs the same cases every time),
/// <c>PGPROJ_FUZZ_CASES</c> (cases, 12 by default), <c>PGPROJ_FUZZ_EDITS</c> (edits per case, 3 by default), <c>PGPROJ_FUZZ_CASE</c> (only that case, to
/// reproduce one), <c>PGPROJ_FUZZ_PROJECT</c> (a project directory to edit instead of the corpus), and <c>PGPROJ_FUZZ_REPORT</c> (where the report goes).
/// A longer run selects the test with <c>--filter "TestCategory=Fuzz"</c> (DEVELOPING.md §7).
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class SchemaFuzzEndToEndTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [TestCategory("Fuzz")]
    [Timeout(3_600_000, CooperativeCancellation = true)]
    public async Task RandomEditsPublishedOverAnExistingDatabaseGiveWhatAFreshPublishGives()
    {
        var settings = FuzzSettings.FromEnvironment();
        var corpus = settings.Project ?? Path.Combine(AppContext.BaseDirectory, "Fuzz", "Corpus");
        await using var runner = await FuzzRunner.StartAsync(corpus);

        var failures = new List<(int Case, IReadOnlyList<FuzzEdit> Edits, IReadOnlyList<FuzzEdit> Minimal, FuzzOutcome Outcome)>();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var number in settings.Cases)
        {
            var edits = EditsFor(runner.Original, settings, number);
            var outcome = await runner.RunAsync(SchemaMutator.ApplyAll(runner.Original, edits));
            counts[outcome.IsFailure ? "failed" : outcome.Category] = counts.GetValueOrDefault(outcome.IsFailure ? "failed" : outcome.Category) + 1;
            var why = outcome.Category == FuzzOutcome.Discarded ? $" ({outcome.Detail})" : string.Empty;
            TestContext.WriteLine($"case {number}: {outcome.Category}{why}: {string.Join("; ", edits)}");
            if (outcome.IsFailure)
            {
                var (minimal, shrunk) = await ShrinkAsync(runner, edits, outcome);
                failures.Add((number, edits, minimal, shrunk));
            }
        }

        var summary = $"seed {settings.Seed}, {settings.Cases.Count} cases of {settings.Edits} edits: "
            + string.Join(", ", counts.Select(static pair => $"{pair.Value} {pair.Key}"));
        TestContext.WriteLine(summary);
        if (failures.Count == 0)
        {
            return;
        }

        var report = WriteReport(runner, settings, summary, failures);
        Assert.Fail($"{summary}. Each failure is a candidate gap; the report, with each case's edited project, is {report}:\n\n" + File.ReadAllText(Path.Combine(report, "report.md")));
    }

    /// <summary>The edits of case <paramref name="number"/>: made one after another, each on the project as the ones before it left it.</summary>
    internal static IReadOnlyList<FuzzEdit> EditsFor(FuzzProject original, FuzzSettings settings, int number)
    {
        var random = new Random(unchecked((settings.Seed * 1_000_003) + number));
        var edits = new List<FuzzEdit>();
        var project = original;
        for (var i = 0; i < settings.Edits; i++)
        {
            if (SchemaMutator.Propose(project, random) is not { } edit)
            {
                break;
            }

            edits.Add(edit);
            project = SchemaMutator.Apply(project, edit)!;
        }

        return edits;
    }

    /// <summary>Takes edits away one at a time while the case still fails the same way.</summary>
    private static async Task<(IReadOnlyList<FuzzEdit> Edits, FuzzOutcome Outcome)> ShrinkAsync(FuzzRunner runner, IReadOnlyList<FuzzEdit> edits, FuzzOutcome outcome)
    {
        var current = edits.ToList();
        var progress = true;
        while (progress && current.Count > 1)
        {
            progress = false;
            for (var i = 0; i < current.Count; i++)
            {
                var fewer = current.Where((_, j) => j != i).ToList();
                var result = await runner.RunAsync(SchemaMutator.ApplyAll(runner.Original, fewer));
                if (result.Category == outcome.Category)
                {
                    (current, outcome, progress) = (fewer, result, true);
                    break;
                }
            }
        }

        return (current, outcome);
    }

    private string WriteReport(FuzzRunner runner, FuzzSettings settings, string summary, List<(int Case, IReadOnlyList<FuzzEdit> Edits, IReadOnlyList<FuzzEdit> Minimal, FuzzOutcome Outcome)> failures)
    {
        var directory = settings.Report
            ?? Path.Combine(TestContext.TestRunResultsDirectory ?? Path.GetTempPath(), "fuzz", $"seed-{settings.Seed}-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(directory);
        var text = new StringBuilder($"# Schema fuzzer (G-419)\n\n{summary} on {PostgresContainerFixture.Image}.\n");
        foreach (var (number, edits, minimal, outcome) in failures)
        {
            var caseDirectory = Path.Combine(directory, $"case-{number}");
            runner.WriteProject(SchemaMutator.ApplyAll(runner.Original, minimal), caseDirectory);
            var script = string.Empty;
            if (outcome.OverScript is { } over)
            {
                File.WriteAllText(Path.Combine(caseDirectory, "over.sql"), over);
                script = $", and the script of the publish over the original `case-{number}/over.sql`";
            }

            text.Append(CultureInfo.InvariantCulture, $"\n## Case {number}: {outcome.Category}\n\nReproduce with `PGPROJ_FUZZ_SEED={settings.Seed} PGPROJ_FUZZ_CASE={number}`")
                .Append(CultureInfo.InvariantCulture, $"; the edited project, with its fewest edits, is `case-{number}`{script}.\n\nEdits ({edits.Count}):\n\n")
                .AppendJoin(string.Empty, edits.Select(static edit => $"- {edit}\n"))
                .Append(CultureInfo.InvariantCulture, $"\nThe fewest that still fail ({minimal.Count}):\n\n")
                .AppendJoin(string.Empty, minimal.Select(static edit => $"- {edit}\n"))
                .Append("\n```\n").Append(outcome.Detail).Append("\n```\n");
        }

        File.WriteAllText(Path.Combine(directory, "report.md"), text.ToString());
        return directory;
    }
}

/// <summary>The fuzzer's settings (see <see cref="SchemaFuzzEndToEndTests"/>).</summary>
internal sealed record FuzzSettings(int Seed, IReadOnlyList<int> Cases, int Edits, string? Project, string? Report)
{
    public static FuzzSettings FromEnvironment()
    {
        static string? Value(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
        static int Number(string name, int fallback) => Value(name) is { } value ? int.Parse(value, CultureInfo.InvariantCulture) : fallback;

        var seed = Value("PGPROJ_FUZZ_SEED") is "random" ? Environment.TickCount & 0xFFFFF : Number("PGPROJ_FUZZ_SEED", 419);
        var cases = Value("PGPROJ_FUZZ_CASE") is { } one
            ? [int.Parse(one, CultureInfo.InvariantCulture)]
            : Enumerable.Range(1, Number("PGPROJ_FUZZ_CASES", 12)).ToArray();
        return new FuzzSettings(seed, cases, Number("PGPROJ_FUZZ_EDITS", 3), Value("PGPROJ_FUZZ_PROJECT"), Value("PGPROJ_FUZZ_REPORT"));
    }
}
