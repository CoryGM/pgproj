// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// How an expression's operator is matched by its operands' types (G-407), case by case: an exact match, a domain taken as its base type, a built-in operator
/// that takes the types, what an operand could be converted to, and what is kept when nothing can be told. Each operator here runs a function named after its
/// operand types (<see cref="Fn"/>), so a test names the operators it expects by their functions.
/// </summary>
[TestClass]
public sealed class OperatorTypeMatchTests
{
    private const string Mood = "CREATE TYPE public.mood AS ENUM ('sad', 'ok'); ";

    [TestMethod]
    public void APrefixUseWithAKnownOperandIsTheExactPrefixOperator()
    {
        var model = Build(Op("~~~", null, "int") + Op("~~~", null, "text") + Op("~~~", "int", "int")
            + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (~~~ n));");

        CollectionAssert.AreEqual(new[] { Fn("~~~", null, "int") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void APrefixUseNoPrefixOperatorTakesExactlyKeepsEveryOneItsOperandCouldReach()
    {
        var model = Build(Op("~~~", null, "int") + Op("~~~", null, "text") + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (~~~ n::int8));");

        CollectionAssert.AreEqual(Sorted(Fn("~~~", null, "int"), Fn("~~~", null, "text")), Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnUntypedLiteralOnTheLeftIsTakenAsTheRightOperandsType()
    {
        var model = Build(Op("===", "int", "int") + Op("===", "text", "text") + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK ('5' === n));");

        CollectionAssert.AreEqual(new[] { Fn("===", "int", "int") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnExactMatchNeedsBothOperandTypes()
    {
        var model = Build(Op("===", "int", "int") + Op("===", "text", "text") + Op("===", "int", "text")
            + "CREATE TABLE public.t (n int, s text, CONSTRAINT t_ck CHECK (n === s));");

        CollectionAssert.AreEqual(new[] { Fn("===", "int", "text") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void ADomainOnTheRightIsMatchedByItsBaseType()
    {
        var model = Build("CREATE DOMAIN public.dint AS int; " + Op("===", "int", "int") + Op("===", "text", "text")
            + "CREATE TABLE public.t (n int, d dint, CONSTRAINT t_ck CHECK (n === d));");

        CollectionAssert.AreEqual(new[] { Fn("===", "int", "int") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnExactMatchOnTheBaseTypesNeedsBothOfThem()
    {
        var model = Build("CREATE DOMAIN public.dint AS int; " + Op("===", "int", "int") + Op("===", "text", "text") + Op("===", "int", "text")
            + "CREATE TABLE public.t (d dint, s text, CONSTRAINT t_ck CHECK (d === s));");

        CollectionAssert.AreEqual(new[] { Fn("===", "int", "text") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void ADomainWithNoOperatorOnItsBaseTypeKeepsEveryOperatorItCouldReach()
    {
        var model = Build("CREATE DOMAIN public.dint AS int; " + Op("===", "int8", "int8") + Op("===", "text", "text")
            + "CREATE TABLE public.t (d dint, CONSTRAINT t_ck CHECK (d === d));");

        CollectionAssert.AreEqual(Sorted(Fn("===", "int8", "int8"), Fn("===", "text", "text")), Uses(model, "t_ck"));
    }

    [TestMethod]
    public void ABuiltInOperatorOnTheBaseTypesIsUsedUnlessTheOperatorIsQualified()
    {
        const string Domains = "CREATE DOMAIN public.int8alias1 AS int8; CREATE DOMAIN public.int8alias2 AS int8; ";
        var model = Build(Domains + Op("<", "int8alias1", "int8alias1")
            + "CREATE TABLE public.t (x int8alias2, CONSTRAINT t_ck CHECK (x < 1::int8), CONSTRAINT t_qk CHECK (x OPERATOR(public.<) 1::int8));");

        Assert.IsEmpty(Uses(model, "t_ck"), "int8alias2 < int8 is the built-in int8 < int8 once the domain is taken as its base type");
        CollectionAssert.AreEqual(new[] { Fn("<", "int8alias1", "int8alias1") }, Uses(model, "t_qk"));
    }

    [TestMethod]
    public void OperatorInPgCatalogNamedWithItsSchemaStillYieldsToTheBuiltInOne()
    {
        // OPERATOR(pg_catalog.<) reaches the built-in operators, so on two int8 values it is the built-in one.
        var model = Build("CREATE DOMAIN public.int8alias1 AS int8; "
            + "CREATE FUNCTION public.lt(a int8alias1, b int8alias1) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT a::int8 < b::int8 $$; "
            + "CREATE OPERATOR pg_catalog.< (LEFTARG = int8alias1, RIGHTARG = int8alias1, FUNCTION = public.lt); "
            + "CREATE TABLE public.t (x int8, CONSTRAINT t_ck CHECK (x OPERATOR(pg_catalog.<) 1::int8));");

        Assert.IsEmpty(model.Constraints.Values.Single(static constraint => constraint.Name == "t_ck").ReferencedOperators);
    }

    [TestMethod]
    public void AnOperandIsCheckedOnEachSideForWhetherItCouldReachTheOperator()
    {
        var leftReaches = Build(Mood + Op("=~=", "mood", "int8") + Op("=~=", "mood", "mood")
            + "CREATE TABLE public.t (m mood, n int, CONSTRAINT t_ck CHECK (m =~= n), CONSTRAINT t_lk CHECK ('ok' =~= n));");
        CollectionAssert.AreEqual(new[] { Fn("=~=", "mood", "int8") }, Uses(leftReaches, "t_ck"));
        CollectionAssert.AreEqual(new[] { Fn("=~=", "mood", "int8") }, Uses(leftReaches, "t_lk"));

        var leftDoesNot = Build(Mood + Op("=~=", "int8", "int8") + Op("=~=", "mood", "int8")
            + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (n =~= n));");
        CollectionAssert.AreEqual(new[] { Fn("=~=", "int8", "int8") }, Uses(leftDoesNot, "t_ck"));

        var rightReaches = Build(Mood + Op("=~=", "int8", "mood") + Op("=~=", "mood", "mood")
            + "CREATE TABLE public.t (m mood, n int, CONSTRAINT t_ck CHECK (n =~= m), CONSTRAINT t_rk CHECK (n =~= 'ok'));");
        CollectionAssert.AreEqual(new[] { Fn("=~=", "int8", "mood") }, Uses(rightReaches, "t_ck"));
        CollectionAssert.AreEqual(new[] { Fn("=~=", "int8", "mood") }, Uses(rightReaches, "t_rk"));

        var rightDoesNot = Build(Mood + Op("=~=", "int8", "int8") + Op("=~=", "int8", "mood")
            + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (n =~= n));");
        CollectionAssert.AreEqual(new[] { Fn("=~=", "int8", "int8") }, Uses(rightDoesNot, "t_ck"));
    }

    [TestMethod]
    public void AValueCastToUnknownIsAnOperandOfUnknownType()
    {
        var model = Build(Mood + Op("=~=", "mood", "mood") + "CREATE TABLE public.t (m mood, CONSTRAINT t_ck CHECK (m =~= 'ok'::unknown));");

        CollectionAssert.AreEqual(new[] { Fn("=~=", "mood", "mood") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    [DataRow("anyelement", "m")]
    [DataRow("anynonarray", "m")]
    [DataRow("anyenum", "m")]
    [DataRow("anycompatible", "m")]
    [DataRow("anycompatiblenonarray", "m")]
    [DataRow("anyrange", "r")]
    [DataRow("anycompatiblerange", "r")]
    [DataRow("record", "p")]
    public void AnOperatorOnAPseudoTypeTakesAProjectType(string pseudoType, string column)
    {
        var model = Build(Mood + "CREATE TYPE public.floatrange AS RANGE (subtype = float8); CREATE TYPE public.pair AS (a int, b int); "
            + Op("@@@", pseudoType, pseudoType, "plpgsql")
            + $"CREATE TABLE public.t (m mood, r floatrange, p pair, CONSTRAINT t_ck CHECK ({column} @@@ {column}));");

        CollectionAssert.AreEqual(new[] { Fn("@@@", pseudoType, pseudoType) }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnOperatorOnTheAnyPseudoTypeTakesAProjectType()
    {
        var model = Build(Mood + Op("@@@", "\"any\"", "\"any\"", "c") + "CREATE TABLE public.t (m mood, CONSTRAINT t_ck CHECK (m @@@ m));");

        CollectionAssert.AreEqual(new[] { Fn("@@@", "\"any\"", "\"any\"") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AValueReachesAnOperatorOnADomainOverItsType()
    {
        var model = Build(Mood + "CREATE DOMAIN public.moodd AS mood; " + Op("=~=", "moodd", "moodd")
            + "CREATE TABLE public.t (m mood, CONSTRAINT t_ck CHECK (m =~= m));");

        CollectionAssert.AreEqual(new[] { Fn("=~=", "moodd", "moodd") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AValueIsTakenToReachAnOperatorOnADomainChainTooDeepToFollow()
    {
        var model = Build(Mood + Chain("dm", "mood", 16) + Op("=~=", "dm16", "dm16") + "CREATE TABLE public.t (m mood, CONSTRAINT t_ck CHECK (m =~= m));");

        CollectionAssert.AreEqual(new[] { Fn("=~=", "dm16", "dm16") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnOperandOnADomainChainTooDeepToFollowKeepsEveryOperatorOfTheName()
    {
        var chain = Mood + Chain("di", "int", 16);
        var left = Build(chain + Op("===", "int", "mood") + Op("===", "text", "text")
            + "CREATE TABLE public.t (d di16, m mood, CONSTRAINT t_ck CHECK (d === m));");
        CollectionAssert.AreEqual(Sorted(Fn("===", "int", "mood"), Fn("===", "text", "text")), Uses(left, "t_ck"));

        var right = Build(chain + Op("===", "mood", "int") + Op("===", "text", "text")
            + "CREATE TABLE public.t (d di16, m mood, CONSTRAINT t_ck CHECK (m === d));");
        CollectionAssert.AreEqual(Sorted(Fn("===", "mood", "int"), Fn("===", "text", "text")), Uses(right, "t_ck"));
    }

    [TestMethod]
    public void AnOperandOnADomainChainOfFifteenIsMatchedByItsBaseType()
    {
        var model = Build(Mood + Chain("di", "int", 15) + Op("===", "int", "mood") + Op("===", "text", "text")
            + "CREATE TABLE public.t (d di15, m mood, CONSTRAINT t_ck CHECK (d === m));");

        CollectionAssert.AreEqual(new[] { Fn("===", "int", "mood") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AProjectCastMustConvertToTheOperatorsOwnTypeToReachIt()
    {
        var model = Build(Mood + "CREATE TYPE public.other AS ENUM ('a'); "
            + "CREATE FUNCTION public.to_other(int) RETURNS other LANGUAGE sql IMMUTABLE AS $$ SELECT 'a'::other $$; "
            + "CREATE CAST (int AS other) WITH FUNCTION public.to_other(int) AS IMPLICIT; "
            + Op("=~=", "mood", "mood") + Op("=~=", "int8", "mood")
            + "CREATE TABLE public.t (n int, CONSTRAINT t_ck CHECK (n =~= 'ok'));");

        CollectionAssert.AreEqual(new[] { Fn("=~=", "int8", "mood") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void ADomainOverAnArrayIsMatchedByTheArrayType()
    {
        var model = Build("CREATE DOMAIN public.ia AS int[]; " + Op("===", "int[]", "int[]") + Op("===", "int", "int")
            + "CREATE TABLE public.t (a ia, CONSTRAINT t_ck CHECK (a === a));");

        CollectionAssert.AreEqual(new[] { Fn("===", "int[]", "int[]") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnArrayOperandIsMatchedByTheArrayType()
    {
        var model = Build(Op("===", "int[]", "int[]") + Op("===", "int", "int")
            + "CREATE TABLE public.t (a int[], CONSTRAINT t_ck CHECK ('{1}'::int[] === a));");

        CollectionAssert.AreEqual(new[] { Fn("===", "int[]", "int[]") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AProjectTypeNamedLikeABuiltInOneDoesNotHideTheBuiltInOne()
    {
        // pg_catalog is searched first, so int8 is the built-in int8 even with a type public.int8; $1::int8 < $2::int8 is the built-in <.
        var model = Build("CREATE TYPE public.int8 AS ENUM ('x'); CREATE DOMAIN public.int8alias1 AS pg_catalog.int8; " + Op("<", "int8alias1", "int8alias1")
            + "CREATE FUNCTION public.g(bigint, bigint) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT $1::int8 < $2::int8';");

        Assert.IsEmpty(model.Functions.Values.Single(static function => function.Name == "g").ReferencedOperators);
    }

    [TestMethod]
    public void AnUnqualifiedTypeIsFoundAlongTheSearchPathBeforePublic()
    {
        var model = Build("CREATE SCHEMA app; CREATE TYPE app.mood AS ENUM ('ok'); CREATE TYPE public.mood AS ENUM ('ok'); "
            + "CREATE FUNCTION app.f(a app.mood, b app.mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT true $$; "
            + "CREATE OPERATOR app.=~= (LEFTARG = app.mood, RIGHTARG = app.mood, FUNCTION = app.f); "
            + "CREATE TABLE app.t (n int, CONSTRAINT t_ck CHECK ('ok'::mood =~= 'ok'::mood));", "app", "public");

        CollectionAssert.AreEqual(
            new[] { OperatorNames.CreateKey("app", "=~=", "app.mood", "app.mood") },
            model.Constraints.Values.Single(static constraint => constraint.Name == "t_ck").ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void ATypeInPublicIsFoundWhenPublicIsNotOnThePath()
    {
        // A type in public is written without its schema in the comparison form (mood), and is still found in public: 'ok'::public.mood cannot reach
        // the operator on public.other.
        var model = Build("CREATE SCHEMA app; CREATE TYPE public.mood AS ENUM ('ok'); CREATE TYPE public.other AS ENUM ('ok'); "
            + Op("=~=", "public.mood", "int8") + Op("=~=", "public.other", "int8")
            + "CREATE TABLE app.t (n int, CONSTRAINT t_ck CHECK ('ok'::public.mood OPERATOR(public.=~=) n));", "app");

        CollectionAssert.AreEqual(new[] { Fn("=~=", "public.mood", "int8") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnOperatorsOperandTypeIsFoundAlongTheOperatorsSchemasPathAndAnOperandsAlongTheExpressions()
    {
        // In the tenant, mood is tenant.mood; the shared operator's operand type is public.mood, found along public's path, so only the tenant's operator
        // takes 'ok'::mood. A cast the tenant declares to its mood makes an int reach the tenant's operator.
        const string Shared = "CREATE TYPE public.mood AS ENUM ('ok'); "
            + "CREATE FUNCTION public.mood_eq(a mood, b mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT true $$; "
            + "CREATE OPERATOR public.=~= (LEFTARG = mood, RIGHTARG = mood, FUNCTION = public.mood_eq); ";
        const string Template = "CREATE TYPE mood AS ENUM ('ok'); "
            + "CREATE FUNCTION mood_eq(a mood, b mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT true $$; "
            + "CREATE OPERATOR =~= (LEFTARG = mood, RIGHTARG = mood, FUNCTION = mood_eq); "
            + "CREATE FUNCTION to_mood(int) RETURNS mood LANGUAGE sql IMMUTABLE AS $$ SELECT 'ok'::mood $$; "
            + "CREATE CAST (int AS mood) WITH FUNCTION to_mood(int) AS IMPLICIT; "
            + "CREATE TABLE t (n int, CONSTRAINT t_ck CHECK ('ok'::mood =~= 'ok'::mood), CONSTRAINT t_nk CHECK (n =~= 'ok'::mood));";

        var model = new SemanticPipeline().Execute(
            [new PgQueryParser().Parse(Shared), new PgQueryParser("tenant").Parse(Template) with { SearchPath = ["tenant", "public"] }],
            searchPath: ["public"]);

        var tenantOperator = OperatorNames.CreateKey("tenant", "=~=", "tenant.mood", "tenant.mood");
        CollectionAssert.AreEqual(new[] { tenantOperator }, model.Constraints.Values.Single(static constraint => constraint.Name == "t_ck").ReferencedOperators.ToArray());
        CollectionAssert.AreEqual(new[] { tenantOperator }, model.Constraints.Values.Single(static constraint => constraint.Name == "t_nk").ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void TheOperatorsAnObjectUsesAreKeptInNameOrder()
    {
        var model = Build(Op("===", "int", "int") + Op("===", "text", "text")
            + "CREATE VIEW public.v AS SELECT 'a'::text === 'b'::text AS a, 1 === 2 AS b;");

        var keys = model.Views["public.v"].ReferencedOperators.ToArray();
        Assert.HasCount(2, keys);
        CollectionAssert.AreEqual(keys.Order(StringComparer.Ordinal).ToArray(), keys);
    }

    [TestMethod]
    public void APrefixOperatorsKeyNamesItsMissingLeftOperandNone()
    {
        var model = Build(Op("~~~", null, "int"));

        Assert.AreEqual("public.~~~(none,int4)", model.Operators.Keys.Single());
    }

    // --- How an operand's type is read from what is written (OperatorUses) ---

    [TestMethod]
    public void ALiteralsTypeIsTheOnePostgreSqlGivesIt()
    {
        var model = Build(Op("===", "numeric", "numeric") + Op("===", "int8", "int8") + Op("===", "int", "int") + Op("===", "bool", "bool")
            + "CREATE TABLE public.t (n int, "
            + "CONSTRAINT c_decimal CHECK (1.5 === 2.5), "
            + "CONSTRAINT c_big CHECK (3000000000 === 3000000000), "
            + "CONSTRAINT c_negative_big CHECK (-3000000000 === -3000000000), "
            + "CONSTRAINT c_huge CHECK (99999999999999999999 === 99999999999999999999), "
            + "CONSTRAINT c_small CHECK (1 === 2), "
            + "CONSTRAINT c_bool CHECK (true === false));");

        CollectionAssert.AreEqual(new[] { Fn("===", "numeric", "numeric") }, Uses(model, "c_decimal"));
        CollectionAssert.AreEqual(new[] { Fn("===", "int8", "int8") }, Uses(model, "c_big"));
        CollectionAssert.AreEqual(new[] { Fn("===", "int8", "int8") }, Uses(model, "c_negative_big"));
        CollectionAssert.AreEqual(new[] { Fn("===", "numeric", "numeric") }, Uses(model, "c_huge"));
        CollectionAssert.AreEqual(new[] { Fn("===", "int", "int") }, Uses(model, "c_small"));
        CollectionAssert.AreEqual(new[] { Fn("===", "bool", "bool") }, Uses(model, "c_bool"));
    }

    [TestMethod]
    public void ANullLiteralHasNoKnownType()
    {
        var model = Build(Mood + Op("=~=", "mood", "mood") + "CREATE TABLE public.t (m mood, CONSTRAINT t_ck CHECK (NULL =~= m));");

        CollectionAssert.AreEqual(new[] { Fn("=~=", "mood", "mood") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void ACollatedOperandKeepsItsType()
    {
        var model = Build(Op("===", "int", "int") + Op("===", "text", "text") + "CREATE TABLE public.t (s text, CONSTRAINT t_ck CHECK (s COLLATE \"C\" === s));");

        CollectionAssert.AreEqual(new[] { Fn("===", "text", "text") }, Uses(model, "t_ck"));
    }

    [TestMethod]
    public void AnAnyUseIsMatchedByTheOperatorsNameAlone()
    {
        var model = Build(Mood + Op("=~=", "mood", "mood") + Op("=~=", "int8", "int8")
            + "CREATE TABLE public.t (m mood, CONSTRAINT t_ck CHECK (m =~= ANY ('{ok}'::mood[])));");

        CollectionAssert.AreEqual(Sorted(Fn("=~=", "mood", "mood"), Fn("=~=", "int8", "int8")), Uses(model, "t_ck"));
    }

    [TestMethod]
    public void IsDistinctFromAndNullIfUseTheEqualityOperatorOnTheirOperandsTypes()
    {
        var model = Build(Mood + Op("=", "mood", "text") + Op("=", "mood", "int8")
            + "CREATE TABLE public.t (m mood, "
            + "CONSTRAINT c_distinct CHECK (m IS DISTINCT FROM 'x'::text), "
            + "CONSTRAINT c_not_distinct CHECK (m IS NOT DISTINCT FROM 'x'::text), "
            + "CONSTRAINT c_nullif CHECK (NULLIF(m, 'x'::text) IS NULL));");

        CollectionAssert.AreEqual(new[] { Fn("=", "mood", "text") }, Uses(model, "c_distinct"));
        CollectionAssert.AreEqual(new[] { Fn("=", "mood", "text") }, Uses(model, "c_not_distinct"));
        CollectionAssert.AreEqual(new[] { Fn("=", "mood", "text") }, Uses(model, "c_nullif"));
    }

    /// <summary>The name of the function the operator <paramref name="name"/> on <paramref name="left"/> and <paramref name="right"/> runs.</summary>
    private static string Fn(string name, string? left, string right) => $"f_{Slug(name)}_{Slug(left ?? "none")}_{Slug(right)}";

    /// <summary>A function and the operator <paramref name="name"/> that runs it, in public.</summary>
    private static string Op(string name, string? left, string right, string language = "sql")
    {
        var function = Fn(name, left, right);
        var parameters = left is null ? $"b {right}" : $"a {left}, b {right}";
        var body = language switch
        {
            "plpgsql" => "AS $$ BEGIN RETURN true; END $$",
            "c" => $"AS 'operators', '{function}'",
            _ => "AS $$ SELECT true $$",
        };
        var operands = left is null ? $"RIGHTARG = {right}" : $"LEFTARG = {left}, RIGHTARG = {right}";
        return $"CREATE FUNCTION public.{function}({parameters}) RETURNS boolean LANGUAGE {language} IMMUTABLE {body}; "
            + $"CREATE OPERATOR public.{name} ({operands}, FUNCTION = public.{function}); ";
    }

    /// <summary><paramref name="count"/> domains, each over the one before: <c>prefix1</c> over <paramref name="baseType"/> up to <c>prefixN</c>.</summary>
    private static string Chain(string prefix, string baseType, int count)
        => string.Concat(Enumerable.Range(1, count).Select(level => $"CREATE DOMAIN public.{prefix}{level} AS {(level == 1 ? baseType : prefix + (level - 1))}; "));

    private static string Slug(string text) => string.Concat(text.Select(static c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : ((int)c).ToString("x", System.Globalization.CultureInfo.InvariantCulture)));

    private static string[] Sorted(params string[] functions) => [.. functions.Order(StringComparer.Ordinal)];

    /// <summary>The functions of the operators the constraint <paramref name="name"/> uses, in name order.</summary>
    private static string[] Uses(DatabaseModel model, string name)
        => [.. model.Constraints.Values.Single(constraint => constraint.Name == name).ReferencedOperators
            .Select(key => model.Operators[key].FunctionName!.Split('.')[^1])
            .Order(StringComparer.Ordinal)];

    private static DatabaseModel Build(string sql, params string[] searchPath)
    {
        var parser = searchPath.Length > 0 ? new PgQueryParser(searchPath[0]) : new PgQueryParser();
        return new SemanticPipeline().Execute([parser.Parse(sql)], searchPath: searchPath.Length > 0 ? searchPath : null);
    }
}
