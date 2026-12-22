// G-459 (package P4)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-434 and G-441: an <c>INHERITS</c> child's own generated column makes way before a table above it drops or retypes a column it uses, and only then; one the
/// parent has too is changed in place with <c>SET EXPRESSION</c>, or left to the parent's alter.
/// </summary>
[TestClass]
public sealed class ChildGeneratedColumnMakeWayDeployTests
{
    private const string MakesWay = "makes way for a change to a table it inherits from: PostgreSQL refuses to change a column a generated column uses.";

    [TestMethod]
    [DataRow("CREATE TABLE s.m () INHERITS (s.p); CREATE TABLE s.t ({0}) INHERITS (s.m);", DisplayName = "its grandparent drops the column")]
    [DataRow("CREATE TABLE s.q (x int); CREATE TABLE s.t ({0}) INHERITS (s.q, s.p);", DisplayName = "one of its two parents drops the column")]
    [DataRow("CREATE TABLE s.t ({0}) INHERITS (x.base, s.p);", DisplayName = "it also inherits from a table outside the project")]
    public void TheChildsGeneratedColumnIsMadeOrdinaryBeforeTheColumnItUsesIsDropped(string child)
    {
        var lines = Script(
            "CREATE TABLE s.p (id int, n int); " + string.Format(child, "g int GENERATED ALWAYS AS (n * 2) STORED"),
            "CREATE TABLE s.p (id int); " + string.Format(child, "g int"));

        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;", "ALTER TABLE \"s\".\"p\" DROP COLUMN \"n\";" }, lines);
        Assert.AreEqual($"s.t.g {MakesWay}", Preserved(
            "CREATE TABLE s.p (id int, n int); " + string.Format(child, "g int GENERATED ALWAYS AS (n * 2) STORED"),
            "CREATE TABLE s.p (id int); " + string.Format(child, "g int")).Single().Reason);
    }

    [TestMethod]
    public void AChildMakesWayForAGrandparentAboveATableThatKeepsItsColumns()
    {
        // m keeps n as its own, so only p changes: it drops n from itself alone.
        var lines = Script(
            "CREATE TABLE s.p (id int, n int); CREATE TABLE s.m () INHERITS (s.p); CREATE TABLE s.t (g int GENERATED ALWAYS AS (n * 2) STORED) INHERITS (s.m);",
            "CREATE TABLE s.p (id int); CREATE TABLE s.m (n int) INHERITS (s.p); CREATE TABLE s.t (g int) INHERITS (s.m);");

        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;", "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"n\";" }, lines);
    }

    [TestMethod]
    public void AnOrdinaryColumnTheChildDropsIsDroppedByItsOwnAlter()
    {
        var lines = Script(
            "CREATE TABLE s.p (id int, n int); CREATE TABLE s.t (g int GENERATED ALWAYS AS (n * 2) STORED, w int) INHERITS (s.p);",
            "CREATE TABLE s.p (id int); CREATE TABLE s.t (g int) INHERITS (s.p);");

        CollectionAssert.AreEqual(
            new[] { "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;", "ALTER TABLE \"s\".\"p\" DROP COLUMN \"n\";", "ALTER TABLE \"s\".\"t\" DROP COLUMN \"w\";" },
            lines);
    }

    [TestMethod]
    public void TwoChildrenMakeWayInTheOrderOfTheirNames()
    {
        var lines = Script(
            "CREATE TABLE s.p (id int, n int); CREATE TABLE s.b (g int GENERATED ALWAYS AS (n * 3) STORED) INHERITS (s.p); CREATE TABLE s.a (g int GENERATED ALWAYS AS (n * 2) STORED) INHERITS (s.p);",
            "CREATE TABLE s.p (id int); CREATE TABLE s.b (g int) INHERITS (s.p); CREATE TABLE s.a (g int) INHERITS (s.p);");

        CollectionAssert.AreEqual(
            new[] { "ALTER TABLE \"s\".\"a\" ALTER COLUMN \"g\" DROP EXPRESSION;", "ALTER TABLE \"s\".\"b\" ALTER COLUMN \"g\" DROP EXPRESSION;", "ALTER TABLE \"s\".\"p\" DROP COLUMN \"n\";" },
            lines);
    }

    [TestMethod]
    [DataRow("", DisplayName = "the parent is not changed")]
    [DataRow(" COMMENT ON TABLE s.p IS 'x';", DisplayName = "the parent's change leaves its columns")]
    public void AChildDroppingItsGeneratedColumnWhileItsParentKeepsItsColumnsDropsItInItsOwnAlter(string parentChange)
    {
        const string Before = "CREATE TABLE s.p (id int, n int); CREATE TABLE s.t (z int, g int GENERATED ALWAYS AS (n * 2) STORED) INHERITS (s.p);";

        Assert.IsEmpty(Preserved(Before, "CREATE TABLE s.p (id int, n int);" + parentChange + " CREATE TABLE s.t (z int) INHERITS (s.p);"));
        Assert.AreEqual("ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";", Script(Before, "CREATE TABLE s.p (id int, n int);" + parentChange + " CREATE TABLE s.t (z int) INHERITS (s.p);").Last());
    }

    [TestMethod]
    public void AGeneratedColumnThatStaysIsLeftAlone()
    {
        var lines = Script(
            "CREATE TABLE s.p (id int, n int); CREATE TABLE s.t (g int GENERATED ALWAYS AS (n * 2) STORED, h int GENERATED ALWAYS AS (id * 3) STORED) INHERITS (s.p);",
            "CREATE TABLE s.p (id int); CREATE TABLE s.t (h int GENERATED ALWAYS AS (id * 3) STORED) INHERITS (s.p);");

        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";", "ALTER TABLE \"s\".\"p\" DROP COLUMN \"n\";" }, lines);
    }

    [TestMethod]
    [DataRow("id int", DisplayName = "the parent drops a column it used")]
    [DataRow("id int, a bigint", DisplayName = "the parent retypes a column it used")]
    public void AGeneratedColumnTheParentHasTooIsChangedInPlaceFirstWithWhatIsBelowIt(string parentColumns)
    {
        const string Rest = "CREATE TABLE s.q (q int); CREATE TABLE s.g (y int) INHERITS (s.k);";
        var before = $"CREATE TABLE s.p (id int, a int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (x int GENERATED ALWAYS AS (a * 5) STORED, z int) INHERITS (s.p, s.q); {Rest}";
        var after = $"CREATE TABLE s.p ({parentColumns}, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (s.p, s.q); {Rest}";

        var preserved = Preserved(before, after);

        CollectionAssert.AreEqual(new[] { "s.k", "s.k" }, preserved.Select(static operation => operation.NodeId).ToArray());
        StringAssert.Contains(preserved[0].GenerateSql(), "EXECUTE 'ALTER TABLE ONLY \"s\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';");
        StringAssert.Contains(preserved[1].GenerateSql(), "EXECUTE 'ALTER TABLE ONLY \"s\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';");
        Assert.AreEqual($"s.k.x {MakesWay}", preserved[0].Reason);
        Assert.IsNull(preserved[1].Reason, "the reason is given once, with the first statement");
        Assert.AreEqual(2, Script(before, after).Count(static line => line.Contains("SET EXPRESSION", StringComparison.Ordinal)), "the child's alter does not change it again");
    }

    [TestMethod]
    [DataRow("id * 7", "", DisplayName = "both expressions change")]
    [DataRow("id * 3", "", DisplayName = "the child's becomes the parent's new one")]
    [DataRow("id * 3", " CREATE TABLE s.q (q int);", DisplayName = "the child's becomes the parent's new one, with a second parent")]
    public void AGeneratedColumnTheParentDropsAndAddsAgainIsLeftToTheParentsAlter(string child, string other)
    {
        var inherits = other.Length == 0 ? "s.p" : "s.p, s.q";
        var lines = Script(
            $"CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED);{other} CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS ({inherits});",
            $"CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED);{other} CREATE TABLE s.k (x int GENERATED ALWAYS AS ({child}) STORED, z int) INHERITS ({inherits});");

        CollectionAssert.AreEqual(
            new[]
            {
                "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"x\";",
                "ALTER TABLE \"s\".\"k\" DROP COLUMN \"x\";",
                $"ALTER TABLE \"s\".\"k\" ADD COLUMN \"x\" int GENERATED ALWAYS AS ({child}) STORED;",
                "ALTER TABLE \"s\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
            },
            lines);
    }

    [TestMethod]
    public void AGeneratedColumnThatComesToUseAColumnTheChildAddsIsChangedWithTheAddBeforeTheParentsChange()
    {
        // G-464: the add and the change come before the parent's DROP COLUMN, which PostgreSQL refuses while the old expression uses the column.
        var lines = Script(
            "CREATE TABLE s.p (id int, b int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (s.p);",
            "CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (m int DEFAULT 4, x int GENERATED ALWAYS AS (id * m) STORED, z int) INHERITS (s.p);");

        CollectionAssert.AreEqual(
            new[]
            {
                "ALTER TABLE \"s\".\"k\" ADD COLUMN \"m\" int DEFAULT 4;",
                "    EXECUTE 'ALTER TABLE ONLY \"s\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * m)';",
                "ALTER TABLE \"s\".\"p\" DROP COLUMN \"b\";",
            },
            lines);
    }

    private static PreservedStatementOperation[] Preserved(string before, string after) => Operations(before, after).OfType<PreservedStatementOperation>().ToArray();

    /// <summary>The script's lines, without the schema's creation and the note of an alter with nothing to do.</summary>
    private static string[] Script(string before, string after)
        => Operations(before, after)
            .Where(static operation => operation is not SchemaCreateOperation)
            .SelectMany(static operation => operation.GenerateSql().ReplaceLineEndings("\n").Split('\n'))
            .Where(static line => !line.StartsWith("-- No column-level changes", StringComparison.Ordinal))
            .Where(static line => line.Contains("SET EXPRESSION", StringComparison.Ordinal) || !line.StartsWith(' ') && line.StartsWith("ALTER", StringComparison.Ordinal))
            .ToArray();

    private static IReadOnlyList<SqlOperation> Operations(string before, string after)
    {
        var (oldModel, newModel) = (Build(before), Build(after));
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE SCHEMA s; " + sql)]);
}
