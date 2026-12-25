// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: what <c>DeepTypeStructurePass</c> reads from a type's statement: a domain's CHECK names (PostgreSQL's defaults beside the ones written) and the
/// functions they call; a base type's boolean options as PostgreSQL reads them, the types and functions it names, and what <c>LIKE</c> leaves to the server;
/// a range's quoted names; a composite field's quoted type.
/// </summary>
[TestClass]
public sealed class DeepTypeStructureTests
{
    private const string BaseFunctions = """
        CREATE SCHEMA app;
        CREATE FUNCTION app.t_in(cstring) RETURNS app.t LANGUAGE internal IMMUTABLE STRICT AS $$int4in$$;
        CREATE FUNCTION app.t_out(app.t) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$int4out$$;

        """;

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static BaseTypeOptionsDefinition BaseOptions(string options) => BaseType(options).BaseTypeOptions!;

    private static TypeDefinition BaseType(string options) => Build(BaseFunctions + $"CREATE TYPE app.t (INPUT = app.t_in, OUTPUT = app.t_out, {options});").Types["app.t"];

    [TestMethod]
    public void AnUnnamedDomainCheckTakesTheNextDefaultNameNotTakenByOneWritten()
    {
        var domain = Build("CREATE DOMAIN public.d AS int CONSTRAINT d_check CHECK (VALUE > 0) CHECK (VALUE < 10) CHECK (VALUE <> 5);").Types["public.d"];

        CollectionAssert.AreEqual(new[] { "d_check", "d_check1", "d_check2" }, domain.DomainCheckConstraints.Select(static check => check.Name).ToArray());
        CollectionAssert.AreEqual(new[] { false, true, true }, domain.DomainCheckConstraints.Select(static check => check.IsNameGenerated).ToArray());
    }

    [TestMethod]
    public void AFunctionADomainCheckCallsIsADependency()
    {
        var domain = Build("""
            CREATE FUNCTION public.is_ok(n int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT n > 0 $$;
            CREATE DOMAIN public.d AS int CHECK (public.is_ok(VALUE));
            """).Types["public.d"];

        CollectionAssert.Contains(domain.ReferencedFunctions.ToArray(), "public.is_ok");
    }

    [TestMethod]
    [DataRow("true", true)]
    [DataRow("'t'", true)]
    [DataRow("'on'", true)]
    [DataRow("'yes'", true)]
    [DataRow("'y'", true)]
    [DataRow("1", true)]
    [DataRow("false", false)]
    [DataRow("'off'", false)]
    [DataRow("'no'", false)]
    [DataRow("0", false)]
    public void ABooleanOptionIsReadAsPostgreSqlReadsIt(string written, bool value)
    {
        Assert.AreEqual(value, BaseOptions($"INTERNALLENGTH = 4, PASSEDBYVALUE = {written}").PassedByValue);
        Assert.AreEqual(value, BaseOptions($"PREFERRED = {written}").Preferred);
        Assert.AreEqual(value, BaseOptions($"COLLATABLE = {written}").Collatable);
    }

    [TestMethod]
    [DataRow("VARIABLE")]
    [DataRow("'variable'")]
    public void AVariableLengthIsMinusOneWrittenAsAWordOrAString(string written)
    {
        // PostgreSQL takes the quoted spelling too (defGetTypeLength).
        Assert.AreEqual(-1, BaseOptions($"INTERNALLENGTH = {written}").InternalLength);
    }

    [TestMethod]
    public void TheTypesElementAndLikeAreDependencies()
    {
        var withEnum = Build(BaseFunctions + """
            CREATE TYPE public.mood AS ENUM ('a');
            CREATE TYPE public.size AS ENUM ('s');
            CREATE TYPE app.t (INPUT = app.t_in, OUTPUT = app.t_out, LIKE = public.mood, ELEMENT = public.size);
            """).Types["app.t"];

        CollectionAssert.IsSubsetOf(new[] { "public.mood", "public.size" }, withEnum.ReferencedTypes.ToArray(), string.Join(", ", withEnum.ReferencedTypes));
        Assert.IsTrue(withEnum.ReferencedTypes.All(static reference => !string.IsNullOrWhiteSpace(reference)));
    }

    [TestMethod]
    public void AnElementKeepsTheSubscriptFunctionWritten()
    {
        var options = BaseOptions("ELEMENT = int4, SUBSCRIPT = app.t_subscript");

        Assert.AreEqual("app.t_subscript", options.Functions["SUBSCRIPT"]);
    }

    [TestMethod]
    public void LikeKeepsTheLengthTheByValueAndTheStorageStatedBesideIt()
    {
        var options = BaseOptions("LIKE = pg_catalog.int8, INTERNALLENGTH = 8, PASSEDBYVALUE, STORAGE = main");

        Assert.AreEqual(8, options.InternalLength);
        Assert.IsTrue(options.PassedByValue);
        Assert.AreEqual("m", options.Storage);
    }

    [TestMethod]
    public void AnUnqualifiedFunctionOnTheSearchPathIsThatSchemas()
    {
        var options = Build(BaseFunctions + """
            CREATE FUNCTION public.t_recv(internal) RETURNS app.t LANGUAGE internal IMMUTABLE STRICT AS $$int4recv$$;
            CREATE TYPE app.t (INPUT = app.t_in, OUTPUT = app.t_out, RECEIVE = t_recv);
            """).Types["app.t"].BaseTypeOptions!;

        Assert.AreEqual("public.t_recv", options.Functions["RECEIVE"]);
    }

    [TestMethod]
    public void ARangesQuotedFunctionIsADependencyByItsNameWithoutQuotes()
    {
        var range = Build("""
            CREATE FUNCTION public."Diff"(a int, b int) RETURNS float8 LANGUAGE sql IMMUTABLE AS $$ SELECT (a - b)::float8 $$;
            CREATE TYPE public.r AS RANGE (SUBTYPE = int4, SUBTYPE_DIFF = public."Diff");
            """).Types["public.r"];

        Assert.AreEqual("public.\"Diff\"", range.RangeOptions?.SubtypeDiffFunction, "kept as written, to be deployed so");
        CollectionAssert.AreEqual(new[] { "public.Diff" }, range.ReferencedFunctions.ToArray());
    }

    [TestMethod]
    public void AnOperatorADomainCheckUsesIsADependency()
    {
        var domain = Build("""
            CREATE FUNCTION public.same(x int, y int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT x = y $$;
            CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.same);
            CREATE DOMAIN public.d AS int CHECK (VALUE OPERATOR(public.===) 1);
            """).Types["public.d"];

        CollectionAssert.AreEqual(new[] { "public.===(int4,int4)" }, domain.ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void ARangesFunctionWithADotInItsQuotedNameIsLeftAsAKeyWritesIt()
    {
        var range = Build("""
            CREATE TYPE public.r AS RANGE (SUBTYPE = int4, SUBTYPE_DIFF = public."my.diff");
            """).Types["public.r"];

        CollectionAssert.Contains(range.ReferencedFunctions.ToArray(), "public.\"my.diff\"", string.Join(", ", range.ReferencedFunctions));
    }

    [TestMethod]
    public void ARangesFunctionWithADoubledQuoteInItsNameIsReadWithOneQuote()
    {
        var range = Build("""
            CREATE TYPE public.r AS RANGE (SUBTYPE = int4, SUBTYPE_DIFF = public."my""diff");
            """).Types["public.r"];

        CollectionAssert.AreEqual(new[] { "public.my\"diff" }, range.ReferencedFunctions.ToArray());
    }

    [TestMethod]
    public void AQuotedTypeNameKeepsItsCaseAndADoubledQuoteIsOneQuote()
    {
        var model = Build("""
            CREATE TYPE public."MyType" AS ENUM ('a');
            CREATE TYPE public."My""Type" AS ENUM ('b');
            CREATE TYPE public.c AS (a public."MyType", b public."My""Type", c INTEGER);
            CREATE TYPE public.r AS RANGE (SUBTYPE = public."My""Type");
            """);

        CollectionAssert.AreEqual(
            new[] { "public.MyType", "public.My\"Type", "integer" },
            model.Types["public.c"].CompositeFields.Select(static field => field.DataType).ToArray());
        Assert.AreEqual("public.My\"Type", model.Types["public.r"].RangeOptions?.Subtype);
    }
}
