namespace PgProj.Parser.Tests;

/// <summary>
/// G-377: an unquoted column name is folded to lower case, so <c>ID</c> is <c>id</c> and <c>"ID"</c> is another column. A column's DEFAULT and generated
/// expression were found in the statement by name, without regard to case, so <c>"ID"</c> took the text of <c>ID</c> written before it. Each column's
/// text is now read at its own place in the statement.
/// </summary>
[TestClass]
public sealed class CaseDistinctColumnTextTests
{
    [TestMethod]
    public void EachColumnOfACreateTableKeepsItsOwnDefault()
    {
        var columns = TableColumns("CREATE TABLE t (ID int DEFAULT 1, \"ID\" int DEFAULT 2);");

        Assert.AreEqual("1", columns["id"].RawDefaultExpression);
        Assert.AreEqual("2", columns["ID"].RawDefaultExpression);
    }

    [TestMethod]
    public void AQuotedUpperCaseColumnWrittenFirstKeepsItsOwnDefault()
    {
        var columns = TableColumns("CREATE TABLE t (\"N\" text DEFAULT 'b', n text DEFAULT 'a');");

        Assert.AreEqual("'b'", columns["N"].RawDefaultExpression);
        Assert.AreEqual("'a'", columns["n"].RawDefaultExpression);
    }

    [TestMethod]
    public void AnUnquotedUpperCaseWordIsTheLowerCaseColumn()
    {
        var columns = TableColumns("CREATE TABLE t (n text DEFAULT 'a', \"N\" text DEFAULT 'b', N2 text DEFAULT 'c');");

        Assert.AreEqual("'a'", columns["n"].RawDefaultExpression);
        Assert.AreEqual("'b'", columns["N"].RawDefaultExpression);
        Assert.AreEqual("'c'", columns["n2"].RawDefaultExpression);
    }

    [TestMethod]
    public void EachColumnOfACreateTableKeepsItsOwnGeneratedExpression()
    {
        var columns = TableColumns("CREATE TABLE t (a int, G int GENERATED ALWAYS AS (a * 2) STORED, \"G\" int GENERATED ALWAYS AS (a * 3) STORED);");

        Assert.AreEqual("a * 2", columns["g"].GeneratedExpression);
        Assert.AreEqual("a * 3", columns["G"].GeneratedExpression);
    }

    [TestMethod]
    public void EachColumnAddedByAlterTableKeepsItsOwnDefault()
    {
        var added = AddedColumns("ALTER TABLE t ADD COLUMN c int DEFAULT 1, ADD COLUMN \"C\" int DEFAULT 2;");

        Assert.AreEqual("1", added["c"].RawDefaultExpression);
        Assert.AreEqual("2", added["C"].RawDefaultExpression);
    }

    [TestMethod]
    public void EachColumnAddedByAlterTableKeepsItsOwnGeneratedExpression()
    {
        var added = AddedColumns("ALTER TABLE t ADD COLUMN G int GENERATED ALWAYS AS (a * 2) STORED, ADD COLUMN \"G\" int GENERATED ALWAYS AS (a * 3) STORED;");

        Assert.AreEqual("a * 2", added["g"].GeneratedExpression);
        Assert.AreEqual("a * 3", added["G"].GeneratedExpression);
    }

    [TestMethod]
    public void TheReaderAloneComparesAnUnquotedWordFolded()
    {
        // Without a place in the statement (a caller that has only the text), the name is compared as PostgreSQL compares it.
        const string sql = "CREATE TABLE t (ID int DEFAULT 1, \"ID\" int DEFAULT 2)";

        Assert.AreEqual("1", ColumnDefaultTextReader.TryRead(sql, "id"));
        Assert.AreEqual("2", ColumnDefaultTextReader.TryRead(sql, "ID"));
        Assert.AreEqual("2", ColumnDefaultTextReader.TryRead("ALTER TABLE t ADD COLUMN c int DEFAULT 1, ADD COLUMN \"C\" int DEFAULT 2", "C"));
    }

    private static Dictionary<string, ColumnNode> TableColumns(string sql)
        => new PgQueryParser().Parse(sql).Nodes.OfType<TableNode>().Single().Columns.ToDictionary(static column => column.Name!, StringComparer.Ordinal);

    private static Dictionary<string, ColumnNode> AddedColumns(string sql)
        => new PgQueryParser().Parse(sql).Nodes.OfType<AlterTableAddColumnNode>().ToDictionary(static add => add.Column.Name!, static add => add.Column, StringComparer.Ordinal);
}
