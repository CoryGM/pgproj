using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>G-433: PostgreSQL 18 has no <c>DROP EXPRESSION</c> for a virtual column, so one that becomes ordinary is made again as a stored one first, which keeps its values.</summary>
[TestClass]
public sealed class VirtualColumnMadeOrdinaryTests
{
    [TestMethod]
    public void ItIsMadeAStoredColumnBeforeItStopsBeingGeneratedAndItsColumnIsDroppedAfter()
    {
        var oldModel = Build("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) VIRTUAL); COMMENT ON COLUMN s.t.g IS 'c';");
        var newModel = Build("CREATE SCHEMA s; CREATE TABLE s.t (id int, g int); COMMENT ON COLUMN s.t.g IS 'c';");
        var alter = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations.OfType<AlterOperation>().Single();

        CollectionAssert.AreEqual(
            new[]
            {
                "ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";",
                "ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 2) STORED;",
                "COMMENT ON COLUMN \"s\".\"t\".\"g\" IS 'c';",
                "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;",
                "ALTER TABLE \"s\".\"t\" DROP COLUMN \"n\";",
            },
            alter.GenerateSql().ReplaceLineEndings("\n").Split('\n'));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
