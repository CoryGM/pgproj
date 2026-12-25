// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The expression tree <see cref="ExpressionAstReader"/> makes of a <c>CHECK</c>, an index predicate, or a default (G-460): each column an identifier,
/// each call a call, each constant a literal written as PostgreSQL would read it back (a string quoted, an integer, a number, a boolean, <c>NULL</c>), and
/// structure that holds neither a grouping node with no text; no tree, or no node, for what cannot be read.
/// </summary>
[TestClass]
public sealed class ExpressionAstReaderTests
{
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("not a tree")]
    public void WhatIsNoTreeHasNoNodeAndNoReferences(string? tree)
    {
        Assert.IsNull(ExpressionAstReader.ToExpressionNode(tree));
        var references = ExpressionAstReader.Collect(tree);
        Assert.IsEmpty(references.Columns);
        Assert.IsEmpty(references.Functions);
        Assert.IsEmpty(references.Types);
    }

    [TestMethod]
    public void AnOperatorIsAGroupingNodeOverItsOperands()
    {
        var node = ExpressionAstReader.ToExpressionNode(Check("b > 0"))!;

        Assert.AreEqual("SimpleExpression", node.Kind);
        Assert.AreEqual(string.Empty, node.Text);
        Assert.HasCount(2, node.Children);
        Assert.AreEqual(ExpressionNode.Identifier("b").Kind, node.Children[0].Kind);
        Assert.AreEqual("b", node.Children[0].Text);
        Assert.AreEqual("Literal", node.Children[1].Kind);
        Assert.AreEqual("0", node.Children[1].Text);
    }

    [TestMethod]
    public void StructureWithNoColumnOrConstantInItAddsNoNode()
    {
        var node = ExpressionAstReader.ToExpressionNode(Check("d > CURRENT_DATE"))!;

        Assert.HasCount(1, node.Children);
        Assert.AreEqual("d", node.Children[0].Text);
    }

    [TestMethod]
    [DataRow("'abc'", "'abc'")]
    [DataRow("42", "42")]
    [DataRow("0", "0")]
    [DataRow("1.5", "1.5")]
    [DataRow("true", "true")]
    [DataRow("false", "false")]
    [DataRow("NULL", "NULL")]
    public void AConstantIsWrittenAsItReadsBack(string written, string text)
    {
        var node = ExpressionAstReader.ToExpressionNode(Check($"b = {written}"))!;

        Assert.AreEqual("Literal", node.Children[1].Kind);
        Assert.AreEqual(text, node.Children[1].Text);
    }

    [TestMethod]
    public void SeveralTreesAreGroupedUnderANodeWithNoText()
    {
        var node = ExpressionAstReader.ToExpressionNode($"[{Check("b > 0")},{Check("d > 1")}]")!;

        Assert.AreEqual("SimpleExpression", node.Kind);
        Assert.AreEqual(string.Empty, node.Text);
        Assert.HasCount(2, node.Children);
    }

    [TestMethod]
    public void ACastTypeIsNamedWithoutPgCatalog()
        => CollectionAssert.AreEqual(new[] { "int4", "app.mood" }, ExpressionAstReader.Collect(Check("b::int > 0 AND d::app.mood IS NOT NULL")).Types.ToArray());

    private static string Check(string expression)
        => new PgQueryParser().Parse($"CREATE TABLE t (b int, d date, CHECK ({expression}));").Nodes.OfType<ConstraintNode>().Single().CheckExpressionAst!;
}
