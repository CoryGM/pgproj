// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="ExpressionMappingPass"/> attaches (G-460): a view's query and a routine's body as one leaf of their text, an index's predicate as the
/// tree its parse tree gives, and nothing for a body or predicate that is blank.
/// </summary>
[TestClass]
public sealed class ExpressionMappingPassTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (id int, b int);
        CREATE VIEW app.v AS SELECT id FROM app.t;
        CREATE INDEX ti ON app.t (id) WHERE b > 0;
        CREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE PROCEDURE app.p() LANGUAGE sql AS $$ SELECT 1 $$;
        """;

    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.ThrowsExactly<ArgumentNullException>(() => new ExpressionMappingPass().Execute(null!));

    [TestMethod]
    public void AViewsQueryIsOneLeafOfItsText()
    {
        var view = Build(Schema).Views["app.v"];

        Assert.IsNotNull(view.SelectExpressionNode);
        Assert.AreEqual("SimpleExpression", view.SelectExpressionNode.Kind);
        Assert.AreEqual(((ViewNode)view.DeclarationNode!).RawBodyExpression!.Trim(), view.SelectExpressionNode.Text, ignoreCase: true, "A later pass folds its case.");
        Assert.IsEmpty(view.SelectExpressionNode.Children);
    }

    [TestMethod]
    public void TheViewsQueryNodeIsThisPasssOwn()
    {
        var model = Build(Schema);
        var view = model.Views["app.v"];
        model = model with { Views = new Dictionary<string, ViewDefinition>(model.Views) { [view.Key] = view with { SelectExpressionNode = null } } };

        var mapped = new ExpressionMappingPass().Execute(model).Views[view.Key].SelectExpressionNode;

        Assert.IsNotNull(mapped);
        Assert.AreEqual(((ViewNode)view.DeclarationNode!).RawBodyExpression!.Trim(), mapped.Text);
    }

    [TestMethod]
    public void AnIndexPredicateIsItsTree()
    {
        var predicate = Build(Schema).Indexes["app.ti"].PredicateExpressionNode;

        Assert.IsNotNull(predicate);
        Assert.HasCount(2, predicate.Children);
        Assert.AreEqual("Identifier", predicate.Children[0].Kind);
        Assert.AreEqual("Literal", predicate.Children[1].Kind);
        Assert.AreEqual("0", predicate.Children[1].Text);
    }

    [TestMethod]
    public void ABlankBodyOrPredicateHasNoExpression()
    {
        var model = Build(Schema);
        var view = model.Views["app.v"];
        var index = model.Indexes["app.ti"];
        var function = model.Functions.Values.Single();
        var procedure = model.Procedures.Values.Single();
        model = model with
        {
            Views = new Dictionary<string, ViewDefinition>(model.Views) { [view.Key] = view with { DeclarationNode = ((ViewNode)view.DeclarationNode!) with { RawBodyExpression = "  " } } },
            Indexes = new Dictionary<string, IndexDefinition>(model.Indexes) { [index.Key] = index with { DeclarationNode = index.DeclarationNode! with { RawPredicateExpression = "  " } } },
            Functions = new Dictionary<string, FunctionDefinition>(model.Functions) { [function.Key] = function with { DeclarationNode = ((FunctionNode)function.DeclarationNode!) with { RawBodyExpression = "  " } } },
            Procedures = new Dictionary<string, ProcedureDefinition>(model.Procedures) { [procedure.Key] = procedure with { DeclarationNode = ((ProcedureNode)procedure.DeclarationNode!) with { RawBodyExpression = "  " } } },
        };

        var mapped = new ExpressionMappingPass().Execute(model);

        Assert.IsNull(mapped.Views[view.Key].SelectExpressionNode);
        Assert.IsNull(mapped.Indexes[index.Key].PredicateExpressionNode);
        Assert.IsNull(mapped.Functions[function.Key].BodyExpressionNode);
        Assert.IsNull(mapped.Procedures[procedure.Key].BodyExpressionNode);
        Assert.IsEmpty(mapped.Diagnostics.Except(model.Diagnostics));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
