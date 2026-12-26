using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-482: unqualified names that were looked up in the object's own schema before, or instead of, the search path now resolve as PostgreSQL resolves them: a
/// view's cast type, a relation in a PL/pgSQL body, a type or collation in a publication row filter, and an operator on types in <c>public</c>.
/// </summary>
[TestClass]
public sealed class SearchPathResolutionTests
{
    private const string TwoMoods = "CREATE SCHEMA app; CREATE TYPE public.mood AS ENUM ('a'); CREATE TYPE app.mood AS ENUM ('a'); ";

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], ["public", "app"], searchPath: searchPath ?? ["public"]);

    private static string[] Messages(DatabaseModel model, string source)
        => model.Diagnostics.Where(diagnostic => diagnostic.Source == source).Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    public void AViewsCastTypeIsTheFirstOnTheSearchPathNotTheViewsSchema()
    {
        // Act: PostgreSQL binds mood to public.mood (atttypid::regtype is mood with the path public).
        var model = Build(TwoMoods + "CREATE VIEW app.v AS SELECT 'a'::mood AS m;");

        // Assert
        CollectionAssert.AreEqual(new[] { "public.mood" }, model.Views["app.v"].ReferencedTypes.ToArray());
    }

    [TestMethod]
    public void AViewsCastTypeOnlyInItsOwnSchemaIsStillBoundAndReported()
    {
        // Act: off the path, the owner's schema still binds it, and SearchPathValidationPass reports it, as before.
        var model = Build("CREATE SCHEMA app; CREATE TYPE app.mood AS ENUM ('a'); CREATE VIEW app.v AS SELECT 'a'::mood AS m;");

        // Assert
        CollectionAssert.AreEqual(new[] { "app.mood" }, model.Views["app.v"].ReferencedTypes.ToArray());
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("mood", StringComparison.Ordinal)));
    }

    private const string Operators = TwoMoods + """
        CREATE FUNCTION public.eqf(public.mood, public.mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT $1 = $2 $$;
        CREATE FUNCTION app.eqf(app.mood, app.mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT $1 = $2 $$;
        CREATE OPERATOR public.=~= (LEFTARG = public.mood, RIGHTARG = public.mood, FUNCTION = public.eqf);
        CREATE OPERATOR app.=~= (LEFTARG = app.mood, RIGHTARG = app.mood, FUNCTION = app.eqf);
        CREATE OPERATOR public.=#= (LEFTARG = public.mood, RIGHTARG = public.mood, FUNCTION = public.eqf);
        CREATE OPERATOR app.=#= (LEFTARG = public.mood, RIGHTARG = public.mood, FUNCTION = public.eqf);
        CREATE TABLE public.t (a public.mood, b public.mood, CONSTRAINT k CHECK (a =~= b), CONSTRAINT k2 CHECK (a =#= b));
        """;

    [TestMethod]
    public void AnOperatorOnPublicTypesIsTheOneTakingThoseTypes()
    {
        // Act: with the path app, public, PostgreSQL links k to public.=~= only: app.=~= takes app.mood. Both were linked, as public.mood was looked for
        // along the path again and found as app.mood.
        var model = Build(Operators, ["app", "public"]);

        // Assert
        CollectionAssert.AreEqual(new[] { "public.=~=(mood,mood)" }, model.Constraints["public.t.k"].ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void AnOperatorInAnEarlierSchemaOfThePathHidesOneWithTheSameOperandTypes()
    {
        // Act: both =#= take public.mood; PostgreSQL links k2 to app's, the first on the path.
        var onApp = Build(Operators, ["app", "public"]);
        var onPublic = Build(Operators, ["public", "app"]);

        // Assert
        CollectionAssert.AreEqual(new[] { "app.=#=(mood,mood)" }, onApp.Constraints["public.t.k2"].ReferencedOperators.ToArray());
        CollectionAssert.AreEqual(new[] { "public.=#=(mood,mood)" }, onPublic.Constraints["public.t.k2"].ReferencedOperators.ToArray());
    }

    [TestMethod]
    public void AQualifiedOperatorIsNotHiddenByThePath()
    {
        // Act
        var model = Build(Operators.Replace("CHECK (a =#= b)", "CHECK (a OPERATOR(public.=#=) b)", StringComparison.Ordinal), ["app", "public"]);

        // Assert
        CollectionAssert.AreEqual(new[] { "public.=#=(mood,mood)" }, model.Constraints["public.t.k2"].ReferencedOperators.ToArray());
    }

    [TestMethod]
    [DataRow(null, "text")]
    [DataRow("public.mood", "public.mood")]
    [DataRow("  public.mood[]", "public.mood[]")]
    [DataRow("pg_catalog.int4", "int4")]
    [DataRow("app.mood", "app.mood")]
    public void TheSchemaKeepingFormKeepsPublicAndTakesNoTypeAsText(string? dataType, string expected)
        => Assert.AreEqual(expected, RoutineTypeNames.CanonicalizeKeepingSchema(dataType));

    private static string Function(string body, string settings = "")
        => $"CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql {settings} AS $$ BEGIN RETURN ({body}); END $$;";

    [TestMethod]
    [DataRow("CREATE SEQUENCE app.s; ", "SELECT last_value FROM s", "s", "app.s", DisplayName = "a sequence")]
    [DataRow("CREATE TABLE app.t (a bigint); ", "SELECT a FROM t", "t", "app.t", DisplayName = "a table")]
    public void ARelationOnlyInTheRoutinesOwnSchemaIsAWarning(string relation, string body, string name, string key)
    {
        // Act: PostgreSQL fails with relation "s" does not exist when the function runs on the path public.
        var model = Build("CREATE SCHEMA app; " + relation + Function(body));

        // Assert
        Assert.AreEqual(
            $"The PL/pgSQL body of function 'app.f()' names '{name}', which its search path (public) does not find: PostgreSQL looks the name up on the search path when the function runs, not in the function's schema, so {key} is not read. Qualify the name, or give the function SET search_path.",
            Messages(model, "PlpgsqlBodyReferencePass").Single());
    }

    [TestMethod]
    [DataRow("SET search_path = app", DisplayName = "its own search_path")]
    [DataRow("SET search_path = \"app\", public", DisplayName = "a quoted schema")]
    public void ARoutinesOwnSearchPathFindsTheRelation(string settings)
    {
        // Act
        var model = Build("CREATE SCHEMA app; CREATE SEQUENCE app.s; CREATE TABLE app.t (a bigint); " + Function("SELECT last_value FROM s) + (SELECT a FROM t", settings));

        // Assert
        Assert.IsEmpty(Messages(model, "PlpgsqlBodyReferencePass"));
    }

    [TestMethod]
    public void AQualifiedOrOnThePathRelationIsNoWarning()
    {
        // Act
        var model = Build("CREATE SCHEMA app; CREATE SEQUENCE app.s; CREATE SEQUENCE public.p; " + Function("SELECT last_value FROM app.s) + (SELECT last_value FROM p"));

        // Assert
        Assert.IsEmpty(Messages(model, "PlpgsqlBodyReferencePass"));
        Assert.IsEmpty(model.Functions["app.f()"].PlpgsqlReferences!.Relations);
    }

    [TestMethod]
    public void TheFirstSchemaOfThePathDecidesWhetherTheNameIsASequence()
    {
        // Act: with the path app, public, s is app's sequence, not public's table; with public, app it is the table.
        const string Sql = "CREATE SCHEMA app; CREATE SEQUENCE app.s; CREATE TABLE public.s (last_value bigint); ";
        var sequenceFirst = Build(Sql + Function("SELECT last_value FROM s"), ["app", "public"]);
        var tableFirst = Build(Sql + Function("SELECT last_value FROM s"), ["public", "app"]);

        // Assert
        Assert.IsEmpty(sequenceFirst.Functions["app.f()"].PlpgsqlReferences!.Relations);
        Assert.HasCount(1, tableFirst.Functions["app.f()"].PlpgsqlReferences!.Relations);
        Assert.IsEmpty(Messages(sequenceFirst, "PlpgsqlBodyReferencePass"));
        Assert.IsEmpty(Messages(tableFirst, "PlpgsqlBodyReferencePass"));
    }

    [TestMethod]
    public void ARowFilterCastToATypeOnlyInTheTablesSchemaIsRefusedForThePath()
    {
        // Act: PostgreSQL refuses it with type "lvl" does not exist.
        var model = Build("CREATE SCHEMA app; CREATE TYPE app.lvl AS ENUM ('a'); CREATE TABLE app.rt (id int PRIMARY KEY, s text); CREATE PUBLICATION pf FOR TABLE app.rt WHERE (s::lvl = 'a');");

        // Assert
        var diagnostic = model.Diagnostics.Single(static diagnostic => diagnostic.Message.Contains("lvl", StringComparison.Ordinal));
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.AreEqual("The publication pf, table app.rt: its row filter casts to the type lvl, which the search path (public) does not find; app.lvl is not on it. PostgreSQL looks an unqualified name up on the search path, not in the table's schema, so publish would fail with 'does not exist'.", diagnostic.Message);
    }

    [TestMethod]
    public void ARowFilterCollationOnlyInTheTablesSchemaIsRefusedForThePath()
    {
        // Act
        var model = Build("CREATE SCHEMA app; CREATE COLLATION app.cx (provider = icu, locale = 'und'); CREATE TABLE app.rt (id int PRIMARY KEY, s text); CREATE PUBLICATION pf FOR TABLE app.rt WHERE (s COLLATE cx = 'a');");

        // Assert
        var diagnostic = model.Diagnostics.Single(static diagnostic => diagnostic.Message.Contains("cx", StringComparison.Ordinal));
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.AreEqual("The publication pf, table app.rt: its row filter uses the collation cx, which the search path (public) does not find; app.cx is not on it. PostgreSQL looks an unqualified name up on the search path, not in the table's schema, so publish would fail with 'does not exist'.", diagnostic.Message);
    }

    [TestMethod]
    public void ARowFilterCastToAProjectTypeOnThePathIsStillUserDefined()
    {
        // Act
        var model = Build("CREATE SCHEMA app; CREATE TYPE public.lvl AS ENUM ('a'); CREATE TABLE app.rt (id int PRIMARY KEY, s text); CREATE PUBLICATION pf FOR TABLE app.rt WHERE (s::lvl = 'a');");

        // Assert
        StringAssert.Contains(model.Diagnostics.Single(static diagnostic => diagnostic.Message.Contains("lvl", StringComparison.Ordinal)).Message, "casts to the user-defined type lvl");
    }
}
