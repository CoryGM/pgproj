using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// A change to a column of an <c>INHERITS</c> parent is written once: PostgreSQL carries it to the children, also to one that lists the column, and refuses it again
/// there (G-441). A drop leaves a child the column that becomes its own (G-440).
/// </summary>
[TestClass]
public sealed class InheritedColumnDeployTests
{
    [TestMethod]
    [DataRow("id int, v int", "z int", "id int,\n-- @renamed-from: v\nw int", "z int", "p\" RENAME COLUMN \"v\" TO \"w\"", DisplayName = "renamed")]
    [DataRow("id int, v int", "v int, z int", "id int,\n-- @renamed-from: v\nw int", "w int, z int", "p\" RENAME COLUMN \"v\" TO \"w\"", DisplayName = "renamed, the child lists it")]
    [DataRow("id int, v int", "v int, z int", "id int, v bigint", "v bigint, z int", "p\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint", DisplayName = "retyped, the child lists it")]
    [DataRow("id int", "z int", "id int, v int", "v int NOT NULL, z int", "k\" ADD COLUMN \"v\" int NOT NULL|p\" ADD COLUMN \"v\" int", DisplayName = "added, the child lists it")]
    [DataRow("id int, v int", "z int", "id int", "z int", "p\" DROP COLUMN \"v\"", DisplayName = "dropped")]
    [DataRow("id int, v int", "z int", "id int", "v int, z int", "ONLY p\" DROP COLUMN \"v\"", DisplayName = "moved to the child")]
    public void TheChangeIsWrittenOnce(string oldParent, string oldChild, string newParent, string newChild, string expected)
    {
        var (oldModel, newModel) = (Build(oldParent, oldChild), Build(newParent, newChild));
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

        CollectionAssert.AreEqual(
            expected.Split('|').Select(static action => action.StartsWith("ONLY ", StringComparison.Ordinal) ? $"ALTER TABLE ONLY \"s\".\"{action[5..]};" : $"ALTER TABLE \"s\".\"{action};").ToArray(),
            batch.Operations.SelectMany(static operation => operation.GenerateSql().ReplaceLineEndings("\n").Split('\n')).Where(static line => line.StartsWith("ALTER", StringComparison.Ordinal)).ToArray());
    }

    private static DatabaseModel Build(string parent, string child)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE SCHEMA s; CREATE TABLE s.p ({parent}); CREATE TABLE s.k ({child}) INHERITS (s.p);")]);
}
