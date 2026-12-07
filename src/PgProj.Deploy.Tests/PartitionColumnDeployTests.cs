using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-436: a column of a partitioned table is added, dropped, renamed, or made again on the parent alone, since PostgreSQL carries the change to the partitions and
/// refuses it there. A partition's own alter writes only what it states for the column otherwise.
/// </summary>
[TestClass]
public sealed class PartitionColumnDeployTests
{
    private const string Partition = " CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (1);";

    [TestMethod]
    [DataRow("id int, v int", "id int, v int, w int DEFAULT 5", "ADD COLUMN \"w\" int DEFAULT 5", DisplayName = "added")]
    [DataRow("id int, v int", "id int", "DROP COLUMN \"v\"", DisplayName = "dropped")]
    [DataRow("id int, v int", "id int,\n-- @renamed-from: v\nx int", "RENAME COLUMN \"v\" TO \"x\"", DisplayName = "renamed")]
    [DataRow("id int, v int GENERATED ALWAYS AS (id * 2) STORED", "id int, v int", "ALTER COLUMN \"v\" DROP EXPRESSION", DisplayName = "made ordinary")]
    [DataRow("id int, v int GENERATED ALWAYS AS (id * 2) STORED", "id int, v int GENERATED ALWAYS AS (id * 3) STORED",
        "DROP COLUMN \"v\"|ADD COLUMN \"v\" int GENERATED ALWAYS AS (id * 3) STORED", DisplayName = "regenerated")]
    public void TheParentAloneIsAltered(string before, string after, string actions)
        => CollectionAssert.AreEqual(
            actions.Split('|').Select(static action => $"ALTER TABLE \"s\".\"p\" {action};").ToArray(),
            AlterStatements(Batch(Parent(before) + Partition, Parent(after) + Partition)));

    [TestMethod]
    public void APartitionSetsWhatItStatesForAnAddedColumn()
    {
        var statements = AlterStatements(Batch(
            Parent("id int, v int") + " CREATE TABLE s.o (v int, id int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1);",
            Parent("id int, v int, w int DEFAULT 5") + " CREATE TABLE s.o (w int, v int, id int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1);"));

        CollectionAssert.AreEqual(
            new[] { "ALTER TABLE \"s\".\"p\" ADD COLUMN \"w\" int DEFAULT 5;", "ALTER TABLE \"s\".\"o\" ALTER COLUMN \"w\" DROP DEFAULT;" },
            statements);
    }

    [TestMethod]
    public void ARenameStatedOnTheParentIsNotARemovalFromAnAttachedPartition()
    {
        var batch = Batch(
            Parent("id int, v int") + " CREATE TABLE s.o (v int, id int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1);",
            Parent("id int,\n-- @renamed-from: v\nx int") + " CREATE TABLE s.o (x int, id int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1);");

        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"s\".\"p\" RENAME COLUMN \"v\" TO \"x\";" }, AlterStatements(batch));
        Assert.IsEmpty(batch.GetDestructiveOperations());
    }

    private static string Parent(string columns) => $"CREATE SCHEMA s; CREATE TABLE s.p ({columns}) PARTITION BY LIST (id);";

    private static string[] AlterStatements(OperationBatch batch)
        => batch.Operations.SelectMany(static operation => operation.GenerateSql().ReplaceLineEndings("\n").Split('\n'))
            .Where(static line => line.StartsWith("ALTER", StringComparison.Ordinal) || line.Contains("TODO", StringComparison.Ordinal)).ToArray();

    private static OperationBatch Batch(string before, string after)
    {
        var (oldModel, newModel) = (Build(before), Build(after));
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
