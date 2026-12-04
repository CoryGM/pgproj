using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-396: a partition key column whose name has capital letters (or is a reserved word, or has an unsafe character) is written quoted, so PostgreSQL finds the column
/// the project meant. It was written bare, which PostgreSQL folds to lower case.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PartitionKeyColumnQuotingDeployTests
{
    [TestMethod]
    public void AColumnWithCapitalsIsQuotedInTheKey()
    {
        var script = Script(Build("CREATE TABLE public.p (\"Code\" int) PARTITION BY LIST (\"Code\");"));

        StringAssert.Contains(script, "PARTITION BY LIST (\"Code\")");
    }

    [TestMethod]
    public void EveryElementOfTheKeyIsQuotedWhenItNeedsIt()
    {
        var script = Script(Build("CREATE TABLE public.p (\"A b\" int, \"order\" int, plain int) PARTITION BY RANGE (\"A b\", \"order\", plain);"));

        StringAssert.Contains(script, "PARTITION BY RANGE (\"A b\", \"order\", plain)");
    }

    [TestMethod]
    public void AQuotedColumnWithACollationAndOperatorClassIsQuotedAlongsideThem()
    {
        var script = Script(Build("CREATE TABLE public.p (\"Code\" text) PARTITION BY LIST (\"Code\" COLLATE \"C\" text_pattern_ops);"));

        StringAssert.Contains(script, "PARTITION BY LIST (\"Code\" COLLATE \"C\" \"text_pattern_ops\")");
    }

    [TestMethod]
    public void ASubPartitionedChildQuotesItsKeyToo()
    {
        var script = Script(Build("""
            CREATE TABLE public.p (id int, "Code" int) PARTITION BY RANGE (id);
            CREATE TABLE public.c PARTITION OF public.p FOR VALUES FROM (0) TO (10) PARTITION BY LIST ("Code");
            """));

        StringAssert.Contains(script, "PARTITION BY LIST (\"Code\")");
    }

    [TestMethod]
    public void ThePlainKeyIsUnchanged()
    {
        var script = Script(Build("CREATE TABLE public.p (a int) PARTITION BY LIST (a);"));

        StringAssert.Contains(script, "PARTITION BY LIST (a)");
    }

    private static string Script(DatabaseModel newModel)
    {
        var oldModel = DatabaseModel.Empty;
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        return string.Join("\n", batch.Operations.Where(static operation => operation is not SchemaCreateOperation).Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal))).Trim();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
