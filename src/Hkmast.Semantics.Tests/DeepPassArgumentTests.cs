// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>G-460: each dependency pass refuses a missing model or missing syntax trees by name, before it reads either.</summary>
[TestClass]
public sealed class DeepPassArgumentTests
{
    private static readonly SqlSyntaxTree[] NoTrees = [];

    [TestMethod]
    public void EachPassRefusesNoModel()
    {
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepColumnDefaultPass().Execute(null!, NoTrees)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepConstraintMappingPass().Execute(null!, NoTrees)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepDependencyPass().Execute(null!)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepIndexExpressionPass().Execute(null!, NoTrees)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepTypeStructurePass().Execute(null!, NoTrees)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new DependencyPass().Execute(null!, NoTrees)).ParamName);
    }

    [TestMethod]
    public void EachPassRefusesNoSyntaxTrees()
    {
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepColumnDefaultPass().Execute(DatabaseModel.Empty, null!)).ParamName);
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepConstraintMappingPass().Execute(DatabaseModel.Empty, null!)).ParamName);
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepIndexExpressionPass().Execute(DatabaseModel.Empty, null!)).ParamName);
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => new DeepTypeStructurePass().Execute(DatabaseModel.Empty, null!)).ParamName);
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => new DependencyPass().Execute(DatabaseModel.Empty, null!)).ParamName);
    }

    [TestMethod]
    public void TheVisitorRefusesNoNode()
    {
        Assert.AreEqual("node", Assert.ThrowsExactly<ArgumentNullException>(() => new SqlDependencyVisitor().Visit(null!)).ParamName);
    }
}
