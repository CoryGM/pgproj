namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: an operator class name is compared without a <c>pg_catalog</c> or <c>public</c> schema, written quoted or not (G-278), and keeps any other schema; found by
/// mutation testing. <see cref="ChangeRecord.MapKind"/> refuses a missing node by name.
/// </summary>
[TestClass]
public sealed class OperatorClassNamesTests
{
    [TestMethod]
    [DataRow("pg_catalog.text_ops")]
    [DataRow("\"pg_catalog\".text_ops")]
    [DataRow("public.text_ops")]
    [DataRow("\"public\".text_ops")]
    [DataRow(" text_ops ")]
    public void TheDefaultSchemasAreLeftOut(string name)
    {
        Assert.AreEqual("text_ops", OperatorClassNames.Comparison(name));
        Assert.IsTrue(OperatorClassNames.Same(name, "text_ops"));
    }

    [TestMethod]
    public void AnotherSchemaIsKept()
    {
        Assert.AreEqual("ext.text_ops", OperatorClassNames.Comparison("ext.text_ops"));
        Assert.IsFalse(OperatorClassNames.Same("ext.text_ops", "text_ops"));
    }

    [TestMethod]
    public void NoNameIsEmpty()
    {
        Assert.AreEqual(string.Empty, OperatorClassNames.Comparison(null));
        Assert.AreEqual(string.Empty, OperatorClassNames.Comparison("  "));
    }

    [TestMethod]
    public void MapKindRefusesAMissingNode()
    {
        Assert.ThrowsExactly<ArgumentNullException>(static () => ChangeRecord.MapKind(null!));
    }
}
