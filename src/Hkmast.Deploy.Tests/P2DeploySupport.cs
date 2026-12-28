// G-459 (package P2)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>Real SQL in, the script's statements out: the database as <c>live</c> has it, the project as <c>project</c> writes it.</summary>
internal static class P2DeploySupport
{
    public static DatabaseModel Build(string sql, IReadOnlyList<string>? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath);

    public static OperationBatch Batch(DatabaseModel live, DatabaseModel project)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));

    public static OperationBatch Batch(string live, string project) => Batch(Build(live), Build(project));

    /// <summary>The SQL of every alter in the script, in order, each operation's as it generates it.</summary>
    public static IReadOnlyList<string> Alters(OperationBatch batch)
        => batch.Operations.OfType<AlterOperation>().Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal)).ToArray();

    /// <summary>The one alter's SQL, whole.</summary>
    public static string Alter(string live, string project)
    {
        var alters = Alters(Batch(live, project));
        Assert.HasCount(1, alters, string.Join("\n---\n", alters));
        return alters[0];
    }

    /// <summary>Every operation's SQL, joined by lines.</summary>
    public static string Script(OperationBatch batch)
        => string.Join("\n", batch.Operations.Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal)));

    public static string Script(string live, string project) => Script(Batch(live, project));
}
