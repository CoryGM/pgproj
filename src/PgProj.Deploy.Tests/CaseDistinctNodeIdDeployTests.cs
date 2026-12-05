using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-375: <c>i</c> and <c>"I"</c> are two objects in PostgreSQL. The script kept the objects it rebuilds in sets that ignored case, so of two indexes on a
/// materialized view whose names differ only in case, only one was dropped and created again around the view; the other was lost with the view.
/// </summary>
[TestClass]
public sealed class CaseDistinctNodeIdDeployTests
{
    private const string Prelude = "CREATE SCHEMA s; CREATE TABLE s.t (grp int, amount numeric); ";

    private const string View = "CREATE MATERIALIZED VIEW s.mv AS SELECT grp, sum(amount) AS total FROM s.t GROUP BY grp; ";

    private const string Indexes = "CREATE INDEX ix ON s.mv (grp); CREATE INDEX \"IX\" ON s.mv (total);";

    [TestMethod]
    public void BothIndexesOfAChangedMaterializedViewAreCreatedAgain()
    {
        var changedView = View.Replace("sum(amount) AS total", "sum(amount) AS total, count(*) AS n", StringComparison.Ordinal);

        var script = Script(Prelude + View + Indexes, Prelude + changedView + Indexes);

        StringAssert.Contains(script, "CREATE INDEX \"ix\" ON \"s\".\"mv\"");
        StringAssert.Contains(script, "CREATE INDEX \"IX\" ON \"s\".\"mv\"");
    }

    private static string Script(string oldSql, string newSql)
    {
        var oldModel = Build(oldSql);
        var newModel = Build(newSql);
        var generator = new ScriptGenerator();
        var batch = generator.Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        return generator.GenerateSqlScript(batch);
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
