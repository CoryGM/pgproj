using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: what a view's comparison reports when PostgreSQL has not rendered both bodies: a materialized view's access method, the output columns' names and
/// types, and the body's expression tree and its normalized form, each on its own. Literal and expression text in the tree is compared exactly.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ViewComparisonDetailDiffTests
{
    private const string View = "CREATE VIEW public.v AS SELECT 1 AS a;";

    [TestMethod]
    public void AMaterializedViewsAccessMethodThatDiffersIsReported()
    {
        var change = new DiffEngine().Diff(
            Build("CREATE MATERIALIZED VIEW public.mv USING heap AS SELECT 1 AS a;"),
            Build("CREATE MATERIALIZED VIEW public.mv USING other_am AS SELECT 1 AS a;")).Modified.Single();

        var detail = change.Details.Single();
        Assert.AreEqual(nameof(ViewDefinition.AccessMethod), detail.PropertyName);
        Assert.AreEqual("heap", detail.OldValue);
        Assert.AreEqual("other_am", detail.NewValue);
    }

    [TestMethod]
    public void OutputColumnNamesAndTypesThatDifferAreReportedEach()
    {
        var oldModel = WithView(Build(View), static view => view with { OutputColumnNames = ["a"], OutputColumnTypes = ["integer"] });
        var newModel = WithView(Build(View), static view => view with { OutputColumnNames = ["b"], OutputColumnTypes = ["bigint"] });

        var details = new DiffEngine().Diff(oldModel, newModel).Modified.Single().Details;

        var names = details.Single(static detail => detail.PropertyName == nameof(ViewDefinition.OutputColumnNames));
        Assert.AreEqual("a", names.OldValue);
        Assert.AreEqual("b", names.NewValue);
        var types = details.Single(static detail => detail.PropertyName == nameof(ViewDefinition.OutputColumnTypes));
        Assert.AreEqual("integer", types.OldValue);
        Assert.AreEqual("bigint", types.NewValue);
    }

    [TestMethod]
    public void NormalizedExpressionsThatDifferAreAChangeWhenTheTreesMatch()
    {
        var oldModel = WithView(Build(View), static view => view with { NormalizedExpressions = ["select 1 as a"] });
        var newModel = WithView(Build(View), static view => view with { NormalizedExpressions = ["select 2 as a"] });

        var detail = new DiffEngine().Diff(oldModel, newModel).Modified.Single().Details.Single();

        Assert.AreEqual(nameof(ViewDefinition.SelectExpressionNode), detail.PropertyName);
        Assert.AreEqual("select 1 as a", detail.OldValue);
        Assert.AreEqual("select 2 as a", detail.NewValue);
    }

    [TestMethod]
    [DataRow("Literal", "'a'", "'A'")]
    [DataRow("SimpleExpression", "a || 'x'", "a || 'X'")]
    public void TextInTheTreeIsComparedExactlyForLiteralsAndExpressions(string kind, string oldText, string newText)
    {
        var oldModel = WithView(Build(View), view => view with { SelectExpressionNode = new ExpressionNode(kind, oldText, []), NormalizedExpressions = ["same"] });
        var newModel = WithView(Build(View), view => view with { SelectExpressionNode = new ExpressionNode(kind, newText, []), NormalizedExpressions = ["same"] });

        var detail = new DiffEngine().Diff(oldModel, newModel).Modified.Single().Details.Single();

        Assert.AreEqual(nameof(ViewDefinition.SelectExpressionNode), detail.PropertyName);
    }

    [TestMethod]
    public void AnIdentifierInTheTreeIsComparedWithoutCase()
    {
        var oldModel = WithView(Build(View), static view => view with { SelectExpressionNode = ExpressionNode.Identifier("A"), NormalizedExpressions = ["same"] });
        var newModel = WithView(Build(View), static view => view with { SelectExpressionNode = ExpressionNode.Identifier("a"), NormalizedExpressions = ["same"] });

        Assert.IsEmpty(new DiffEngine().Diff(oldModel, newModel).Modified);
    }

    private static DatabaseModel WithView(DatabaseModel model, Func<ViewDefinition, ViewDefinition> change)
    {
        model.Views = model.Views.ToDictionary(static pair => pair.Key, pair => change(pair.Value), SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
