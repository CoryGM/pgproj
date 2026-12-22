// G-459 (package P4)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-432 and G-435: a child's own default is set aside while its parent's column changes type, and given back where the parent's alter reaches it; nothing is written
/// for a child the parent's alter leaves alone.
/// </summary>
[TestClass]
public sealed class ChildDefaultRestoreDeployTests
{
    [TestMethod]
    public void TheChildrenOfTwoRetypedParentsHaveTheirDefaultsSetAsideAndGivenBackInTheOrderOfTheirNames()
    {
        static string Tables(string type)
            => $"CREATE TABLE s.q (id int, v {type}); CREATE TABLE s.e (v {type} DEFAULT 4, z int) INHERITS (s.q); CREATE TABLE s.d (v {type} DEFAULT 3, z int) INHERITS (s.q);"
                + $" CREATE TABLE s.p (id int, v {type}); CREATE TABLE s.c (v {type} DEFAULT 3, z int) INHERITS (s.p);";

        var preserved = Preserved(Tables("int"), Tables("bigint"));

        CollectionAssert.AreEqual(
            new[]
            {
                "ALTER TABLE ONLY \"s\".\"c\" ALTER COLUMN \"v\" DROP DEFAULT;",
                "ALTER TABLE ONLY \"s\".\"d\" ALTER COLUMN \"v\" DROP DEFAULT;",
                "ALTER TABLE ONLY \"s\".\"e\" ALTER COLUMN \"v\" DROP DEFAULT;",
                "ALTER TABLE ONLY \"s\".\"c\" ALTER COLUMN \"v\" SET DEFAULT 3;",
                "ALTER TABLE ONLY \"s\".\"d\" ALTER COLUMN \"v\" SET DEFAULT 3;",
                "ALTER TABLE ONLY \"s\".\"e\" ALTER COLUMN \"v\" SET DEFAULT 4;",
            },
            preserved.Select(static operation => operation.GenerateSql()).ToArray());
        Assert.AreEqual("s.d's own default for v is set aside while the type of s.q.v changes.", preserved[1].Reason);
        Assert.AreEqual("s.d keeps its own default for v: it was set aside above.", preserved[4].Reason);
    }

    [TestMethod]
    public void TheChildrenOfTwoParentsWhoseDefaultsChangeGetTheirsBackInTheOrderOfTheirParentsNames()
    {
        static string Tables(string options)
            => $"CREATE TABLE s.q (id int, v int {options}) PARTITION BY LIST (id); CREATE TABLE s.qc PARTITION OF s.q FOR VALUES IN (1); ALTER TABLE ONLY s.qc ALTER COLUMN v SET DEFAULT 3;"
                + $" CREATE TABLE s.p (id int, v int {options}) PARTITION BY LIST (id); CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (1); ALTER TABLE ONLY s.c ALTER COLUMN v SET DEFAULT 3;";

        CollectionAssert.AreEqual(new[] { "s.c", "s.qc" }, Preserved(Tables(""), Tables("DEFAULT 5")).Select(static operation => operation.NodeId).ToArray());
    }

    [TestMethod]
    public void AParentWithADefaultIsNotSetAsideAroundItsChangeOfTypeButItsChildGetsItsOwnBack()
    {
        var preserved = Preserved(
            "CREATE TABLE s.p (id int, v int DEFAULT 1); CREATE TABLE s.c (v int DEFAULT 3, z int) INHERITS (s.p);",
            "CREATE TABLE s.p (id int, v bigint DEFAULT 1); CREATE TABLE s.c (v bigint DEFAULT 3, z int) INHERITS (s.p);");

        Assert.AreEqual("ALTER TABLE ONLY \"s\".\"c\" ALTER COLUMN \"v\" SET DEFAULT 3;", preserved.Single().GenerateSql());
        Assert.AreEqual("s.c keeps its own default for v: PostgreSQL gave it the new one of s.p above.", preserved.Single().Reason);
    }

    [TestMethod]
    [DataRow("v int DEFAULT 1", "v int GENERATED ALWAYS AS IDENTITY", "int", DisplayName = "the parent's default becomes an identity")]
    [DataRow("v int", "v bigint GENERATED ALWAYS AS IDENTITY", "bigint", DisplayName = "the parent's column is retyped and becomes an identity")]
    public void AParentWhoseColumnBecomesAnIdentityLeavesItsChildsDefaultAlone(string before, string after, string childType)
        => Assert.IsEmpty(Preserved(
            $"CREATE TABLE s.p (id int, {before}); CREATE TABLE s.c (v int DEFAULT 3, z int) INHERITS (s.p);",
            $"CREATE TABLE s.p (id int, {after}); CREATE TABLE s.c (v {childType} DEFAULT 3, z int) INHERITS (s.p);"));

    [TestMethod]
    public void AColumnATableAboveBothAddedGetsTheChildsOwnDefaultBackAfterTheParentsDifferentOne()
    {
        const string Before = "CREATE TABLE s.gp (id int); CREATE TABLE s.p () INHERITS (s.gp); CREATE TABLE s.c () INHERITS (s.p);";

        var preserved = Preserved(Before, "CREATE TABLE s.gp (id int, v int DEFAULT 1); CREATE TABLE s.p (v int DEFAULT 2) INHERITS (s.gp); CREATE TABLE s.c (v int DEFAULT 3) INHERITS (s.p);");

        Assert.AreEqual("ALTER TABLE ONLY \"s\".\"c\" ALTER COLUMN \"v\" SET DEFAULT 3;", preserved.Single().GenerateSql());
        Assert.AreEqual("s.c keeps its own default for v: PostgreSQL gave it the new one of s.p above.", preserved.Single().Reason);
        Assert.IsEmpty(
            Preserved(Before, "CREATE TABLE s.gp (id int, v int DEFAULT 1); CREATE TABLE s.p (v int DEFAULT 1) INHERITS (s.gp); CREATE TABLE s.c (v int DEFAULT 3) INHERITS (s.p);"),
            "a parent that takes the default of the table above it changes nothing below it");
    }

    [TestMethod]
    [DataRow("CREATE TABLE s.p (id int, v int DEFAULT 5); CREATE TABLE s.c (id int, z int);", DisplayName = "the child leaves its parent without the column")]
    [DataRow("CREATE TABLE s.p (id int, v int DEFAULT 5); CREATE TABLE s.c (id int, v int GENERATED ALWAYS AS IDENTITY, z int);", DisplayName = "the child leaves its parent, its column an identity")]
    public void AChildThatLeavesItsParentGetsNothing(string after)
        => Assert.IsEmpty(Preserved("CREATE TABLE s.p (id int, v int); CREATE TABLE s.c (v int, z int) INHERITS (s.p);", after));

    [TestMethod]
    public void AChildGetsItsOwnDefaultBackUnderTheNewNameOfARenamedColumn()
    {
        var preserved = Preserved(
            "CREATE TABLE s.p (id int, v int); CREATE TABLE s.c (v int DEFAULT 4, z int) INHERITS (s.p);",
            "CREATE TABLE s.p (id int,\n-- @renamed-from: v\nw int DEFAULT 5); CREATE TABLE s.c (w int DEFAULT 4, z int) INHERITS (s.p);");

        Assert.AreEqual("ALTER TABLE ONLY \"s\".\"c\" ALTER COLUMN \"w\" SET DEFAULT 4;", preserved.Single().GenerateSql());
    }

    [TestMethod]
    [DataRow("CREATE SCHEMA a; CREATE TABLE s.p (id int, v int {0}) PARTITION BY LIST (id); CREATE TABLE a.c PARTITION OF s.p FOR VALUES IN (1); ALTER TABLE ONLY a.c ALTER COLUMN v SET DEFAULT 3;",
        "ALTER TABLE ONLY \"a\".\"c\" ALTER COLUMN \"v\" SET DEFAULT 3;", DisplayName = "a partition in another schema")]
    [DataRow("CREATE TABLE p (id int, v int {0}) PARTITION BY LIST (id); CREATE TABLE c PARTITION OF p FOR VALUES IN (1); ALTER TABLE ONLY c ALTER COLUMN v SET DEFAULT 3;",
        "ALTER TABLE ONLY \"public\".\"c\" ALTER COLUMN \"v\" SET DEFAULT 3;", DisplayName = "unqualified names")]
    public void APartitionIsFoundUnderItsParentsSchema(string sql, string expected)
        => Assert.AreEqual(expected, Preserved(string.Format(sql, ""), string.Format(sql, "DEFAULT 5")).Single().GenerateSql());

    private static PreservedStatementOperation[] Preserved(string before, string after)
    {
        var (oldModel, newModel) = (Build(before), Build(after));
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel))
            .Operations.OfType<PreservedStatementOperation>().ToArray();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE SCHEMA s; " + sql)]);
}
