using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-480: the fallback comparison form of an expression keeps a string constant's value as it is. It undoubled quotes that were not doubled, so a value with
/// two quotes in a row (written <c>'a''''b'</c>) read as one with one (<c>'a''b'</c>).
/// </summary>
[TestClass]
public sealed class LiteralNormalizationTests
{
    private static IReadOnlyList<string> CheckForm(string literal)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE TABLE public.t (c text CONSTRAINT k CHECK (c <> {literal}));")]).Constraints["public.t.k"].NormalizedExpressions;

    [TestMethod]
    public void AValueWithTwoQuotesInARowIsNotOneWithOne()
    {
        Assert.AreEqual("c, a''b", CheckForm("'a''''b'").Single());
        Assert.AreEqual("c, a'b", CheckForm("'a''b'").Single());
    }

    [TestMethod]
    public void AColumnDefaultsConstantKeepsItsQuotes()
        => Assert.AreEqual("x''y", new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE TABLE public.t (c text DEFAULT 'x''''y');")]).Tables["public.t"].Columns.Single().DefaultExpressionNode?.Text);
}
