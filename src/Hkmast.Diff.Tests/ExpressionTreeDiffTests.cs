using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: two expression trees are the same only when they match node for node: the same kind, the same text, and the same children in order, compared all the way
/// down. A tree missing on one side differs, and a node without a kind or a text differs and is reported as an error diagnostic. The trees are set on a view whose SQL is
/// the same on both sides, so only the tree can make the difference.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ExpressionTreeDiffTests
{
    private static readonly ExpressionNode Tree = ExpressionNode.Operator("+", [ExpressionNode.Identifier("a"), ExpressionNode.FunctionCall("f", [ExpressionNode.Literal("1")])]);

    [TestMethod]
    public void TheSameTreeBuiltTwiceIsNoChange()
    {
        var copy = ExpressionNode.Operator("+", [ExpressionNode.Identifier("A"), ExpressionNode.FunctionCall("F", [ExpressionNode.Literal("1")])]);

        Assert.IsFalse(IsChanged(Tree, copy));
        Assert.IsFalse(IsChanged(copy, Tree));
        Assert.IsFalse(IsChanged(null, null));
    }

    [TestMethod]
    public void ATreeOnOneSideOnlyIsAChange()
    {
        Assert.IsTrue(IsChanged(Tree, null));
        Assert.IsTrue(IsChanged(null, Tree));
    }

    [TestMethod]
    public void AnotherKindTextOrNumberOfChildrenIsAChange()
    {
        Assert.IsTrue(IsChanged(Tree, Tree with { Kind = "SimpleExpression" }));
        Assert.IsTrue(IsChanged(Tree, Tree with { Text = "-" }));
        Assert.IsTrue(IsChanged(Tree, Tree with { Children = [ExpressionNode.Identifier("a")] }));
    }

    [TestMethod]
    public void ADifferenceInAChildIsAChange()
    {
        Assert.IsTrue(IsChanged(Tree, Tree with { Children = [ExpressionNode.Identifier("b"), Tree.Children[1]] }));
        Assert.IsTrue(IsChanged(Tree, Tree with { Children = [Tree.Children[0], ExpressionNode.FunctionCall("f", [ExpressionNode.Literal("2")])] }));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ANodeWithoutAKindIsAChangeAndAnError(bool onTheOldSide)
    {
        var blank = Tree with { Kind = " " };
        var result = Execute(onTheOldSide ? blank : Tree, onTheOldSide ? Tree : blank);

        Assert.HasCount(1, result.ModifiedViews);
        Assert.AreEqual("CompareExpressions: Encountered malformed expression tree with missing kind.", Describe(result));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ANodeWithoutATextIsAChangeAndAnError(bool onTheOldSide)
    {
        var blank = Tree with { Text = "" };
        var result = Execute(onTheOldSide ? blank : Tree, onTheOldSide ? Tree : blank);

        Assert.HasCount(1, result.ModifiedViews);
        Assert.AreEqual("CompareExpressions: Encountered malformed expression tree with missing text.", Describe(result));
    }

    private static bool IsChanged(ExpressionNode? oldTree, ExpressionNode? newTree)
    {
        var result = Execute(oldTree, newTree);
        Assert.AreEqual(string.Empty, Describe(result));
        return result.ModifiedViews.Count > 0;
    }

    private static DiffResult Execute(ExpressionNode? oldTree, ExpressionNode? newTree)
        => new DiffEngine().Execute(WithTree(oldTree), WithTree(newTree));

    private static DatabaseModel WithTree(ExpressionNode? tree)
    {
        var model = new SemanticPipeline().Execute([new Hkmast.Parser.PgQueryParser().Parse("CREATE VIEW public.v AS SELECT 1 AS a;")]);
        return model with { Views = model.Views.ToDictionary(static pair => pair.Key, pair => pair.Value with { SelectExpressionNode = tree }, SqlIdentifiers.NameComparer) };
    }

    private static string Describe(DiffResult result)
        => string.Join("; ", result.Diagnostics.Select(static diagnostic => $"{diagnostic.Source}: {diagnostic.Message}"));
}
