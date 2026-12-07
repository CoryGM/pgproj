using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-432: PostgreSQL carries a parent's <c>SET DEFAULT</c> and <c>DROP DEFAULT</c> down to its children. A partition or child with a default of its own that the
/// publish does not change gets it back at the end; one that takes its parent's default, or whose own default changes, gets no extra statement.
/// </summary>
[TestClass]
public sealed class ChildDefaultDeployTests
{
    private const string Attached = " CREATE TABLE s.c (v int, id int); ALTER TABLE s.p ATTACH PARTITION s.c FOR VALUES IN (1);";

    [TestMethod]
    public void AnAttachedPartitionWithoutADefaultStaysWithoutOne()
    {
        var operations = Restored(Parent("") + Attached, Parent("DEFAULT 5") + Attached);

        Assert.AreEqual("ALTER TABLE ONLY \"s\".\"c\" ALTER COLUMN \"v\" DROP DEFAULT;", operations.Single().GenerateSql());
        Assert.AreEqual("s.c keeps its own default for v: PostgreSQL gave it the new one of s.p above.", operations.Single().Reason);
    }

    [TestMethod]
    public void APartitionAndASubPartitionWithTheirOwnDefaultsKeepThem()
    {
        const string Partitions = " CREATE TABLE s.m PARTITION OF s.p FOR VALUES IN (2) PARTITION BY LIST (v); CREATE TABLE s.leaf PARTITION OF s.m FOR VALUES IN (1);"
            + " ALTER TABLE ONLY s.m ALTER COLUMN v SET DEFAULT 3; ALTER TABLE ONLY s.leaf ALTER COLUMN v SET DEFAULT 4;";

        CollectionAssert.AreEqual(
            new[] { "ALTER TABLE ONLY \"s\".\"leaf\" ALTER COLUMN \"v\" SET DEFAULT 4;", "ALTER TABLE ONLY \"s\".\"m\" ALTER COLUMN \"v\" SET DEFAULT 3;" },
            Restored(Parent("DEFAULT 5") + Partitions, Parent("") + Partitions).Select(static operation => operation.GenerateSql()).ToArray());
    }

    [TestMethod]
    [DataRow(" CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (1);", " CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (1);", DisplayName = "takes its parent's")]
    [DataRow(" CREATE TABLE s.c (v int DEFAULT 5, id int); ALTER TABLE s.p ATTACH PARTITION s.c FOR VALUES IN (1);", " CREATE TABLE s.c (v int DEFAULT 5, id int); ALTER TABLE s.p ATTACH PARTITION s.c FOR VALUES IN (1);", DisplayName = "already has the parent's new one")]
    [DataRow(Attached, " CREATE TABLE s.c (v int DEFAULT 7, id int); ALTER TABLE s.p ATTACH PARTITION s.c FOR VALUES IN (1);", DisplayName = "its own changes too")]
    [DataRow("", Attached, DisplayName = "new in this publish")]
    [DataRow(Attached, "", DisplayName = "removed by this publish")]
    public void AChildThatNeedsNothingGetsNothing(string before, string after)
        => Assert.IsEmpty(Restored(Parent("") + before, Parent("DEFAULT 5") + after));

    [TestMethod]
    public void AnotherChangeToTheParentRestoresNothing()
        => Assert.IsEmpty(Restored(Parent("DEFAULT 5") + Attached, Parent("DEFAULT 5") + Attached + " COMMENT ON TABLE s.p IS 'x';"));

    private static string Parent(string options) => $"CREATE SCHEMA s; CREATE TABLE s.p (id int, v int {options}) PARTITION BY LIST (id);";

    private static PreservedStatementOperation[] Restored(string before, string after)
    {
        var (oldModel, newModel) = (Build(before), Build(after));
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel))
            .Operations.OfType<PreservedStatementOperation>().ToArray();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
