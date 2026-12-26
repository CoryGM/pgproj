namespace Hkmast.Semantics.Tests;

/// <summary>G-480: the comparison form of an expression or a body collapses white space only outside quoted text, which PostgreSQL keeps as written.</summary>
[TestClass]
public sealed class CollapseWhiteSpaceTests
{
    [TestMethod]
    [DataRow("  a   +\n\tb  ", "a + b")]
    [DataRow("x = 'A  B'", "x = 'A  B'")]
    [DataRow("x =   'it''s  so'  ", "x = 'it''s  so'")]
    [DataRow("x = E'a\\'  b'   AND y", "x = E'a\\'  b' AND y")]
    [DataRow("x = '\\'   AND y", "x = '\\' AND y")]
    [DataRow("\"Big  Name\"   = 1", "\"Big  Name\" = 1")]
    [DataRow("f($$ a   b $$,   $q$ c  'd $q$)", "f($$ a   b $$, $q$ c  'd $q$)")]
    [DataRow("$1   +   $2", "$1 + $2")]
    [DataRow("'unterminated   text", "'unterminated   text")]
    public void WhiteSpaceIsCollapsedOutsideQuotedText(string text, string expected)
        => Assert.AreEqual(expected, ExpressionNormalizationPass.CollapseWhiteSpace(text));

    [TestMethod]
    public void TwoLiteralsThatDifferInWhiteSpaceStayDifferent()
        => Assert.AreNotEqual(ExpressionNormalizationPass.CollapseWhiteSpace("x = 'A  B'"), ExpressionNormalizationPass.CollapseWhiteSpace("x = 'A B'"));
}
