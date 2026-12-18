using PgProj.Parser;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: <see cref="DiffEngine.SamePartitionKey(IReadOnlyList{PartitionKeyElementNode}, IReadOnlyList{PartitionKeyElementNode})"/> compares each element by its
/// canonical tree when both have one (G-365), and otherwise as written: a column by its name, an expression by its text.
/// </summary>
[TestClass]
public sealed class PartitionKeyComparisonTests
{
    [TestMethod]
    public void ElementsWithoutATreeOnBothSidesAreComparedAsWritten()
    {
        var withTree = new PartitionKeyElementNode(null, "lower(b)") { NormalizedExpression = "tree" };
        var withoutTree = new PartitionKeyElementNode(null, "lower(b)");

        Assert.IsTrue(DiffEngine.SamePartitionKey([withTree], [withoutTree]));
        Assert.IsFalse(DiffEngine.SamePartitionKey([withTree], [new PartitionKeyElementNode(null, "upper(b)")]));
    }

    [TestMethod]
    public void TwoColumnsAreComparedByName()
    {
        Assert.IsTrue(DiffEngine.SamePartitionKey([new PartitionKeyElementNode("a", null)], [new PartitionKeyElementNode("a", null)]));
        Assert.IsFalse(DiffEngine.SamePartitionKey([new PartitionKeyElementNode("a", null)], [new PartitionKeyElementNode("b", null)]));
    }

    [TestMethod]
    public void TwoElementsWithNeitherNameNorTextAreTheSame()
    {
        Assert.IsTrue(DiffEngine.SamePartitionKey([new PartitionKeyElementNode(null, null)], [new PartitionKeyElementNode(null, null)]));
        Assert.IsFalse(DiffEngine.SamePartitionKey([new PartitionKeyElementNode(null, null)], [new PartitionKeyElementNode("a", null)]));
    }

    [TestMethod]
    public void TwoTreesAreComparedByTree()
    {
        Assert.IsTrue(DiffEngine.SamePartitionKey(
            [new PartitionKeyElementNode(null, "lower(b)") { NormalizedExpression = "tree" }],
            [new PartitionKeyElementNode(null, "LOWER(b)") { NormalizedExpression = "tree" }]));
    }
}
