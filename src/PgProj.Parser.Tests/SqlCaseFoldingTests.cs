using PgProj.Parser;

namespace PgProj.Parser.Tests;

/// <summary>
/// G-363: the comparison form of SQL text lower-cases keywords and unquoted names, as PostgreSQL folds them, and keeps string literals, dollar-quoted bodies, and
/// quoted names exactly, case and inner white space included.
/// </summary>
[TestClass]
public sealed class SqlCaseFoldingTests
{
    [TestMethod]
    [DataRow("CREATE RULE R AS ON INSERT TO Public.T DO INSTEAD NOTHING", "create rule r as on insert to public.t do instead nothing")]
    [DataRow("WHERE  Status =\n'Active'", "where status = 'Active'")]
    [DataRow("WHERE \"Flag\" AND x = 'a  B'", "where \"Flag\" and x = 'a  B'")]
    [DataRow("SELECT E'It''S', B'01', U&\"D\\0061ta\"", "select e'It''S', b'01', u&\"D\\0061ta\"")]
    [DataRow("SELECT $Tag$ Keep CASE $Tag$, $1", "select $Tag$ Keep CASE $Tag$, $1")]
    public void KeywordsAndUnquotedNamesFoldAndQuotedTextIsKept(string text, string expected)
    {
        Assert.AreEqual(expected, SqlCaseFolding.Fold(text));
    }

    [TestMethod]
    public void TwoSpellingsThatPostgreSqlReadsAlikeFoldAlike()
    {
        Assert.AreEqual(SqlCaseFolding.Fold("select A, \"B\" from T where c = 'x'"), SqlCaseFolding.Fold("SELECT a,  \"B\"\nFROM t WHERE C = 'x'"));
    }

    [TestMethod]
    [DataRow("where c = 'x'", "where c = 'X'")]
    [DataRow("where \"C\" = 1", "where c = 1")]
    [DataRow("where c = 'a b'", "where c = 'a  b'")]
    public void TextThatPostgreSqlReadsDifferentlyFoldsDifferently(string first, string second)
    {
        Assert.AreNotEqual(SqlCaseFolding.Fold(first), SqlCaseFolding.Fold(second));
    }

    [TestMethod]
    public void TextTheLexerCannotReadGivesNull()
    {
        Assert.IsNull(SqlCaseFolding.Fold("where c = 'unterminated"));
    }
}
