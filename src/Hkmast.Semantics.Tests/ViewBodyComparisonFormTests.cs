// G-460 (package P2)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: the comparison form of a view's body (<see cref="ExpressionNormalizationPass.NormalizeSqlStatement"/>), which <c>diff</c> compares when PostgreSQL has not
/// rendered both bodies. Found by mutation testing: white space and comments are folded and words lower-cased, while string literals, quoted names, and dollar-quoted
/// text are kept exactly, so a change inside them is still a change.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ViewBodyComparisonFormTests
{
    [TestMethod]
    [DataRow("select  1", "select 1")]
    [DataRow("SELECT A  ,  B FROM T", "select a,b from t")]
    [DataRow("select t . a from t", "select t.a from t")]
    [DataRow("select f( a )", "select f(a)")]
    [DataRow("(select 1)", "(select 1)")]
    [DataRow("select (1)as x", "select(1)as x")]
    [DataRow("select a || b", "select a || b")]
    [DataRow("select a||b", "select a||b")]
    [DataRow("select 1::int", "select 1::int")]
    [DataRow("select 1-1", "select 1-1")]
    [DataRow("select count(*) from t", "select count(*) from t")]
    public void WhiteSpaceIsFoldedAndWordsAreLowerCased(string body, string expected)
    {
        Assert.AreEqual(expected, ExpressionNormalizationPass.NormalizeSqlStatement(body), body);
    }

    [TestMethod]
    [DataRow("select 1 -- c\nfrom t", "select 1 from t")]
    [DataRow("select 1\n-- c\nfrom t", "select 1 from t")]
    [DataRow("select 1 -- c", "select 1")]
    [DataRow("select 1 /* c */ from t", "select 1 from t")]
    [DataRow("select 1/* c */from t", "select 1 from t")]
    [DataRow("select 1 /* a /* b */ c */ from t", "select 1 from t")]
    [DataRow("select 1 /* a/b*c */ from t", "select 1 from t")]
    public void CommentsAreNotPartOfTheBody(string body, string expected)
    {
        Assert.AreEqual(expected, ExpressionNormalizationPass.NormalizeSqlStatement(body), body);
    }

    [TestMethod]
    [DataRow("select 'it''S X'", "select 'it''S X'")]
    [DataRow("select \"A  B\"", "select \"A  B\"")]
    [DataRow("select $$A  B$$", "select $$A  B$$")]
    [DataRow("select $$A  B$$ AS X", "select $$A  B$$ as x")]
    [DataRow("select $t$A$tX$t$", "select $t$A$tX$t$")]
    [DataRow("select ($$x$$) AS Y", "select($$x$$) as y")]
    public void LiteralsQuotedNamesAndDollarQuotedTextAreKeptExactly(string body, string expected)
    {
        Assert.AreEqual(expected, ExpressionNormalizationPass.NormalizeSqlStatement(body), body);
    }

    /// <summary>Text that ends early (an unterminated literal, comment, or dollar quote, or an operator at the end) is kept as far as it goes, without throwing.</summary>
    [TestMethod]
    [DataRow("a -", "a-")]
    [DataRow("a /", "a/")]
    [DataRow("a 'b", "a 'b")]
    [DataRow("a /* b /", "a")]
    [DataRow("a /* b *", "a")]
    [DataRow("x $abc", "x $abc")]
    [DataRow("x $$abc", "x $$abc")]
    public void TextThatEndsEarlyIsKeptAsFarAsItGoes(string body, string expected)
    {
        Assert.AreEqual(expected, ExpressionNormalizationPass.NormalizeSqlStatement(body), body);
    }

    [TestMethod]
    public void BlankTextIsRefused()
    {
        Assert.ThrowsExactly<ArgumentException>(() => ExpressionNormalizationPass.NormalizeSqlStatement("  "));
        Assert.ThrowsExactly<ArgumentException>(() => ExpressionNormalizationPass.NormalizeExpression(" \n "));
    }

    [TestMethod]
    public void AViewsComparisonFormIsItsNormalizedBody()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("create table public.t (a int); create view public.v as SELECT  A  FROM public.t;")]);

        var view = model.Views["public.v"];
        CollectionAssert.AreEqual(new[] { "select a from public.t" }, view.NormalizedExpressions.ToArray());
        Assert.AreEqual("select a from public.t", view.SelectExpressionNode?.Text);
    }
}
