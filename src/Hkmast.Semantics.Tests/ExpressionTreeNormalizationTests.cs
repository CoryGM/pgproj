// G-460 (package P2)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: the expression trees <see cref="ExpressionNormalizationPass"/> leaves on the model (a column's default, a CHECK, an index predicate, a routine's body) and the
/// text each renders to, the form <c>diff</c> falls back on when it has no canonical form of an expression. Found by mutation testing.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ExpressionTreeNormalizationTests
{
    [TestMethod]
    public void ADefaultsTreeIsKeptWithItsCallAndArguments()
    {
        var column = Column("c int default ABS(1)");

        Assert.IsNotNull(column.DefaultExpressionNode);
        Assert.AreEqual("FunctionCall", column.DefaultExpressionNode.Kind);
        Assert.AreEqual("abs(1)", ExpressionNormalizationPass.RenderExpression(column.DefaultExpressionNode));
    }

    [TestMethod]
    public void AnArgumentThatIsAnExpressionIsFlattenedIntoTheCallAndANestedCallIsNot()
    {
        var column = Column("c int default mod(a + 1, abs(2))");

        var call = column.DefaultExpressionNode!;
        CollectionAssert.AreEqual(new[] { "Identifier", "Literal", "FunctionCall" }, call.Children.Select(static child => child.Kind).ToArray());
        Assert.AreEqual("mod(a, 1, abs(2))", ExpressionNormalizationPass.RenderExpression(call), string.Join("/", call.Children.Select(c => c.Kind + ":" + c.Text)));
    }

    /// <summary>A default <c>NULL</c> has no comparison form of its own (PostgreSQL stores none), so the rendered tree stands in for it on the model.</summary>
    [TestMethod]
    public void ADefaultWithNoComparisonFormKeepsItsRenderedTree()
    {
        Assert.AreEqual("NULL", Column("c text default null").NormalizedDefaultExpression);
    }

    [TestMethod]
    public void ARoutinesBodyIsItsComparisonForm()
    {
        var model = Build("create function public.f() returns int language sql as $$ select  1 $$; create procedure public.p() language sql as $$ select  2 $$;");

        CollectionAssert.AreEqual(new[] { "select 1" }, model.Functions.Values.Single().NormalizedExpressions.ToArray());
        CollectionAssert.AreEqual(new[] { "select 2" }, model.Procedures.Values.Single().NormalizedExpressions.ToArray());
    }

    [TestMethod]
    public void AnIndexPredicateAndACheckRenderTheirTrees()
    {
        var model = Build("create table public.t (a int, b text, CONSTRAINT k CHECK (a > .5 AND b <> 'x''y')); create index i on public.t (a) where a > 0 and b is not null;");

        CollectionAssert.AreEqual(new[] { "a, 0.5, b, x'y" }, model.Constraints.Values.Single(static constraint => constraint.Name == "k").NormalizedExpressions.ToArray());
        CollectionAssert.AreEqual(new[] { "a, 0, b" }, model.Indexes.Values.Single().NormalizedExpressions.ToArray());
    }

    /// <summary>An empty string literal is written as two quotes, which are taken off like any literal's, leaving nothing to list.</summary>
    [TestMethod]
    public void AnEmptyStringLiteralLosesItsQuotes()
    {
        var model = Build("create table public.t (b text, CONSTRAINT k CHECK (b <> ''));");

        Assert.AreEqual("[b]", string.Join("|", model.Constraints.Values.Single(static constraint => constraint.Name == "k").NormalizedExpressions.Select(static e => "[" + e + "]")));
    }

    [TestMethod]
    public void ThePassesRefuseNoModel()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new ExpressionNormalizationPass().Execute(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new SemanticDiffNormalizationPass().Execute(null!));
    }

    private static ColumnDefinition Column(string column)
        => Build($"create table public.t (a int, {column});").Tables["public.t"].Columns.Single(static candidate => candidate.Name == "c");

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
