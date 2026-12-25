// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// An aggregate's options in comparison form (G-130, G-466), its argument signature, and the project aggregates a call can mean (<see cref="AggregateReferences"/>):
/// the schema it is qualified with, else the first schema of the search path that has one, else the context's own schema.
/// </summary>
[TestClass]
public sealed class AggregateOptionFormTests
{
    private const string Sum = "CREATE FUNCTION public.add(a int, b int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT a + b $$; ";

    [TestMethod]
    public void AnOrderedSetAggregateWithNoDirectArgumentsHasReadWriteForItsDefaultModify()
    {
        Assert.IsEmpty(AggregateOptions.Normalize(0, Options(("finalfunc_modify", "READ_WRITE"))));
        Assert.AreEqual("read_only", AggregateOptions.Normalize(0, Options(("finalfunc_modify", "READ_ONLY")))["finalfunc_modify"]);
        Assert.IsEmpty(AggregateOptions.Normalize(-1, Options(("finalfunc_modify", "read_only"))));
    }

    [TestMethod]
    public void TheMovingFinalFunctionsModifyIsLeftOutWhenItIsTheDefault()
    {
        Assert.IsEmpty(AggregateOptions.Normalize(-1, Options(("mfinalfunc_modify", "READ_ONLY"))));
        Assert.AreEqual("shareable", AggregateOptions.Normalize(-1, Options(("mfinalfunc_modify", " SHAREABLE ")))["mfinalfunc_modify"]);
    }

    [TestMethod]
    public void AFlagIsKeptOnlyWhenItIsSet()
    {
        Assert.IsEmpty(AggregateOptions.Normalize(-1, Options(("hypothetical", "false"))));
        Assert.IsEmpty(AggregateOptions.Normalize(-1, Options(("finalfunc_extra", "FALSE"))));
        CollectionAssert.AreEqual(new[] { "true" }, AggregateOptions.Normalize(-1, Options(("hypothetical", "true"))).Values.ToArray());
        CollectionAssert.AreEqual(new[] { "true" }, AggregateOptions.Normalize(-1, Options(("finalfunc_extra", ""))).Values.ToArray(), "A flag written without a value is set.");
    }

    [TestMethod]
    public void AStateSpaceOfZeroIsLeftOutAndAnyOtherIsKeptTrimmed()
    {
        Assert.IsEmpty(AggregateOptions.Normalize(-1, Options(("sspace", "0"))));
        Assert.IsEmpty(AggregateOptions.Normalize(-1, Options(("msspace", " 0 "))));
        Assert.AreEqual("100", AggregateOptions.Normalize(-1, Options(("sspace", " 100 ")))["sspace"]);
        Assert.AreEqual("64", AggregateOptions.Normalize(-1, Options(("msspace", "64")))["msspace"]);
    }

    [TestMethod]
    public void TheArgumentSignatureLeavesOutVariadicMarkers()
        => Assert.AreEqual("int4,text[]", AggregateOptions.ArgumentSignature(["int4", "VARIADIC text[]"]));

    [TestMethod]
    public void AnAggregateMadeWithoutADirectArgumentCountIsNotOrderedSet()
        => Assert.IsFalse(new AggregateDefinition("public.agg(int4)", "agg").IsOrderedSet);

    [TestMethod]
    public void AQualifiedCallMeansTheAggregatesOfThatSchemaOnly()
    {
        var model = Build(TwoAggregates);

        CollectionAssert.AreEqual(new[] { "app" }, Schemas(AggregateReferences.Find(model, null, "app.agg")));
        CollectionAssert.AreEqual(new[] { "app" }, Schemas(AggregateReferences.Find(model, null, "app.agg(int)")), "an argument list after the name is not part of it");
        CollectionAssert.AreEqual(new[] { "public" }, Schemas(AggregateReferences.Find(model, null, "\"public\".\"agg\"")));
    }

    [TestMethod]
    public void AnUnqualifiedCallMeansTheFirstSchemaOnThePathThatHasOne()
    {
        CollectionAssert.AreEqual(new[] { "public" }, Schemas(AggregateReferences.Find(Build(TwoAggregates), null, "agg")));
        CollectionAssert.AreEqual(new[] { "public" }, Schemas(AggregateReferences.Find(Build(TwoAggregates), "app", "agg")), "the path comes before the context's own schema");
        CollectionAssert.AreEqual(new[] { "public" }, Schemas(AggregateReferences.Find(Build(Sum + "CREATE SCHEMA app; CREATE AGGREGATE public.agg(int) (SFUNC = public.add, STYPE = int);", "app", "public"), null, "agg")));
    }

    [TestMethod]
    public void AnUnqualifiedCallOffThePathMeansTheContextsOwnSchema()
    {
        var model = Build(Sum + "CREATE SCHEMA app; CREATE AGGREGATE app.agg(int) (SFUNC = public.add, STYPE = int);");

        CollectionAssert.AreEqual(new[] { "app" }, Schemas(AggregateReferences.Find(model, "app", "agg")));
        Assert.IsEmpty(AggregateReferences.Find(model, null, "agg"));
    }

    [TestMethod]
    public void NoReferenceMeansNoAggregate()
    {
        var model = Build(TwoAggregates);

        Assert.IsEmpty(AggregateReferences.Find(model, "public", null));
        Assert.IsEmpty(AggregateReferences.Find(model, "public", "  "));
        Assert.ThrowsExactly<ArgumentNullException>(() => AggregateReferences.Find(null!, "public", "agg"));
    }

    private const string TwoAggregates = Sum + "CREATE SCHEMA app; CREATE AGGREGATE app.agg(int) (SFUNC = public.add, STYPE = int); CREATE AGGREGATE public.agg(int) (SFUNC = public.add, STYPE = int);";

    private static Dictionary<string, string> Options(params (string Name, string Value)[] options)
        => options.ToDictionary(static option => option.Name, static option => option.Value, StringComparer.Ordinal);

    private static string?[] Schemas(IReadOnlyList<AggregateDefinition> aggregates) => [.. aggregates.Select(static aggregate => aggregate.SchemaName)];

    private static DatabaseModel Build(string sql, params string[] searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath.Length > 0 ? searchPath : null);
}
