namespace PgProj.Core.Tests;

/// <summary>
/// G-379: an included file is checked by <c>build</c> on its own, and psql ends a file's last statement at the end of the file, so an included file whose
/// last statement has no <c>;</c> must not run into what follows the <c>:r</c> line: the expanded script gets the <c>;</c> after that statement.
/// </summary>
[TestClass]
public sealed class ScriptIncludeStatementEndTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "pgproj-g379");

    private static string At(params string[] parts) => Path.Combine([Root, .. parts]);

    [TestMethod]
    public void AnIncludedFileWithoutAFinalSemicolonEndsItsStatementAtItsEnd()
    {
        // Arrange
        var source = new InMemoryFileSource(caseSensitive: true)
            .Set(At("post.sql"), ":r one.sql\nSELECT 3;\n")
            .Set(At("one.sql"), "SELECT 1;\nUPDATE t SET x = 1\n");

        // Act
        var expanded = ScriptIncludeExpander.Expand(At("post.sql"), source);

        // Assert
        Assert.AreEqual("-- :r one.sql\nSELECT 1;\nUPDATE t SET x = 1;\nSELECT 3;\n", expanded.Text);
        Assert.AreEqual(expanded.Text, expanded.Root!.Render(static _ => true));
    }

    [TestMethod]
    public void AnIncludedFileEndingInACommentGetsTheSemicolonBeforeTheComment()
    {
        // Arrange
        var source = new InMemoryFileSource(caseSensitive: true)
            .Set(At("post.sql"), ":r one.sql\nSELECT 3;\n")
            .Set(At("one.sql"), "UPDATE t SET x = 1 -- the last one\n");

        // Act
        var expanded = ScriptIncludeExpander.Expand(At("post.sql"), source);

        // Assert
        Assert.AreEqual("-- :r one.sql\nUPDATE t SET x = 1; -- the last one\nSELECT 3;\n", expanded.Text);
    }

    [TestMethod]
    public void AnIncludedFileEndingInASemicolonAndACommentIsUnchanged()
    {
        // Arrange
        var source = new InMemoryFileSource(caseSensitive: true)
            .Set(At("post.sql"), ":r one.sql\nSELECT 3;\n")
            .Set(At("one.sql"), "UPDATE t SET x = 1; -- done\n");

        // Act
        var expanded = ScriptIncludeExpander.Expand(At("post.sql"), source);

        // Assert
        Assert.AreEqual("-- :r one.sql\nUPDATE t SET x = 1; -- done\nSELECT 3;\n", expanded.Text);
    }

    [TestMethod]
    public void EachFilesOwnTextIsStillAsWritten()
    {
        // Arrange
        var source = new InMemoryFileSource(caseSensitive: true)
            .Set(At("post.sql"), ":r one.sql\nSELECT 3;\n")
            .Set(At("one.sql"), "UPDATE t SET x = 1\n");

        // Act
        var expanded = ScriptIncludeExpander.Expand(At("post.sql"), source);

        // Assert: build checks each file as written, so a position is a position in its file.
        Assert.AreEqual("UPDATE t SET x = 1\n", expanded.Files.Single(static file => file.FilePath.EndsWith("one.sql", StringComparison.Ordinal)).Text);
    }
}
