using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-439: a generated column whose expression changes is dropped and added again, and PostgreSQL drops its indexes, constraints, and statistics with it, so each is
/// dropped before and created again after, and the privileges on the column are given again. What does not use the column is left alone.
/// </summary>
[TestClass]
public sealed class ColumnMadeAgainDeployTests
{
    private const string Sql = """
        CREATE SCHEMA s;
        CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT t_ck CHECK (g >= 0), CONSTRAINT t_other CHECK (id > 0), CONSTRAINT t_uq UNIQUE (g));
        CREATE INDEX t_ix ON s.t (id) WHERE g > 1;
        CREATE INDEX t_ix_other ON s.t (id);
        CREATE STATISTICS s.t_st ON id, g FROM s.t;
        CREATE STATISTICS s.t_st_other ON id, n FROM s.t;
        CREATE TABLE s.r (g int, CONSTRAINT r_fk FOREIGN KEY (g) REFERENCES s.t (g));
        GRANT SELECT (g, n) ON s.t TO rdr;
        GRANT SELECT (id) ON s.t TO other;
        """;

    [TestMethod]
    public void WhatUsesTheColumnIsDroppedAndCreatedAgainAroundIt()
    {
        var operations = Operations(Sql, Sql.Replace("n * 2", "n * 3", StringComparison.Ordinal));
        var alter = operations.FindIndex(static operation => operation is AlterOperation);

        string[] expected = ["s.r.r_fk", "s.t.t_ck", "s.t.t_uq", "s.t_ix"];
        CollectionAssert.AreEqual(expected, Keys(operations.Take(alter).OfType<DropOperation>().Where(static operation => operation.Node is not StatisticsDefinition)));
        CollectionAssert.AreEqual(new[] { "t_st" }, operations.Take(alter).OfType<DropOperation>().Select(static operation => operation.Node).OfType<StatisticsDefinition>().Select(static node => node.Name).ToArray());

        var after = string.Join("\n", operations.Skip(alter + 1).Select(static operation => operation.GenerateSql()));
        foreach (var name in new[] { "\"r_fk\"", "\"t_ck\"", "\"t_uq\"", "\"t_ix\"", "\"t_st\"", "GRANT SELECT (\"g\", \"n\")" })
        {
            StringAssert.Contains(after, name);
        }

        Assert.DoesNotContain("other", after);
    }

    [TestMethod]
    public void APrivilegeOfAProjectWithoutGrantsIsGivenAgainOnThatColumnAlone()
    {
        const string before = "CREATE SCHEMA s; CREATE TABLE s.t (n int, gone int, g int GENERATED ALWAYS AS (n * 2) STORED);";
        const string after = "CREATE SCHEMA s; CREATE TABLE s.t (n int, g int GENERATED ALWAYS AS (n * 3) STORED);";
        var live = new UnmodeledPrivilege("table", "s", "t", "GRANT SELECT (g, gone) ON TABLE s.t TO rdr") { Columns = ["g", "gone"], ColumnPrivilege = "SELECT", ColumnGrantTail = "ON TABLE s.t TO rdr" };

        var restored = Operations(before, after, live).OfType<PreservedStatementOperation>().Select(static operation => operation.GenerateSql()).ToArray();

        CollectionAssert.AreEqual(new[] { "GRANT SELECT (\"g\") ON TABLE s.t TO rdr;" }, restored);
    }

    private static string[] Keys(IEnumerable<SqlOperation> operations) => operations.Select(static operation => operation.NodeId).Order(StringComparer.Ordinal).ToArray();

    private static List<SqlOperation> Operations(string before, string after, params UnmodeledPrivilege[] privileges)
    {
        var (oldModel, newModel) = (Build(before), Build(after));
        oldModel.UnmodeledPrivileges = privileges;
        return [.. new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations];
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
