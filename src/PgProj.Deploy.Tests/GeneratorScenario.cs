// G-459 (package P3)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// The project and live models a script is generated between, as <c>publish</c> generates it: real SQL through the parser and the semantic pipeline, the diff,
/// the dependency graph, and <see cref="ScriptGenerator"/>. Shared by the tests that review the generator's mutation survivors (G-459).
/// </summary>
internal static class GeneratorScenario
{
    public static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    /// <summary>A live model with the dependencies PostgreSQL records (<c>pg_depend</c>) that the project's text may not show.</summary>
    public static DatabaseModel Live(string sql, params LiveDependency[] dependencies)
    {
        var model = Build(sql);
        model.LiveDependencies = dependencies;
        return model;
    }

    public static OperationBatch Batch(DatabaseModel live, DatabaseModel project)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));

    public static OperationBatch Batch(string live, string project) => Batch(Build(live), Build(project));

    /// <summary>Each operation's SQL, trimmed, with <c>\n</c> line ends.</summary>
    public static List<string> Statements(OperationBatch batch)
        => batch.Operations.Select(static operation => Normalize(operation.GenerateSql()).Trim()).ToList();

    public static List<string> Statements(DatabaseModel live, DatabaseModel project) => Statements(Batch(live, project));

    public static List<string> Statements(string live, string project) => Statements(Batch(live, project));

    /// <summary>The whole script as <c>publish</c> writes it, reasons and all, with <c>\n</c> line ends.</summary>
    public static string Script(OperationBatch batch) => Normalize(new ScriptGenerator().GenerateSqlScript(batch));

    public static string Script(DatabaseModel live, DatabaseModel project) => Script(Batch(live, project));

    public static string Script(string live, string project) => Script(Batch(live, project));

    /// <summary>The messages of the statements the script refuses (<c>-- TODO:</c>).</summary>
    public static List<string> Refusals(OperationBatch batch)
        => batch.GetUnsupportedOperations().OfType<BlockedOperation>().Select(static operation => operation.Message).ToList();

    /// <summary>The reason the script writes above the first operation whose SQL starts with <paramref name="prefix"/>.</summary>
    public static string? ReasonOf(OperationBatch batch, string prefix)
        => batch.Operations.First(operation => Normalize(operation.GenerateSql()).Trim().StartsWith(prefix, StringComparison.Ordinal)).Reason;

    public static int IndexOf(List<string> statements, string prefix)
        => statements.FindIndex(statement => statement.StartsWith(prefix, StringComparison.Ordinal));

    public static string Show(IEnumerable<string> statements) => string.Join("\n", statements);

    private static string Normalize(string sql) => sql.Replace("\r\n", "\n", StringComparison.Ordinal);
}
