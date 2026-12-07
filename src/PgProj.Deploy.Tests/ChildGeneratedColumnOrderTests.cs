using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>G-434: an <c>INHERITS</c> child's own generated column is dropped or made ordinary before its parent drops the column it uses, and only once.</summary>
[TestClass]
public sealed class ChildGeneratedColumnOrderTests
{
    [TestMethod]
    [DataRow("g int GENERATED ALWAYS AS (id * 2) STORED", "t\" DROP COLUMN \"g\"|p\" DROP COLUMN \"n\"|t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (id * 2) STORED", DisplayName = "regenerated")]
    [DataRow("", "t\" DROP COLUMN \"g\"|p\" DROP COLUMN \"n\"", DisplayName = "dropped")]
    [DataRow("g int", "t\" ALTER COLUMN \"g\" DROP EXPRESSION|p\" DROP COLUMN \"n\"", DisplayName = "made ordinary")]
    public void TheChildsColumnGoesFirst(string child, string expected)
    {
        var oldModel = Build("id int, n int", "g int GENERATED ALWAYS AS (n * 2) STORED");
        var newModel = Build("id int", child);
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

        CollectionAssert.AreEqual(
            expected.Split('|').Select(static action => $"ALTER TABLE \"s\".\"{action};").ToArray(),
            batch.Operations.SelectMany(static operation => operation.GenerateSql().ReplaceLineEndings("\n").Split('\n')).Where(static line => line.StartsWith("ALTER", StringComparison.Ordinal)).ToArray());
    }

    private static DatabaseModel Build(string parent, string child)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE SCHEMA s; CREATE TABLE s.p ({parent}); CREATE TABLE s.t ({child}) INHERITS (s.p);")]);
}
