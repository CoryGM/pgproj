namespace PgProj.Parser.Tests;

/// <summary>
/// G-359: a <c>-- @renamed-from:</c> annotation was read only when its <c>CREATE TABLE</c> began the file. The column's <c>location</c> counts from the file's start
/// and was used against the statement's own text, so with anything before the table (another statement, or only a comment line) the lines read were the wrong
/// ones and the rename became a dropped and an added column.
/// </summary>
[TestClass]
public sealed class RenameAnnotationAfterOtherStatementsTests
{
    private const string Table = "CREATE TABLE public.a (\n    id int,\n    -- @renamed-from: x\n    x2 int\n);\n";

    [TestMethod]
    [DataRow("", DisplayName = "the table first")]
    [DataRow("CREATE TABLE public.b (id int);\n\n", DisplayName = "after a statement and a blank line")]
    [DataRow("CREATE TABLE public.b (id int);\n", DisplayName = "after a statement")]
    [DataRow("CREATE TABLE public.b (id int); ", DisplayName = "after a statement on the same line")]
    [DataRow("-- a comment\n", DisplayName = "after a comment")]
    [DataRow("/* a block\n   comment */\n", DisplayName = "after a block comment")]
    [DataRow("SET search_path = public;\n", DisplayName = "after a SET")]
    [DataRow("CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$;\n", DisplayName = "after a function")]
    [DataRow("-- Größe, 日本, ☕\n", DisplayName = "after a comment with characters of several bytes")]
    [DataRow("COMMENT ON SCHEMA public IS 'café ☕';\n", DisplayName = "after a statement with characters of several bytes")]
    public void TheAnnotationIsReadWhereverTheTableIsInTheFile(string before)
    {
        var tree = new PgQueryParser().Parse(before + Table);

        Assert.AreEqual("x", tree.Columns.Single(static column => column.Name == "x2").RenamedFrom);
        // The other column is not renamed: with the old offsets, 32 characters before the table put id's position on x2's line, so id took x2's annotation.
        Assert.IsNull(tree.Columns.Single(static column => column.TableName == "a" && column.Name == "id").RenamedFrom);
    }

    [TestMethod]
    public void TheAnnotationIsReadInAFileWithCrLfLineEndings()
    {
        var tree = new PgQueryParser().Parse(("CREATE TABLE public.b (id int);\n\n" + Table).ReplaceLineEndings("\r\n"));

        Assert.AreEqual("x", tree.Columns.Single(static column => column.Name == "x2").RenamedFrom);
        Assert.IsNull(tree.Columns.Single(static column => column.TableName == "a" && column.Name == "id").RenamedFrom);
    }

    [TestMethod]
    public void EachTableOfAFileReadsItsOwnAnnotations()
    {
        var tree = new PgQueryParser().Parse(
            "CREATE TABLE public.a (\n    id int,\n    -- @renamed-from: x\n    x2 int\n);\n\n"
            + "CREATE TABLE public.b (\n    id int,\n    -- @renamed-from: y\n    y2 int,\n    z int\n);\n");

        Assert.AreEqual("x", tree.Columns.Single(static column => column.TableName == "a" && column.Name == "x2").RenamedFrom);
        Assert.AreEqual("y", tree.Columns.Single(static column => column.TableName == "b" && column.Name == "y2").RenamedFrom);
        Assert.IsNull(tree.Columns.Single(static column => column.TableName == "b" && column.Name == "z").RenamedFrom);
        Assert.IsNull(tree.Columns.Single(static column => column.TableName == "b" && column.Name == "id").RenamedFrom);
    }

    [TestMethod]
    public void AnAnnotationAboveTheCreateTableLineIsNotItsFirstColumns()
    {
        // The comment is outside the statement: a column written on the CREATE TABLE line has no line of its own to be annotated on.
        var tree = new PgQueryParser().Parse("CREATE TABLE public.b (id int);\n-- @renamed-from: x\nCREATE TABLE public.a (x2 int,\n    y int);\n");

        Assert.IsNull(tree.Columns.Single(static column => column.Name == "x2").RenamedFrom);
    }

    [TestMethod]
    public void ANearMissAfterAnotherStatementIsAWarningAtItsComment()
    {
        var tree = new PgQueryParser().Parse("CREATE TABLE public.b (id int);\n\nCREATE TABLE public.t (\n    id int,\n    -- @renamed-from email\n    email_address text\n);");

        Assert.IsNull(tree.Columns.Single(static column => column.Name == "email_address").RenamedFrom);
        var warning = tree.Diagnostics.Single(static diagnostic => diagnostic.Message.Contains("not read as a column rename", StringComparison.Ordinal));
        Assert.AreEqual(5, warning.LineNumber);
        Assert.AreEqual(5, warning.Column);
    }
}
