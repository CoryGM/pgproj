using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-407: an operator an expression uses is matched by its operands' types where they are known (a cast, a typed or numeric literal, a column, a routine's
/// parameter), as PostgreSQL resolves it, and by its name alone where they are not. Before, every operator of the name was a requirement, so a SQL function
/// comparing two <c>int8</c> values with <c>&lt;</c> required a project <c>&lt;</c> on a domain over <c>int8</c>, and when that operator ran the function,
/// <c>publish</c> and <c>diff</c> failed with a dependency cycle.
/// </summary>
[TestClass]
public sealed class OperatorOperandTypeSemanticsTests
{
    private const string Domain = "CREATE DOMAIN public.int8alias1 AS int8; "
        + "CREATE FUNCTION public.f(int8alias1, int8alias1) RETURNS bool LANGUAGE sql IMMUTABLE AS 'select $1::int8 < $2::int8'; "
        + "CREATE OPERATOR public.< (PROCEDURE = f, LEFTARG = int8alias1, RIGHTARG = int8alias1); ";

    private static readonly string Less = OperatorNames.CreateKey("public", "<", "int8alias1", "int8alias1");

    private const string Overloads = "CREATE FUNCTION public.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT a = b $$; "
        + "CREATE FUNCTION public.same_text(a text, b text) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT a = b $$; "
        + "CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.same); "
        + "CREATE OPERATOR public.=== (LEFTARG = text, RIGHTARG = text, FUNCTION = public.same_text); ";

    private static readonly string IntEquals = OperatorNames.CreateKey("public", "===", "integer", "integer");
    private static readonly string TextEquals = OperatorNames.CreateKey("public", "===", "text", "text");

    [TestMethod]
    public void TwoInt8ValuesAreComparedByTheBuiltInOperatorNotTheOneOnADomainOverInt8()
    {
        var model = Build(Domain + "CREATE FUNCTION public.g(int8, int8) RETURNS bool LANGUAGE sql IMMUTABLE AS 'select $1::int8 < $2::int8';");

        Assert.IsEmpty(Function(model, "g").ReferencedOperators);
    }

    [TestMethod]
    public void ParametersOfTheBaseTypeAreComparedByTheBuiltInOperatorToo()
    {
        var model = Build(Domain + "CREATE FUNCTION public.g(a int8, b int8) RETURNS bool LANGUAGE sql IMMUTABLE BEGIN ATOMIC SELECT a < b; END;");

        Assert.IsEmpty(Function(model, "g").ReferencedOperators);
    }

    [TestMethod]
    public void ValuesOfTheDomainUseTheOperatorOnTheDomain()
    {
        var model = Build(Domain
            + "CREATE FUNCTION public.g(int8alias1, int8alias1) RETURNS bool LANGUAGE sql IMMUTABLE AS 'select $1 < $2'; "
            + "CREATE FUNCTION public.h(int8, int8) RETURNS bool LANGUAGE sql IMMUTABLE AS 'select $1::int8alias1 < $2::public.int8alias1';");

        CollectionAssert.AreEqual(new[] { Less }, Function(model, "g").ReferencedOperators.ToArray());
        CollectionAssert.AreEqual(new[] { Less }, Function(model, "h").ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void OperandsOfUnknownTypeKeepEveryOperatorOfTheName()
    {
        var model = Build(Overloads + "CREATE TABLE public.t (n int, s text); "
            + "CREATE VIEW public.v AS SELECT abs(n) === 1 AS a, 'x' === 'y' AS b, (SELECT n FROM public.t LIMIT 1) === 1 AS c FROM public.t;");

        CollectionAssert.AreEqual(new[] { IntEquals, TextEquals }.Order(StringComparer.Ordinal).ToArray(), model.Views["public.v"].ReferencedOperators.Order(StringComparer.Ordinal).ToArray());
    }

    [TestMethod]
    public void ACastAColumnAParameterAndALiteralEachGiveTheirType()
    {
        var model = Build(Overloads + "CREATE TABLE public.t (n int, s text, CONSTRAINT t_ck CHECK (s === 'a')); "
            + "CREATE INDEX t_idx ON public.t (n) WHERE n === 2; "
            + "CREATE VIEW public.v AS SELECT x.s === y.s AS same FROM public.t x JOIN public.t y ON true; "
            + "CREATE FUNCTION public.g(p text) RETURNS boolean LANGUAGE sql BEGIN ATOMIC SELECT p === 'a'; END; "
            + "CREATE FUNCTION public.h(int) RETURNS boolean LANGUAGE sql AS 'SELECT $1 === 1';");

        CollectionAssert.AreEqual(new[] { TextEquals }, model.Constraints.Values.Single(static c => c.Name == "t_ck").ReferencedOperators.ToArray());
        CollectionAssert.AreEqual(new[] { IntEquals }, model.Indexes.Values.Single(static i => i.Name == "t_idx").ReferencedOperators.ToArray());
        CollectionAssert.AreEqual(new[] { TextEquals }, model.Views["public.v"].ReferencedOperators.ToArray());
        CollectionAssert.AreEqual(new[] { TextEquals }, Function(model, "g").ReferencedOperators.ToArray());
        CollectionAssert.AreEqual(new[] { IntEquals }, Function(model, "h").ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void AnOperatorABuiltInTypeMayBeCastToImplicitlyIsKept()
    {
        // int4 has an implicit cast to numeric, so 1 ### 2 is the project's operator.
        var model = Build("CREATE FUNCTION public.near(a numeric, b numeric) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT abs(a - b) < 1 $$; "
            + "CREATE OPERATOR public.### (LEFTARG = numeric, RIGHTARG = numeric, FUNCTION = public.near); "
            + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (n ### 2));");

        Assert.HasCount(1, model.Constraints.Values.Single(static c => c.Name == "t_ck").ReferencedOperators);
    }

    [TestMethod]
    public void AnOperatorOnAProjectTypeNoCastReachesIsNotUsedByAnotherType()
    {
        const string Mood = "CREATE TYPE public.mood AS ENUM ('sad', 'ok'); "
            + "CREATE FUNCTION public.mood_eq(a mood, b mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT a::text = b::text $$; "
            + "CREATE OPERATOR public.=~= (LEFTARG = mood, RIGHTARG = mood, FUNCTION = public.mood_eq); ";

        var unrelated = Build(Mood + "CREATE TABLE public.t (n int, m mood, CONSTRAINT t_ck CHECK (n =~= 2), CONSTRAINT t_mk CHECK (m =~= 'ok'));");
        Assert.IsEmpty(unrelated.Constraints.Values.Single(static c => c.Name == "t_ck").ReferencedOperators);
        Assert.HasCount(1, unrelated.Constraints.Values.Single(static c => c.Name == "t_mk").ReferencedOperators);

        // A project cast from int to the type may make it reach.
        var cast = Build(Mood + "CREATE FUNCTION public.to_mood(int) RETURNS mood LANGUAGE sql IMMUTABLE AS $$ SELECT 'ok'::mood $$; "
            + "CREATE CAST (int AS mood) WITH FUNCTION public.to_mood(int) AS IMPLICIT; "
            + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (n =~= 2));");
        Assert.HasCount(1, cast.Constraints.Values.Single(static c => c.Name == "t_ck").ReferencedOperators);
    }

    [TestMethod]
    public void APrefixUseIsOnlyThePrefixOperator()
    {
        var model = Build("CREATE FUNCTION public.neg(b int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT -b $$; "
            + "CREATE FUNCTION public.sub(a int, b int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT a - b $$; "
            + "CREATE OPERATOR public.~~~ (RIGHTARG = int, FUNCTION = public.neg); "
            + "CREATE OPERATOR public.~~~ (LEFTARG = int, RIGHTARG = int, FUNCTION = public.sub); "
            + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (~~~ abs(n) < 0));");

        CollectionAssert.AreEqual(
            new[] { OperatorNames.CreateKey("public", "~~~", null, "integer") },
            model.Constraints.Values.Single(static c => c.Name == "t_ck").ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void ASchemaQualifiedOperatorKeepsItsEdgeEvenWhereABuiltInTakesTheTypes()
    {
        // OPERATOR(public.<) never reaches pg_catalog's <, so int8 values reach the operator on the domain over int8.
        var model = Build(Domain + "CREATE FUNCTION public.g(int8, int8) RETURNS bool LANGUAGE sql IMMUTABLE AS 'select $1::int8 OPERATOR(public.<) $2::int8';");

        CollectionAssert.AreEqual(new[] { Less }, Function(model, "g").ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void ADomainValueUsesAnOperatorOnItsBaseType()
    {
        var model = Build(Overloads + "CREATE DOMAIN public.pos AS int CHECK (VALUE === 0 OR VALUE > 0);");

        CollectionAssert.AreEqual(new[] { IntEquals }, model.Types["public.pos"].ReferencedOperators.ToArray());
    }

    private static FunctionDefinition Function(DatabaseModel model, string name) => model.Functions.Values.Single(function => function.Name == name);

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
