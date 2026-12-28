// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The range a multirange's name finds (<see cref="MultirangeTypes.FindRange"/>, G-204): in the schema its <c>MULTIRANGE_TYPE_NAME</c> names, else the range's own, and an
/// unqualified name in <c>public</c> too; and the names <see cref="ObjectNameLiterals"/> reads from string literals (G-173, G-373, G-410), written in any case.
/// </summary>
[TestClass]
public sealed class MultirangeAndNameLiteralTests
{
    [TestMethod]
    public void AMultirangeNamedInAnotherSchemaIsFoundThere()
    {
        var model = Build("CREATE SCHEMA app; CREATE SCHEMA other; CREATE TYPE app.floatrange AS RANGE (subtype = float8, multirange_type_name = other.floatranges);");

        Assert.AreEqual("app.floatrange", MultirangeTypes.FindRange(model, null, "other.floatranges")?.Key);
        Assert.IsNull(MultirangeTypes.FindRange(model, null, "app.floatranges"));
    }

    [TestMethod]
    public void AMultirangeWithItsDefaultNameIsInItsRangesSchema()
    {
        var model = Build("CREATE SCHEMA app; CREATE TYPE app.floatrange AS RANGE (subtype = float8);");

        Assert.AreEqual("app.floatrange", MultirangeTypes.FindRange(model, null, "app.floatmultirange")?.Key);
        Assert.IsNull(MultirangeTypes.FindRange(model, null, "public.floatmultirange"));
    }

    [TestMethod]
    public void AnUnqualifiedMultirangeIsFoundInPublicFromAnotherSchema()
    {
        var model = Build("CREATE TYPE public.floatrange AS RANGE (subtype = float8);");

        Assert.AreEqual("public.floatrange", MultirangeTypes.FindRange(model, "app", "floatmultirange")?.Key);
    }

    [TestMethod]
    public void FindingARangeNeedsAModel()
        => Assert.ThrowsExactly<ArgumentNullException>(() => MultirangeTypes.FindRange(null!, "public", "floatmultirange"));

    [TestMethod]
    public void ASequenceCallIsReadInAnyCase()
        => CollectionAssert.AreEqual(new[] { "app.seq", "a'b" }, ObjectNameLiterals.SequenceCalls("NEXTVAL('app.seq') + SetVal('a''b', 1)").ToArray());

    [TestMethod]
    public void AnObjectIdentifierLiteralIsReadInAnyCaseInEachOfItsForms()
    {
        CollectionAssert.AreEqual(new[] { ("regclass", "app.t") }, ObjectNameLiterals.Identifiers("'app.t'::PG_CATALOG.REGCLASS").ToArray());
        CollectionAssert.AreEqual(new[] { ("regtype", "app.t") }, ObjectNameLiterals.Identifiers("Cast('app.t' As RegType)").ToArray());
        CollectionAssert.AreEqual(new[] { ("regproc", "app.f") }, ObjectNameLiterals.Identifiers("REGPROC 'app.f'").ToArray());
    }

    [TestMethod]
    public void AStringLiteralReadsADoubledQuoteAsOne()
    {
        CollectionAssert.AreEqual(new[] { "it's", "x" }, ObjectNameLiterals.StringLiterals("'it''s' || 'x'").ToArray());
        Assert.IsEmpty(ObjectNameLiterals.StringLiterals(null));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
