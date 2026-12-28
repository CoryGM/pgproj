// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): what <see cref="PlpgsqlBodyReferencePass"/> records and reports of a PL/pgSQL body (G-303a, G-303b), beyond
/// <see cref="PlpgsqlBodyReferenceTests"/>: only a PL/pgSQL routine gets references; what the body creates, a trigger's transition table, and a system
/// relation give no column; a sequence is found in its own schema or along a tenant's path; a call is recorded with its schema; an aggregate or a project
/// procedure is not missing; which schemas are the project's; and a table and a function with names that look alike are each reported.
/// </summary>
[TestClass]
public sealed class PlpgsqlBodyReferencePassTests
{
    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], schemas: schemas);

    private static string[] BodyWarnings(DatabaseModel model)
        => [.. model.Diagnostics.Where(static diagnostic => diagnostic.Source == "PlpgsqlBodyReferencePass").Select(static diagnostic => diagnostic.Message)];

    private static string Function(string body, string schema = "public") => $"CREATE FUNCTION {schema}.f() RETURNS int LANGUAGE plpgsql AS $$ {body} $$;";

    private static PlpgsqlBodyReferences References(DatabaseModel model, string key = "public.f()")
        => model.Functions[key].PlpgsqlReferences ?? throw new AssertFailedException("no references for " + key);

    [TestMethod]
    public void ANullArgumentIsRefusedByName()
    {
        var pass = new PlpgsqlBodyReferencePass();

        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => pass.Execute(null!, [])).ParamName);
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => pass.Execute(DatabaseModel.Empty, null!)).ParamName);
    }

    [TestMethod]
    public void OnlyAPlpgsqlRoutineHasBodyReferences()
    {
        var model = Build("""
            CREATE TABLE public.orders (id int);
            CREATE FUNCTION public.s() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) FROM orders';
            CREATE PROCEDURE public.sp() LANGUAGE sql AS 'SELECT count(*) FROM orders';
            CREATE PROCEDURE public.pp() LANGUAGE plpgsql AS $$ BEGIN PERFORM 1 FROM orders; END $$;
            """);

        Assert.IsNull(model.Functions["public.s()"].PlpgsqlReferences);
        Assert.IsNull(model.Procedures["public.sp()"].PlpgsqlReferences);
        CollectionAssert.AreEqual(new[] { new BodyRelation(null, "orders") }, model.Procedures["public.pp()"].PlpgsqlReferences?.Relations.ToArray());
    }

    [TestMethod]
    public void ATableOrViewTheBodyCreatesIsNeitherMissingNorAColumnsTable()
    {
        var model = Build(Function("DECLARE v int; BEGIN CREATE TEMP TABLE tmp (a int); INSERT INTO tmp VALUES (1); SELECT tmp.a INTO v FROM tmp; CREATE VIEW vv AS SELECT 1 AS b; SELECT vv.b INTO v FROM vv; RETURN v; END"));

        CollectionAssert.AreEqual(Array.Empty<string>(), BodyWarnings(model));
        Assert.IsEmpty(References(model).Columns);
    }

    [TestMethod]
    public void ATransitionTableAndASystemRelationGiveNoColumn()
    {
        var model = Build("""
            CREATE TABLE public.orders (id int);
            CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ DECLARE v int; BEGIN SELECT new_rows.id INTO v FROM new_rows; SELECT pg_class.relpages INTO v FROM pg_class LIMIT 1; SELECT o.id INTO v FROM orders o; RETURN NULL; END $$;
            CREATE TRIGGER t AFTER INSERT ON public.orders REFERENCING NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION public.f();
            """);

        CollectionAssert.AreEqual(new[] { new BodyColumn(null, "orders", "id") }, References(model).Columns.ToArray());
    }

    [TestMethod]
    public void ASequenceInAnotherSchemaIsFoundThere()
    {
        var model = Build("CREATE SEQUENCE app.ticket_seq; CREATE TABLE app.t (id int);" + Function("DECLARE v bigint; BEGIN SELECT last_value INTO v FROM app.ticket_seq; RETURN 1; END"));

        CollectionAssert.AreEqual(Array.Empty<string>(), BodyWarnings(model));
        Assert.IsEmpty(References(model).Relations);
    }

    [TestMethod]
    public void ATenantsSequenceIsFoundAlongTheTenantsPath()
    {
        var shared = new PgQueryParser().Parse("CREATE TABLE public.shared (id int);");
        var template = new PgQueryParser("tenant").Parse(
            "CREATE SEQUENCE ticket_seq; CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $$ DECLARE v bigint; BEGIN SELECT last_value INTO v FROM ticket_seq; RETURN 1; END $$;")
            with { SearchPath = ["tenant", "public"] };

        var model = new SemanticPipeline().Execute([shared, template]);

        CollectionAssert.AreEqual(Array.Empty<string>(), BodyWarnings(model));
        Assert.IsEmpty(References(model, "tenant.f()").Relations);
    }

    [TestMethod]
    public void ACallIsRecordedWithTheSchemaItWasWrittenWith()
    {
        var model = Build("CREATE SCHEMA app; CREATE FUNCTION app.g() RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE FUNCTION public.h() RETURNS int LANGUAGE sql AS 'SELECT 1';"
            + Function("BEGIN PERFORM app.g(); PERFORM h(); RETURN 1; END"));

        CollectionAssert.AreEquivalent(new[] { new BodyFunction("app", "g"), new BodyFunction(null, "h") }, References(model).Functions.ToArray());
    }

    [TestMethod]
    public void AProjectAggregateIsNotMissing()
    {
        var model = Build("CREATE TABLE public.orders (id int); CREATE AGGREGATE public.my_sum(int) (sfunc = int4pl, stype = int);"
            + Function("DECLARE v int; BEGIN SELECT my_sum(o.id) INTO v FROM orders o; RETURN v; END"));

        CollectionAssert.AreEqual(Array.Empty<string>(), BodyWarnings(model));
    }

    [TestMethod]
    public void AProcedureIsFoundByItsNameAndTheSchemaItWasWrittenWith()
    {
        var model = Build("CREATE SCHEMA app; CREATE PROCEDURE app.pr() LANGUAGE sql AS 'SELECT 1';"
            + Function("BEGIN CALL app.pr(); CALL elsewhere.pr(); CALL app.nope(); RETURN 1; END"));

        var warnings = BodyWarnings(model);
        Assert.HasCount(2, warnings, string.Join('\n', warnings));
        Assert.IsTrue(warnings.Any(static warning => warning.Contains("calls function 'elsewhere.pr'", StringComparison.Ordinal)), string.Join('\n', warnings));
        Assert.IsTrue(warnings.Any(static warning => warning.Contains("calls function 'app.nope'", StringComparison.Ordinal)), string.Join('\n', warnings));
    }

    [TestMethod]
    public void ASchemaWithOnlyATableIsTheProjects()
    {
        var model = Build("CREATE TABLE app.t (id int);" + Function("BEGIN PERFORM 1 FROM app.missing; RETURN 1; END"));

        StringAssert.Contains(BodyWarnings(model).Single(), "'app.missing'");
    }

    [TestMethod]
    public void ASchemaInTheProjectsSchemaListIsTheProjects()
    {
        var model = Build(Function("BEGIN PERFORM 1 FROM ext.missing; RETURN 1; END"), schemas: ["public", "ext"]);

        StringAssert.Contains(BodyWarnings(model).Single(), "'ext.missing'");
    }

    [TestMethod]
    public void ASchemaTheProjectHasNothingInIsNotReportedEvenWhenTheProjectHasNoTableViewOrSequence()
        => CollectionAssert.AreEqual(Array.Empty<string>(), BodyWarnings(Build(Function("BEGIN PERFORM 1 FROM ext.thing; RETURN 1; END"))));

    [TestMethod]
    public void ASchemaTheProjectHasNothingInIsNotReportedEvenWhenTheProjectHasNoFunction()
        => CollectionAssert.AreEqual(
            Array.Empty<string>(),
            BodyWarnings(Build("CREATE PROCEDURE public.p() LANGUAGE plpgsql AS $$ BEGIN PERFORM 1 FROM ext.thing; END $$;")));

    [TestMethod]
    public void ATableAndAFunctionWhoseNamesLookAlikeAreEachReported()
    {
        var model = Build(Function("""DECLARE v int; BEGIN SELECT x() INTO v FROM "function:x"; SELECT "relation:y"() INTO v FROM y; RETURN 1; END"""));

        var warnings = BodyWarnings(model);
        Assert.HasCount(4, warnings, string.Join('\n', warnings));
    }
}
