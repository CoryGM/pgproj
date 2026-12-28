// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): <see cref="RoutineNameLookup"/>, which finds a routine named without an argument list (G-426, G-427): what it reports when it finds one or
/// none, how a schema narrows it, the key order of overloads, and an aggregate's argument types without <c>VARIADIC</c>.
/// </summary>
[TestClass]
public sealed class RoutineNameLookupTests
{
    private static readonly DatabaseModel Model = new SemanticPipeline().Execute([new PgQueryParser().Parse("""
        CREATE SCHEMA a;
        CREATE SCHEMA b;
        CREATE SCHEMA app;
        CREATE FUNCTION a.f() RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION b.f() RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.o(text) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION app.o(integer) RETURNS int LANGUAGE sql AS 'SELECT 1';
        CREATE AGGREGATE app.agg(text) (sfunc = textcat, stype = text);
        CREATE AGGREGATE app.agg(integer) (sfunc = int4pl, stype = int);
        CREATE AGGREGATE app.va(VARIADIC integer[]) (sfunc = array_cat, stype = integer[]);
        CREATE PROCEDURE app.pr(text) LANGUAGE sql AS 'SELECT 1';
        CREATE PROCEDURE app.pr(integer) LANGUAGE sql AS 'SELECT 1';
        """)]);

    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => RoutineNameLookup.FindWithoutArguments(null!, "function", null, "f")).ParamName);

    [TestMethod]
    public void TheOneRoutineFoundIsReturnedAndItsNameIsDeclared()
    {
        var result = RoutineNameLookup.FindWithoutArguments(Model, "function", "a", "f");

        Assert.AreEqual("a.f()", result.Found?.Node.Key);
        Assert.IsNull(result.Problem);
        Assert.IsTrue(result.NameIsDeclared);
    }

    [TestMethod]
    public void ANameWithoutASchemaIsWrittenWithoutOneInTheProblem()
    {
        Assert.AreEqual("could not find a function named \"nothere\"", RoutineNameLookup.FindWithoutArguments(Model, "function", null, "nothere").Problem);
        Assert.AreEqual("function name \"f\" is not unique", RoutineNameLookup.FindWithoutArguments(Model, "function", null, "f").Problem);
    }

    [TestMethod]
    public void OverloadsComeInKeyOrderForEachKind()
    {
        CollectionAssert.AreEqual(new[] { "app.o(int4)", "app.o(text)" }, RoutineNameLookup.Named(Model, "app", "o").Select(static match => match.Node.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "app.agg(int4)", "app.agg(text)" }, RoutineNameLookup.Named(Model, "app", "agg").Select(static match => match.Node.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "app.pr(int4)", "app.pr(text)" }, RoutineNameLookup.Named(Model, "app", "pr").Select(static match => match.Node.Key).ToArray());
    }

    [TestMethod]
    public void AVariadicAggregatesArgumentTypeIsGivenWithoutTheMarker()
    {
        var match = RoutineNameLookup.Named(Model, "app", "va").Single();

        Assert.AreEqual("aggregate", match.Kind);
        CollectionAssert.AreEqual(new[] { "pg_catalog.int4[]" }, match.ArgumentTypes.ToArray());
    }
}
