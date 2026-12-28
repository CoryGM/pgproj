// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): <see cref="SchemaElementSearchPath"/>'s guards and its scope (G-415). A null or blank argument is refused by name, and the schema whose
/// elements' names are being resolved goes back to what it was when the scope is disposed, once, however many times it is disposed.
/// </summary>
[TestClass]
public sealed class SchemaElementSearchPathScopeTests
{
    private static SqlNode ElementOf(string schema)
        => new PgQueryParser().Parse($"CREATE SCHEMA {schema} CREATE TABLE t (id int);").Nodes.OfType<TableNode>().Single();

    [TestMethod]
    public void PrependRefusesABlankSchemaAndANullPath()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => SchemaElementSearchPath.Prepend(null!, ["public"]));
        Assert.ThrowsExactly<ArgumentException>(() => SchemaElementSearchPath.Prepend(" ", ["public"]));
        Assert.AreEqual("path", Assert.ThrowsExactly<ArgumentNullException>(() => SchemaElementSearchPath.Prepend("s", null!)).ParamName);
    }

    [TestMethod]
    public void SearchPathForRefusesANullModelOrOwner()
    {
        var table = new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE TABLE public.t (id int);")]).Tables["public.t"];
        var node = new PgQueryParser().Parse("CREATE TABLE public.t (id int);").Nodes.OfType<TableNode>().Single();

        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => SchemaElementSearchPath.SearchPathFor(null!, table)).ParamName);
        Assert.AreEqual("owner", Assert.ThrowsExactly<ArgumentNullException>(() => DatabaseModel.Empty.SearchPathFor((ISemanticNode)null!)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => SchemaElementSearchPath.SearchPathFor(null!, node)).ParamName);
        Assert.AreEqual("node", Assert.ThrowsExactly<ArgumentNullException>(() => DatabaseModel.Empty.SearchPathFor((SqlNode)null!)).ParamName);
    }

    [TestMethod]
    public void DisposingTheScopeRestoresTheSchemaBeforeIt()
    {
        Assert.IsNull(SchemaElementSearchPath.Current);

        var scope = SchemaElementSearchPath.ResolvingNamesOf(ElementOf("s"));
        Assert.AreEqual("s", SchemaElementSearchPath.Current);
        scope.Dispose();

        Assert.IsNull(SchemaElementSearchPath.Current);
    }

    [TestMethod]
    public void AScopeDisposedTwiceRestoresOnlyOnce()
    {
        var outer = SchemaElementSearchPath.ResolvingNamesOf(ElementOf("s"));
        var inner = SchemaElementSearchPath.ResolvingNamesOf(ElementOf("u"));
        Assert.AreEqual("u", SchemaElementSearchPath.Current);

        inner.Dispose();
        Assert.AreEqual("s", SchemaElementSearchPath.Current);
        outer.Dispose();
        inner.Dispose();

        Assert.IsNull(SchemaElementSearchPath.Current, "the inner scope, disposed again, does not bring back the schema it had replaced");
    }
}
