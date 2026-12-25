// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): every kind of statement <see cref="SearchPathValidationPass"/> reads reports a name it writes without a schema that the project
/// declares only off the search path (G-93), with the owner it names, the place it points at, and the schemas it lists. The project's path is
/// <c>public</c> unless a test sets one; the objects are in <c>shop</c>.
/// </summary>
[TestClass]
public sealed class SearchPathValidationPassTests
{
    private const string File = "/project/sql/a.sql";

    private const string Shop = """
        CREATE SCHEMA shop;
        CREATE TABLE shop.customer (id bigint PRIMARY KEY);
        CREATE TYPE shop.mood AS ENUM ('ok');
        CREATE FUNCTION shop.order_total(p bigint) RETURNS numeric LANGUAGE sql AS $$ SELECT 1::numeric $$;

        """;

    private static DatabaseModel Build(string sql, params string[] searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Shop + sql) with { FilePath = File }], searchPath: searchPath.Length > 0 ? searchPath : null);

    private static SemanticDiagnostic[] Errors(DatabaseModel model)
        => [.. model.Diagnostics.Where(static diagnostic => diagnostic.Source == "SearchPathValidationPass")];

    private static string Dump(DatabaseModel model) => string.Join(" | ", model.Diagnostics.Select(static diagnostic => $"{diagnostic.Severity}: {diagnostic.Message}"));

    private static void AssertReported(DatabaseModel model, string owner, string reference)
        => Assert.IsTrue(
            Errors(model).Any(error => error.Message.StartsWith(owner + " references " + reference + " without a schema", StringComparison.Ordinal)),
            $"{owner} / {reference}: {Dump(model)}");

    [TestMethod]
    public void ANullArgumentIsRefusedByName()
    {
        var pass = new SearchPathValidationPass();

        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => pass.Execute(null!, [])).ParamName);
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => pass.Execute(DatabaseModel.Empty, null!)).ParamName);
    }

    [TestMethod]
    public void AProceduresBodyAndSignatureAreRead()
    {
        var model = Build("CREATE PROCEDURE shop.p(m mood) LANGUAGE sql AS $$ SELECT count(*) FROM customer $$;");

        AssertReported(model, "Procedure 'shop.p'", "the relation 'customer'");
        AssertReported(model, "Procedure 'shop.p'", "the type 'mood'");
    }

    [TestMethod]
    public void AFunctionsResultTypeIsRead()
        => AssertReported(Build("CREATE FUNCTION shop.g() RETURNS mood LANGUAGE sql AS $$ SELECT 'ok'::shop.mood $$;"), "Function 'shop.g'", "the type 'mood'");

    [TestMethod]
    public void ATypeAQueryCastsToIsRead()
        => AssertReported(Build("CREATE VIEW shop.v AS SELECT 'ok'::mood AS m;"), "View 'shop.v'", "the type 'mood'");

    [TestMethod]
    public void AColumnAddedByAlterTableIsRead()
    {
        var model = Build("ALTER TABLE shop.customer ADD COLUMN m mood;");

        AssertReported(model, "Column 'shop.customer.m'", "the type 'mood'");
    }

    [TestMethod]
    public void AGeneratedColumnsExpressionIsRead()
        => AssertReported(Build("CREATE TABLE shop.t (id bigint, g numeric GENERATED ALWAYS AS (order_total(id)) STORED);"), "Column 'shop.t.g'", "the function 'order_total'");

    [TestMethod]
    public void AnIndexsPredicateIsRead()
        => AssertReported(Build("CREATE INDEX i ON shop.customer (id) WHERE order_total(id) > 0;"), "Index 'shop.i'", "the function 'order_total'");

    [TestMethod]
    public void ADomainsCheckIsRead()
        => AssertReported(Build("CREATE DOMAIN shop.d AS bigint CHECK (order_total(VALUE) > 0);"), "Domain 'shop.d'", "the function 'order_total'");

    [TestMethod]
    public void ARangeTypesSubtypeIsRead()
        => AssertReported(Build("CREATE TYPE shop.r AS RANGE (subtype = mood);"), "Type 'shop.r'", "the type 'mood'");

    [TestMethod]
    public void ATriggersFunctionAndWhenConditionAreRead()
    {
        var model = Build("""
            CREATE FUNCTION shop.tf() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER trg BEFORE INSERT ON shop.customer FOR EACH ROW WHEN (order_total(NEW.id) > 0) EXECUTE FUNCTION tf();
            """);

        AssertReported(model, "Trigger 'trg' on 'shop.customer'", "the function 'tf'");
        AssertReported(model, "Trigger 'trg' on 'shop.customer'", "the function 'order_total'");
    }

    [TestMethod]
    public void ACastsTypesFunctionAndArgumentTypesAreRead()
    {
        var model = Build("""
            CREATE TYPE shop.a AS (x int);
            CREATE TYPE shop.b AS (y int);
            CREATE TYPE shop.c AS (z int);
            CREATE FUNCTION shop.conv(shop.c) RETURNS shop.b LANGUAGE sql AS 'SELECT NULL::shop.b';
            CREATE CAST (a AS b) WITH FUNCTION conv(c);
            """);

        var cast = Errors(model).Where(static error => error.Message.StartsWith("Cast '", StringComparison.Ordinal)).Select(static error => error.Message).ToArray();
        Assert.HasCount(4, cast, Dump(model));
        Assert.IsTrue(cast.Any(static message => message.Contains("the type 'a' without", StringComparison.Ordinal)), Dump(model));
        Assert.IsTrue(cast.Any(static message => message.Contains("the type 'b' without", StringComparison.Ordinal)), Dump(model));
        Assert.IsTrue(cast.Any(static message => message.Contains("the function 'conv' without", StringComparison.Ordinal)), Dump(model));
        Assert.IsTrue(cast.Any(static message => message.Contains("the type 'c' without", StringComparison.Ordinal)), Dump(model));
    }

    [TestMethod]
    public void AnAggregatesArgumentsAndItsTypeAndFunctionOptionsAreRead()
    {
        var model = Build("""
            CREATE TYPE shop.st AS (n int);
            CREATE TYPE shop.md AS ENUM ('ok');
            CREATE FUNCTION shop.sf(shop.st, shop.mood) RETURNS shop.st LANGUAGE sql AS 'SELECT $1';
            CREATE AGGREGATE shop.agg(mood) (sfunc = sf, stype = st, initcond = '(0)');
            CREATE AGGREGATE shop.vagg(VARIADIC md[]) (sfunc = array_cat, stype = shop.md[]);
            """);

        AssertReported(model, "Aggregate 'agg'", "the type 'mood'");
        AssertReported(model, "Aggregate 'agg'", "the function 'sf'");
        AssertReported(model, "Aggregate 'agg'", "the type 'st'");
        AssertReported(model, "Aggregate 'vagg'", "the type 'md'");
        Assert.HasCount(4, Errors(model).Where(static error => error.Message.StartsWith("Aggregate '", StringComparison.Ordinal)).ToArray(), Dump(model));
    }

    [TestMethod]
    public void AnOperatorsTypesAndFunctionsAreRead()
    {
        var model = Build("""
            CREATE TYPE shop.l AS (x int);
            CREATE TYPE shop.r AS (y int);
            CREATE FUNCTION shop.f3(shop.l, shop.r) RETURNS boolean LANGUAGE sql AS 'SELECT true';
            CREATE FUNCTION shop.rs(internal, oid, internal, integer) RETURNS float8 LANGUAGE internal AS 'eqsel';
            CREATE FUNCTION shop.js(internal, oid, internal, smallint, internal) RETURNS float8 LANGUAGE internal AS 'eqjoinsel';
            CREATE OPERATOR shop.=== (LEFTARG = l, RIGHTARG = r, FUNCTION = f3, RESTRICT = rs, JOIN = js);
            """);

        var owner = Errors(model).Select(static error => error.Message).FirstOrDefault(static message => message.StartsWith("Operator '", StringComparison.Ordinal));
        Assert.IsNotNull(owner, Dump(model));
        var prefix = owner[..owner.IndexOf(" references ", StringComparison.Ordinal)];
        AssertReported(model, prefix, "the type 'l'");
        AssertReported(model, prefix, "the type 'r'");
        AssertReported(model, prefix, "the function 'f3'");
        AssertReported(model, prefix, "the function 'rs'");
        AssertReported(model, prefix, "the function 'js'");
    }

    [TestMethod]
    public void AnEventTriggersFunctionIsRead()
        => AssertReported(
            Build("CREATE FUNCTION shop.etf() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$; CREATE EVENT TRIGGER et ON ddl_command_start EXECUTE FUNCTION etf();"),
            "Event trigger 'et'",
            "the function 'etf'");

    [TestMethod]
    public void APolicysUsingAndWithCheckAreRead()
    {
        var model = Build("""
            CREATE FUNCTION shop.allowed(bigint) RETURNS boolean LANGUAGE sql AS 'SELECT true';
            CREATE POLICY pol ON shop.customer USING (order_total(id) > 0) WITH CHECK (allowed(id));
            """);

        AssertReported(model, "Policy 'pol' on 'shop.customer'", "the function 'order_total'");
        AssertReported(model, "Policy 'pol' on 'shop.customer'", "the function 'allowed'");
    }

    [TestMethod]
    public void AnAggregateATableAndAViewAreFoundByName()
    {
        var model = Build("""
            CREATE AGGREGATE shop.total(bigint) (sfunc = int8pl, stype = bigint);
            CREATE VIEW shop.vw AS SELECT id FROM shop.customer;
            CREATE VIEW shop.v AS SELECT total(id) FROM shop.customer;
            CREATE FUNCTION shop.by_row(r customer) RETURNS int LANGUAGE sql AS 'SELECT 1';
            CREATE FUNCTION shop.by_view(r vw) RETURNS int LANGUAGE sql AS 'SELECT 1';
            """);

        AssertReported(model, "View 'shop.v'", "the function 'total'");
        AssertReported(model, "Function 'shop.by_row'", "the type 'customer'");
        AssertReported(model, "Function 'shop.by_view'", "the type 'vw'");
    }

    [TestMethod]
    public void AProcedureASqlFunctionCallsIsFoundByName()
        => AssertReported(
            Build("CREATE PROCEDURE shop.pr() LANGUAGE sql AS 'SELECT 1'; CREATE FUNCTION shop.f() RETURNS void LANGUAGE sql AS $$ CALL pr() $$;"),
            "Function 'shop.f'",
            "the function 'pr'");

    [TestMethod]
    public void EachNameIsReportedOncePerOwnerAndEveryDifferentNameIsReported()
    {
        var model = Build("CREATE FUNCTION shop.h(m mood, c customer) RETURNS mood LANGUAGE sql AS $$ SELECT 'ok'::shop.mood $$;");

        var errors = Errors(model).Where(static error => error.Message.StartsWith("Function 'shop.h'", StringComparison.Ordinal)).Select(static error => error.Message).ToArray();
        Assert.HasCount(2, errors, Dump(model));
        Assert.AreEqual(1, errors.Count(static message => message.Contains("the type 'mood'", StringComparison.Ordinal)), Dump(model));
        Assert.AreEqual(1, errors.Count(static message => message.Contains("the type 'customer'", StringComparison.Ordinal)), Dump(model));
    }

    [TestMethod]
    public void TheMessageListsThePathAndEverySchemaInOrderAndSuggestsTheFirst()
    {
        var model = Build("CREATE SCHEMA zoo; CREATE TYPE zoo.mood AS ENUM ('ok'); CREATE SCHEMA other; CREATE TABLE other.t (m mood);", "other", "public");

        var error = Errors(model).Single();
        Assert.AreEqual(
            "Column 'other.t.m' references the type 'mood' without a schema, and it is not on the search path (other, public): it is in schema 'shop, zoo'. "
            + "PostgreSQL will not find it. Write it as shop.mood, or add shop to \"searchPath\" in hkmast.json.",
            error.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        CollectionAssert.AreEqual(new[] { "shop", "zoo" }, model.SearchPathFindings.Single().ToArray());
    }

    [TestMethod]
    public void AColumnsTypeIsPlacedAtTheTypeAndItsDefaultAtTheColumn()
    {
        var model = Build("CREATE TABLE shop.t (\n  id int,\n  m\n    mood DEFAULT order_total(1)\n);");

        var errors = Errors(model);
        Assert.AreEqual(new SemanticLocation(File, 8) { Column = 5, EndLine = 8, EndColumn = 9 }, errors.Single(static error => error.Message.Contains("the type 'mood'", StringComparison.Ordinal)).Location);
        Assert.AreEqual(new SemanticLocation(File, 7) { Column = 3, EndLine = 7, EndColumn = 4 }, errors.Single(static error => error.Message.Contains("the function 'order_total'", StringComparison.Ordinal)).Location);
    }

    [TestMethod]
    public void ATypedTablesColumnWithNoTypeOfItsOwnIsPlacedAtTheColumn()
    {
        var model = Build("CREATE TYPE shop.pair AS (a int, m mood);\nCREATE TABLE shop.tt OF shop.pair (\n  a WITH OPTIONS DEFAULT 1,\n  m WITH OPTIONS NOT NULL\n);");

        var error = Errors(model).Single(static error => error.Message.StartsWith("Column 'shop.tt.m'", StringComparison.Ordinal));
        Assert.AreEqual(new SemanticLocation(File, 8) { Column = 3, EndLine = 8, EndColumn = 4 }, error.Location, Dump(model));
    }
}
