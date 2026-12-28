// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): the order in which <see cref="FunctionReferences"/> finds the routine a call names (G-54, G-93, G-175): the exact key, then along the
/// search path, then in the caller's schema, then a match on name in any schema, the first by key among overloads; a quoted schema may hold a dot.
/// </summary>
[TestClass]
public sealed class FunctionReferencesTests
{
    private static readonly DatabaseModel Model = new SemanticPipeline().Execute([new PgQueryParser().Parse("""
        CREATE SCHEMA shop;
        CREATE SCHEMA other;
        CREATE SCHEMA "a.b";
        CREATE TYPE shop.mood AS ENUM ('ok');
        CREATE FUNCTION public.f(integer) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION shop.f(integer) RETURNS int LANGUAGE sql AS 'SELECT 2';
        CREATE FUNCTION public.g(shop.mood) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION shop.g(shop.mood) RETURNS int LANGUAGE sql AS 'SELECT 2';
        CREATE FUNCTION shop.only_shop(integer) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.h(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.h(integer) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION other.far() RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION "a.b".q() RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE public.p(integer) LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE shop.p(integer) LANGUAGE sql AS 'SELECT 2';
        CREATE PROCEDURE public.p2(text) LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE public.p2(integer) LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE other.pfar() LANGUAGE sql AS 'SELECT 1';
        """)]);

    [TestMethod]
    public void ANullModelIsRefused()
    {
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => FunctionReferences.Resolve(null!, "public", "f")).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => FunctionReferences.ResolveProcedure(null!, "public", "p")).ParamName);
    }

    [TestMethod]
    public void AnUnqualifiedReferenceWithArgumentTypesIsFoundAlongThePathBeforeTheCallersSchema()
        => Assert.AreEqual("public.f(int4)", FunctionReferences.Resolve(Model, "shop", "f(int4)")?.Key);

    [TestMethod]
    public void AReferenceWithArgumentTypesOffThePathIsFoundInTheCallersSchema()
    {
        Assert.AreEqual("shop.only_shop(int4)", FunctionReferences.Resolve(Model, "shop", "only_shop(int4)")?.Key);
        Assert.IsNull(FunctionReferences.Resolve(Model, null, "only_shop(int4)"));
    }

    [TestMethod]
    public void AmongOverloadsTheFirstByKeyIsFound()
    {
        Assert.AreEqual("public.h(int4)", FunctionReferences.Resolve(Model, "public", "h")?.Key);
        Assert.AreEqual("public.p2(int4)", FunctionReferences.ResolveProcedure(Model, "public", "p2")?.Key);
    }

    [TestMethod]
    public void ANameInNoSchemaOfThePathNorTheCallersIsFoundInAnyOther()
    {
        Assert.AreEqual("other.far()", FunctionReferences.Resolve(Model, "shop", "far")?.Key);
        Assert.AreEqual("other.pfar()", FunctionReferences.ResolveProcedure(Model, "shop", "pfar")?.Key);
    }

    [TestMethod]
    public void AQuotedSchemaMayHoldADot()
    {
        var function = FunctionReferences.Resolve(Model, null, "\"a.b\".q");

        Assert.AreEqual("a.b", function?.SchemaName);
        Assert.AreEqual("q", function?.Name);
    }

    [TestMethod]
    public void AnEmptySchemaPartIsNoSchema()
        => Assert.AreEqual("other.far()", FunctionReferences.Resolve(Model, null, ".far")?.Key);

    [TestMethod]
    public void AProcedureIsFoundByItsExactKey()
        => Assert.AreEqual("public.p(int4)", FunctionReferences.ResolveProcedure(Model, null, "public.p(int4)")?.Key);

    [TestMethod]
    public void AnUnqualifiedProcedureIsFoundAlongThePathBeforeTheCallersSchema()
        => Assert.AreEqual("public.p(int4)", FunctionReferences.ResolveProcedure(Model, "shop", "p")?.Key);

    [TestMethod]
    public void ABlankOrUnknownProcedureIsNone()
    {
        Assert.IsNull(FunctionReferences.ResolveProcedure(Model, "public", null));
        Assert.IsNull(FunctionReferences.ResolveProcedure(Model, "public", "missing"));
    }
}
